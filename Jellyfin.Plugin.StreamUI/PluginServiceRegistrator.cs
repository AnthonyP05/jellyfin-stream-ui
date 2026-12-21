using Jellyfin.Plugin.StreamUI.Middleware;
using Jellyfin.Plugin.StreamUI.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.StreamUI;

/// <summary>
/// Registers plugin middleware and broadcast scheduler into Jellyfin's ASP.NET Core DI container.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<BroadcastScheduleService>();
        serviceCollection.AddSingleton<LiveChannelStreamService>();
        serviceCollection.AddSingleton<Top10Service>();
        serviceCollection.AddTransient<IStartupFilter, StreamUiStartupFilter>();
    }
}
