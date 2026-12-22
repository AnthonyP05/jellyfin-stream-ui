using System.Collections.Concurrent;
using System.Text;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamUI.Services;

/// <summary>
/// The movie and series catalog behind the home screen: metadata shared by all users, rebuilt in the background when
/// the library changes, and which part of it each user can see.
/// </summary>
public sealed class CatalogService : IDisposable
{
    // Library events cover every change worth showing; the maximum age is a safety net.
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(30);

    // An empty catalog is usually a new server whose first scan is still running.
    private static readonly TimeSpan MaxAgeWhenEmpty = TimeSpan.FromSeconds(30);

    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IUserDataManager _userDataManager;
    private readonly ILogger<CatalogService> _logger;
    private readonly BackgroundSnapshot<CatalogSnapshot> _snapshot;
    private readonly VisibleItemCache _visibleItems;

    // Jellyfin reads a user's data from the item it is given, and the items in a snapshot keep what was saved when they
    // were loaded. So everything saved since the server started is kept here.
    private readonly ConcurrentDictionary<(Guid UserId, Guid ItemId), UserItemData> _savedUserData = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="CatalogService"/> class.
    /// </summary>
    public CatalogService(
        ILibraryManager libraryManager,
        IUserManager userManager,
        IUserDataManager userDataManager,
        ILogger<CatalogService> logger)
        : this(libraryManager, userManager, userDataManager, logger, TimeProvider.System, null)
    {
    }

    internal CatalogService(
        ILibraryManager libraryManager,
        IUserManager userManager,
        IUserDataManager userDataManager,
        ILogger<CatalogService> logger,
        TimeProvider time,
        Func<CatalogSnapshot>? build)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _userDataManager = userDataManager;
        _logger = logger;
        _visibleItems = new VisibleItemCache(QueryVisibleIds, DescribeLibraries, logger, time);
        _snapshot = new BackgroundSnapshot<CatalogSnapshot>(
            () => BuildForRecentViewers(build ?? BuildSnapshot),
            snapshot => snapshot.Items.Count > 0 ? MaxAge : MaxAgeWhenEmpty,
            logger,
            time);

