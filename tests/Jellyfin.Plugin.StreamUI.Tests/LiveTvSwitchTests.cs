using System.Reflection;
using Jellyfin.Plugin.StreamUI.Api;
using Jellyfin.Plugin.StreamUI.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using static Jellyfin.Plugin.StreamUI.Services.LiveChannelStreamService;

namespace Jellyfin.Plugin.StreamUI.Tests;

[Collection(StreamTestCollection.Name)]
public class LiveTvSwitchTests(FakeEncoder encoder)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RoutesAnswerNotFoundWhileLiveTvIsOff(bool enabled)
    {
        using var tv = new StreamHarness(encoder, encoder.Working) { LiveTvEnabled = enabled };
        var services = new ServiceCollection().AddSingleton(tv.Service).BuildServiceProvider();
        var request = new ActionContext(
            new DefaultHttpContext { RequestServices = services },
            new RouteData(),
            new ActionDescriptor());
        var context = new ResourceExecutingContext(request, [], []);

        foreach (var filter in typeof(LiveTvController).GetCustomAttributes().OfType<IResourceFilter>())
        {
            filter.OnResourceExecuting(context);
        }

        Assert.Equal(enabled, context.Result is null);
        Assert.True(enabled || context.Result is NotFoundResult);
    }

    [Fact]
    public void EveryLiveTvRouteIsBehindTheSwitch()
    {
        var elsewhere = typeof(LiveTvController).Assembly.GetTypes()
            .Where(t => t != typeof(LiveTvController) && typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(t => t.GetMethods())
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>())
            .Select(a => a.Template ?? string.Empty);

        Assert.DoesNotContain(elsewhere, template => template.StartsWith("tv/", StringComparison.Ordinal));
    }

    [UnixFact]
    public async Task TurningLiveTvOffStopsRunningStreams()
    {
        using var tv = new StreamHarness(encoder, encoder.Working);
        var folders = new List<string>();
        foreach (var channel in new[] { "ch-1", "ch-2" })
        {
            folders.Add(Path.Combine(tv.TempRoot, (await tv.Watch(channel)).SessionId()));
        }

        tv.LiveTvEnabled = false;
        tv.Service.RunCleanup();

        Assert.Equal(0, tv.Service.SessionCount);
        await StreamTestExtensions.Eventually(() => !folders.Any(Directory.Exists), "the streams are stopped");
        Assert.Equal(PlaylistStatus.NotAvailable, (await tv.Watch("ch-1")).Status);

        tv.LiveTvEnabled = true;
        Assert.Equal(PlaylistStatus.Ready, (await tv.Watch("ch-1")).Status);
    }

    [UnixFact]
    public async Task AStreamThatIsStartingWhenLiveTvIsTurnedOffIsStoppedToo()
    {
        using var tv = new StreamHarness(encoder, encoder.Slow);
        var starting = tv.Watch("ch-1");

        tv.LiveTvEnabled = false;
        tv.Service.StopAllSessions();

        Assert.NotEqual(PlaylistStatus.Ready, (await starting).Status);
        Assert.Equal(0, tv.Service.SessionCount);
    }
}
