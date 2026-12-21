using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamUI.Middleware;

/// <summary>
/// Middleware that dynamically injects the Stream UI stylesheet and scripts into Jellyfin's index.html.
/// Works in-memory without touching read-only web files on disk.
/// </summary>
public class StreamUiInjectionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<StreamUiInjectionMiddleware> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamUiInjectionMiddleware"/> class.
    /// </summary>
    public StreamUiInjectionMiddleware(RequestDelegate next, ILogger<StreamUiInjectionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    /// <summary>
    /// Processes HTTP requests and injects plugin assets when index.html is served.
    /// </summary>
    public async Task InvokeAsync(HttpContext context)
    {
        var config = Plugin.Instance?.Configuration;
        if (config is null || !config.Enabled || !HttpMethods.IsGet(context.Request.Method))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        var path = context.Request.Path.Value ?? string.Empty;
        if (!IsWebIndexPath(path))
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

            buffer.Seek(0, SeekOrigin.Begin);
            var contentType = context.Response.ContentType ?? string.Empty;

            if (context.Response.StatusCode == StatusCodes.Status200OK
                && contentType.Contains("text/html", StringComparison.OrdinalIgnoreCase))
            {
                using var reader = new StreamReader(buffer, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
                var html = await reader.ReadToEndAsync().ConfigureAwait(false);

                if (html.Contains("</body>", StringComparison.OrdinalIgnoreCase)
                    && !html.Contains("stream-ui.js", StringComparison.OrdinalIgnoreCase))
                {
                    var version = typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "1.0.0";
                    var assetPrefix = ComputeAssetPrefix(path);
                    var cssTag = $"<link rel=\"stylesheet\" id=\"nf-plugin-css\" href=\"{assetPrefix}stream-ui.css?v={version}\">";
                    var satJsTag = $"<script defer id=\"nf-plugin-sat-js\" src=\"{assetPrefix}sat-tv.js?v={version}\"></script>";
                    var jsTag = $"<script defer id=\"nf-plugin-js\" src=\"{assetPrefix}stream-ui.js?v={version}\"></script>";

                    if (html.Contains("</head>", StringComparison.OrdinalIgnoreCase))
                    {
                        html = ReplaceFirstIgnoreCase(html, "</head>", $"{cssTag}</head>");
                    }

                    html = ReplaceFirstIgnoreCase(html, "</body>", $"{satJsTag}{jsTag}</body>");

                    var bytes = Encoding.UTF8.GetBytes(html);
                    context.Response.Headers.Remove("ETag");
                    context.Response.Headers.Remove("Content-Encoding");
                    context.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
                    context.Response.ContentLength = bytes.Length;
                    context.Response.Body = originalBody;
                    await originalBody.WriteAsync(bytes).ConfigureAwait(false);
                    return;
                }
            }

            buffer.Seek(0, SeekOrigin.Begin);
            context.Response.Body = originalBody;
            await buffer.CopyToAsync(originalBody).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Stream UI injection middleware encountered an error for path {Path}", path);
            context.Response.Body = originalBody;
            if (!context.Response.HasStarted && buffer.Length > 0)
            {
                buffer.Seek(0, SeekOrigin.Begin);
                await buffer.CopyToAsync(originalBody).ConfigureAwait(false);
            }
        }
    }

    private static bool IsWebIndexPath(string path)
    {
        return path.EndsWith("/web/index.html", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/web/", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/web", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/index.html", StringComparison.OrdinalIgnoreCase);
    }

    private static string ComputeAssetPrefix(string path)
    {
        // Works at root (/web/index.html), behind reverse-proxy subpaths (/jellyfin/web/index.html),
        // and on deeper nested paths (/web/sub/index.html).
        var webIdx = path.IndexOf("/web/", StringComparison.OrdinalIgnoreCase);
        if (webIdx >= 0)
        {
            var tail = path[(webIdx + 5)..];
            var extraSlashes = 0;
            foreach (var ch in tail)
            {
                if (ch == '/') extraSlashes++;
            }

            return string.Concat(System.Linq.Enumerable.Repeat("../", extraSlashes + 1)) + "StreamUI/assets/";
        }

        return "StreamUI/assets/";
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
