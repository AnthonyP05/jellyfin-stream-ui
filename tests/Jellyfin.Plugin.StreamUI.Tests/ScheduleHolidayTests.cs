using Jellyfin.Plugin.StreamUI.Configuration;
using Jellyfin.Plugin.StreamUI.Services;

namespace Jellyfin.Plugin.StreamUI.Tests;

/// <summary>What the seasonal channel takes for a holiday title.</summary>
[Collection("Schedule")]
public class ScheduleHolidayTests
{
    private static readonly DateTime SixAm = new(2026, 12, 14, 6, 0, 0, DateTimeKind.Utc);

    private readonly ScheduleTestLibrary _library = ScheduleTestLibrary.CreateDefault();

    public ScheduleHolidayTests()
    {
        // With fewer than three holiday titles the channel falls back to others
        for (var i = 0; i < 3; i++) _library.Movies[i].Overview = "It is Christmas Eve.";
    }

    [Fact]
    public void ASeriesOnlyAirsItsHolidayEpisodes()
    {
        var episodes = _library.Episodes.Where(e => e.SeriesId == _library.Series[1].Id).ToList();
        episodes[4].Overview = "The team spends Christmas at the office.";
        episodes[13].Name = "Secret Santa";
        // As a tag of the series it says nothing about an episode
        _library.Series[2].Tags = ["christmas"];

        Assert.Equal(["Movie 01 ", "Movie 02 ", "Movie 03 ", "Show B S1:E5", "Show B S2:E6"], Aired());
    }

    [Fact]
    public void AnEpisodeIsNotOnTwiceADay()
    {
        // One in each show, which is far less than a day of them
        foreach (var show in _library.Episodes.GroupBy(e => e.SeriesId)) show.First().Overview = "It snows at Christmas.";
        foreach (var movie in _library.Movies.Take(30)) movie.Overview = "It is Christmas Eve.";

        var config = new PluginConfiguration { LiveTvTimeZone = "UTC", MaxVirtualChannels = 120 };
        var service = new BroadcastScheduleService(_library.Manager, new TimeZoneTests.RecordingLogger(), () => config);
        var shows = ScheduleWalk.Channel(service, "ch-239", SixAm, SixAm.AddHours(20))
            .Where(s => !s.IsCommercial).DistinctBy(s => s.ProgramStartUtc).Select(s => $"{s.Title} {s.EpisodeCode}").ToList();

        Assert.Equal(shows.Distinct(), shows);
    }

    [Theory]
    [InlineData("Holiday Special", "", "")]
    [InlineData("", "Everyone comes home for the holidays.", "")]
    [InlineData("", "They miss the last bus on New Year\u2019s Eve.", "")]
    [InlineData("", "Santa Claus is stuck.", "")]
    [InlineData("", "", "christmas")]
    [InlineData("", "The most horrible X-Mas ever.", "")]
    public void HolidayTitlesAreOn(string title, string overview, string tag) => Assert.Contains("Movie 05", Aired(title, overview, tag));

    [Theory]
    // Vacations, other holidays, names, and a single scene of a long movie
    [InlineData("Roman Holiday", "", "")]
    [InlineData("", "On Halloween night, the holiday turns deadly.", "halloween, holiday")]
    [InlineData("", "Uncle Scrooge and Santiago look for gold near Santa Fe.", "")]
    [InlineData("", "An elf and a dwarf travel north.", "elf")]
    [InlineData("", "He was a soldier.", "new year's eve")]
    public void OthersAreNot(string title, string overview, string tag) => Assert.DoesNotContain("Movie 05", Aired(title, overview, tag));

    [Fact]
    public void HorrorStaysWithHalloween()
    {
        _library.Movies[5].Overview = "A killer dressed as Santa Claus.";

        Assert.DoesNotContain("Movie 06 ", Aired());
        Assert.Contains("Movie 06 ", Aired(new DateTime(2026, 10, 14, 6, 0, 0, DateTimeKind.Utc)));
    }

    private string Aired(string title, string overview, string tag)
    {
        var movie = _library.Movies[4];
        movie.Name = $"Movie 05 {title}".TrimEnd();
        movie.Overview = overview;
        movie.Tags = tag.Split(", ", StringSplitOptions.RemoveEmptyEntries);
        return string.Join('|', Aired());
    }

    private List<string> Aired(DateTime? from = null)
    {
        var start = from ?? SixAm;
        var config = new PluginConfiguration { LiveTvTimeZone = "UTC", MaxVirtualChannels = 120 };
        var service = new BroadcastScheduleService(_library.Manager, new TimeZoneTests.RecordingLogger(), () => config);
        return ScheduleWalk.Channel(service, "ch-239", start, start.AddDays(3))
            .Where(s => !s.IsCommercial).Select(s => $"{s.Title} {s.EpisodeCode}").Distinct().Order(StringComparer.Ordinal).ToList();
    }
}
