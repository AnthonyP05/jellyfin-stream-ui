using Jellyfin.Plugin.StreamUI.Api;
using Jellyfin.Plugin.StreamUI.Services;

namespace Jellyfin.Plugin.StreamUI.Tests;

public class SigningTests
{
    private static readonly DateTime Now = new(2030, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(0.5)]
    [InlineData(1800)]
    [InlineData(5 * 3600)]
    public void AStreamLinkOutlivesItsProgrammeByAMinute(double remainingSec)
    {
        var expires = LiveTvController.StreamLinkExpiry(Target("segment-1", remainingSec), "segment-1", Now);

        Assert.Equal(Now.AddSeconds(remainingSec + 60), expires);
    }

    [Fact]
    public void ALinkToAnythingNotOnAirIsShortLived()
    {
        Assert.Equal(Now.AddMinutes(1), LiveTvController.StreamLinkExpiry(null, "segment-1", Now));
        Assert.Equal(Now.AddMinutes(1), LiveTvController.StreamLinkExpiry(Target("segment-2", 9000), "segment-1", Now));
    }

    private static BroadcastScheduleService.SharedStreamTarget Target(string segmentKey, double remainingSec) =>
        new("ch-201", segmentKey, "programme.mkv", 0, remainingSec, 0, 0, "h264", false, string.Empty, 1280, 720, true, 3_500_000);
}
