using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.StreamUI.Tests;

public class ContinueWatchingServiceTests
{
    private readonly WatchHistory _history = new();

    [Fact]
    public void WhatWasWatchedLastComesFirst()
    {
        var film = _history.Film("First Film");
        var older = _history.Show("First Show", 3);
        var latest = _history.Show("Second Show", 3);
        _history.Leave(older[0], daysAgo: 9);
        _history.Leave(film, daysAgo: 5);
        _history.Play(latest[0], times: 1, daysAgo: 1);
        _history.NextEpisodes.Add(latest[1]);

        Assert.Equal([(latest[1], true), (film, false), (older[0], false)], Row());
        Assert.Equal([(latest[1], true), (film, false)], Row(limit: 2));
    }

    [Fact]
    public void LibraryHiddenFromTheHomeScreenStaysAway()
    {
        var hidden = _history.Film("Hidden Film");
        var film = _history.Film("First Film");
        _history.Leave(hidden, daysAgo: 1);
        _history.Leave(film, daysAgo: 2);
        var user = WatchHistory.NewUser();
        user.SetPreference(PreferenceKind.LatestItemExcludes, [_history.LibraryOf(hidden).Id]);

        Assert.Equal([(film, false)], Row(user));
        Assert.Equal([(hidden, false), (film, false)], Row());
    }

    [Theory]
    [InlineData(3, true)] // finished the second episode after leaving the first
    [InlineData(1, false)] // left the first one again since
    public void NextEpisodeGoesBeforeAnOlderHalfWatchedOne(int leftDaysAgo, bool expected)
    {
        var show = _history.Show("First Show", 4);
        _history.Play(show[1], times: 1, daysAgo: 2);
        _history.Leave(show[0], leftDaysAgo);
        _history.NextEpisodes.Add(show[2]);

        Assert.Equal([(expected ? show[2] : show[0], expected)], Row());
    }

    [Fact]
    public void HalfWatchedNextEpisodeIsResumed()
    {
        var show = _history.Show("First Show", 4);
        _history.Leave(show[2], daysAgo: 5);
        _history.Play(show[1], times: 1, daysAgo: 2);
        _history.NextEpisodes.Add(show[2]);

        Assert.Equal([(show[2], false)], Row());
    }

    [Fact]
    public void ShowHasOneEntryForTheEpisodeLeftLast()
    {
        var show = _history.Show("First Show", 4);
        _history.Leave(show[3], daysAgo: 3);
        _history.Leave(show[1], daysAgo: 1);
        _history.Leave(show[2], daysAgo: 2);

        Assert.Equal([(show[1], false)], Row());
    }

    [Theory]
    [InlineData(1, false)] // finished elsewhere, and a player that was still open noted its old place afterwards
    [InlineData(2, true)] // started again after it was finished
    public void OldPlaceInAFinishedEpisodeDoesNotCount(int timesStarted, bool expected)
    {
        var show = _history.Show("First Show", 4);
        _history.Leave(show[0], daysAgo: 1, played: true, timesStarted);
        _history.Leave(show[2], daysAgo: 2);
        _history.NextEpisodes.Add(show[2]);
        Assert.Equal([(expected ? show[0] : show[2], false)], Row());

        _history.Play(show[2], times: 1, daysAgo: 2);
        _history.NextEpisodes[0] = show[3];
        Assert.Equal([expected ? (show[0], false) : (show[3], true)], Row());
    }

    private List<(BaseItem Item, bool IsUpNext)> Row(User? user = null, int limit = 48) =>
        _history.ContinueWatching.GetEntries(user ?? WatchHistory.Viewer, limit, new DtoOptions(false)).Select(entry => (entry.Item, entry.IsUpNext)).ToList();
}
