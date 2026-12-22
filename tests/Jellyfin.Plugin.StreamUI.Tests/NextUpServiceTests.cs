using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.StreamUI.Services;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.TV;
using MediaBrowser.Model.Querying;

namespace Jellyfin.Plugin.StreamUI.Tests;

public class NextUpServiceTests
{
    private static readonly User Viewer = new("viewer", "provider", "reset");

    private readonly Dictionary<Guid, UserItemData> _plays = [];
    private readonly List<BaseItem> _candidates = [];
    private NextUpQuery? _asked;

    [Fact]
    public void FinishedShowComesBackWhenItIsWatchedAgain()
    {
        var show = Show("First Show", 4);
        Watched(show, daysAgo: 200);
        Play(show[0], times: 2, daysAgo: 1);
        _candidates.Add(show[1]);

        Assert.Equal([show[1]], NextUp());
        Assert.True(_asked!.EnableRewatching);
    }

    [Fact]
    public void ShowThatWasOnlyMarkedAsWatchedStaysAway()
    {
        var show = Show("First Show", 4);
        Watched(show, daysAgo: 1);
        _candidates.Add(show[2]);

        Assert.Empty(NextUp());
    }

    [Fact]
    public void ShowThatWasLeftLongAgoStaysAway()
    {
        var show = Show("First Show", 4);
        Watched(show, daysAgo: 400);
        Play(show[0], times: 2, daysAgo: 120);
        _candidates.Add(show[1]);

        Assert.Empty(NextUp());
    }

    [Theory]
    [InlineData(1, 3)] // one old episode in between: the place in the show is kept
    [InlineData(2, 2)] // two in a row: the show is being watched again
    public void UnwatchedEpisodeIsKeptUntilTheShowIsReallyWatchedAgain(int repeats, int expected)
    {
        var show = Show("First Show", 5);
        Watched(show[..3], daysAgo: 10);
        for (var i = 0; i < repeats; i++) Play(show[i], times: 2, daysAgo: 5 - i);
        _candidates.AddRange([show[repeats], show[3]]);

        Assert.Equal([show[expected]], NextUp());
    }

    [Fact]
    public void OtherShowsKeepJellyfinsOrderAndTheLimitCountsWhatIsLeft()
    {
        var marked = Show("Marked Show", 3);
        Watched(marked, daysAgo: 0);
        var first = Show("First Show", 3);
        var second = Show("Second Show", 3);
        var third = Show("Third Show", 3);
        _candidates.AddRange([marked[1], first[1], second[2], third[0]]);

        Assert.Equal([first[1], second[2]], NextUp(limit: 2));
    }

    [Theory]
    [InlineData(3, true)] // finished the second episode after leaving the first
    [InlineData(1, false)] // left the first one again since
    public void NextEpisodeGoesBeforeAnOlderHalfWatchedOne(int leftDaysAgo, bool expected)
    {
        var show = Show("First Show", 4);
        Play(show[1], times: 1, daysAgo: 2);
        Leave(show[0], leftDaysAgo);
        _candidates.Add(show[2]);

        Assert.Equal(expected ? [show[2].SeriesId] : [], Ask().NewerThanHalfWatched);
    }

    [Fact]
    public void HalfWatchedNextEpisodeIsResumed()
    {
        var show = Show("First Show", 4);
        Leave(show[2], daysAgo: 5);
        Play(show[1], times: 1, daysAgo: 2);
        _candidates.Add(show[2]);

        Assert.Empty(Ask().NewerThanHalfWatched);
    }

    private IReadOnlyList<BaseItem> NextUp(int limit = 24) => Ask(limit).Episodes;

    private NextUpEpisodes Ask(int limit = 24)
    {
        var series = ApiStub<ITVSeriesManager>.New().On(nameof(ITVSeriesManager.GetNextUp), args =>
        {
            _asked = (NextUpQuery)args[0]!;
            return new QueryResult<BaseItem>(_candidates);
        });
        var library = ApiStub<ILibraryManager>.New().On(nameof(ILibraryManager.GetItemList), args =>
        {
            var query = (InternalItemsQuery)args[0]!;
            if (query.IsResumable == true) return _episodes.Where(e => _plays.GetValueOrDefault(e.Id)?.PlaybackPositionTicks > 0).ToList<BaseItem>();
            Assert.True(query.IsPlayed);
            Assert.Equal([(ItemSortBy.DatePlayed, SortOrder.Descending)], query.OrderBy);
            return _episodes.Where(e => e.SeriesPresentationUniqueKey == query.SeriesPresentationUniqueKey && _plays.GetValueOrDefault(e.Id)?.Played == true)
                .OrderByDescending(e => _plays[e.Id].LastPlayedDate).Take(query.Limit!.Value).ToList<BaseItem>();
        });
        var userData = ApiStub<IUserDataManager>.New().On(nameof(IUserDataManager.GetUserData), args => _plays.GetValueOrDefault(((BaseItem)args[1]!).Id));

        return new NextUpService(series.Object, library.Object, userData.Object).GetNextUp(Viewer, null, limit, new DtoOptions(false));
    }

    private readonly List<Episode> _episodes = [];

    private Episode[] Show(string name, int episodes)
    {
        var seriesId = Guid.NewGuid();
        var show = Enumerable.Range(1, episodes).Select(number => new Episode
        {
            Id = Guid.NewGuid(),
            Name = $"{name} {number}",
            SeriesId = seriesId,
            SeriesPresentationUniqueKey = name,
            ParentIndexNumber = 1,
            IndexNumber = number
        }).ToArray();
        _episodes.AddRange(show);
        return show;
    }

    private void Watched(IEnumerable<Episode> episodes, int daysAgo)
    {
        foreach (var episode in episodes) Play(episode, times: 1, daysAgo);
    }

    private void Leave(Episode episode, int daysAgo) =>
        _plays[episode.Id] = new UserItemData { Key = "k", PlayCount = 1, PlaybackPositionTicks = 42, LastPlayedDate = DateTime.UtcNow.AddDays(-daysAgo) };

    private void Play(Episode episode, int times, int daysAgo) =>
        _plays[episode.Id] = new UserItemData { Key = "k", Played = true, PlayCount = times, LastPlayedDate = DateTime.UtcNow.AddDays(-daysAgo) };
}
