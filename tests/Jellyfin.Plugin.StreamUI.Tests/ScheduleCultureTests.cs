using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.StreamUI.Services;
using Jellyfin.Plugin.StreamUI.Services.Scheduling;

namespace Jellyfin.Plugin.StreamUI.Tests;

/// <summary>The server's language must not change what airs.</summary>
public class ScheduleCultureTests
{
    [Fact]
    public void WordsAreMatchedTheSameInEveryLanguage()
    {
        // A pattern takes its letter rules from the language the server starts with, so a test can't switch it later
        var patterns = new[] { typeof(BroadcastScheduleService), typeof(ClipFolder) }
            .SelectMany(t => t.GetFields(BindingFlags.Static | BindingFlags.NonPublic))
            .Select(f => f.GetValue(null))
            .OfType<Regex>()
            .ToList();

        Assert.NotEmpty(patterns);
        Assert.All(patterns, p => Assert.True(p.Options.HasFlag(RegexOptions.CultureInvariant), p.ToString()));
    }

    [Fact]
    public void ACatalogIsTheSameInEveryLanguage()
    {
        var item = new ProgramItem { Id = new Guid(1, 0, 0, new byte[8]), Title = "Movie", CommunityRating = 7.1f, Year = 2001 };
        var catalog = new ChannelCatalog { Items = new Dictionary<Guid, ProgramItem> { [item.Id] = item } };
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var expected = catalog.Fingerprint();
            var comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            comma.NumberFormat.NumberDecimalSeparator = ",";
            CultureInfo.CurrentCulture = comma;

            Assert.Equal(expected, catalog.Fingerprint());
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}
