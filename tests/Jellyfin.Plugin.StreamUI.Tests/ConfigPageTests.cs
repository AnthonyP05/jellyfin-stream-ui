using System.Reflection;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.StreamUI.Configuration;

namespace Jellyfin.Plugin.StreamUI.Tests;

public class ConfigPageTests
{
    // The page's script writes these two together, from the "Ad breaks" select.
    private static readonly string[] SetByScript = [nameof(PluginConfiguration.CommercialBreakMode), nameof(PluginConfiguration.EnableCommercialBreaks)];

    // Replaced by MaxCommercialBreakSeconds; saving leaves the stored value alone.
    private static readonly string[] Retired = ["CommercialBreakSeconds"];

    [Fact]
    public void EverySettingHasAFieldOfItsType()
    {
        var expected = typeof(PluginConfiguration)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(p => !SetByScript.Contains(p.Name) && !Retired.Contains(p.Name))
            .ToDictionary(p => p.Name, p => p.PropertyType == typeof(bool) ? "bool" : p.PropertyType == typeof(int) ? "number" : "text");

        var fields = Regex.Matches(ReadPage(), "name=\"(\\w+)\" data-setting=\"(\\w+)\"")
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);

        Assert.Equal(expected.OrderBy(x => x.Key), fields.OrderBy(x => x.Key));
    }

    [Fact]
    public void PageAcceptsTheSameBreakLengthsAsTheServer()
    {
        var field = Regex.Match(ReadPage(), "<input id=\"MaxCommercialBreakSeconds\"[^>]* min=\"(\\d+)\" max=\"(\\d+)\"");

        Assert.Equal(new PluginConfiguration { MaxCommercialBreakSeconds = 0 }.GetMaxCommercialBreakSeconds().ToString(), field.Groups[1].Value);
        Assert.Equal(new PluginConfiguration { MaxCommercialBreakSeconds = int.MaxValue }.GetMaxCommercialBreakSeconds().ToString(), field.Groups[2].Value);
    }

    [Fact]
    public void PageHasNoTranslationPlaceholders()
    {
        // Jellyfin Web replaces these in the whole file, script included.
        Assert.DoesNotContain("${", ReadPage(), StringComparison.Ordinal);
    }

    private static string ReadPage()
    {
        using var stream = typeof(Plugin).Assembly.GetManifestResourceStream("Jellyfin.Plugin.StreamUI.Configuration.configPage.html")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
