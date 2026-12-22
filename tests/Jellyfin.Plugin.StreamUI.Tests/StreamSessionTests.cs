using Jellyfin.Plugin.StreamUI.Services;
using static Jellyfin.Plugin.StreamUI.Services.LiveChannelStreamService;

namespace Jellyfin.Plugin.StreamUI.Tests;

[Collection(StreamTestCollection.Name)]
public class StreamSessionTests(FakeEncoder encoder)
{
    [UnixFact]
    public async Task ViewersOfOneChannelShareASession()
    {
        using var tv = new StreamHarness(encoder, encoder.Slow);

        var playlists = await Task.WhenAll(tv.Watch("ch-1"), tv.Watch("ch-1"), tv.Watch("ch-1"));

        Assert.Single(playlists.Select(p => p.SessionId()).Distinct());
        Assert.Equal(1, tv.Service.SessionCount);
    }

    [UnixFact]
    public async Task CopiedVideoStartsWithEnoughToPlayOn()
    {
        using var tv = new StreamHarness(encoder, encoder.Copying);
        tv.Schedule = channelId => tv.Target(channelId) with { VideoCodec = "h264", IsH264CopySafe = true };

        var playlist = await tv.Watch("ch-1");

        Assert.Contains("seg1.mp4", playlist.Content);
        var args = await File.ReadAllTextAsync(Path.Combine(tv.TempRoot, playlist.SessionId(), "args"));
        Assert.Contains("-readrate_initial_burst 20 ", args);
    }

    [UnixTheory]
    [InlineData(true, "hevc", "scale_vaapi=w=1920:h=1080:format=p010,hwdownload,format=p010,setparams=")]
    [InlineData(true, "av1", "scale=1920:1080,setparams=")]
    [InlineData(false, "hevc", "scale=1920:1080,setparams=")]
    public async Task HdrIsConvertedToTheColorsOfANormalScreen(bool vaapi, string codec, string start)
    {
        using var tv = new StreamHarness(encoder, encoder.Copying, vaapi);
        tv.Schedule = channelId => tv.Target(channelId) with
        {
            VideoCodec = codec,
            Is10BitVideo = true,
            HdrTransfer = "arib-std-b67",
            VideoWidth = 3840,
            VideoHeight = 2160,
            VideoBitrate = 12_000_000
        };

        var playlist = await tv.Watch("ch-1");

        var args = await File.ReadAllTextAsync(Path.Combine(tv.TempRoot, playlist.SessionId(), "args"));
        Assert.Contains($"-vf {start}color_primaries=bt2020:color_trc=arib-std-b67:colorspace=bt2020nc,tonemapx=", args);
        Assert.Contains(vaapi ? "p=bt709:format=nv12,hwupload -c:v h264_vaapi" : "p=bt709:format=yuv420p -c:v libx264", args);
        Assert.Contains("-b:v 12000000 -maxrate 12000000 -bufsize 24000000 ", args);
    }

    [UnixTheory]
    [InlineData(true, "scale_vaapi=w=1280:h=720:format=nv12 ")]
    [InlineData(false, "scale=1280:720,format=yuv420p ")]
    public async Task WithoutTheFilterHdrPlaysWithPaleColors(bool vaapi, string filter)
    {
        using var tv = new StreamHarness(encoder, encoder.Copying, vaapi, canToneMap: false);
        tv.Schedule = channelId => tv.Target(channelId) with { HdrTransfer = "smpte2084", VideoBitrate = 2_500_000 };

        var playlist = await tv.Watch("ch-1");

        var args = await File.ReadAllTextAsync(Path.Combine(tv.TempRoot, playlist.SessionId(), "args"));
        Assert.Contains(filter, args);
        Assert.DoesNotContain("tonemapx", args);
    }

    [UnixFact]
    public async Task LeavingDuringStartUpDoesNotStopTheSessionForOthers()
    {
        using var tv = new StreamHarness(encoder, encoder.Slow);
        using var firstViewer = new CancellationTokenSource();

        var first = tv.Watch("ch-1", ct: firstViewer.Token);
        var second = tv.Watch("ch-1");
        await firstViewer.CancelAsync();
        Assert.NotEqual(PlaylistStatus.Ready, (await first).Status);
        var sessionId = (await second).SessionId();

        // Long after the first viewer left, the second one is still polling the same session
        for (var i = 0; i < 20; i++)
        {
            tv.Time.Advance(1);
            tv.Service.RunCleanup();
            Assert.Equal(sessionId, (await tv.Watch("ch-1")).SessionId());
        }
    }

