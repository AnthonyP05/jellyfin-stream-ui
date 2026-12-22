using System.Text.Json.Nodes;
using Jellyfin.Plugin.StreamUI.Configuration;
using Jellyfin.Plugin.StreamUI.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.StreamUI.Tests;

/// <summary>Who gets ad breaks: the server's mode, what there is to play, and the viewer's Ads button.</summary>
[Collection("Schedule")]
public class BreakSettingsTests
{
    private static readonly DateTime Noon = new(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    // mode, something to play, viewers may choose, the viewer's choice -> on, available, viewerToggle
    [InlineData("Auto", true, true, null, true, true, true)]
    [InlineData("Auto", true, true, true, true, true, true)]
    [InlineData("Auto", true, true, false, false, true, true)]
    [InlineData("Auto", true, false, false, true, true, false)]
    [InlineData("Auto", false, true, null, false, false, false)]
    [InlineData("Auto", false, true, true, false, false, false)]
    [InlineData("On", false, true, null, true, true, true)]
    [InlineData("On", false, true, false, false, true, true)]
    [InlineData("On", true, false, false, true, true, false)]
    [InlineData("Off", true, true, true, false, false, false)]
    public void GuideTuneAndStreamAgree(string mode, bool hasClips, bool allowToggle, bool? choice, bool on, bool available, bool toggle)
    {
        var library = ScheduleTestLibrary.CreateDefault();
        library.UseFile(typeof(BreakSettingsTests).Assembly.Location);
        if (hasClips)
        {
            library.AddTrailer(library.Movies[0], TimeSpan.FromSeconds(60));
        }

        var config = new PluginConfiguration { CommercialBreakMode = mode, AllowViewerAdsToggle = allowToggle, LiveTvTimeZone = "UTC" };
        var service = new BroadcastScheduleService(library.Manager, NullLogger<BroadcastScheduleService>.Instance, () => config);

        var breaks = ScheduleWalk.Guide(service, Noon, 4, choice)["breaks"]!;
        Assert.Equal((on, available, toggle), ((bool)breaks["on"]!, (bool)breaks["available"]!, (bool)breaks["viewerToggle"]!));

        var aired = ScheduleWalk.Channel(service, "ch-501", Noon.AddHours(-6), Noon.AddHours(12), choice);
        Assert.Equal(on, aired.Any(s => s.IsCommercial));

        foreach (var segment in aired)
        {
            var url = (string?)segment.Raw["current"]!["sharedStream"]?["url"];
            if (url is null)
            {
                Assert.Equal("bumper", segment.Kind);
                continue;
            }

            // The link carries the resolved value, and resolving the link finds the same segment
            var parts = url.Split('|');
            Assert.Equal(on ? "1" : "0", parts[1]);
            var target = service.ResolveSharedStreamTarget(parts[0], segment.StartUtc, parts[1] == "1");
            if (segment.Kind != "trailer")
            {
                Assert.Equal(parts[2], target?.SegmentKey);
            }
        }
    }

    [Fact]
    public void WithAdsOffOneShowFollowsTheOther()
    {
        var library = ScheduleTestLibrary.CreateDefault();
        library.AddTrailer(library.Movies[0], TimeSpan.FromSeconds(60));
        var config = new PluginConfiguration { LiveTvTimeZone = "UTC" };
        var service = new BroadcastScheduleService(library.Manager, NullLogger<BroadcastScheduleService>.Instance, () => config);

        var aired = ScheduleWalk.Channel(service, "ch-501", Noon.AddHours(-6), Noon.AddHours(12), commercials: false);

        Assert.True(aired.Count > 5);
        Assert.All(aired, s => Assert.False(s.IsCommercial));
        Assert.All(aired.Zip(aired.Skip(1)), pair =>
        {
            Assert.Equal(pair.First.EndUtc, pair.Second.StartUtc);
            Assert.Equal(pair.Second.ProgramStartUtc, pair.Second.StartUtc);
        });
    }

    [Fact]
    public void AStreamLinkIsNotResolvedAgain()
    {
        // Viewers may not choose here, but a link made with ads off must keep meaning that
        var library = ScheduleTestLibrary.CreateDefault();
        library.UseFile(typeof(BreakSettingsTests).Assembly.Location);
        library.AddTrailer(library.Movies[0], TimeSpan.FromSeconds(60));
        var config = new PluginConfiguration { LiveTvTimeZone = "UTC" };
        var service = new BroadcastScheduleService(library.Manager, NullLogger<BroadcastScheduleService>.Instance, () => config);
        var key = LinkKey(ScheduleWalk.Tune(service, "ch-501", Noon, commercials: false)!);

        config.AllowViewerAdsToggle = false;

        Assert.Equal(key, service.ResolveSharedStreamTarget("ch-501", Noon, false)?.SegmentKey);
        Assert.NotEqual(key, LinkKey(ScheduleWalk.Tune(service, "ch-501", Noon, commercials: false)!));

        static string LinkKey(JsonNode tune) => ((string)tune["current"]!["sharedStream"]!["url"]!).Split('|')[2];
    }

    [Fact]
    public void NothingToPlayMeansCardsOnlyWhenTurnedOn()
    {
        var config = new PluginConfiguration { CommercialBreakMode = "On", LiveTvTimeZone = "UTC" };
        var service = new BroadcastScheduleService(
            ScheduleTestLibrary.CreateDefault().Manager, NullLogger<BroadcastScheduleService>.Instance, () => config);

        var aired = ScheduleWalk.Channel(service, "ch-501", Noon.AddHours(-6), Noon.AddHours(18));

        var cards = aired.Where(s => s.IsCommercial).ToList();
        Assert.NotEmpty(cards);
        Assert.All(cards, c => Assert.True(c.Kind == "bumper" && c.Seconds <= 30 && c.EndUtc == c.ProgramEndUtc));
    }
}
