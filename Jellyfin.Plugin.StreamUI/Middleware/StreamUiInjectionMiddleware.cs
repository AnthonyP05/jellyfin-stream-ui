using System.Text;
using Jellyfin.Plugin.StreamUI.Api;
using Jellyfin.Plugin.StreamUI.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamUI.Middleware;

/// <summary>
/// Middleware that dynamically injects the Stream UI stylesheet and scripts into Jellyfin Web's index.html.
/// Works in-memory without touching read-only web files on disk.
/// </summary>
public class StreamUiInjectionMiddleware
{
    // Relative to {base URL}/web/, so it also holds behind a reverse proxy that adds or removes a path prefix.
    private const string AssetPrefix = "../StreamUI/assets/";

    private readonly RequestDelegate _next;
    private readonly ILogger<StreamUiInjectionMiddleware> _logger;
    private readonly string _webFolder;

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamUiInjectionMiddleware"/> class.
    /// </summary>
    public StreamUiInjectionMiddleware(
        RequestDelegate next,
        ILogger<StreamUiInjectionMiddleware> logger,
        IServerConfigurationManager serverConfiguration)
    {
        _next = next;
        _logger = logger;

        // Jellyfin also reads its base URL once, when the server starts. It is empty, or like "/jellyfin".
        _webFolder = serverConfiguration.GetNetworkConfiguration().BaseUrl + "/web/";
    }

    // Replaced in tests, which have no plugin instance.
    internal Func<PluginConfiguration?> Config { get; init; } = () => Plugin.Instance?.Configuration;

    /// <summary>
    /// Processes HTTP requests and injects plugin assets when Jellyfin Web's index.html is served.
    /// </summary>
    public async Task InvokeAsync(HttpContext context)
    {
        if (!HttpMethods.IsGet(context.Request.Method)
            || !IsWebIndexPath(context.Request.Path.Value)
            || Config() is not { Enabled: true })
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        // Force uncompressed 200 OK HTML from StaticFileMiddleware so we can safely rewrite it.
        context.Request.Headers.Remove("Accept-Encoding");
        context.Request.Headers.Remove("If-None-Match");
        context.Request.Headers.Remove("If-Modified-Since");

        var originalBody = context.Response.Body;
        await using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await _next(context).ConfigureAwait(false);
        }
        finally
        {
            context.Response.Body = originalBody;
        }

        if (TryInject(context.Response, buffer) is { } html)
        {
            await originalBody.WriteAsync(html).ConfigureAwait(false);
            return;
        }

        buffer.Seek(0, SeekOrigin.Begin);
        await buffer.CopyToAsync(originalBody).ConfigureAwait(false);
    }

    private bool IsWebIndexPath(string? path) =>
        path is not null
        && path.StartsWith(_webFolder, StringComparison.OrdinalIgnoreCase)
        && (path.Length == _webFolder.Length
            || path.AsSpan(_webFolder.Length).Equals("index.html", StringComparison.OrdinalIgnoreCase));

    // Returns the page with the plugin's tags added, or null when the buffered response has to go out as it is.
    private byte[]? TryInject(HttpResponse response, MemoryStream buffer)
    {
        if (response.StatusCode != StatusCodes.Status200OK
            || response.ContentType?.Contains("text/html", StringComparison.OrdinalIgnoreCase) != true)
        {
            return null;
        }

        try
        {
            buffer.Seek(0, SeekOrigin.Begin);
            using var reader = new StreamReader(buffer, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
            var html = reader.ReadToEnd();
            if (!html.Contains("</body>", StringComparison.OrdinalIgnoreCase)
                || html.Contains("stream-ui.js", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var cssTag = $"<link rel=\"stylesheet\" id=\"sui-plugin-css\" href=\"{AssetPrefix}{EmbeddedAssets.GetVersionedName("stream-ui.css")}\">";
            var satJsTag = $"<script defer id=\"sui-plugin-sat-js\" src=\"{AssetPrefix}{EmbeddedAssets.GetVersionedName("sat-tv.js")}\"></script>";
            var jsTag = $"<script defer id=\"sui-plugin-js\" src=\"{AssetPrefix}{EmbeddedAssets.GetVersionedName("stream-ui.js")}\"></script>";

            html = ReplaceFirstIgnoreCase(html, "</head>", $"{cssTag}</head>");
            html = ReplaceFirstIgnoreCase(html, "</body>", $"{satJsTag}{jsTag}</body>");
            var bytes = Encoding.UTF8.GetBytes(html);

            // Validators and range support of the original static file do not apply to the rewritten body
            response.Headers.Remove("ETag");
            response.Headers.Remove("Last-Modified");
            response.Headers.Remove("Accept-Ranges");
            response.Headers.Remove("Content-Encoding");
            response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
            response.ContentLength = bytes.Length;
            return bytes;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Stream UI could not be added to Jellyfin Web's index page");
            return null;
        }
    }

    private static string ReplaceFirstIgnoreCase(string source, string target, string replacement)
    {
        var idx = source.IndexOf(target, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return source;
        }

        return string.Concat(source.AsSpan(0, idx), replacement, source.AsSpan(idx + target.Length));
    }
}
