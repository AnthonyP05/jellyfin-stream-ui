using Jellyfin.Plugin.StreamUI.Services.Scheduling;

namespace Jellyfin.Plugin.StreamUI.Tests;

public class ScheduleSeriesArcTests
{
    private const int Seasons = 4;
    private const int EpisodesPerSeason = 20;

    [Theory]
    [InlineData("Drama", true, false)]
    [InlineData("Drama", false, false)]
    [InlineData("Family", true, true)]
    public void ShowsWithAStoryAirInOrder(string genre, bool isKidsFriendly, bool isAnime)
    {
        var aired = Air(genre, isKidsFriendly, isAnime);

        // Every episode is followed by the next one, through all seasons and around
        Assert.All(aired.Zip(aired.Skip(1)), pair => Assert.Equal((pair.First + 1) % (Seasons * EpisodesPerSeason), pair.Second));
    }

    [Theory]
    [InlineData("Comedy", false)]
    [InlineData("Documentary", true)]
    public void OtherShowsJumpBetweenSeasons(string genre, bool isKidsFriendly)
    {
        var aired = Air(genre, isKidsFriendly, isAnime: false);

        Assert.Contains(aired.Zip(aired.Skip(1)), pair => pair.Second != (pair.First + 1) % (Seasons * EpisodesPerSeason));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void EveryEpisodeHasItsTurn(int seasonCount)
    {
        var seasons = Show("Comedy", isKidsFriendly: false, isAnime: false).Take(seasonCount).ToList();
        var cursor = SeriesArcCursor.Create(seasons[0][0], seasons, channelNumber: 5, isSeriesChannel: false, daysSinceEpoch: 9000);

        var aired = Enumerable.Range(0, 1500).Select(_ => cursor.TakeNext(_ => true, _ => true)!.Id).Distinct();

        Assert.Equal(seasonCount * EpisodesPerSeason, aired.Count());
    }

    [Theory]
    // What is up next is gone: the one after it, or the first one of the next season
    [InlineData(1, 7, 1, 8)]
    [InlineData(1, 19, 2, 0)]
    [InlineData(3, 19, 0, 0)]
    public void ARemovedEpisodeIsSkipped(int season, int episode, int nextSeason, int nextEpisode)
    {
        var seasons = Show("Drama", isKidsFriendly: false, isAnime: false);
        var expected = seasons[nextSeason][nextEpisode];
        var place = new ArcState(seasons[season][episode].Id, season, episode, AiredInArc: 3, Arc: 1);
        seasons[season].RemoveAt(episode);

        var cursor = SeriesArcCursor.Create(seasons[0][0], seasons, channelNumber: 5, isSeriesChannel: false, daysSinceEpoch: 9000, place);

        Assert.Equal(expected.Id, cursor.TakeNext(_ => true, _ => true)!.Id);
    }

    [Theory]
    [InlineData("Drama")]
    [InlineData("Comedy")]
    public void OnlyTheEpisodesOfTheChannelAir(string genre)
    {
        var seasons = Show(genre, isKidsFriendly: false, isAnime: false);
        // More than a dozen others between them
        List<Guid> shown = [seasons[0][3].Id, seasons[1][8].Id, seasons[3][17].Id];
        var cursor = SeriesArcCursor.Create(seasons[0][0], seasons, channelNumber: 5, isSeriesChannel: false, daysSinceEpoch: 9000);

        var aired = Enumerable.Range(0, 60).Select(_ => cursor.TakeNext(e => shown.Contains(e.Id), _ => true)?.Id).OfType<Guid>().ToList();

        Assert.Equal(shown.Order(), aired.Distinct().Order());
        if (genre == "Drama") Assert.All(aired.Zip(aired.Skip(1)), pair => Assert.Equal(shown[(shown.IndexOf(pair.First) + 1) % 3], pair.Second));
    }

    [Fact]
    public void AShowKeepsItsPlaceWhenNothingFits()
    {
        var seasons = Show("Drama", isKidsFriendly: false, isAnime: false);
        var cursor = SeriesArcCursor.Create(seasons[0][0], seasons, channelNumber: 5, isSeriesChannel: false, daysSinceEpoch: 9000);
        var place = cursor.State;

        Assert.Null(cursor.TakeNext(_ => false, _ => true));
        Assert.Null(cursor.TakeNext(_ => true, _ => false));

        Assert.Equal(place, cursor.State);
    }

    private static List<int> Air(string genre, bool isKidsFriendly, bool isAnime)
    {
        var seasons = Show(genre, isKidsFriendly, isAnime);
        var cursor = SeriesArcCursor.Create(seasons[0][0], seasons, channelNumber: 5, isSeriesChannel: false, daysSinceEpoch: 9000);
        return Enumerable.Range(0, 100)
            .Select(_ => cursor.TakeNext(_ => true, _ => true)!)
            .Select(p => ((p.SeasonNumber - 1) * EpisodesPerSeason) + p.EpisodeNumber - 1)
            .ToList();
    }

    private static List<List<ProgramItem>> Show(string genre, bool isKidsFriendly, bool isAnime)
    {
        var seriesId = new Guid(1, 2, 3, [4, 5, 6, 7, 8, 9, 10, 11]);
        return Enumerable.Range(0, Seasons)
            .Select(s => Enumerable.Range(0, EpisodesPerSeason)
                .Select(e => new ProgramItem
                {
                    Id = new Guid((s * EpisodesPerSeason) + e + 1, 0, 0, new byte[8]),
                    SeriesId = seriesId,
                    IsEpisode = true,
                    SeasonNumber = s + 1,
                    EpisodeNumber = e + 1,
                    Genres = [genre],
                    IsKidsFriendly = isKidsFriendly,
                    IsAnime = isAnime
                })
                .ToList())
            .ToList();
    }
}
