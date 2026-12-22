using Jellyfin.Plugin.StreamUI.Services;

namespace Jellyfin.Plugin.StreamUI.Tests;

public class LiveVideoQualityTests
{
    [Theory]
    [InlineData(0, 4_000_000, "hevc", 1920, 3_500_000)] // no limit in the settings
    [InlineData(0, 9_000_000, "h264", 1920, 2_500_000)]
    [InlineData(15_000_000, 0, "", 0, 3_500_000)] // nothing known about the file
    [InlineData(15_000_000, 1_000_000, "hevc", 1920, 3_500_000)]
    [InlineData(15_000_000, 5_000_000, "hevc", 1920, 10_000_000)]
    [InlineData(15_000_000, 5_000_000, "h264", 1920, 6_500_000)]
    [InlineData(15_000_000, 10_000_000, "hevc", 3840, 10_000_000)]
    [InlineData(15_000_000, 80_000_000, "hevc", 3840, 15_000_000)]
    [InlineData(120_000_000, 80_000_000, "h264", 1920, 20_000_000)]
    [InlineData(1_500_000, 9_000_000, "h264", 1920, 1_500_000)]
    [InlineData(int.MaxValue, int.MaxValue, "hevc", 1920, 20_000_000)]
    public void ConvertedVideoGetsWhatItNeedsWithinTheLimit(int setting, int source, string codec, int width, int expected)
        => Assert.Equal(expected, LiveVideoQuality.ConvertedBitrate(setting, source, codec, width));

    [Theory]
    [InlineData(1_500_000, 1280)]
    [InlineData(2_500_000, 1280)]
    [InlineData(3_500_000, 1920)]
    [InlineData(15_000_000, 1920)]
    public void ALowBitrateGetsASmallerPicture(int bitrate, int width) => Assert.Equal(width, LiveVideoQuality.MaxWidth(bitrate));

    [Fact]
    public void AdClipsStayModest()
    {
        Assert.Equal(2_500_000, LiveVideoQuality.ClipBitrate(0));
        Assert.Equal(2_500_000, LiveVideoQuality.ClipBitrate(15_000_000));
        Assert.Equal(1_500_000, LiveVideoQuality.ClipBitrate(1_500_000));
    }
}