        _libraryManager.ItemAdded += OnItemChanged;
        _libraryManager.ItemUpdated += OnItemChanged;
        _libraryManager.ItemRemoved += OnItemChanged;
        _userDataManager.UserDataSaved += OnUserDataSaved;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _libraryManager.ItemAdded -= OnItemChanged;
        _libraryManager.ItemUpdated -= OnItemChanged;
        _libraryManager.ItemRemoved -= OnItemChanged;
        _userDataManager.UserDataSaved -= OnUserDataSaved;
        _snapshot.Dispose();
    }

    /// <summary>
    /// Gets the catalog items the user can see, newest first.
    /// </summary>
    /// <param name="user">The user as Jellyfin returned it for this request.</param>
    /// <param name="cancellationToken">Stops waiting for the first build.</param>
    internal async Task<CatalogView> GetViewAsync(User user, CancellationToken cancellationToken)
    {
        // Visibility comes second, so a change that was reported while waiting for the snapshot counts already.
        var snapshot = await _snapshot.GetAsync(cancellationToken).ConfigureAwait(false);
        return _visibleItems.GetFor(user).In(snapshot);
    }

    /// <summary>
    /// Gets the catalog ready, and what the given users can see of it, so that they don't have to wait for it.
    /// </summary>
    internal async Task PrepareAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken)
    {
        await _snapshot.GetAsync(cancellationToken).ConfigureAwait(false);
        PrepareVisibleItems(userIds, cancellationToken);
    }

    /// <summary>
    /// Gets what a user has set on an item of the catalog, such as My List, as it is now.
    /// </summary>
    internal UserItemData? GetUserData(User user, BaseItem item) =>
        _savedUserData.TryGetValue((user.Id, item.Id), out var saved) ? saved : _userDataManager.GetUserData(user, item);

    private void OnUserDataSaved(object? sender, UserDataSaveEventArgs e)
    {
        if (e.Item is Movie or Series)
        {
            _savedUserData[(e.UserId, e.Item.Id)] = e.UserData;
        }
    }

    private void OnItemChanged(object? sender, ItemChangeEventArgs e)
    {
        switch (e.Item)
        {
            case Movie or Series:
                _visibleItems.Invalidate();
                _snapshot.Invalidate();
                break;
            case Episode or { ExtraType: ExtraType.Trailer }:
                _snapshot.Invalidate();
                break;
            case Season or UserView:
                break;
            case Folder:
                // Libraries and the folders in them pass their tags and access rules on to their items.
                _visibleItems.Invalidate();
                break;
        }
    }

    // A rebuild mostly follows a change in the library, which also made what is known about every user unusable. Asking
    // again here means that nobody has to wait for it when they come back.
    private CatalogSnapshot BuildForRecentViewers(Func<CatalogSnapshot> build)
    {
        var snapshot = build();
        try
        {
            PrepareVisibleItems(_visibleItems.GetRecentViewers(), CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't prepare the catalog for all recent viewers. The others have to wait for it.");
        }

        return snapshot;
    }

    private void PrepareVisibleItems(IEnumerable<Guid> userIds, CancellationToken cancellationToken)
    {
        foreach (var userId in userIds)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Read just before the query, so that the user's current settings apply.
            if (_userManager.GetUserById(userId) is { } user)
            {
                _visibleItems.Prepare(user);
            }
        }
    }

    // What decides about access besides the users and the items, and is not reported when it changes: which libraries
    // there are, whether they are turned on and which folders belong to them. Jellyfin takes all of it from the same
    // objects in memory when it is asked what a user can see.
    private string DescribeLibraries()
    {
        var text = new StringBuilder();
        foreach (var library in _libraryManager.GetUserRootFolder().Children.OfType<CollectionFolder>())
        {
            text.Append(library.Id).Append(library.GetLibraryOptions().Enabled ? '+' : '-').Append(library.CollectionType)
                .Append(':').AppendJoin(',', library.PhysicalFolderIds).Append('|');
        }

        return text.ToString();
    }

    // Not GetItemIds, although only the ids are used: that call doesn't merge duplicate versions of a title.
    private IEnumerable<Guid> QueryVisibleIds(User user) =>
        _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series],
            Recursive = true,
            IsVirtualItem = false
        }).Select(i => i.Id);

    private CatalogSnapshot BuildSnapshot()
    {
        var allItems = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series],
            Recursive = true,
            IsVirtualItem = false
        }).OrderByDescending(i => i.DateCreated).ToList();

        var allEpisodes = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Episode],
            Recursive = true,
            IsVirtualItem = false
        }).OfType<Episode>().ToList();
        var episodes = allEpisodes.Where(e => e.SeriesId != Guid.Empty && (e.ParentIndexNumber ?? 1) > 0);

        var epMap = new Dictionary<Guid, (HashSet<int> Seasons, int EpCount, Episode SampleEp)>();
        foreach (var ep in episodes)
        {
            var seasonNum = ep.ParentIndexNumber ?? 1;
            if (!epMap.TryGetValue(ep.SeriesId, out var acc))
            {
                acc = ([seasonNum], 1, ep);
            }
            else
            {
                acc.Seasons.Add(seasonNum);
                acc.EpCount++;
            }
            epMap[ep.SeriesId] = acc;
        }

        var seriesStats = new Dictionary<Guid, SeriesMediaStats>(epMap.Count);
        foreach (var (seriesId, acc) in epMap)
        {
            var (res, hdr, aud) = InspectMediaStreams(acc.SampleEp.GetMediaStreams());
            seriesStats[seriesId] = new SeriesMediaStats(acc.Seasons.Count, acc.EpCount, res, hdr, aud);
        }

        var metaList = new List<CatalogItem>(allItems.Count);
        foreach (var item in allItems)
        {
            metaList.Add(BuildItem(item, seriesStats));
        }

        return new CatalogSnapshot(metaList) { ShowOfEpisode = MapToShows(allEpisodes) };
    }

    private static Dictionary<Guid, string> MapToShows(List<Episode> episodes)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal); // every episode brings its own copy of the key
        var shows = new Dictionary<Guid, string>(episodes.Count);
        foreach (var episode in episodes)
        {
            if (episode.SeriesPresentationUniqueKey is not { Length: > 0 } key) continue;
            if (!keys.TryGetValue(key, out var known)) keys.Add(known = key);
            shows[episode.Id] = known;
        }

        return shows;
    }

    private static CatalogItem BuildItem(BaseItem item, Dictionary<Guid, SeriesMediaStats> seriesStats)
    {
        // Empty values stay null so the serializer omits them from the catalog JSON.
        var type = "Movie";
        int? seasonCount = null;
        int? episodeCount = null;
        string? resolution = null;
        bool isHdr = false;
        string? audioBadge = null;
        int? endYear = item.EndDate?.Year;
        string? status = null;

        if (item is Series series)
        {
            type = "Series";
            status = series.Status?.ToString();
            if (seriesStats.TryGetValue(series.Id, out var st))
            {
                seasonCount = st.SeasonCount;
                episodeCount = st.EpisodeCount;
                resolution = st.Resolution;
                isHdr = st.IsHdr;
                audioBadge = st.AudioBadge;
            }
        }
        else
        {
            (resolution, isHdr, audioBadge) = InspectMediaStreams(item.GetMediaStreams());
        }

        var imageTags = new Dictionary<string, string>(StringComparer.Ordinal);
        AddImageTag(imageTags, item, ImageType.Primary, "Primary");
        AddImageTag(imageTags, item, ImageType.Thumb, "Thumb");
        AddImageTag(imageTags, item, ImageType.Logo, "Logo");

        var backdropTags = new List<string>(1);
        if (ImageTagOf(item, ImageType.Backdrop) is { } backdropTag)
        {
            backdropTags.Add(backdropTag);
        }

        var overview = item.Overview ?? string.Empty;
        if (overview.Length > 340)
        {
            overview = overview[..337].TrimEnd() + "...";
        }

        var localTrailerCount = item.GetExtras([ExtraType.Trailer]).Count();
        int? remoteTrailerCount = item.RemoteTrailers is { Count: > 0 } remoteTrailers ? remoteTrailers.Count : null;

        return new CatalogItem(
            item,
            item.Id.ToString("N"),
            item.Name ?? string.Empty,
            type,
            overview,
            item.Genres ?? [],
            item.Tags ?? [],
            (item.Studios ?? []).Select(s => (object)new { Name = s }).ToArray(),
            item.OfficialRating ?? string.Empty,
            item.CommunityRating,
            item.CriticRating,
            item.ProductionYear,
            endYear,
            status,
            item.RunTimeTicks,
            seasonCount,
            episodeCount,
            resolution,
            isHdr ? true : null,
            audioBadge,
            item.DateCreated,
            imageTags,
            backdropTags,
            localTrailerCount > 0 ? localTrailerCount : null,
            remoteTrailerCount);
    }

    private static void AddImageTag(Dictionary<string, string> dict, BaseItem item, ImageType type, string key)
    {
        if (ImageTagOf(item, type) is { } tag)
        {
            dict[key] = tag;
        }
    }

    // Pseudo image tag: hex ticks of the first image's DateModified, "1" when its info is missing, null when there is no image.
    private static string? ImageTagOf(BaseItem item, ImageType type)
    {
        if (!item.HasImage(type)) return null;
        var info = item.GetImageInfo(type, 0);
        return info is not null ? info.DateModified.Ticks.ToString("x") : "1";
    }

    private static (string? Resolution, bool IsHdr, string? AudioBadge) InspectMediaStreams(IReadOnlyList<MediaStream>? streams)
    {
        if (streams is null || streams.Count == 0)
        {
            return (null, false, null);
        }

        string? resolution = null;
        bool isHdr = false;
        string? audioBadge = null;

        var video = streams.FirstOrDefault(s => s.Type == MediaStreamType.Video);
        if (video is not null)
        {
            var w = video.Width ?? 0;
            var h = video.Height ?? 0;
            if (w >= 3800 || h >= 2100) resolution = "4K";
            else if (w >= 1200 || h >= 700) resolution = "HD";
            else if (w > 0 || h > 0) resolution = "SD";

            isHdr = video.VideoRange is not (VideoRange.SDR or VideoRange.Unknown);
        }

        var audio = streams.Where(s => s.Type == MediaStreamType.Audio)
            .OrderByDescending(s => s.Channels ?? 0)
            .FirstOrDefault();
        if (audio is not null)
        {
            var ch = audio.Channels ?? 0;
            var title = (audio.DisplayTitle ?? audio.Title ?? string.Empty).ToLowerInvariant();
            if (title.Contains("atmos")) audioBadge = "Atmos";
            else if (ch >= 8) audioBadge = "7.1";
            else if (ch >= 6) audioBadge = "5.1";
        }

        return (resolution, isHdr, audioBadge);
    }

    private sealed record SeriesMediaStats(int SeasonCount, int EpisodeCount, string? Resolution, bool IsHdr, string? AudioBadge);
}

