using System.Net.Mime;
using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.StreamUI.Services;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.StreamUI.Api;

/// <summary>
/// The Live TV part of the Stream UI API under /StreamUI/tv: the guide, tuning, the shared HLS channel streams
/// and the commercial clips. Stream and clip URLs need no Jellyfin login because video elements and hls.js
/// cannot send one; instead they carry an HMAC signature issued by the authenticated tune route.
/// While Live TV is turned off in the settings, every route here answers 404.
/// </summary>
[ApiController]
[Route("StreamUI")]
[RequireLiveTv]
public class LiveTvController : ControllerBase
{
    // Per-process HMAC key for the signed stream and commercial URLs.
    private static readonly byte[] SigningKey = RandomNumberGenerator.GetBytes(32);
    private static readonly TimeSpan CommercialSignatureLifetime = TimeSpan.FromMinutes(15);

    // How long a stream link outlives its broadcast segment, for viewers who are a little behind the live edge
    private static readonly TimeSpan StreamLinkGrace = TimeSpan.FromMinutes(1);

    private readonly BroadcastScheduleService _broadcastSchedule;
    private readonly LiveChannelStreamService _liveStreams;

    /// <summary>
    /// Initializes a new instance of the <see cref="LiveTvController"/> class.
    /// </summary>
    public LiveTvController(BroadcastScheduleService broadcastSchedule, LiveChannelStreamService liveStreams)
    {
        _broadcastSchedule = broadcastSchedule;
        _liveStreams = liveStreams;
    }

    /// <summary>
    /// Returns the 2012-2016 Satellite EPG guide grid for all virtual broadcast channels.
    /// </summary>
    [HttpGet("tv/guide")]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult GetTvGuide([FromQuery] int hours = 4, [FromQuery] bool? commercials = null)
    {
        Response.Headers.CacheControl = "no-cache";
        return Ok(_broadcastSchedule.GetGuideResponse(DateTime.UtcNow, hours, commercials));
    }

    /// <summary>
    /// Tunes into a virtual broadcast channel at its exact real-time playback offset or commercial break.
    /// </summary>
    [HttpGet("tv/tune/{channelId}")]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult TuneTvChannel([FromRoute] string channelId, [FromQuery] bool? commercials = null)
    {
        Response.Headers.CacheControl = "no-cache";
        var now = DateTime.UtcNow;
        var result = _broadcastSchedule.TuneChannel(
            channelId,
            now,
            index => Sign(CommercialPayload(index), now + CommercialSignatureLifetime),
            commercials,
            (resolvedChannelId, commEnabled, segKey) =>
            {
                var target = _broadcastSchedule.ResolveSharedStreamTarget(resolvedChannelId, now, commEnabled);
                return $"/StreamUI/tv/stream/{Uri.EscapeDataString(resolvedChannelId)}/live.m3u8"
                    + StreamLinkQuery(resolvedChannelId, commEnabled, segKey, StreamLinkExpiry(target, segKey, now));
            });
        if (result is null)
        {
            return NotFound();
        }

        return Ok(result);
    }

    /// <summary>
    /// Serves a wall-clock-synchronized shared HLS playlist (.m3u8) for a Live TV channel
    /// with server-side broadcast audio equalization baked in.
    /// </summary>
    [HttpGet("tv/stream/{channelId}/live.m3u8")]
    [AllowAnonymous]
    public async Task<ActionResult> GetSharedLivePlaylist(
        [FromRoute] string channelId,
        [FromQuery] int c = 1,
        [FromQuery] string seg = "",
        [FromQuery] long exp = 0,
        [FromQuery] string sig = "",
        CancellationToken cancellationToken = default)
    {
        var commercialsEnabled = c != 0;
        if (!Verify(StreamPayload(channelId, commercialsEnabled, seg), exp, sig, DateTime.UtcNow))
        {
            return Unauthorized();
        }

        // The segment URLs inside the playlist carry the same signature
        var querySuffix = StreamLinkQuery(commercialsEnabled, seg, exp, sig);
        var playlist = await _liveStreams
            .GetLivePlaylistAsync(channelId, commercialsEnabled, seg, querySuffix, cancellationToken)
            .ConfigureAwait(false);

        Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
        switch (playlist.Status)
        {
            case LiveChannelStreamService.PlaylistStatus.Ready:
                return Content(playlist.Content!, "application/vnd.apple.mpegurl", Encoding.UTF8);
            case LiveChannelStreamService.PlaylistStatus.TryAgain:
                // Players ask once more after a second, then the client uses Jellyfin's per-viewer stream
                Response.Headers.RetryAfter = "1";
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            default:
                return NotFound();
        }
    }

