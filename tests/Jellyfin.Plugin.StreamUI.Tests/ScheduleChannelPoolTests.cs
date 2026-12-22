using Jellyfin.Plugin.StreamUI.Configuration;
using Jellyfin.Plugin.StreamUI.Services;

namespace Jellyfin.Plugin.StreamUI.Tests;

/// <summary>Which shows end up on which channels.</summary>
[Collection("Schedule")]
public class ScheduleChannelPoolTests
{
    private static readonly DateTime Noon = new(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("Action", "Action & Adventure")]
    [InlineData("Science Fiction", "Sci-Fi & Fantasy")]
    [InlineData("Fantasy", "Sci-Fi & Fantasy")]
    public void CombinedGenresCountAsTheirParts(string genre, string combined)
    {
        // A series gets every channel that one with the separate genre gets
        var separate = Channels(genre);
        var both = Channels(combined);

        Assert.NotEmpty(separate);
        Assert.Subset(both.ToHashSet(), separate.ToHashSet());
    }

    [Fact]
    public void AStudioCanFillTheAnimeChannel()
    {
        var library = ScheduleTestLibrary.CreateDefault();
        foreach (var episode in library.Episodes.Where(e => e.SeriesId == library.Series[5].Id).ToList()) library.Remove(episode);
        library.Series[1].Studios = ["Example Studio"];
        var config = new PluginConfiguration { LiveTvTimeZone = "UTC", MaxVirtualChannels = 120 };
        var service = new BroadcastScheduleService(library.Manager, new TimeZoneTests.RecordingLogger(), () => config);
        Assert.DoesNotContain("ch-308", ScheduleWalk.ChannelIds(service, Noon));

        config.ChannelOverridesJson = """{ "308": { "preferredStudios": ["Example Studio"] } }""";

        Assert.Contains("ch-308", ScheduleWalk.ChannelIds(service, Noon));
        Assert.All(ScheduleWalk.Channel(service, "ch-308", Noon, Noon.AddHours(6)), s => Assert.Equal(library.Series[1].Name, s.Title));
    }

    private static List<string> Channels(string genre)
    {
        var library = new ScheduleTestLibrary();
        var series = library.AddSeries("Show", [genre], "TV-14", 2015);
        for (var i = 0; i < 12; i++) library.AddEpisode(series, 1, i + 1, TimeSpan.FromSeconds(2500 + (i * 7)));

        var service = new BroadcastScheduleService(
            library.Manager, new TimeZoneTests.RecordingLogger(), () => new PluginConfiguration { LiveTvTimeZone = "UTC", MaxVirtualChannels = 120 });
        return ScheduleWalk.ChannelIds(service, Noon);
    }
}