/// <summary>
/// The metadata of every movie and series, newest first.
/// </summary>
internal sealed record CatalogSnapshot(List<CatalogItem> Items)
{
    /// <summary>Gets the key of the show for the id of each episode, specials included.</summary>
    public IReadOnlyDictionary<Guid, string> ShowOfEpisode { get; init; } = new Dictionary<Guid, string>();
}

/// <summary>
/// The part of a snapshot that one user can see.
/// </summary>
internal sealed record CatalogView(CatalogSnapshot Snapshot, List<CatalogItem> Items)
{
    /// <summary>Gets the library items behind <see cref="Items"/>, in the same order.</summary>
    public IReadOnlyList<BaseItem> BaseItems { get; } = Items.ConvertAll(i => i.BaseItem);
}

internal sealed record CatalogItem(
    BaseItem BaseItem,
    string Id,
    string Name,
    string Type,
    string Overview,
    string[] Genres,
    string[] Tags,
    object[] Studios,
    string OfficialRating,
    float? CommunityRating,
    float? CriticRating,
    int? ProductionYear,
    int? EndYear,
    string? Status,
    long? RunTimeTicks,
    int? SeasonCount,
    int? EpisodeCount,
    string? Resolution,
    bool? IsHdr,
    string? AudioBadge,
    DateTime DateCreated,
    Dictionary<string, string> ImageTags,
    List<string> BackdropImageTags,
    int? LocalTrailerCount,
    int? RemoteTrailerCount);
