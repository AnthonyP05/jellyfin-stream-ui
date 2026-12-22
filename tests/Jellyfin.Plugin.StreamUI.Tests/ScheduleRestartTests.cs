using Jellyfin.Plugin.StreamUI.Configuration;
using Jellyfin.Plugin.StreamUI.Services;
using Jellyfin.Plugin.StreamUI.Services.Scheduling;

namespace Jellyfin.Plugin.StreamUI.Tests;

/// <summary>What viewers see of a server restart in the middle of the day.</summary>
[Collection("Schedule")]
public sealed class ScheduleRestartTests : IDisposable
{
    private static readonly DateTime Six = new(2026, 3, 10, 6, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Noon = Six.AddHours(6);
    private static readonly DateTime Tomorrow = Six.AddDays(1);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "stream-ui-" + Guid.NewGuid().ToString("N"));
    private readonly ScheduleTestLibrary _library = ScheduleTestLibrary.CreateDefault();
    private readonly PluginConfiguration _config = new() { LiveTvTimeZone = "UTC" };
    private readonly TimeZoneTests.RecordingLogger _log = new();
    private readonly ManualTime _time = new() { Now = Noon };

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyChannelsThatMissAShowChange(bool ads)
    {
        _library.AddTrailer(_library.Movies[3], TimeSpan.FromSeconds(60));
        var before = Today(Start(), ads);
        var gone = AiredLater(before);
        _library.Remove(_library.Movies.Single(m => m.Name == gone));
        // This also makes another show the longest one, which would move the numbers of the 24/7 channels
        for (var i = 0; i < 9; i++) _library.AddEpisode(_library.Series[4], 3, i + 1, TimeSpan.FromSeconds(1301 + (i * 7)));
        _library.AddMovie("New movie", TimeSpan.FromMinutes(101), ["Comedy", "Drama"], "PG-13", 2025, 8.1f);

        var after = Today(Start(), ads);

        Assert.Equal(before.Keys, after.Keys);
        var changed = 0;
        foreach (var (channel, planned) in before)
        {
            var until = planned.FirstOrDefault(s => s.Title == gone && s.ProgramEndUtc > Noon)?.ProgramStartUtc;
            if (until is not null) changed++;
            Assert.Equal(Describe(planned, until), Describe(after[channel], until));
            Assert.DoesNotContain(after[channel], s => s.Title == gone && s.ProgramEndUtc > Noon);
            Assert.All(after[channel].Zip(after[channel].Skip(1)), pair => Assert.True(
                pair.First.ProgramStartUtc == pair.Second.ProgramStartUtc || pair.First.ProgramEndUtc == pair.Second.ProgramStartUtc));
        }

        Assert.InRange(changed, 1, before.Count / 2);

        // The replacements are kept, too
        _library.AddMovie("Another movie", TimeSpan.FromMinutes(95), ["Comedy", "Drama"], "PG-13", 2025, 8.2f);
        Assert.Equal(after.Select(c => Describe(c.Value)), Today(Start(), ads).Select(c => Describe(c.Value)));
    }

    [Fact]
    public async Task AChangeWhileTheServerRunsIsKept()
    {
        var service = Start();
        var before = Today(service);
        var gone = AiredLater(before);
        _library.Remove(_library.Movies.Single(m => m.Name == gone));
        _time.Now += TimeSpan.FromMinutes(6);
        ScheduleWalk.Guide(service, _time.Now);
        await service.Refresh;
        var changed = Today(service);
        Assert.NotEqual(before.Select(c => Describe(c.Value)), changed.Select(c => Describe(c.Value)));

        _library.AddMovie("New movie", TimeSpan.FromMinutes(101), ["Comedy", "Drama"], "PG-13", 2025, 8.1f);

        Assert.Equal(changed.Select(c => Describe(c.Value)), Today(Start()).Select(c => Describe(c.Value)));
    }

    [Fact]
    public void AShowThatIsOverCanGo()
    {
        _time.Now = Tomorrow.AddHours(-2);
        var before = Today(Start());
        var last = before.Values.SelectMany(c => c).Where(s => !s.IsCommercial).GroupBy(s => (s.Title, s.EpisodeCode)).MinBy(g => g.Max(s => s.ProgramEndUtc))!;
        Assert.True(last.Max(s => s.ProgramEndUtc) < _time.Now);
        _library.Remove(last.Key.EpisodeCode.Length == 0
            ? _library.Movies.Single(m => m.Name == last.Key.Title)
            : _library.Episodes.Single(e => (e.SeriesName, $"S{e.ParentIndexNumber}:E{e.IndexNumber}") == last.Key));

        Assert.Equal(Later(before), Later(Today(Start())));

        IEnumerable<string> Later(SortedDictionary<string, List<AiredSegment>> day)
            => day.Select(c => Describe(c.Value.Where(s => s.ProgramEndUtc > _time.Now)));
    }

