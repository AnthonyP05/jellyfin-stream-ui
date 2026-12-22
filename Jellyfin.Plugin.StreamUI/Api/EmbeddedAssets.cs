using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Jellyfin.Plugin.StreamUI.Api;

/// <summary>
/// The scripts and the stylesheet that are built into the plugin.
/// </summary>
internal static class EmbeddedAssets
{
    private static readonly ConcurrentDictionary<string, EmbeddedAsset?> Loaded = new(StringComparer.Ordinal);

    /// <summary>Finds a file by the name it has under <c>/StreamUI/assets</c>.</summary>
    public static EmbeddedAsset? Find(string fileName)
    {
        var name = fileName.ToLowerInvariant();
        var contentType = name switch
        {
            "stream-ui.css" => "text/css; charset=utf-8",
            "stream-ui.js" or "sat-tv.js" or "hls.light.min.js" => "application/javascript; charset=utf-8",
            _ => null
        };

        return contentType is null ? null : Loaded.GetOrAdd(name, Load, contentType);
    }

    /// <summary>
    /// Gets the name and the version to request a file with. The version changes with the content and not only with the
    /// plugin's number, because browsers and proxies in between may keep what they got under the same address for hours.
    /// </summary>
    public static string GetVersionedName(string fileName) =>
        $"{fileName}?v={Plugin.VersionString}-{Find(fileName)?.Hash[..12]}";

    private static EmbeddedAsset? Load(string name, string contentType)
    {
        using var stream = typeof(Plugin).Assembly.GetManifestResourceStream("Jellyfin.Plugin.StreamUI.Web." + name);
        if (stream is null) return null;
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        var bytes = ms.ToArray();
        return new EmbeddedAsset(bytes, contentType, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }
}

/// <summary>A file with its hash.</summary>
internal sealed record EmbeddedAsset(byte[] Bytes, string ContentType, string Hash);
