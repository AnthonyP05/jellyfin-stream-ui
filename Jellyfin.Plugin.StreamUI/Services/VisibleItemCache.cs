using System.Text;
using Jellyfin.Database.Implementations.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamUI.Services;

/// <summary>
/// Remembers which items each user can see, because asking Jellyfin takes about a second on a large library. An
/// answer is only used while everything known to decide about access is what it was when it was asked for: the user's
/// own settings, the libraries, and the items and folders in them.
/// </summary>
internal sealed class VisibleItemCache
{
    /// <summary>
    /// An answer older than this is still given, but renewed in the background for the next request, in case something
    /// changed that nobody reported.
    /// </summary>
    internal static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(2);

    /// <summary>
    /// The oldest answer that is given, and how long somebody who doesn't come back is remembered. More than a day, so
    /// that people who watch every evening don't wait.
    /// </summary>
    internal static readonly TimeSpan MaxAge = TimeSpan.FromDays(2);

    private readonly Func<User, IEnumerable<Guid>> _query;
    private readonly Func<string> _describeLibraries;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, Viewer> _viewers = [];
    private int _itemChanges;

    /// <param name="query">Asks Jellyfin which items a user can see.</param>
    /// <param name="describeLibraries">
    /// Everything about the libraries that decides about access, as text. Called for every request.
    /// </param>
    public VisibleItemCache(Func<User, IEnumerable<Guid>> query, Func<string> describeLibraries, ILogger logger, TimeProvider time)
    {
        _query = query;
        _describeLibraries = describeLibraries;
        _logger = logger;
        _time = time;
    }

    /// <summary>Makes every answer unusable, because items or folders were added, changed or removed.</summary>
    public void Invalidate() => Interlocked.Increment(ref _itemChanges);

    /// <summary>
    /// Gets the ids of the items the user can see.
    /// </summary>
    /// <param name="user">The user as Jellyfin returned it for this request, so that it has the current settings.</param>
    public VisibleItems GetFor(User user)
    {
        var access = CurrentAccess(user);
        var now = _time.GetUtcNow();
        Viewer viewer;
        lock (_lock)
        {
            viewer = GetViewer(user.Id, now);
            viewer.AskedAt = now;
            if (viewer.Answer is { } answer && answer.IsUsable(access, now))
            {
                if (now - answer.QueriedAt >= FreshFor && !viewer.IsRenewing)
                {
                    viewer.IsRenewing = true;
                    _ = Task.Run(() => Renew(viewer, user, access));
                }

                return answer.Items;
            }
        }

        return Query(viewer, user, access);
    }

    /// <summary>
    /// Asks Jellyfin now if the user's next request would have to wait for the answer.
    /// </summary>
    /// <param name="user">The user as Jellyfin just returned it.</param>
    public void Prepare(User user)
    {
        var access = CurrentAccess(user);
        var now = _time.GetUtcNow();
        Viewer viewer;
        lock (_lock)
        {
            viewer = GetViewer(user.Id, now);
            if (viewer.Answer is { } answer && answer.IsUsable(access, now))
            {
                return;
            }
        }

        Query(viewer, user, access);
    }

    /// <summary>
    /// Gets the users who asked within <see cref="MaxAge"/>, and forgets the others.
    /// </summary>
    public List<Guid> GetRecentViewers()
    {
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            foreach (var (id, viewer) in _viewers)
            {
                if (now - viewer.AskedAt >= MaxAge)
                {
                    _viewers.Remove(id);
                }
            }

            return [.. _viewers.Keys];
        }
    }

    // The caller holds the lock.
    private Viewer GetViewer(Guid userId, DateTimeOffset now)
    {
        if (!_viewers.TryGetValue(userId, out var viewer))
        {
            _viewers[userId] = viewer = new Viewer { AskedAt = now };
        }

        return viewer;
    }

    private void Renew(Viewer viewer, User user, Access access)
    {
        try
        {
            Query(viewer, user, access);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't renew the list of items a user can see. The next request tries again.");
        }
        finally
        {
            lock (_lock)
            {
                viewer.IsRenewing = false;
            }
        }
    }

    /// <param name="access">What was true before the query.</param>
    private VisibleItems Query(Viewer viewer, User user, Access access)
    {
        var queriedAt = _time.GetUtcNow();
        var items = new VisibleItems(_query(user).ToHashSet());

        // Kept for later requests only if nothing changed during the query, and if no query that began later is done.
        var isCurrent = CurrentAccess(user) == access;
        lock (_lock)
        {
            if (isCurrent && !(viewer.Answer?.QueriedAt > queriedAt))
            {
                viewer.Answer = new Answer(access, queriedAt, items);
            }
        }

        return items;
    }

    private Access CurrentAccess(User user) =>
        new(Volatile.Read(ref _itemChanges), _describeLibraries(), DescribeSettings(user));

    // Everything on the user that can decide about access, compared as a whole: library access, blocked and allowed
    // tags, unrated items and so on are all stored as permissions and preferences.
    private static string DescribeSettings(User user)
    {
        var text = new StringBuilder();
        text.Append(user.MaxParentalRatingScore).Append('/').Append(user.MaxParentalRatingSubScore);
        foreach (var permission in user.Permissions.OrderBy(p => p.Kind))
        {
            text.Append('|').Append((int)permission.Kind).Append(permission.Value ? '+' : '-');
        }

        foreach (var preference in user.Preferences.OrderBy(p => p.Kind))
        {
            text.Append('|').Append((int)preference.Kind).Append('=').Append(preference.Value.Length).Append(':').Append(preference.Value);
        }

        return text.ToString();
    }

    private sealed record Access(int ItemChanges, string Libraries, string UserSettings);

    private sealed record Answer(Access Access, DateTimeOffset QueriedAt, VisibleItems Items)
    {
        public bool IsUsable(Access access, DateTimeOffset now) => Access == access && now - QueriedAt < MaxAge;
    }

    // Changed only while holding the lock.
    private sealed class Viewer
    {
        public DateTimeOffset AskedAt { get; set; }

        public Answer? Answer { get; set; }

        public bool IsRenewing { get; set; }
    }
}

/// <summary>
/// The items one user can see.
/// </summary>
internal sealed class VisibleItems(HashSet<Guid> ids)
{
    private CatalogView? _view;

    /// <summary>
    /// Gets the part of a snapshot that is visible, the same instance for as long as the snapshot is the same.
    /// </summary>
    public CatalogView In(CatalogSnapshot snapshot)
    {
        var view = _view;
        if (view is null || !ReferenceEquals(view.Snapshot, snapshot))
        {
            _view = view = new CatalogView(snapshot, snapshot.Items.Where(i => ids.Contains(i.BaseItem.Id)).ToList());
        }

        return view;
    }
}
