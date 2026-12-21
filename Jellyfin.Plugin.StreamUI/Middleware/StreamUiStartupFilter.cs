using System;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace Jellyfin.Plugin.StreamUI.Middleware;

/// <summary>
/// Hooks the HTML injection middleware into the ASP.NET Core request pipeline.
/// </summary>
public class StreamUiStartupFilter : IStartupFilter
{
    /// <inheritdoc />
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            app.UseMiddleware<StreamUiInjectionMiddleware>();
            next(app);
        };
    }
}
