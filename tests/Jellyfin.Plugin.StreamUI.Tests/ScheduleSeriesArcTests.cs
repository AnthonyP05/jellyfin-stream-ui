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

    private static List<int> Air(string genre, bool isKidsFriendly, bool isAnime)
    {
        var seriesId = new Guid(1, 2, 3, [4, 5, 6, 7, 8, 9, 10, 11]);
        var seasons = Enumerable.Range(0, Seasons)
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

        var cursor = SeriesArcCursor.Create(seasons[0][0], seasons, channelNumber: 5, isSeriesChannel: false, daysSinceEpoch: 9000);
        return Enumerable.Range(0, 100)
            .Select(_ => cursor.TakeNext(_ => true)!)
            .Select(p => ((p.SeasonNumber - 1) * EpisodesPerSeason) + p.EpisodeNumber - 1)
            .ToList();
    }
}
