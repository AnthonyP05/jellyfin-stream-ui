namespace Jellyfin.Plugin.StreamUI.Services;

/// <summary>
/// How good the picture of Live TV is. A file within the limit keeps its own picture where every browser can play it;
/// anything else is converted to H.264 with <see cref="ConvertedBitrate"/>. The limit is the streaming quality from the
/// plugin settings (<c>setting</c>, 0 for none).
/// </summary>
internal static class LiveVideoQuality
{
    // Without a limit in the settings Live TV stays modest: all viewers of a channel share one stream, so it can't adapt
    // to a slow connection
    private const int DefaultLimit = 5_000_000;
    private const int GoodBitrate = 3_500_000;
    private const int LowBitrate = 2_500_000;

    // More than this is not visible in 1080p
    private const int HighestBitrate = 20_000_000;

    /// <summary>Gets the bitrate up to which a file may be sent as it is.</summary>
    public static int Limit(int setting) => setting > 0 ? setting : DefaultLimit;

    /// <summary>Gets the bitrate for a file that has to be converted. An unknown source bitrate is 0.</summary>
    public static int ConvertedBitrate(int setting, int sourceBitrate, string sourceCodec, int sourceWidth)
    {
        if (setting <= 0)
        {
            return sourceBitrate > DefaultLimit ? LowBitrate : GoodBitrate;
        }

        // H.264 needs about twice the bits of the newer codecs, and every conversion needs some more to hide itself.
        // Scaling 4K down to 1080p saves about half.
        var factor = sourceCodec is "hevc" or "h265" or "av1" or "vp9" ? 2 : 1.3;
        if (sourceWidth > 1920) factor /= 2;

        var highest = Math.Min(setting, HighestBitrate);
        return (int)Math.Clamp(sourceBitrate * factor, Math.Min(GoodBitrate, highest), highest);
    }

    /// <summary>Gets the bitrate for ad clips and trailers, whose files nobody has looked into.</summary>
    public static int ClipBitrate(int setting) => Math.Min(Limit(setting), LowBitrate);

    /// <summary>Gets the widest picture that still looks good with a bitrate.</summary>
    public static int MaxWidth(int bitrate) => bitrate < GoodBitrate ? 1280 : 1920;
}
