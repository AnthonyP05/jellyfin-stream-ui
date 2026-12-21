using Jellyfin.Plugin.StreamUI.Services;
using static Jellyfin.Plugin.StreamUI.Services.LiveChannelStreamService;

namespace Jellyfin.Plugin.StreamUI.Tests;

[Collection(StreamTestCollection.Name)]
public class StreamVaapiTests(FakeEncoder encoder)
{
    private static readonly DateTime Now = new(2030, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [UnixFact]
    public async Task AFailedStartContinuesWithSoftwareAtTheLivePosition()
    {
        using var tv = new StreamHarness(encoder, encoder.FailingWithVaapi, vaapi: true);
        var offset = 100;
        tv.Schedule = channel => tv.Target(channel, offsetSec: offset++);

        Assert.Equal(PlaylistStatus.Ready, (await tv.Watch("ch-1")).Status);

        // The second attempt asked the schedule again instead of reusing the offset of the failed one
        Assert.Equal(101, tv.Service.GetActiveSessionBaseOffset("ch-1", true, "segment-1"));
    }

    [UnixFact]
    public async Task ViewersOfAFailedStartShareTheSoftwareStream()
    {
        using var tv = new StreamHarness(encoder, encoder.FailingWithVaapi, vaapi: true);

        var playlists = await Task.WhenAll(tv.Watch("ch-1"), tv.Watch("ch-1"));

        Assert.All(playlists, p => Assert.Equal(PlaylistStatus.Ready, p.Status));
        Assert.Single(playlists.Select(p => p.SessionId()).Distinct());
        Assert.Equal(1, tv.Service.SessionCount);
    }

    [UnixFact]
    public async Task AFileThatFailedOnceGoesStraightToSoftware()
    {
        using var tv = new StreamHarness(encoder, encoder.FailingWithVaapi, vaapi: true);
        await tv.Watch("ch-1");
        var lookups = tv.ScheduleLookups;

        Assert.Equal(PlaylistStatus.Ready, (await tv.Watch("ch-2")).Status);

        Assert.Equal(lookups + 1, tv.ScheduleLookups);
    }

    [UnixFact]
    public async Task OneSlowStartIsNotAVaapiFailure()
    {
        using var tv = new StreamHarness(encoder, encoder.StuckWithVaapi, vaapi: true);

        // The first viewer gives up after seven seconds
        using (var impatient = new CancellationTokenSource())
        {
            var first = tv.Watch("ch-1", ct: impatient.Token);
            tv.Time.Advance(7);
            await impatient.CancelAsync();
            Assert.NotEqual(PlaylistStatus.Ready, (await first).Status);
        }

        Assert.Equal(1, tv.Service.SessionCount);
        tv.Time.Advance(10);
        tv.Service.RunCleanup();
        Assert.Equal(0, tv.Service.SessionCount);

        // The second time the file gets nowhere, the request continues with libx264
        var second = tv.Watch("ch-1");
        tv.Time.Advance(10);
        Assert.Equal(PlaylistStatus.Ready, (await second).Status);
    }

    [Fact]
    public void FailuresOnSeveralFilesInARowPauseVaapi()
    {
        var health = new VaapiHealth();
        Assert.False(health.ReportFailure("a.mkv", Now));
        Assert.False(health.ReportFailure("b.mkv", Now));
        Assert.True(health.CanUse("other.mkv", Now));

        Assert.True(health.ReportFailure("c.mkv", Now));

        Assert.False(health.CanUse("other.mkv", Now));
        Assert.False(health.CanUse("other.mkv", Now + VaapiHealth.PauseLength - TimeSpan.FromSeconds(1)));
        Assert.True(health.CanUse("other.mkv", Now + VaapiHealth.PauseLength));
        Assert.False(health.CanUse("a.mkv", Now + VaapiHealth.PauseLength));
    }

    [Fact]
    public void AWorkingStreamShowsThatTheHostIsFine()
    {
        var health = new VaapiHealth();
        for (var i = 0; i < 10; i++)
        {
            Assert.False(health.ReportFailure($"broken-{i}.mkv", Now));
            health.ReportSuccess();
        }

        Assert.True(health.CanUse("other.mkv", Now));
    }

    [Fact]
    public void RepeatedFailuresOfOneFileCountOnce()
    {
        var health = new VaapiHealth();
        for (var i = 0; i < 10; i++)
        {
            Assert.False(health.ReportFailure("broken.mkv", Now));
        }

        Assert.True(health.CanUse("other.mkv", Now));
    }
}
