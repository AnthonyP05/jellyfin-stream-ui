using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Jellyfin.Plugin.StreamUI.Configuration;
using Jellyfin.Plugin.StreamUI.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.StreamUI.Tests;

public sealed class Top10ServiceTests : IDisposable
{
    private readonly PluginConfiguration _config = new();
    private readonly TestTime _time = new();
    private readonly FakeCharts _web = new();
    private readonly Top10Service _service;
    private readonly List<BaseItem> _library;

    public Top10ServiceTests()
    {
        _service = new Top10Service(NullLogger<Top10Service>.Instance, _web, () => _config, _time);
        _library =
        [
            NewItem<Movie>("Alpha Film"), NewItem<Movie>("Beta Film"), NewItem<Movie>("Gamma Film"),
            NewItem<Series>("Alpha Show"), NewItem<Series>("Beta Show")
        ];
        _web.AppleMovies = ["Alpha Film", "Beta Film"];
        _web.AppleTv = ["Alpha Show"];
    }

    public void Dispose() => _service.Dispose();

    [Fact]
    public async Task NothingIsRequestedWhileTheRowsAreOff()
    {
        _config.ShowTop10Row = false;
        _config.TmdbApiKey = "key";

        var wait = await Fetch();

        Assert.Equal(Timeout.InfiniteTimeSpan, wait);
        Assert.Empty(_web.Requests);
        Assert.Null(_service.ResolveForLibrary(_library));
    }

    [Fact]
    public async Task NothingIsRequestedWhileThePluginIsDisabled()
    {
        _config.Enabled = false;

        Assert.Equal(Timeout.InfiniteTimeSpan, await Fetch());
        Assert.Empty(_web.Requests);
    }

    [Fact]
    public async Task ResolvingNeverRequestsAnything()
    {
        Assert.Null(_service.ResolveForLibrary(_library));
        Assert.Empty(_web.Requests);

        await Fetch();
        var requests = _web.Requests.Count;
        _time.Advance(TimeSpan.FromDays(2));

        Assert.Equal(["Alpha Film", "Beta Film"], ChartedMovies());
        Assert.Equal(requests, _web.Requests.Count);
    }

    [Fact]
    public async Task ChartsDisappearWhenTheRowsAreTurnedOff()
    {
        await Fetch();
        Assert.NotNull(_service.ResolveForLibrary(_library));

        _config.ShowTop10Row = false;

        Assert.Null(_service.ResolveForLibrary(_library));
    }

    [Fact]
    public async Task FreshChartsAreNotFetchedAgainBeforeSixHours()
    {
        Assert.Equal(TimeSpan.FromHours(6), await Fetch());
        var requests = _web.Requests.Count;

        _time.Advance(TimeSpan.FromHours(5));
        Assert.Equal(TimeSpan.FromHours(1), await Fetch());
        Assert.Equal(requests, _web.Requests.Count);

        _time.Advance(TimeSpan.FromHours(1));
        await Fetch();
        Assert.Equal(requests * 2, _web.Requests.Count);
    }

    [Fact]
    public async Task FailedFetchKeepsTheChartsAndRetriesLater()
    {
        await Fetch();
        _time.Advance(TimeSpan.FromHours(6));
        _web.Status = HttpStatusCode.ServiceUnavailable;

        Assert.Equal(TimeSpan.FromMinutes(10), await Fetch());
        Assert.Equal(["Alpha Film", "Beta Film"], ChartedMovies());

        _time.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(TimeSpan.FromMinutes(20), await Fetch());

        // Back online: the retry replaces the chart and the normal interval returns.
        _time.Advance(TimeSpan.FromMinutes(20));
        _web.Status = HttpStatusCode.OK;
        _web.AppleMovies = ["Gamma Film"];
        Assert.Equal(TimeSpan.FromHours(6), await Fetch());
        Assert.Equal(["Gamma Film"], ChartedMovies());
    }

    [Fact]
    public async Task RetryDelayNeverExceedsTheNormalInterval()
    {
        _web.Status = HttpStatusCode.BadGateway;
        var wait = TimeSpan.Zero;
        for (var i = 0; i < 40; i++)
        {
            wait = await Fetch();
            _time.Advance(wait);
        }

        Assert.Equal(TimeSpan.FromHours(6), wait);
    }

    [Fact]
    public async Task OneFailingFeedDoesNotDiscardTheOther()
    {
        await Fetch();
        _time.Advance(TimeSpan.FromHours(6));
        _web.AppleMovies = ["Gamma Film"];
        _web.AppleTv = [];

        Assert.Equal(TimeSpan.FromMinutes(10), await Fetch());

        Assert.Equal(["Gamma Film"], ChartedMovies());
        Assert.Equal(["Alpha Show"], ChartedShows());
    }

    [Fact]
    public async Task CancelledFetchChangesNothing()
    {
        await Fetch();
        _time.Advance(TimeSpan.FromHours(6));
        _web.Hold = new TaskCompletionSource();
        using var cts = new CancellationTokenSource();

        var fetch = _service.FetchIfDueAsync(true, string.Empty, cts.Token);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fetch);

