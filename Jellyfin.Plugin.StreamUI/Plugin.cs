using Jellyfin.Plugin.StreamUI.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.StreamUI;

/// <summary>
/// Main entry point for the Stream UI Jellyfin plugin.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    // Read-only fallback for code that runs before the plugin instance exists.
    private static readonly PluginConfiguration DefaultConfiguration = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="Plugin"/> class.
    /// </summary>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    /// <summary>
    /// Gets the current plugin instance.
    /// </summary>
    public static Plugin? Instance { get; private set; }

    /// <summary>
    /// Gets the current plugin configuration, or the defaults while no plugin instance exists.
    /// </summary>
    public static PluginConfiguration Config => Instance?.Configuration ?? DefaultConfiguration;

    /// <summary>
    /// Gets the assembly version (e.g. "2.0.0.0").
    /// </summary>
    public static string VersionString { get; } = typeof(Plugin).Assembly.GetName().Version!.ToString();

    /// <inheritdoc />
    public override string Name => "Stream UI";

    /// <inheritdoc />
    public override Guid Id => Guid.Parse("8c4d2e91-7a5f-4b3e-9c12-6f8a0d3b5e14");

    /// <inheritdoc />
    public override string Description =>
        "Transforms Jellyfin Web, iOS Mobile, and Android Mobile into a modern streaming interface with auto-playing trailers, ratings, hover previews, Top 10, retro Satellite Live TV, and responsive layouts.";

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        return
        [
            new PluginPageInfo
            {
                Name = Name,
                EmbeddedResourcePath = $"{GetType().Namespace}.Configuration.configPage.html",
                // A link of its own in the dashboard's side menu, under Plugins
                EnableInMainMenu = true,
                DisplayName = Name,
                MenuIcon = "theaters"
            }
        ];
    }
}
