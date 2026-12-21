using System.Net;
using System.Runtime.CompilerServices;
using Jellyfin.Plugin.StreamUI.Api;
using Jellyfin.Plugin.StreamUI.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamUI.Tests;

/// <summary>Requests the routes a player uses over real HTTP, with signed links as the tune route issues them.</summary>
[Collection(StreamTestCollection.Name)]
public class LiveTvHttpTests(FakeEncoder encoder)
{
    private const string Segment = "v:0123456789abcdef0123456789abcdef:638000000000000000";

    [UnixFact]
    public async Task ASignedLinkPlays()
    {
        await using var server = await Server.StartAsync(encoder);
        server.Tv.Schedule = channel => server.Tv.Target(channel, Segment);

        var playlist = await server.Get(PlaylistUrl("ch-201", ads: true, Segment));
        Assert.Equal(HttpStatusCode.OK, playlist.StatusCode);
        Assert.Equal("application/vnd.apple.mpegurl", playlist.Content.Headers.ContentType!.MediaType);

        var urls = (await playlist.Content.ReadAsStringAsync()).Split('\n')
            .Select(l => l.StartsWith("#EXT-X-MAP:", StringComparison.Ordinal) ? l.Split('"')[1] : l)
            .Where(l => l.Contains(".mp4", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(4, urls.Count);
        foreach (var url in urls)
        {
            var file = await server.Get("/StreamUI/tv/stream/ch-201/" + url);
            Assert.Equal(HttpStatusCode.OK, file.StatusCode);
            Assert.StartsWith("data", await file.Content.ReadAsStringAsync());
        }
    }

    [UnixFact]
    public async Task ALinkOnlyReachesItsOwnSession()
    {
        await using var server = await Server.StartAsync(encoder);
        server.Tv.Schedule = channel => server.Tv.Target(channel, Segment);
        var sessionId = (await server.Tv.Watch("ch-201", Segment)).SessionId();
        string SegmentUrl(string channel, bool ads, string segment) =>
            $"/StreamUI/tv/stream/{channel}/{sessionId}/seg0.mp4{Query(channel, ads, segment)}";

        Assert.Equal(HttpStatusCode.OK, (await server.Get(SegmentUrl("ch-201", true, Segment))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await server.Get(SegmentUrl("ch-202", true, Segment))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await server.Get(SegmentUrl("ch-201", false, Segment))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await server.Get(SegmentUrl("ch-201", true, "v:other:1"))).StatusCode);
    }

    [UnixFact]
    public async Task AChangedOrExpiredLinkIsRefused()
    {
        await using var server = await Server.StartAsync(encoder);
        server.Tv.Schedule = channel => server.Tv.Target(channel, Segment);
        var url = PlaylistUrl("ch-201", ads: true, Segment);

        Assert.Equal(HttpStatusCode.Unauthorized, (await server.Get(url.Replace("ch-201", "ch-202", StringComparison.Ordinal))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.Get(url.Replace("c=1", "c=0", StringComparison.Ordinal))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.Get(url.Replace("638", "639", StringComparison.Ordinal))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.Get(url[..url.IndexOf('?')])).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await server.Get(PlaylistUrl("ch-201", ads: true, Segment, DateTime.UtcNow.AddSeconds(-2)))).StatusCode);
        Assert.Equal(0, server.Tv.Service.SessionCount);
    }

    [UnixFact]
    public async Task AnOldLinkKeepsItsStreamButStartsNoNewOne()
    {
        await using var server = await Server.StartAsync(encoder);
        server.Tv.Schedule = channel => server.Tv.Target(channel, Segment);
        var url = PlaylistUrl("ch-201", ads: true, Segment);
        Assert.Equal(HttpStatusCode.OK, (await server.Get(url)).StatusCode);

        // The next programme is on air; this viewer is still watching the end of the last one
        server.Tv.Schedule = channel => server.Tv.Target(channel, "v:next:2");
        Assert.Equal(HttpStatusCode.OK, (await server.Get(url)).StatusCode);

        server.Tv.Time.Advance(60);
        server.Tv.Service.RunCleanup();
        Assert.Equal(HttpStatusCode.NotFound, (await server.Get(url)).StatusCode);
        Assert.Equal(0, server.Tv.Service.SessionCount);
    }

    [UnixFact]
    public async Task AFullServerAsksToTryAgain()
    {
        await using var server = await Server.StartAsync(encoder);
        for (var i = 0; i < LiveChannelStreamService.MaxConcurrentSessions; i++)
        {
            await server.Tv.Watch($"ch-{i}");
        }

        var response = await server.Get(PlaylistUrl("ch-201", ads: true, "segment-1"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.NotNull(response.Headers.RetryAfter);
    }

    [UnixFact]
    public async Task EveryPlayerRouteIsGoneWhileLiveTvIsOff()
    {
        await using var server = await Server.StartAsync(encoder);
        var sessionId = (await server.Tv.Watch("ch-201")).SessionId();
        server.Tv.LiveTvEnabled = false;

        foreach (var url in new[]
        {
            PlaylistUrl("ch-201", ads: true, "segment-1"),
            $"/StreamUI/tv/stream/ch-201/{sessionId}/seg0.mp4{Query("ch-201", true, "segment-1")}",
            "/StreamUI/tv/commercial/0?exp=1&sig=x"
        })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await server.Get(url)).StatusCode);
        }
    }

    private static string PlaylistUrl(string channel, bool ads, string segment, DateTime? expires = null) =>
        $"/StreamUI/tv/stream/{channel}/live.m3u8{Query(channel, ads, segment, expires)}";

    private static string Query(string channel, bool ads, string segment, DateTime? expires = null) =>
        LiveTvController.StreamLinkQuery(channel, ads, segment, expires ?? DateTime.UtcNow.AddMinutes(5));

    private sealed class Server : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly HttpClient _client;

        private Server(WebApplication app, StreamHarness tv)
        {
            _app = app;
            Tv = tv;
            _client = new HttpClient { BaseAddress = new Uri(app.Urls.First()), Timeout = TimeSpan.FromSeconds(20) };
        }

        public StreamHarness Tv { get; }

        public static async Task<Server> StartAsync(FakeEncoder encoder)
        {
            var tv = new StreamHarness(encoder, encoder.Working);
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddControllers().AddApplicationPart(typeof(LiveTvController).Assembly);
            builder.Services.AddAuthorization();
            builder.Services.AddSingleton(tv.Service);

            // The controller asks for the scheduler, but no route tested here uses it
            builder.Services.AddSingleton(
                (BroadcastScheduleService)RuntimeHelpers.GetUninitializedObject(typeof(BroadcastScheduleService)));
            var app = builder.Build();
            app.UseAuthorization();
            app.MapControllers();
            await app.StartAsync();
            return new Server(app, tv);
        }

        public Task<HttpResponseMessage> Get(string url) => _client.GetAsync(url);

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
            Tv.Dispose();
        }
    }
}
