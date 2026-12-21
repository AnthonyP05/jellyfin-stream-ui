using System.Collections.Concurrent;
using System.Text;
using Jellyfin.Database.Implementations.Entities;

namespace Jellyfin.Plugin.StreamUI.Services;

/// <summary>
/// Remembers for a short while which items each user can see, because asking Jellyfin takes about a second on a
/// large library. An answer is only reused while the user's own access settings and the library are what they were
/// when it was asked for.
/// </summary>
internal sealed class VisibleItemCache
{
    /// <summary>Upper limit for changes that Jellyfin doesn't announce, such as a library being switched off.</summary>
    internal static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(2);

    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();
    private readonly Func<User, IEnumerable<Guid>> _query;
    private readonly TimeProvider _time;
    private int _libraryVersion;

    /// <param name="query">Asks Jellyfin which items a user can see.</param>
    public VisibleItemCache(Func<User, IEnumerable<Guid>> query, TimeProvider time)
    {
        _query = query;
        _time = time;
    }

    /// <summary>Forgets every answer, because items or folders were added, changed or removed.</summary>
    public void Invalidate() => Interlocked.Increment(ref _libraryVersion);

    /// <summary>
    /// Gets the ids of the items the user can see.
    /// </summary>
    /// <param name="user">The user as Jellyfin returned it for this request, so that it has the current settings.</param>
    public VisibleItems GetFor(User user)
    {
        // Both are read before the query: a change during the query makes its answer unusable for the next request.
        var libraryVersion = Volatile.Read(ref _libraryVersion);
        var access = AccessSettingsOf(user);
        var now = _time.GetUtcNow();

        if (_entries.TryGetValue(user.Id, out var known)
            && known.LibraryVersion == libraryVersion
            && string.Equals(known.AccessSettings, access, StringComparison.Ordinal)
            && now - known.AskedAt < MaxAge)
        {
            return known.Items;
        }

        var items = new VisibleItems(_query(user).ToHashSet());
        _entries[user.Id] = new Entry(libraryVersion, access, now, items);

        foreach (var (id, entry) in _entries)
        {
            if (now - entry.AskedAt >= MaxAge)
            {
                _entries.TryRemove(id, out _);
            }
        }

        return items;
    }

    // Everything on the user that can decide about access, compared as a whole: library access, blocked and allowed
    // tags, unrated items and so on are all stored as permissions and preferences.
    private static string AccessSettingsOf(User user)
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

    private sealed record Entry(int LibraryVersion, string AccessSettings, DateTimeOffset AskedAt, VisibleItems Items);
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
