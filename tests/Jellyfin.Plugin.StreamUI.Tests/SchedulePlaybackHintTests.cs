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
        Assert.Equal(2_500_000, target.VideoBitrate);
        Assert.Equal(2_500_000, (int)hints["videoBitrate"]!);
        Assert.False(target.IsH264CopySafe);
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

    [Theory]
    [InlineData("h264", 9_000_000, 15_000_000, true, 15_000_000)]
    [InlineData("h264", 18_000_000, 15_000_000, false, 15_000_000)]
    [InlineData("hevc", 4_000_000, 15_000_000, false, 15_000_000)]
    [InlineData("h264", 4_000_000, 3_000_000, false, 3_000_000)]
    [InlineData("h264", 4_000_000, 0, true, 5_000_000)]
    public void TheQualityFromTheSettingsIsTheLimit(string codec, int bitrate, int setting, bool sentAsItIs, int offered)
    {
        _library.Streams =
        [
            new() { Type = MediaStreamType.Video, Index = 0, Codec = codec, Width = 1920, Height = 1080, BitRate = bitrate },
            new() { Type = MediaStreamType.Audio, Index = 1, Codec = "aac", Channels = 2, Language = "eng" }
        ];

        var (hints, target) = Resolve(setting);

        Assert.Equal(sentAsItIs, target.IsH264CopySafe);
        Assert.Equal(offered, (int)hints["videoBitrate"]!);
    }

    [Theory]
    [InlineData("smpte2084", "smpte2084")]
    [InlineData("arib-std-b67", "arib-std-b67")]
    [InlineData("bt709", "")]
    [InlineData(null, "")]
    public void HdrIsRecognizedByItsTransferFunction(string? transfer, string expected)
    {
        _library.Streams = [new() { Type = MediaStreamType.Video, Index = 0, Codec = "h264", Width = 1920, Height = 1080, ColorTransfer = transfer }];

        var (_, target) = Resolve(15_000_000);

        Assert.Equal(expected, target.HdrTransfer);
        Assert.Equal(expected.Length == 0, target.IsH264CopySafe);
    }

    private (System.Text.Json.Nodes.JsonNode Hints, BroadcastScheduleService.SharedStreamTarget Target) Resolve(int quality = 0)
    {
        _library.UseFile(typeof(SchedulePlaybackHintTests).Assembly.Location);
        var service = new BroadcastScheduleService(
            _library.Manager, new TimeZoneTests.RecordingLogger(), () => new PluginConfiguration { LiveTvTimeZone = "UTC", DefaultMaxStreamingBitrate = quality });
        return (ScheduleWalk.Tune(service, "ch-2", Noon)!["current"]!["playback"]!, service.ResolveSharedStreamTarget("ch-2", Noon, null)!);
    }
}