    [UnixFact]
    public async Task ReturningToAnAbandonedStartKeepsIt()
    {
        using var tv = new StreamHarness(encoder, encoder.Slow);
        using var surfing = new CancellationTokenSource();
        var abandoned = tv.Watch("ch-1", ct: surfing.Token);
        await surfing.CancelAsync();
        await abandoned;

        tv.Time.Advance(3);
        var sessionId = (await tv.Watch("ch-1")).SessionId();
        tv.Time.Advance(5);
        tv.Service.RunCleanup();

        Assert.Equal(sessionId, (await tv.Watch("ch-1")).SessionId());
        Assert.Equal(1, tv.Service.SessionCount);
    }

    [UnixFact]
    public async Task AnAbandonedStartIsStoppedSoon()
    {
        using var tv = new StreamHarness(encoder, encoder.Slow);
        using var surfing = new CancellationTokenSource();
        var abandoned = tv.Watch("ch-1", ct: surfing.Token);
        await surfing.CancelAsync();
        await abandoned;

        tv.Time.Advance(7);
        tv.Service.RunCleanup();

        Assert.Equal(0, tv.Service.SessionCount);
    }

    [UnixFact]
    public async Task AnUnusedSessionEndsItsProcessAndRemovesItsFolder()
    {
        using var tv = new StreamHarness(encoder, encoder.Working);
        var folder = Path.Combine(tv.TempRoot, (await tv.Watch("ch-1")).SessionId());
        var pid = int.Parse(await File.ReadAllTextAsync(Path.Combine(folder, "pid")));

        tv.Time.Advance(27);
        tv.Service.RunCleanup();
        Assert.Equal(1, tv.Service.SessionCount);

        tv.Time.Advance(2);
        tv.Service.RunCleanup();
        Assert.Equal(0, tv.Service.SessionCount);
        await StreamTestExtensions.Eventually(() => !Directory.Exists(folder), "the session folder is deleted");
        Assert.Throws<ArgumentException>(() => System.Diagnostics.Process.GetProcessById(pid));
    }

    [UnixFact]
    public async Task ANewChannelNeverTakesTheSlotOfAWatchedOne()
    {
        using var tv = new StreamHarness(encoder, encoder.Working);
        var watched = new Dictionary<string, string>();
        for (var i = 0; i < MaxConcurrentSessions; i++)
        {
            watched[$"ch-{i}"] = (await tv.Watch($"ch-{i}")).SessionId();
        }

        Assert.Equal(PlaylistStatus.TryAgain, (await tv.Watch("one-more")).Status);
        foreach (var (channel, sessionId) in watched)
        {
            Assert.Equal(sessionId, (await tv.Watch(channel)).SessionId());
        }

        // Everyone keeps polling except the viewer of ch-3
        for (var i = 0; i < 8; i++)
        {
            tv.Time.Advance(1);
            foreach (var channel in watched.Keys.Where(c => c != "ch-3"))
            {
                await tv.Watch(channel);
            }
        }

        Assert.Equal(PlaylistStatus.Ready, (await tv.Watch("one-more")).Status);
        Assert.Equal(MaxConcurrentSessions, tv.Service.SessionCount);
        foreach (var (channel, sessionId) in watched.Where(w => w.Key != "ch-3"))
        {
            Assert.Equal(sessionId, (await tv.Watch(channel)).SessionId());
        }
    }

    [UnixFact]
    public async Task AbandonedStartsMakeRoomAtOnce()
    {
        using var tv = new StreamHarness(encoder, encoder.Slow);
        for (var i = 0; i < MaxConcurrentSessions; i++)
        {
            using var surfing = new CancellationTokenSource();
            var passing = tv.Watch($"ch-{i}", ct: surfing.Token);
            await surfing.CancelAsync();
            await passing;
        }

        Assert.Equal(PlaylistStatus.Ready, (await tv.Watch("final")).Status);
    }

