using Jellyfin.Plugin.StreamUI.Configuration;
using Jellyfin.Plugin.StreamUI.Services;
using Jellyfin.Plugin.StreamUI.Services.Scheduling;

namespace Jellyfin.Plugin.StreamUI.Tests;

/// <summary>The rules in the channel overrides for what a channel may show.</summary>
[Collection("Schedule")]
public class ScheduleChannelRuleTests
{
    // A Saturday, so that the late block of channel 296 is in it
    private static readonly DateTime SixAm = new(2026, 3, 14, 6, 0, 0, DateTimeKind.Utc);

    private readonly ScheduleTestLibrary _library = ScheduleTestLibrary.CreateDefault();
    private readonly PluginConfiguration _config = new() { LiveTvTimeZone = "UTC", MaxVirtualChannels = 120 };

    [Fact]
    public void OnlyFittingShowsAreOn()
    {
        _library.Series[0].Studios = ["Example Network"];
        _library.Series[1].Studios = ["Example Network Two"];
        _library.Movies[0].Studios = ["Example Network"];

        var service = With("""{ "4": { "only": [{ "type": "series", "studios": ["example network"] }, { "titles": ["movie 05"] }] } }""");

        Assert.Equal(["Movie 05", "Show A"], Titles(service, "ch-4", SixAm, SixAm.AddHours(24)));
    }

    [Fact]
    public void AChannelWithoutFittingShowsIsNotOnAir()
    {
        var usual = ScheduleWalk.ChannelIds(With(string.Empty), SixAm);
        string[] closed = ["ch-4", "ch-5", "ch-7", "ch-239"];
        Assert.Subset(usual.ToHashSet(), closed.ToHashSet());

        var service = With("""
            {
              "4": { "only": [{ "titles": ["Not here"] }] },
              "5": { "only": [] },
              "7": { "only": [{}, null] },
              "239": { "only": [{ "titles": ["Not here"] }] }
            }
            """);

        Assert.Equal(usual.Except(closed), ScheduleWalk.ChannelIds(service, SixAm));
    }

    [Fact]
    public void TheNightAndTheLateBlockHaveTheirOwnRules()
    {
        var service = With("""
            {
              "296": {
                "only": [{ "titles": ["Show C"] }],
                "nightOnly": [{ "titles": ["Show A", "Show B"] }],
                "lateNightOnly": [{ "genres": ["anime"] }]
              }
            }
            """);

        Assert.Equal(["Show C"], Titles(service, "ch-296", SixAm, SixAm.AddHours(14)));
        AssertNight(14, 17);
        Assert.Equal(["Show F"], Titles(service, "ch-296", SixAm.AddHours(17), SixAm.AddHours(22)));
        AssertNight(22, 23);
        // On Sunday there is no late block
        AssertNight(38, 47);

        void AssertNight(int from, int to)
        {
            var titles = Titles(service, "ch-296", SixAm.AddHours(from), SixAm.AddHours(to));
            Assert.NotEmpty(titles);
            Assert.All(titles, title => Assert.True(title is "Show A" or "Show B", title));
        }
    }

    [Fact]
    public void WithoutNightRulesTheRulesOfTheDayCount()
    {
        var service = With("""{ "299": { "only": [{ "titles": ["Show C", "Show E"] }] } }""");

        Assert.Equal(["Show C", "Show E"], Titles(service, "ch-299", SixAm, SixAm.AddHours(24)));
    }

    [Fact]
    public void ShowsCanBeLeftOut()
    {
        Assert.Contains("Show B", Titles(With(string.Empty), "ch-2", SixAm, SixAm.AddDays(2)));

        var service = With("""{ "2": { "not": [{ "genres": ["Crime"] }] } }""");

        Assert.DoesNotContain("Show B", Titles(service, "ch-2", SixAm, SixAm.AddDays(2)));
        Assert.Contains("Show A", Titles(service, "ch-2", SixAm, SixAm.AddDays(2)));
    }

    [Fact]
    public void KidsChannelsNeverShowAdultTitles()
    {
        var service = With("""{ "299": { "only": [{ "titles": ["Show C", "Show I"] }] } }""");

        Assert.Equal(["Show C"], Titles(service, "ch-299", SixAm, SixAm.AddHours(24)));
    }

    [Fact]
    public void ASeriesOnlyAirsTheEpisodesThatFit()
    {
        var show = _library.Series[3];
        foreach (var episode in _library.Episodes.Where(e => e.SeriesId == show.Id)) episode.ProductionYear = episode.ParentIndexNumber == 1 ? 2004 : 2005;

        var service = With("""{ "4": { "only": [{ "titles": ["Show D"], "from": 2005 }] } }""");
        var codes = ScheduleWalk.Channel(service, "ch-4", SixAm, SixAm.AddHours(24)).Where(s => !s.IsCommercial).Select(s => s.EpisodeCode).Distinct().Order();

        Assert.Equal(Enumerable.Range(1, 8).Select(e => $"S2:E{e}"), codes);
    }

