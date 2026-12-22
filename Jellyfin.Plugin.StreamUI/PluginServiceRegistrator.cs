using Jellyfin.Plugin.StreamUI.Middleware;
using Jellyfin.Plugin.StreamUI.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.StreamUI;

/// <summary>
/// Registers the broadcast scheduler, the shared Live TV stream service, the catalog, Next Up, Continue Watching,
/// watched shows and Top 10 services, the service that prepares them at the server start, the one that keeps the marks
/// of episodes right and the index.html injection middleware (via a startup filter) in Jellyfin's ASP.NET Core DI
/// container.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<BroadcastScheduleService>();
        serviceCollection.AddSingleton<LiveChannelStreamService>();
        serviceCollection.AddSingleton<CatalogService>();
        serviceCollection.AddSingleton<NextUpService>();
        serviceCollection.AddSingleton<ContinueWatchingService>();
        serviceCollection.AddSingleton<WatchedShowsService>();
        serviceCollection.AddSingleton<Top10Service>();
        serviceCollection.AddHostedService(provider => provider.GetRequiredService<Top10Service>());
        serviceCollection.AddHostedService<WarmUpService>();
        serviceCollection.AddHostedService<EpisodeMarksService>();
        serviceCollection.AddTransient<IStartupFilter, StreamUiStartupFilter>();
    }
}
