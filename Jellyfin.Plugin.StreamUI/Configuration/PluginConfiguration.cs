using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.StreamUI.Configuration;

/// <summary>
/// Configuration options for the Stream UI plugin.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets a value indicating whether Stream UI is active.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Gets or sets the customizable brand name displayed in the top navigation bar.
    /// </summary>
    public string BrandName { get; set; } = "STREAMUI";

    /// <summary>
    /// Gets or sets an optional custom logo image URL. Leave empty to use the stylized wordmark.
    /// </summary>
    public string LogoUrl { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the primary accent color (default Cinema Red #E50914).
    /// </summary>
    public string AccentColor { get; set; } = "#E50914";

    /// <summary>
    /// Gets or sets the trailer resolution strategy: Auto, LocalOnly, or RemoteOnly.
    /// </summary>
    public string TrailerSourceMode { get; set; } = "Auto";

    /// <summary>
    /// Gets or sets a value indicating whether hero billboard trailers autoplay.
    /// </summary>
    public bool EnableHeroTrailers { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether hover preview cards autoplay trailers on desktop.
    /// </summary>
    public bool EnableHoverTrailers { get; set; } = true;

    /// <summary>
    /// Gets or sets the delay in milliseconds before hero trailers start playing.
    /// </summary>
    public int HeroTrailerDelayMs { get; set; } = 2200;

    /// <summary>
    /// Gets or sets a value indicating whether auto-playing trailers start muted.
    /// </summary>
    public bool AutoMuteTrailers { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the Top 10 rows are shown. While false, no charts are fetched and the
    /// server makes no outbound requests for this plugin.
    /// </summary>
    public bool ShowTop10Row { get; set; } = true;

    /// <summary>
    /// Gets or sets an optional TMDb v3 API key to combine TMDb U.S. Trending with Apple U.S. Top Charts.
    /// Leave blank to use zero-config Apple U.S. Top 200 charts automatically.
    /// </summary>
    public string TmdbApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether match percentage badges are shown.
    /// </summary>
    public bool ShowMatchScore { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether critic and community ratings are displayed.
    /// </summary>
    public bool ShowRatings { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether users can toggle back to Classic Jellyfin from the profile menu.
    /// </summary>
    public bool AllowClassicToggle { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the 2012-2016 Satellite Live TV Channel Surfing mode is enabled.
    /// </summary>
    public bool EnableLiveTvMode { get; set; } = true;

    /// <summary>
    /// Gets or sets an optional server directory containing retro 2012-2016 commercial video files (.mp4, .m4v, .webm or .mov).
    /// </summary>
    public string CommercialsFolderPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the Live TV ad break mode: "Auto" (breaks only when ad clips or local trailer files exist),
    /// "On" (always; time with nothing to play shows a Station Break card) or "Off".
    /// </summary>
    public string CommercialBreakMode { get; set; } = "Auto";

    /// <summary>
    /// Gets or sets the legacy on/off switch for ad breaks saved by version 2.0. When false, breaks are off
    /// whatever <see cref="CommercialBreakMode"/> says; the settings page keeps it equal to (mode != "Off").
    /// </summary>
    public bool EnableCommercialBreaks { get; set; } = true;

    /// <summary>
    /// Gets or sets the break length used by version 2.0. Nothing reads it any more; it is kept so that going back to
    /// 2.0 finds the saved value.
    /// </summary>
    public int CommercialBreakSeconds { get; set; } = 75;

    /// <summary>
    /// Gets or sets the longest single Live TV ad break in seconds (30-600, default 180).
    /// </summary>
    public int MaxCommercialBreakSeconds { get; set; } = 180;

    /// <summary>
    /// Gets or sets a value indicating whether viewers get an Ads on/off button in Live TV.
    /// </summary>
    public bool AllowViewerAdsToggle { get; set; } = true;

    /// <summary>
    /// Gets or sets the time zone the Live TV schedule runs in (an IANA id such as "America/New_York").
    /// Empty uses the server's time zone.
    /// </summary>
    public string LiveTvTimeZone { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the default streaming quality cap in bits per second that each browser applies once whenever
    /// this value changes. 0 (default) uses Jellyfin's own quality setting and takes back a cap applied earlier.
    /// Live TV follows it on the server; for 0 see <see cref="Services.LiveVideoQuality"/>.
    /// </summary>
    public int DefaultMaxStreamingBitrate { get; set; }

    /// <summary>
    /// Gets or sets the maximum number of auto-generated themed and 24/7 channels (default 75).
    /// </summary>
    public int MaxVirtualChannels { get; set; } = 75;

    /// <summary>
    /// Gets or sets a value indicating whether seasonal/holiday programming boosts and pop-up channels are enabled.
    /// </summary>
    public bool EnableSeasonalProgramming { get; set; } = true;

    /// <summary>
    /// Gets or sets optional JSON overrides for virtual Live TV channels, keyed by channel number (e.g. "296", "501").
    /// Supports overriding callSign, name, nightCallSign, nightName, lateNightCallSign, lateNightName, badgeColor,
    /// and preferredStudios so admins can customize channel branding locally in Jellyfin Dashboard settings.
    /// </summary>
    public string ChannelOverridesJson { get; set; } = string.Empty;

    /// <summary>
    /// Gets the effective ad break mode: "Auto", "On" or "Off". Unknown values count as "Auto",
    /// and the legacy <see cref="EnableCommercialBreaks"/> switch set to false forces "Off".
    /// </summary>
    /// <returns>The effective mode.</returns>
    public string GetEffectiveCommercialBreakMode()
    {
        if (!EnableCommercialBreaks || string.Equals(CommercialBreakMode, "Off", StringComparison.OrdinalIgnoreCase))
        {
            return "Off";
        }

        return string.Equals(CommercialBreakMode, "On", StringComparison.OrdinalIgnoreCase) ? "On" : "Auto";
    }

    /// <summary>
    /// Gets <see cref="MaxCommercialBreakSeconds"/> clamped to 30-600 seconds.
    /// </summary>
    /// <returns>The longest allowed break in seconds.</returns>
    public int GetMaxCommercialBreakSeconds() => Math.Clamp(MaxCommercialBreakSeconds, 30, 600);
}
