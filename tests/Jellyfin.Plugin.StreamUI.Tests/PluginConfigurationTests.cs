using Jellyfin.Plugin.StreamUI.Configuration;

namespace Jellyfin.Plugin.StreamUI.Tests;

public class PluginConfigurationTests
{
    [Theory]
    [InlineData("Auto", true, "Auto")]
    [InlineData("on", true, "On")]
    [InlineData("OFF", true, "Off")]
    [InlineData("", true, "Auto")]
    [InlineData("something else", true, "Auto")]
    [InlineData("On", false, "Off")]
    [InlineData("Auto", false, "Off")]
    public void EffectiveBreakModeAppliesLegacySwitch(string mode, bool legacyEnabled, string expected)
    {
        var cfg = new PluginConfiguration { CommercialBreakMode = mode, EnableCommercialBreaks = legacyEnabled };

        Assert.Equal(expected, cfg.GetEffectiveCommercialBreakMode());
    }

    [Theory]
    [InlineData(0, 30)]
    [InlineData(180, 180)]
    [InlineData(5000, 600)]
    public void MaxBreakSecondsIsClamped(int configured, int expected)
    {
        var cfg = new PluginConfiguration { MaxCommercialBreakSeconds = configured };

        Assert.Equal(expected, cfg.GetMaxCommercialBreakSeconds());
    }
}