        Assert.Equal(["Alpha Film", "Beta Film"], ChartedMovies());
        _web.Hold = null;
        _web.AppleMovies = ["Gamma Film"];
        await Fetch(); // still due: the cancelled fetch did not count as one
        Assert.Equal(["Gamma Film"], ChartedMovies());
    }

    [Fact]
    public async Task ChangedTmdbKeyFetchesEvenWhenChartsAreFresh()
    {
        await Fetch();
        _web.TmdbMovies = ["Gamma Film"];
        _web.TmdbTv = ["Beta Show"];

        _config.TmdbApiKey = " new-key ";
        await Fetch();

        Assert.Contains(_web.Requests, r => r.Contains("api_key=new-key&", StringComparison.Ordinal));
        Assert.Equal(["Gamma Film", "Alpha Film", "Beta Film"], ChartedMovies());
        Assert.Equal(["Beta Show", "Alpha Show"], ChartedShows());
    }

    [Fact]
    public async Task RefusedTmdbKeyLeavesTheAppleCharts()
    {
        _config.TmdbApiKey = "bad-key";
        _web.TmdbStatus = HttpStatusCode.Unauthorized;

        Assert.Equal(TimeSpan.FromHours(6), await Fetch());

        Assert.Equal(["Alpha Film", "Beta Film"], ChartedMovies());
    }

    [Fact]
    public async Task SavedSettingsStartAndStopTheFetchLoop()
    {
        _config.ShowTop10Row = false;
        _service.ApplySettings();
        using var stop = new CancellationTokenSource();
        var loop = Task.Run(() => _service.RunAsync(stop.Token));
        await Task.Delay(100);
        Assert.Empty(_web.Requests);

        // Turning the rows on fetches without a restart.
        _config.ShowTop10Row = true;
        _service.ApplySettings();
        await Until(() => _service.ResolveForLibrary(_library) is not null);

        // Turning them off cancels a fetch that is under way.
        _web.Hold = new TaskCompletionSource();
        _config.TmdbApiKey = "new-key";
        _service.ApplySettings();
        await Until(() => _web.Waiting > 0);
        _config.ShowTop10Row = false;
        _service.ApplySettings();
        await Until(() => _web.Waiting == 0);
        var requests = _web.Requests.Count;

        // Saving something unrelated wakes nothing.
        _config.BrandName = "Another name";
        _service.ApplySettings();
        await Task.Delay(100);
        Assert.Equal(requests, _web.Requests.Count);

        await stop.CancelAsync();
        await loop;
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = Environment.TickCount64 + 10_000;
        while (!condition())
        {
            Assert.True(Environment.TickCount64 < deadline, "Timed out");
            await Task.Delay(10);
        }
    }

    private static T NewItem<T>(string name)
        where T : BaseItem, new() => new() { Id = Guid.NewGuid(), Name = name };

    private Task<TimeSpan> Fetch() =>
        _service.FetchIfDueAsync(_config.Enabled && _config.ShowTop10Row, _config.TmdbApiKey.Trim(), CancellationToken.None);

    private string[] ChartedMovies() => Charted(_service.ResolveForLibrary(_library)!.Movies);

    private string[] ChartedShows() => Charted(_service.ResolveForLibrary(_library)!.Shows);

    private static string[] Charted(List<Top10Service.ResolvedTop10Item> row) =>
        row.Where(x => !x.IsFallback).Select(x => x.Item.Name).ToArray();

    private sealed class TestTime : TimeProvider
    {
        private DateTimeOffset _now = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class FakeCharts : HttpMessageHandler
    {
        private int _waiting;

        public ConcurrentQueue<string> Requests { get; } = new();

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public HttpStatusCode TmdbStatus { get; set; } = HttpStatusCode.OK;

        public string[] AppleMovies { get; set; } = [];

        public string[] AppleTv { get; set; } = [];

        public string[] TmdbMovies { get; set; } = [];

        public string[] TmdbTv { get; set; } = [];

        public TaskCompletionSource? Hold { get; set; }

        public int Waiting => Volatile.Read(ref _waiting);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Enqueue(url);
            if (Hold is { } hold)
            {
                Interlocked.Increment(ref _waiting);
                try
                {
                    await hold.Task.WaitAsync(cancellationToken);
                }
                finally
                {
                    Interlocked.Decrement(ref _waiting);
                }
            }

            object body;
            var status = Status;
            if (url.Contains("themoviedb", StringComparison.Ordinal))
            {
                status = status == HttpStatusCode.OK ? TmdbStatus : status;
                body = url.Contains("/tv/", StringComparison.Ordinal)
                    ? new { results = TmdbTv.Select((name, i) => new { id = 100 + i, name }) }
                    : (object)new { results = TmdbMovies.Select((title, i) => new { id = 200 + i, title }) };
            }
            else
            {
                body = url.Contains("topmovies", StringComparison.Ordinal) ? Feed("im:name", AppleMovies) : Feed("im:artist", AppleTv);
            }

            return new HttpResponseMessage(status) { Content = new StringContent(JsonSerializer.Serialize(body)) };
        }

        private static object Feed(string titleProperty, string[] titles) => new
        {
            feed = new
            {
                entry = titles.Select(t => new Dictionary<string, object> { [titleProperty] = new { label = t } })
            }
        };
    }
}