    /// <summary>
    /// Serves CMAF fMP4 init/media segments for an active shared Live TV channel stream.
    /// </summary>
    [HttpGet("tv/stream/{channelId}/{sessionId}/{fileName}")]
    [AllowAnonymous]
    public ActionResult GetSharedLiveSegment(
        [FromRoute] string channelId,
        [FromRoute] string sessionId,
        [FromRoute] string fileName,
        [FromQuery] int c = 1,
        [FromQuery] string seg = "",
        [FromQuery] long exp = 0,
        [FromQuery] string sig = "")
    {
        var commercialsEnabled = c != 0;
        if (!Verify(StreamPayload(channelId, commercialsEnabled, seg), exp, sig, DateTime.UtcNow))
        {
            return Unauthorized();
        }

        var file = _liveStreams.OpenSegment(channelId, commercialsEnabled, seg, sessionId, fileName);
        if (file is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "public, max-age=30";
        return File(file, "video/mp4", enableRangeProcessing: true);
    }

    /// <summary>
    /// Tells an administrator what the server finds in the ad clips folder from the settings.
    /// </summary>
    [HttpGet("tv/clips")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult GetClipFolderStatus()
    {
        Response.Headers.CacheControl = "no-cache";
        var status = _broadcastSchedule.GetClipFolderStatus();
        return Ok(new
        {
            isSet = status.IsSet,
            isFound = status.IsFound,
            playable = status.Playable,
            forKids = status.ForKids,
            wrongLength = status.WrongLength
        });
    }

    /// <summary>
    /// Streams a local retro commercial clip by index with byte-range seeking support,
    /// authorized via a short-lived HMAC signature issued by the authenticated tune endpoint.
    /// </summary>
    [HttpGet("tv/commercial/{index:int}")]
    [AllowAnonymous]
    public ActionResult StreamCommercial([FromRoute] int index, [FromQuery] long exp = 0, [FromQuery] string sig = "")
    {
        if (!Verify(CommercialPayload(index), exp, sig, DateTime.UtcNow))
        {
            return Unauthorized();
        }

        var clip = _broadcastSchedule.GetCommercialByIndex(index);
        if (clip is null || !System.IO.File.Exists(clip.FilePath))
        {
            return NotFound();
        }

        var ext = Path.GetExtension(clip.FilePath).ToLowerInvariant();
        var mime = ext switch
        {
            ".webm" => "video/webm",
            ".mov" => "video/quicktime",
            _ => "video/mp4"
        };

        return PhysicalFile(clip.FilePath, mime, enableRangeProcessing: true);
    }

    /// <summary>
    /// When a stream link expires: shortly after its broadcast segment ends, however long that is, so a viewer can watch
    /// a programme of several hours on one link.
    /// </summary>
    internal static DateTime StreamLinkExpiry(BroadcastScheduleService.SharedStreamTarget? target, string segmentKey, DateTime utcNow)
    {
        var onAir = target is not null && string.Equals(target.SegmentKey, segmentKey, StringComparison.Ordinal);
        return utcNow.AddSeconds(onAir ? target!.RemainingSec : 0) + StreamLinkGrace;
    }

    /// <summary>The query string of a signed link to one channel, ads setting and broadcast segment.</summary>
    internal static string StreamLinkQuery(string channelId, bool commercialsEnabled, string segmentKey, DateTime expiresUtc)
    {
        var (exp, sig) = Sign(StreamPayload(channelId, commercialsEnabled, segmentKey), expiresUtc);
        return StreamLinkQuery(commercialsEnabled, segmentKey, exp, sig);
    }

    private static string StreamLinkQuery(bool commercialsEnabled, string segmentKey, long exp, string sig) =>
        $"?c={(commercialsEnabled ? "1" : "0")}&seg={Uri.EscapeDataString(segmentKey)}&exp={exp}&sig={Uri.EscapeDataString(sig)}";

    // The segment key comes last because it contains colons itself; channel ids don't
    private static string StreamPayload(string channelId, bool commercialsEnabled, string segmentKey) =>
        $"stream:{channelId}:{(commercialsEnabled ? 1 : 0)}:{segmentKey}";

    private static string CommercialPayload(int index) => $"{index}";

    private static (long Exp, string Sig) Sign(string payload, DateTime expiresUtc)
    {
        var exp = new DateTimeOffset(expiresUtc, TimeSpan.Zero).ToUnixTimeSeconds();
        return (exp, ComputeSignature(payload, exp));
    }

    private static bool Verify(string payload, long exp, string sig, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(sig) || exp < new DateTimeOffset(utcNow, TimeSpan.Zero).ToUnixTimeSeconds())
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(ComputeSignature(payload, exp)),
            Encoding.UTF8.GetBytes(sig.Trim().ToLowerInvariant()));
    }

    // HMAC-SHA256 of "{payload}:{exp}" with the per-process key, as lowercase hex.
    private static string ComputeSignature(string payload, long exp) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(SigningKey, Encoding.UTF8.GetBytes($"{payload}:{exp}")));
}

/// <summary>Answers 404 for every action of the controller while Live TV is turned off in the settings.</summary>
[AttributeUsage(AttributeTargets.Class)]
internal sealed class RequireLiveTvAttribute : Attribute, IResourceFilter
{
    /// <inheritdoc />
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        if (!context.HttpContext.RequestServices.GetRequiredService<LiveChannelStreamService>().IsEnabled)
        {
            context.Result = new NotFoundResult();
        }
    }

    /// <inheritdoc />
    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }
}
