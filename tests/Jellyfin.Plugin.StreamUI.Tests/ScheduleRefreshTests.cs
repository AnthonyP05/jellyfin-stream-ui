using Jellyfin.Plugin.StreamUI.Configuration;
using Jellyfin.Plugin.StreamUI.Services;
using Jellyfin.Plugin.StreamUI.Services.Scheduling;

namespace Jellyfin.Plugin.StreamUI.Tests;

/// <summary>How the line-up follows changes in the library and the settings.</summary>
[Collection("Schedule")]
public class ScheduleRefreshTests
{
    private static readonly DateTime Six = new(2026, 3, 10, 6, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Noon = Six.AddHours(6);

    private readonly ScheduleTestLibrary _library = ScheduleTestLibrary.CreateDefault();
    private readonly PluginConfiguration _config = new() { LiveTvTimeZone = "UTC" };
    private readonly TimeZoneTests.RecordingLogger _log = new();
    private readonly ManualTime _time = new() { Now = Noon };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TodayStaysWhenTheLibraryChanges(bool ads)
    {
        _library.AddTrailer(_library.Movies[3], TimeSpan.FromSeconds(60));
        var service = CreateService();
        var ids = ScheduleWalk.ChannelIds(service, Noon);
        var today = ids.ToDictionary(id => id, id => Walk(service, id, Six.AddDays(1).AddMinutes(-1), ads));
        var names = Names(service);

        // This also makes another show the longest one, which would move the numbers of the 24/7 channels
        var series = _library.Series[4];
        for (var i = 0; i < 9; i++)
        {
            _library.AddEpisode(series, 3, i + 1, TimeSpan.FromSeconds(1301 + (i * 7)));
        }

        _library.AddMovie("New movie", TimeSpan.FromMinutes(101), ["Comedy", "Drama"], "PG-13", 2025, 8.1f);
        await RefreshAsync(service);

        Assert.Equal(names, Names(service));
        Assert.Equal(today, ids.ToDictionary(id => id, id => Walk(service, id, Six.AddDays(1).AddMinutes(-1), ads)));

        // Tomorrow joins up without a gap and has the new channels
        var fresh = CreateService();
        foreach (var id in ScheduleWalk.ChannelIds(service, Six.AddDays(1).AddHours(1)))
        {
            var aired = ScheduleWalk.Channel(service, id, Noon, Six.AddDays(2), ads);
            Assert.All(aired.Zip(aired.Skip(1)), pair => Assert.True(
                pair.First.ProgramStartUtc == pair.Second.ProgramStartUtc || pair.First.ProgramEndUtc == pair.Second.ProgramStartUtc));
        }

        Assert.Equal(Names(fresh, Six.AddDays(1).AddHours(1)), Names(service, Six.AddDays(1).AddHours(1)));
    }

    [Fact]
    public async Task RemovedItemsAreReplacedAndTheRestOfTheirChannelOnly()
    {
        var service = CreateService();
        var ids = ScheduleWalk.ChannelIds(service, Noon);
        var before = ids.ToDictionary(id => id, id => ScheduleWalk.Channel(service, id, Noon, Six.AddDays(1).AddHours(2)));
        // A movie that some channel airs later today
        var (channel, removed) = before
            .SelectMany(c => c.Value.Where(s => s.ProgramStartUtc > Noon.AddHours(3) && s.EpisodeCode.Length == 0).Select(s => (c.Key, s.Title)))
            .First();

        _library.Remove(_library.Movies.Single(m => m.Name == removed));
        await RefreshAsync(service);

        foreach (var id in ids)
        {
            var after = ScheduleWalk.Channel(service, id, Noon, Six.AddDays(1).AddHours(2));
            Assert.DoesNotContain(after, s => s.Title == removed && s.StartUtc > Noon.AddMinutes(1));
            Assert.All(after.Zip(after.Skip(1)), pair => Assert.True(
                pair.First.ProgramStartUtc == pair.Second.ProgramStartUtc || pair.First.ProgramEndUtc == pair.Second.ProgramStartUtc));

            var until = before[id].FirstOrDefault(s => s.Title == removed && s.ProgramStartUtc < Six.AddDays(1))?.ProgramStartUtc ?? Six.AddDays(1);
            Assert.Equal(
                before[id].TakeWhile(s => s.StartUtc < until).Select(s => (s.StartUtc, s.Title, s.EpisodeCode)),
                after.TakeWhile(s => s.StartUtc < until).Select(s => (s.StartUtc, s.Title, s.EpisodeCode)));
        }

        Assert.Contains(before[channel], s => s.Title == removed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AShowRemovedWhileItRunsPastSixIsReplaced(bool isRestarted)
    {
        var folder = Path.Combine(Path.GetTempPath(), "stream-ui-" + Guid.NewGuid().ToString("N"));
        try
        {
            var service = CreateService(folder);
            var ids = ScheduleWalk.ChannelIds(service, Noon);
            var tomorrow = Six.AddDays(1);
            foreach (var id in ids) ScheduleWalk.Channel(service, id, Noon, tomorrow.AddHours(1));
            _time.Now = tomorrow.AddMinutes(2);
            if (isRestarted) service = CreateService(folder);
            ScheduleWalk.Guide(service, _time.Now);
            await service.Refresh;

            // The episode with the longest way to go
            var running = ids.Select(id => ScheduleWalk.Channel(service, id, _time.Now, _time.Now.AddMinutes(1))[0])
                .Where(s => s.EpisodeCode.Length > 0 && s.ProgramStartUtc < tomorrow)
                .MaxBy(s => s.ProgramEndUtc)!;
            Assert.True(running.ProgramEndUtc > tomorrow.AddMinutes(12));

            _library.Remove(_library.Episodes.Single(e =>
                e.SeriesName == running.Title && $"S{e.ParentIndexNumber}:E{e.IndexNumber}" == running.EpisodeCode));
            _time.Now += TimeSpan.FromMinutes(6);
            ScheduleWalk.Guide(service, _time.Now);
            await service.Refresh;

            foreach (var id in ids)
            {
                var after = ScheduleWalk.Channel(service, id, _time.Now, tomorrow.AddHours(6));
                Assert.DoesNotContain(after, s => (s.Title, s.EpisodeCode) == (running.Title, running.EpisodeCode) || s.Kind == "none");
                Assert.All(after.Zip(after.Skip(1)), pair => Assert.True(
                    pair.First.ProgramStartUtc == pair.Second.ProgramStartUtc || pair.First.ProgramEndUtc == pair.Second.ProgramStartUtc));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task OnlyTheLineupInUseIsSaved()
    {
        var folder = Path.Combine(Path.GetTempPath(), "stream-ui-" + Guid.NewGuid().ToString("N"));
        try
        {
            _library.AddTrailer(_library.Movies[0], TimeSpan.FromSeconds(60));
            var service = CreateService(folder);
            ScheduleWalk.Guide(service, Noon);
            _config.MaxCommercialBreakSeconds = 90;
            ScheduleWalk.Guide(service, Noon);

            // Every refresh takes the line-ups along
            for (var i = 0; i < 2; i++)
            {
                _library.AddMovie($"New movie {i}", TimeSpan.FromMinutes(101), ["Comedy"], "PG-13", 2025, 8.1f);
                _time.Now += TimeSpan.FromDays(1);
                ScheduleWalk.Guide(service, _time.Now);
                await service.Refresh;
            }

            var ids = ScheduleWalk.ChannelIds(service, _time.Now);
            var until = _time.Now.AddMinutes(1);
            var expected = ids.Select(id => Walk(service, id, until, ads: true, _time.Now)).ToList();
            var restarted = CreateService(folder);
            var same = ids.Select(id => Walk(restarted, id, until, ads: true, _time.Now)).Zip(expected).Count(p => p.First == p.Second);

            Assert.InRange(same, ids.Count * 3 / 4, ids.Count);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task AMuchLargerLibraryTakesOverAtOnce()
    {
        var service = CreateService();
        ScheduleWalk.Guide(service, Noon);
        for (var s = 0; s < 4; s++)
        {
            var series = _library.AddSeries($"Added {s}", ["Drama"], "TV-14", 2020);
            for (var i = 0; i < 20; i++) _library.AddEpisode(series, 1, i + 1, TimeSpan.FromSeconds(2500 + (i * 13)));
        }

        await RefreshAsync(service);

        Assert.Contains(Names(service), n => n.Contains("Added 0", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RequestsDoNotWaitForARefresh()
    {
        var service = CreateService();
        var before = ScheduleWalk.Guide(service, Noon).ToJsonString();
        using var release = new ManualResetEventSlim();
        _library.BeforeQuery = () => release.Wait(TimeSpan.FromSeconds(30));
        _library.AddMovie("New movie", TimeSpan.FromMinutes(101), ["Comedy"], "PG-13", 2025, 8.1f);
        _time.Now += TimeSpan.FromMinutes(6);

        // The refresh is stuck in its first query, and only one runs
        var queries = _library.ItemQueries;
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(before, ScheduleWalk.Guide(service, Noon).ToJsonString());
        }

        Assert.False(service.Refresh.IsCompleted);
        release.Set();
        await service.Refresh;
        Assert.Equal(queries + 3, _library.ItemQueries);
    }

    [Fact]
    public async Task ConcurrentFirstRequestsBuildOnce()
    {
        var service = CreateService();

        var guides = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => ScheduleWalk.Guide(service, Noon).ToJsonString())));

        Assert.Single(guides.Distinct());
        Assert.Equal(3, _library.ItemQueries);
    }

    [Fact]
    public async Task AnEmptyLibraryIsTriedAgainSoonButNotOnEveryRequest()
    {
        var empty = new ScheduleTestLibrary();
        var service = new BroadcastScheduleService(empty.Manager, _log, () => _config, _time);
        for (var i = 0; i < 5; i++) Assert.Empty(ScheduleWalk.ChannelIds(service, Noon));
        Assert.Equal(3, empty.ItemQueries);

        for (var i = 0; i < 12; i++) empty.AddMovie($"Movie {i}", TimeSpan.FromMinutes(90 + i), ["Comedy"], "PG", 2000 + i, 7f);
        _time.Now += TimeSpan.FromSeconds(31);
        ScheduleWalk.Guide(service, Noon);
        await service.Refresh;

        Assert.NotEmpty(ScheduleWalk.ChannelIds(service, Noon));
    }

    [Fact]
    public async Task AFailingLibraryDoesNotBreakTheGuide()
    {
        _library.FailQueries = true;
        var service = CreateService();
        Assert.Empty(ScheduleWalk.ChannelIds(service, Noon));
        Assert.Single(_log.Warnings);

        _library.FailQueries = false;
        _time.Now += TimeSpan.FromSeconds(31);
        ScheduleWalk.Guide(service, Noon);
        await service.Refresh;
        var guide = ScheduleWalk.Guide(service, Noon).ToJsonString();
        Assert.NotEmpty(ScheduleWalk.ChannelIds(service, Noon));

        // Later failures keep what there is
        _library.FailQueries = true;
        await RefreshAsync(service);
        Assert.Equal(guide, ScheduleWalk.Guide(service, Noon).ToJsonString());
        Assert.Equal(2, _log.Warnings.Count);
    }

    [Fact]
    public void SettingsApplyAtOnce()
    {
        var service = CreateService();
        Assert.Contains("ch-239", ScheduleWalk.ChannelIds(service, Noon));

        _config.EnableSeasonalProgramming = false;
        Assert.DoesNotContain("ch-239", ScheduleWalk.ChannelIds(service, Noon));

        _config.ChannelOverridesJson = """{ "2": { "name": "My channel" } }""";
        Assert.Contains("ch-2 My channel", Names(service));
    }

    [Fact]
    public async Task TheFirstClipTurnsBreaksOnTodayAndMoreClipsWaitForTomorrow()
    {
        var service = CreateService();
        Assert.False((bool)ScheduleWalk.Guide(service, Noon)["breaks"]!["on"]!);

        _library.AddTrailer(_library.Movies[0], TimeSpan.FromSeconds(60));
        await RefreshAsync(service);
        Assert.True((bool)ScheduleWalk.Guide(service, Noon)["breaks"]!["on"]!);
        var today = ScheduleWalk.Channel(service, "ch-501", Noon, Six.AddDays(1).AddMinutes(-1));
        Assert.Contains(today, s => s.IsCommercial);

        _library.AddTrailer(_library.Movies[1], TimeSpan.FromSeconds(75));
        await RefreshAsync(service);
        Assert.Equal(ScheduleWalk.Describe(today), Walk(service, "ch-501", Six.AddDays(1).AddMinutes(-1), ads: true));
    }

    [Fact]
    public async Task BrokenOverridesAreReportedOnce()
    {
        _config.ChannelOverridesJson = """{ "2": { "name": "My channel" }""";
        var service = CreateService();

        Assert.NotEmpty(ScheduleWalk.ChannelIds(service, Noon));
        await RefreshAsync(service);

        Assert.Single(_log.Warnings);
    }

    [Fact]
    public void AskingForAnAdClipNeverReadsTheLibrary()
    {
        var service = CreateService();
        ScheduleWalk.Guide(service, Noon);
        _time.Now += TimeSpan.FromHours(1);

        Assert.Null(service.GetCommercialByIndex(0));

        Assert.True(service.Refresh.IsCompleted);
        Assert.Equal(3, _library.ItemQueries);
    }

    private async Task RefreshAsync(BroadcastScheduleService service)
    {
        _time.Now += TimeSpan.FromMinutes(6);
        ScheduleWalk.Guide(service, Noon);
        await service.Refresh;
    }

    private BroadcastScheduleService CreateService(string? folder = null)
        => new(_library.Manager, _log, () => _config, _time, folder is null ? null : new LineupStore(folder, _log));

    private static List<string> Names(BroadcastScheduleService service, DateTime? at = null)
        => ScheduleWalk.Guide(service, at ?? Noon)["channels"]!.AsArray().Select(c => $"{c!["id"]} {c["name"]}").ToList();

    private static string Walk(BroadcastScheduleService service, string id, DateTime to, bool ads, DateTime? from = null)
        => ScheduleWalk.Describe(ScheduleWalk.Channel(service, id, from ?? Noon, to, ads));

    private sealed class ManualTime : TimeProvider
    {
        public DateTime Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
