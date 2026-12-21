using System.Reflection.PortableExecutable;

namespace Jellyfin.Plugin.StreamUI.Tests;

public class ConfigAssemblyTests
{
    [Fact]
    public void EveryFileThePluginServesIsEmbeddedUnderItsExpectedName()
    {
        string[] expected =
        [
            "Jellyfin.Plugin.StreamUI.Configuration.configPage.html",
            "Jellyfin.Plugin.StreamUI.Web.hls.light.min.js",
            "Jellyfin.Plugin.StreamUI.Web.sat-tv.js",
            "Jellyfin.Plugin.StreamUI.Web.stream-ui.css",
            "Jellyfin.Plugin.StreamUI.Web.stream-ui.js"
        ];

        Assert.Equal(expected, typeof(Plugin).Assembly.GetManifestResourceNames().Order(StringComparer.Ordinal));
    }

#if !DEBUG
    [Fact]
    public void ReleaseBuildDoesNotNameTheFolderItWasBuiltIn()
    {
        using var file = File.OpenRead(typeof(Plugin).Assembly.Location);
        using var pe = new PEReader(file);
        var entry = pe.ReadDebugDirectory().Single(e => e.Type == DebugDirectoryEntryType.CodeView);

        Assert.StartsWith("/_/", pe.ReadCodeViewDebugDirectoryData(entry).Path, StringComparison.Ordinal);
    }
#endif
}
