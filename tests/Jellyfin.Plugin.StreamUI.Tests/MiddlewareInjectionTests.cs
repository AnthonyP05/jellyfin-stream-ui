using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.StreamUI.Configuration;
using Jellyfin.Plugin.StreamUI.Middleware;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.StreamUI.Tests;

public class MiddlewareInjectionTests
{
    private const string Page = "<html><head><title>x</title></head><body><p>hi</p></body></html>";

    private readonly PluginConfiguration _config = new();

    [Theory]
    [InlineData("", "/web/")]
    [InlineData("", "/web/index.html")]
    [InlineData("/jellyfin", "/jellyfin/web/")]
    [InlineData("/jellyfin", "/jellyfin/web/index.html")]
    [InlineData("jellyfin/", "/Jellyfin/web/index.html")]
    public async Task JellyfinWebGetsTheTags(string baseUrl, string path)
    {
        var context = await Get(baseUrl, path);

        var html = BodyOf(context);
        Assert.Contains("href=\"../StreamUI/assets/stream-ui.css?v=", html, StringComparison.Ordinal);
        Assert.Contains("src=\"../StreamUI/assets/sat-tv.js?v=", html, StringComparison.Ordinal);
        Assert.Contains("src=\"../StreamUI/assets/stream-ui.js?v=", html, StringComparison.Ordinal);
        Assert.Contains("<p>hi</p>", html, StringComparison.Ordinal);
        Assert.Equal(Encoding.UTF8.GetByteCount(html), context.Response.ContentLength);
        Assert.False(context.Response.Headers.ContainsKey("ETag"));
        Assert.False(context.Request.Headers.ContainsKey("Accept-Encoding"));
    }

    [Theory]
    [InlineData("stream-ui.css")]
    [InlineData("sat-tv.js")]
    [InlineData("stream-ui.js")]
    public async Task AddressOfAFileChangesWithItsContent(string name)
    {
        var controller = ApiControllerFactory.Create();
        var file = Assert.IsType<FileContentResult>(controller.GetAsset(name));
        var hash = Convert.ToHexStringLower(SHA256.HashData(file.FileContents));

        Assert.Contains($"/{name}?v={Plugin.VersionString}-{hash[..12]}\"", BodyOf(await Get(string.Empty, "/web/")), StringComparison.Ordinal);
        Assert.Equal($"\"{hash}\"", file.EntityTag!.Tag.Value);
    }

    [Theory]
    [InlineData("", "/index.html")]
    [InlineData("", "/OtherPlugin/index.html")]
    [InlineData("", "/OtherPlugin/web/index.html")]
    [InlineData("", "/web/sub/index.html")]
    [InlineData("", "/web/main.html")]
    [InlineData("/jellyfin", "/web/index.html")]
    public async Task OtherPagesPassThroughUntouched(string baseUrl, string path)
    {
        var context = await Get(baseUrl, path);

        Assert.Equal(Page, BodyOf(context));
        Assert.True(context.Response.Headers.ContainsKey("ETag"));
        Assert.True(context.Request.Headers.ContainsKey("Accept-Encoding"));
    }

    [Fact]
    public async Task DisabledPluginChangesNothing()
    {
        _config.Enabled = false;

        Assert.Equal(Page, BodyOf(await Get(string.Empty, "/web/index.html")));
    }

    [Fact]
    public async Task ResponseThatIsNotThePageKeepsItsBody()
    {
        var context = await Get(string.Empty, "/web/", async response =>
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            response.ContentType = "text/html";
            await response.WriteAsync(Page);
        });

        Assert.Equal(StatusCodes.Status404NotFound, context.Response.StatusCode);
        Assert.Equal(Page, BodyOf(context));
    }

    [Fact]
    public async Task FailureFurtherDownReachesTheServersOwnErrorHandling()
    {
        // Swallowing it would answer with an empty page and status 200.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Get(string.Empty, "/web/", _ => throw new InvalidOperationException("broken")));
    }

    private static string BodyOf(HttpContext context) => Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());

    private async Task<HttpContext> Get(string baseUrl, string path, Func<HttpResponse, Task>? respond = null)
    {
        var server = ApiStub<IServerConfigurationManager>.New()
            .On(nameof(IServerConfigurationManager.GetConfiguration), _ => new NetworkConfiguration { BaseUrl = baseUrl });
        var middleware = new StreamUiInjectionMiddleware(
            context => (respond ?? ServePage)(context.Response),
            NullLogger<StreamUiInjectionMiddleware>.Instance,
            server.Object)
        {
            Config = () => _config
        };

        var http = new DefaultHttpContext();
        http.Request.Method = "GET";
        http.Request.Path = path;
        http.Request.Headers.AcceptEncoding = "gzip";
        http.Response.Body = new MemoryStream();
        await middleware.InvokeAsync(http);
        return http;
    }

    private static async Task ServePage(HttpResponse response)
    {
        response.ContentType = "text/html";
        response.Headers.ETag = "\"static\"";
        await response.WriteAsync(Page);
    }
}
