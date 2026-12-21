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
