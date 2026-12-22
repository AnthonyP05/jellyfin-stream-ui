using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.StreamUI.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.TV;
using MediaBrowser.Model.Querying;

namespace Jellyfin.Plugin.StreamUI.Tests;

/// <summary>A few made-up shows, what one user has watched of them, and the services that look at it.</summary>
internal sealed class WatchHistory
{
    private readonly Dictionary<Guid, UserItemData> _plays = [];
    private readonly List<BaseItem> _items = [];

    public WatchHistory()
    {
        var series = ApiStub<ITVSeriesManager>.New().On(nameof(ITVSeriesManager.GetNextUp), args =>
        {
            AskedForNextUp = (NextUpQuery)args[0]!;
            return new QueryResult<BaseItem>(NextEpisodes);
        });
        var library = ApiStub<ILibraryManager>.New()
            .On(nameof(ILibraryManager.GetItemList), args => Find((InternalItemsQuery)args[0]!, args.Length > 1 ? args[1] as List<BaseItem> : null))
            .On(nameof(ILibraryManager.GetUserRootFolder), _ => new Libraries(this));
        var userData = ApiStub<IUserDataManager>.New().On(nameof(IUserDataManager.GetUserData), args => _plays.GetValueOrDefault(((BaseItem)args[1]!).Id));

        NextUp = new NextUpService(series.Object, library.Object, userData.Object);
        ContinueWatching = new ContinueWatchingService(NextUp, library.Object, userData.Object);
    }

    public static User Viewer { get; } = NewUser();

    public NextUpService NextUp { get; }

    public ContinueWatchingService ContinueWatching { get; }

    /// <summary>Gets what Jellyfin offers as next episodes.</summary>
    public List<BaseItem> NextEpisodes { get; } = [];

    public NextUpQuery? AskedForNextUp { get; private set; }

    public static User NewUser() => new("viewer", "provider", "reset");

    /// <summary>The library folder that the items of one kind are in.</summary>
    public Folder LibraryOf(BaseItem item) => new() { Id = item.ParentId };

    public Episode[] Show(string name, int episodes)
    {
        var seriesId = Guid.NewGuid();
        var show = Enumerable.Range(1, episodes).Select(number => new Episode
        {
            Id = Guid.NewGuid(),
            ParentId = Guid.NewGuid(),
            Name = $"{name} {number}",
            SeriesId = seriesId,
            SeriesPresentationUniqueKey = name,
            ParentIndexNumber = 1,
            IndexNumber = number
        }).ToArray();
        _items.AddRange(show);
        return show;
    }

    public Video Film(string name)
    {
        var film = new Video { Id = Guid.NewGuid(), ParentId = Guid.NewGuid(), Name = name };
        _items.Add(film);
        return film;
    }

    public void Watched(IEnumerable<Episode> episodes, int daysAgo)
    {
        foreach (var episode in episodes) Play(episode, times: 1, daysAgo);
    }

    /// <summary>Watched to the end.</summary>
    public void Play(BaseItem item, int times, int daysAgo) => Save(item, played: true, times, position: 0, daysAgo);

    /// <summary>Stopped halfway.</summary>
    public void Leave(BaseItem item, int daysAgo, bool played = false, int times = 1) => Save(item, played, times, position: 42, daysAgo);

    private void Save(BaseItem item, bool played, int times, long position, int daysAgo) => _plays[item.Id] = new UserItemData
    {
        Key = "k", Played = played, PlayCount = times, PlaybackPositionTicks = position, LastPlayedDate = DateTime.UtcNow.AddDays(-daysAgo)
    };

    private List<BaseItem> Find(InternalItemsQuery query, List<BaseItem>? libraries)
    {
        Assert.Empty(query.AncestorIds); // titles can have lost those links
        if (query.IsResumable == true)
        {
            return _items.Where(item => _plays.GetValueOrDefault(item.Id)?.PlaybackPositionTicks > 0)
                .Where(item => libraries is null || libraries.Any(library => library.Id == item.ParentId)).ToList();
        }

        Assert.True(query.IsPlayed);
        Assert.Equal([(ItemSortBy.DatePlayed, SortOrder.Descending)], query.OrderBy);
        return _items.OfType<Episode>().Where(e => e.SeriesPresentationUniqueKey == query.SeriesPresentationUniqueKey && _plays.GetValueOrDefault(e.Id)?.Played == true)
            .OrderByDescending(e => _plays[e.Id].LastPlayedDate).Take(query.Limit!.Value).ToList<BaseItem>();
    }

    private sealed class Libraries(WatchHistory history) : Folder
    {
        public override IReadOnlyList<BaseItem> GetChildren(User user, bool includeLinkedChildren, InternalItemsQuery? query = null) =>
            history._items.Select(history.LibraryOf).ToList<BaseItem>();
    }
}
