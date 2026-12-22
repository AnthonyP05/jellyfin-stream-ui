using Jellyfin.Plugin.StreamUI.Configuration;
using Jellyfin.Plugin.StreamUI.Services;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.StreamUI.Tests;

/// <summary>What the player is told about a file must match what the shared stream reads from it.</summary>
[Collection("Schedule")]
public class SchedulePlaybackHintTests
{
    private static readonly DateTime Noon = new(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc);

    private readonly ScheduleTestLibrary _library = ScheduleTestLibrary.CreateDefault();

    [Fact]
    public void CoverArtAndSeparateAudioFilesAreLeftOut()
    {
        _library.Streams =
        [
            new() { Type = MediaStreamType.Audio, Index = 0, Codec = "aac", Channels = 2, Language = "eng", IsExternal = true },
            new() { Type = MediaStreamType.Video, Index = 1, Codec = "mjpeg", Width = 600, Height = 900 },
            new() { Type = MediaStreamType.Video, Index = 2, Codec = "h264", Width = 1920, Height = 1080, BitRate = 9_000_000 },
            new() { Type = MediaStreamType.Audio, Index = 3, Codec = "aac", Channels = 2, Language = "fre" },
            new() { Type = MediaStreamType.Audio, Index = 4, Codec = "aac", Channels = 2, Language = "eng" }
        ];

        var (hints, target) = Resolve();

        Assert.Equal(1, target.VideoStreamIndex);
        Assert.Equal(1, target.AudioStreamIndex);
        Assert.Equal(4, (int)hints["audioStreamIndex"]!);
        Assert.True(target.NeedsBitrateCap);
        Assert.True((bool)hints["needsBitrateCap"]!);
        Assert.False((bool)hints["iosNeedsTranscode"]!);
    }

    [Fact]
    public void ASeparateAudioFileIsBetterThanNone()
    {
        _library.Streams =
        [
            new() { Type = MediaStreamType.Video, Index = 0, Codec = "h264", Width = 1280, Height = 720, BitRate = 2_000_000 },
            new() { Type = MediaStreamType.Audio, Index = 1, Codec = "aac", Channels = 2, Language = "eng", IsExternal = true }
        ];

        var (hints, target) = Resolve();

        Assert.Null(target.AudioStreamIndex);
        Assert.Equal(1, (int)hints["audioStreamIndex"]!);
    }

    private (System.Text.Json.Nodes.JsonNode Hints, BroadcastScheduleService.SharedStreamTarget Target) Resolve()
    {
        _library.UseFile(typeof(SchedulePlaybackHintTests).Assembly.Location);
        var service = new BroadcastScheduleService(
            _library.Manager, new TimeZoneTests.RecordingLogger(), () => new PluginConfiguration { LiveTvTimeZone = "UTC" });
        return (ScheduleWalk.Tune(service, "ch-2", Noon)!["current"]!["playback"]!, service.ResolveSharedStreamTarget("ch-2", Noon, null)!);
    }
}
