using Jellyfin.Plugin.StreamUI.Middleware;
using Jellyfin.Plugin.StreamUI.Services;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Jellyfin.Plugin.StreamUI.Tests;

public class ApiRegistrationTests
{
    [Fact]
    public async Task ServicesAndPipelineCanBeCreatedTheWayJellyfinDoes()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(ApiStub<ILibraryManager>.New()
            .On("add_ItemAdded", _ => null).On("add_ItemUpdated", _ => null).On("add_ItemRemoved", _ => null)
            .On("remove_ItemAdded", _ => null).On("remove_ItemUpdated", _ => null).On("remove_ItemRemoved", _ => null)
            .Object);
        services.AddSingleton(ApiStub<IUserManager>.New().Object);
        services.AddSingleton(ApiStub<IUserDataManager>.New()
            .On("add_UserDataSaved", _ => null).On("remove_UserDataSaved", _ => null)
            .Object);
        services.AddSingleton(ApiStub<IServerConfigurationManager>.New()
            .On(nameof(IServerConfigurationManager.GetConfiguration), _ => new NetworkConfiguration())
            .Object);
        services.AddSingleton(ApiStub<IApplicationPaths>.New().On("get_DataPath", _ => Path.GetTempPath()).Object);
        new PluginServiceRegistrator().RegisterServices(services, null!);
        await using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<CatalogService>());
        // The fetch loop and the catalog route have to share one instance.
        Assert.Same(provider.GetRequiredService<Top10Service>(), Assert.Single(provider.GetServices<IHostedService>().OfType<Top10Service>()));
        Assert.Single(provider.GetServices<IHostedService>().OfType<WarmUpService>());

        var app = new ApplicationBuilder(provider);
        Assert.Single(provider.GetServices<IStartupFilter>().OfType<StreamUiStartupFilter>())
            .Configure(next => next.Run(context => context.Response.WriteAsync("ok")))(app);
        var http = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        await app.Build()(http);
        Assert.Equal(2, http.Response.Body.Length);
    }

    [Fact]
    public async Task ChartServiceStaysIdleWithoutAPluginInstance()
    {
        // The saved settings are unknown then, and with them whether requests are allowed.
        using var service = new Top10Service(Microsoft.Extensions.Logging.Abstractions.NullLogger<Top10Service>.Instance);

        await service.StartAsync(CancellationToken.None);

        Assert.Null(service.ExecuteTask);
        await service.StopAsync(CancellationToken.None);
    }
}
