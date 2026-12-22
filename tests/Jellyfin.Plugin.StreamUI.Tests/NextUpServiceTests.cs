using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities.TV;

namespace Jellyfin.Plugin.StreamUI.Tests;

public class NextUpServiceTests
{
    private readonly WatchHistory _history = new();

    [Fact]
    public void FinishedShowComesBackWhenItIsWatchedAgain()
    {
        var show = _history.Show("First Show", 4);
        _history.Watched(show, daysAgo: 200);
        _history.Play(show[0], times: 2, daysAgo: 1);
        _history.NextEpisodes.Add(show[1]);

        Assert.Equal([show[1]], NextUp());
        Assert.True(_history.AskedForNextUp!.EnableRewatching);
    }

    [Fact]
    public void ShowThatWasOnlyMarkedAsWatchedStaysAway()
    {
        var show = _history.Show("First Show", 4);
        _history.Watched(show, daysAgo: 1);
        _history.NextEpisodes.Add(show[2]);

        Assert.Empty(NextUp());
    }

    [Fact]
    public void ShowThatWasLeftLongAgoStaysAway()
    {
        var show = _history.Show("First Show", 4);
        _history.Watched(show, daysAgo: 400);
        _history.Play(show[0], times: 2, daysAgo: 120);
        _history.NextEpisodes.Add(show[1]);

        Assert.Empty(NextUp());
    }

    [Theory]
    [InlineData(1, 3)] // one old episode in between: the place in the show is kept
    [InlineData(2, 2)] // two in a row: the show is being watched again
    public void UnwatchedEpisodeIsKeptUntilTheShowIsReallyWatchedAgain(int repeats, int expected)
    {
        var show = _history.Show("First Show", 5);
        _history.Watched(show[..3], daysAgo: 10);
        for (var i = 0; i < repeats; i++) _history.Play(show[i], times: 2, daysAgo: 5 - i);
        _history.NextEpisodes.AddRange([show[repeats], show[3]]);

        Assert.Equal([show[expected]], NextUp());
    }

    [Fact]
    public void OtherShowsKeepJellyfinsOrderAndTheLimitCountsWhatIsLeft()
    {
        var marked = _history.Show("Marked Show", 3);
        _history.Watched(marked, daysAgo: 0);
        var first = _history.Show("First Show", 3);
        var second = _history.Show("Second Show", 3);
        var third = _history.Show("Third Show", 3);
        _history.NextEpisodes.AddRange([marked[1], first[1], second[2], third[0]]);

        Assert.Equal([first[1], second[2]], NextUp(limit: 2));
    }

    private IReadOnlyList<Episode> NextUp(int limit = 24) => _history.NextUp.GetNextUp(WatchHistory.Viewer, null, limit, new DtoOptions(false));
}