    [Fact]
    public void AChannelForOneShowStaysWithIt()
    {
        var show = Assert.Single(Titles(With(string.Empty), "ch-601", SixAm, SixAm.AddHours(24)));

        var service = With("""{ "601": { "only": [{ "titles": ["Movie 05"] }], "not": [{ "type": "series" }] } }""");

        Assert.Equal([show], Titles(service, "ch-601", SixAm, SixAm.AddHours(24)));
    }

    [Fact]
    public void AShowWithItsOwnChannelIsOnTheOthersToo()
    {
        var show = Assert.Single(Titles(With(string.Empty), "ch-601", SixAm, SixAm.AddHours(24)));

        var service = With($$"""{ "4": { "only": [{ "titles": ["{{show}}"] }, { "type": "movie" }] } }""");

        Assert.Equal([show], Titles(service, "ch-601", SixAm, SixAm.AddHours(24)));
        Assert.Contains(show, Titles(service, "ch-4", SixAm, SixAm.AddHours(24)));
        // But not the same episode at the same time
        var own = Shows("ch-601");
        Assert.DoesNotContain(Shows("ch-4"), s => own.Any(o => o.Title == s.Title && o.EpisodeCode == s.EpisodeCode && o.StartUtc < s.EndUtc && o.EndUtc > s.StartUtc));

        List<AiredSegment> Shows(string id) => ScheduleWalk.Channel(service, id, SixAm, SixAm.AddHours(24)).Where(s => !s.IsCommercial).ToList();
    }

    [Fact]
    public void AFewShowsTakeTurns()
    {
        // One has ten times as many episodes as the others
        var series = _library.AddSeries("Long Show", ["Comedy"], "TV-PG", 2010);
        for (var i = 0; i < 160; i++) _library.AddEpisode(series, 1 + (i / 20), 1 + (i % 20), TimeSpan.FromSeconds(1300 + i));

        var service = With("""{ "4": { "only": [{ "titles": ["Long Show", "Show A", "Show E"] }] } }""");
        var titles = ScheduleWalk.Channel(service, "ch-4", SixAm, SixAm.AddDays(3))
            .Where(s => !s.IsCommercial).DistinctBy(s => s.ProgramStartUtc).Select(s => s.Title).ToList();

        Assert.All(titles.CountBy(t => t), show => Assert.InRange(show.Value, titles.Count / 5, titles.Count / 2));
        // Up to three episodes in a row
        Assert.DoesNotContain(Enumerable.Range(0, titles.Count - 3), i => titles.Skip(i).Take(4).Distinct().Count() == 1);
    }

    [Theory]
    [InlineData("""{ "titles": ["the example"] }""", true)]
    [InlineData("""{ "titles": ["Example"] }""", false)]
    [InlineData("""{ "studios": ["other", "network"] }""", true)]
    [InlineData("""{ "studios": ["Net"] }""", false)]
    [InlineData("""{ "genres": ["fantasy"] }""", true)]
    [InlineData("""{ "genres": ["Anime"] }""", true)]
    [InlineData("""{ "genres": ["Drama"] }""", false)]
    [InlineData("""{ "ratings": ["PG", "tv-14"] }""", true)]
    [InlineData("""{ "ratings": ["PG"] }""", false)]
    [InlineData("""{ "type": "series" }""", true)]
    [InlineData("""{ "type": "movie" }""", false)]
    [InlineData("""{ "from": 2004, "to": 2004 }""", true)]
    [InlineData("""{ "from": 2005 }""", false)]
    [InlineData("""{ "to": 2003 }""", false)]
    [InlineData("""{ "studios": ["Network"], "genres": ["Drama"] }""", false)]
    [InlineData("{}", false)]
    public void EveryConditionHasToFit(string json, bool fits)
    {
        var rule = System.Text.Json.JsonSerializer.Deserialize<ShowRule>(json, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        var item = new ProgramItem
        {
            IsEpisode = true, Title = "The Example", Studios = ["Network", "Net One"], Genres = ["Animation", "Fantasy"], IsAnime = true,
            OfficialRating = "TV-14", Year = 2004
        };

        Assert.Equal(fits, rule.Fits(item));
    }

    private BroadcastScheduleService With(string overrides)
    {
        _config.ChannelOverridesJson = overrides;
        return new BroadcastScheduleService(_library.Manager, new TimeZoneTests.RecordingLogger(), () => _config);
    }

    // The shows that start between two moments
    private static List<string> Titles(BroadcastScheduleService service, string channel, DateTime from, DateTime to)
        => ScheduleWalk.Channel(service, channel, from, to)
            .Where(s => !s.IsCommercial && s.ProgramStartUtc >= from && s.ProgramStartUtc < to)
            .Select(s => s.Title).Distinct().Order().ToList();
}
