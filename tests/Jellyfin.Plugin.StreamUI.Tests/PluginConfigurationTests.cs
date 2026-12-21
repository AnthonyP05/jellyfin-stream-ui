using System.Xml.Serialization;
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

    [Fact]
    public void SettingsSavedByVersion20StillLoad()
    {
        // Jellyfin reads plugin settings with XmlSerializer. This file has none of the settings added after 2.0.
        const string Xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <PluginConfiguration xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
              <Enabled>true</Enabled>
              <BrandName>MY SERVER</BrandName>
              <LogoUrl />
              <AccentColor>#123456</AccentColor>
              <TrailerSourceMode>LocalOnly</TrailerSourceMode>
              <EnableHeroTrailers>false</EnableHeroTrailers>
              <EnableHoverTrailers>true</EnableHoverTrailers>
              <HeroTrailerDelayMs>900</HeroTrailerDelayMs>
              <AutoMuteTrailers>true</AutoMuteTrailers>
              <ShowTop10Row>false</ShowTop10Row>
              <TmdbApiKey>key</TmdbApiKey>
              <ShowMatchScore>true</ShowMatchScore>
              <ShowRatings>true</ShowRatings>
              <AllowClassicToggle>true</AllowClassicToggle>
              <EnableLiveTvMode>true</EnableLiveTvMode>
              <CommercialsFolderPath>/clips</CommercialsFolderPath>
              <EnableCommercialBreaks>false</EnableCommercialBreaks>
              <CommercialBreakSeconds>120</CommercialBreakSeconds>
              <MaxVirtualChannels>40</MaxVirtualChannels>
              <EnableSeasonalProgramming>false</EnableSeasonalProgramming>
              <ChannelOverridesJson>{"296":{"name":"Toons"}}</ChannelOverridesJson>
            </PluginConfiguration>
            """;

        var cfg = (PluginConfiguration)new XmlSerializer(typeof(PluginConfiguration)).Deserialize(new StringReader(Xml))!;

        Assert.Equal("MY SERVER", cfg.BrandName);
        Assert.Equal("LocalOnly", cfg.TrailerSourceMode);
        Assert.False(cfg.ShowTop10Row);
        Assert.Equal("/clips", cfg.CommercialsFolderPath);
        Assert.Equal(40, cfg.MaxVirtualChannels);
        Assert.Equal("""{"296":{"name":"Toons"}}""", cfg.ChannelOverridesJson);

        // Breaks were off in 2.0 and stay off; the new settings get their defaults.
        Assert.Equal("Off", cfg.GetEffectiveCommercialBreakMode());
        Assert.Equal("Auto", cfg.CommercialBreakMode);
        Assert.Equal(180, cfg.GetMaxCommercialBreakSeconds());
        Assert.True(cfg.AllowViewerAdsToggle);
        Assert.Equal(string.Empty, cfg.LiveTvTimeZone);
        Assert.Equal(3000000, cfg.DefaultMaxStreamingBitrate);
    }
}