    [Fact]
    public void TomorrowIsTheSameWithoutALibraryChange()
    {
        var before = Start();
        Today(before);
        var ids = ScheduleWalk.ChannelIds(before, Tomorrow.AddHours(1));
        var expected = ids.Select(id => Describe(ScheduleWalk.Channel(before, id, Tomorrow, Tomorrow.AddDays(1)))).ToList();

        var after = Start();

        Assert.Equal(expected, ids.Select(id => Describe(ScheduleWalk.Channel(after, id, Tomorrow, Tomorrow.AddDays(1)))));
    }

    [Fact]
    public void AShowThatIsOnFromYesterdayStays()
    {
        var before = Start();
        Today(before);
        _time.Now = Tomorrow.AddMinutes(2);
        var ids = ScheduleWalk.ChannelIds(before, _time.Now);
        var expected = ids.Select(id => Describe(ScheduleWalk.Channel(before, id, _time.Now, Tomorrow.AddHours(8)))).ToList();
        _library.AddMovie("New movie", TimeSpan.FromMinutes(101), ["Comedy", "Drama"], "PG-13", 2025, 8.1f);

        var after = Start();

        Assert.Equal(expected, ids.Select(id => Describe(ScheduleWalk.Channel(after, id, _time.Now, Tomorrow.AddHours(8)))));
    }

    [Fact]
    public void SettingsChangedBeforeTheRestartApply()
    {
        Assert.Contains("ch-239", Today(Start()).Keys);

        _config.EnableSeasonalProgramming = false;

        Assert.DoesNotContain("ch-239", Today(Start()).Keys);
    }

    [Fact]
    public void AMuchLargerLibraryTakesOver()
    {
        Today(Start());
        for (var s = 0; s < 4; s++)
        {
            var series = _library.AddSeries($"Added {s}", ["Drama"], "TV-14", 2020);
            for (var i = 0; i < 20; i++) _library.AddEpisode(series, 1, i + 1, TimeSpan.FromSeconds(2500 + (i * 13)));
        }

        Assert.Contains(Today(Start()).Values.SelectMany(c => c), s => s.Title.StartsWith("Added", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheLineupComesBackWhenTheLibraryCanBeReadAgain()
    {
        var before = Today(Start());
        _library.AddMovie("New movie", TimeSpan.FromMinutes(101), ["Comedy", "Drama"], "PG-13", 2025, 8.1f);
        _library.FailQueries = true;
        var service = Start();
        Assert.Empty(ScheduleWalk.ChannelIds(service, Noon));

        _library.FailQueries = false;
        _time.Now += TimeSpan.FromSeconds(31);
        ScheduleWalk.Guide(service, Noon);
        await service.Refresh;

        Assert.Equal(before.Select(c => Describe(c.Value)), Today(service).Select(c => Describe(c.Value)));
    }

    [Fact]
    public void AChannelForAShowThatIsGoneCloses()
    {
        var before = Today(Start(), ads: false);
        var (channel, show) = before.Where(c => c.Key.StartsWith("ch-6", StringComparison.Ordinal)).Select(c => (c.Key, c.Value[0].Title)).First();
        foreach (var episode in _library.Episodes.Where(e => e.SeriesName == show).ToList()) _library.Remove(episode);

        var after = Today(Start(), ads: false);

        Assert.DoesNotContain(channel, after.Keys);
        Assert.DoesNotContain(after.Values.SelectMany(c => c), s => s.Title == show && s.ProgramEndUtc > Noon);
    }

    private BroadcastScheduleService Start() => new(_library.Manager, _log, () => _config, _time, new LineupStore(_folder, _log));

    /// <summary>What every channel airs from 6 AM to 6 AM.</summary>
    private static SortedDictionary<string, List<AiredSegment>> Today(BroadcastScheduleService service, bool ads = true)
        => new(ScheduleWalk.ChannelIds(service, Noon).ToDictionary(
            id => id, id => ScheduleWalk.Channel(service, id, FirstOnAir(service, id, ads), Tomorrow.AddMinutes(-1), ads)));

    private string AiredLater(SortedDictionary<string, List<AiredSegment>> day)
        => day.Values.SelectMany(c => c).First(s =>
            !s.IsCommercial && s.EpisodeCode.Length == 0 && s.ProgramStartUtc > Noon.AddHours(3) && s.Title != _library.Movies[3].Name).Title;

    // The first day has no programme from the day before, and starts at 6
    private static DateTime FirstOnAir(BroadcastScheduleService service, string id, bool ads)
        => ScheduleWalk.Tune(service, id, Six, ads) is null ? Six.AddMinutes(1) : Six;

    private static string Describe(IEnumerable<AiredSegment> segments, DateTime? until = null)
        => ScheduleWalk.Describe(segments.Where(s => until is null || s.ProgramStartUtc < until));

    private sealed class ManualTime : TimeProvider
    {
        public DateTime Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