    [UnixFact]
    public async Task SimultaneousStartsStayWithinTheCap()
    {
        using var tv = new StreamHarness(encoder, encoder.Slow);

        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Task.Run(() => tv.Watch($"ch-{i}"))));

        Assert.Equal(MaxConcurrentSessions, results.Count(r => r.Status == PlaylistStatus.Ready));
        Assert.Equal(MaxConcurrentSessions, tv.Service.SessionCount);
    }

    [UnixFact]
    public async Task AReplacedSessionLastsWhileItsTailIsWatched()
    {
        using var tv = new StreamHarness(encoder, encoder.Working);
        var ending = (await tv.Watch("ch-1")).SessionId();
        tv.Schedule = channel => tv.Target(channel, "segment-2");
        var next = (await tv.Watch("ch-1", "segment-2")).SessionId();
        Assert.NotEqual(ending, next);

        for (var i = 0; i < 8; i++)
        {
            tv.Time.Advance(1);
            tv.Service.RunCleanup();
            Assert.Equal(ending, (await tv.Watch("ch-1")).SessionId());
            Assert.Equal(next, (await tv.Watch("ch-1", "segment-2")).SessionId());
        }

        tv.Time.Advance(7);
        await tv.Watch("ch-1", "segment-2");
        tv.Service.RunCleanup();
        Assert.Equal(1, tv.Service.SessionCount);
    }

    [UnixFact]
    public async Task TheOrphanSweepLeavesRunningSessionsAlone()
    {
        using var tv = new StreamHarness(encoder, encoder.Slow);
        var starting = tv.Watch("ch-1");
        var orphan = Directory.CreateDirectory(Path.Combine(tv.TempRoot, "left-behind"));

        while (!starting.IsCompleted)
        {
            tv.Service.SweepOrphanedFolders();
            await Task.Delay(5);
        }

        Assert.Equal(PlaylistStatus.Ready, (await starting).Status);
        Assert.False(Directory.Exists(orphan.FullName));
    }

    [UnixFact]
    public async Task ABrokenFileIsReportedAndLeavesNothingBehind()
    {
        using var tv = new StreamHarness(encoder, encoder.Failing);

        Assert.Equal(PlaylistStatus.NotAvailable, (await tv.Watch("ch-1")).Status);

        Assert.Equal(0, tv.Service.SessionCount);
        await StreamTestExtensions.Eventually(() => Directory.GetDirectories(tv.TempRoot).Length == 0, "the folder is deleted");
    }

    [Fact]
    public async Task AMissingEncoderIsReportedAndLeavesNothingBehind()
    {
        using var tv = new StreamHarness(encoder, Path.Combine(encoder.Root, "no-such-program"));

        Assert.Equal(PlaylistStatus.NotAvailable, (await tv.Watch("ch-1")).Status);

        Assert.Equal(0, tv.Service.SessionCount);
    }

    [UnixFact]
    public async Task ThePlaylistSaysWhenItsFirstSegmentIsOnAir()
    {
        using var tv = new StreamHarness(encoder, encoder.Long);
        var start = tv.Time.UtcNow;
        Assert.Equal(start, FirstSegmentDate(await tv.Watch("ch-1")));

        // 30 s in, the window of ten 1.5 s segments ends at 33 s and so begins at 18 s
        tv.Time.Advance(30);
        var playlist = await tv.Watch("ch-1");

        Assert.Contains("#EXT-X-MEDIA-SEQUENCE:12\n", playlist.Content!.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Equal(start.AddSeconds(18), FirstSegmentDate(playlist));
    }

    private static DateTime FirstSegmentDate(LivePlaylist playlist)
    {
        const string Tag = "#EXT-X-PROGRAM-DATE-TIME:";
        var line = Assert.Single(playlist.Content!.Split('\n'), l => l.StartsWith(Tag, StringComparison.Ordinal));
        return DateTime.Parse(line[Tag.Length..].Trim(), null, System.Globalization.DateTimeStyles.RoundtripKind);
    }

    [UnixFact]
    public async Task DisposingEndsAllProcesses()
    {
        var tv = new StreamHarness(encoder, encoder.Working);
        var pids = new List<int>();
        foreach (var channel in new[] { "ch-1", "ch-2", "ch-3" })
        {
            var folder = Path.Combine(tv.TempRoot, (await tv.Watch(channel)).SessionId());
            pids.Add(int.Parse(await File.ReadAllTextAsync(Path.Combine(folder, "pid"))));
        }

        tv.Dispose();

        Assert.All(pids, pid => Assert.Throws<ArgumentException>(() => System.Diagnostics.Process.GetProcessById(pid)));
        Assert.False(Directory.Exists(tv.TempRoot));
        Assert.NotEqual(PlaylistStatus.Ready, (await tv.Watch("ch-1")).Status);
    }
}
