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
    /// Gets or sets a value indicating whether the Top 10 row is shown on the home screen.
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
    /// Gets or sets a value indicating whether commercial / promo breaks are woven between and inside broadcasts.
    /// </summary>
    public bool EnableCommercialBreaks { get; set; } = true;

    /// <summary>
    /// Gets or sets the target commercial break duration in seconds (default 75s).
    /// </summary>
    public int CommercialBreakSeconds { get; set; } = 75;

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
}
