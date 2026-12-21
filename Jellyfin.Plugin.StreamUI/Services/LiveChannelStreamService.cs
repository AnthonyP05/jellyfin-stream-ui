using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamUI.Services;

/// <summary>
/// Manages on-demand shared per-channel Live TV HLS streams with real-time server-side
/// broadcast audio equalization (highpass + 2.4kHz vocal clarity + dynaudnorm AGC + limiter).
/// Each active channel runs at most ONE FFmpeg process shared by all concurrent viewers
/// (0ms startup for 2nd+ viewers, 0% idle CPU/GPU/disk when nobody is watching).
/// </summary>
public sealed class LiveChannelStreamService : IDisposable
{
    private const string BroadcastAudioFilter =
        "highpass=f=65,equalizer=f=2400:t=q:w=1.1:g=2.5,dynaudnorm=f=150:g=15:p=0.88:m=12:r=0.45:s=12,alimiter=level_in=1:level_out=0.95:limit=0.90:attack=2:release=40:level=disabled";

    private static readonly Regex SafeSegmentFileRegex = new(@"^(?:init\.mp4|seg\d+\.mp4)$", RegexOptions.Compiled);
    private static readonly TimeSpan IdleShutdownTimeout = TimeSpan.FromSeconds(28);
    private static readonly TimeSpan RetiredGracePeriod = TimeSpan.FromSeconds(6);
    private const int MaxConcurrentSessions = 6;
    private int _cleanupTickCount;

    private readonly BroadcastScheduleService _schedule;
    private readonly IMediaEncoder _mediaEncoder;
    private readonly ILogger<LiveChannelStreamService> _logger;
    private readonly string _rootTempDir;
    private readonly bool _vaapiDevicePresent;
    private readonly string _aacEncoder;

    private readonly ConcurrentDictionary<string, ChannelSession> _activeByChannel = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ChannelSession> _sessionsById = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _channelLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _cleanupTimer;
    private bool _disposed;

    public LiveChannelStreamService(
        BroadcastScheduleService schedule,
        IMediaEncoder mediaEncoder,
        IApplicationPaths applicationPaths,
        ILogger<LiveChannelStreamService> logger)
    {
        _schedule = schedule;
        _mediaEncoder = mediaEncoder;
        _logger = logger;
        _rootTempDir = Path.Combine(applicationPaths.TempDirectory, "nf-live-channels");
        _vaapiDevicePresent = OperatingSystem.IsLinux() && File.Exists("/dev/dri/renderD128");
        _aacEncoder = DetectAacEncoder(mediaEncoder);

        CleanupStaleTempRoot();
        _cleanupTimer = new Timer(CleanupTick, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    private static string DetectAacEncoder(IMediaEncoder encoder)
    {
        try
        {
            if (encoder.SupportsEncoder("libfdk_aac"))
            {
                return "libfdk_aac";
            }
        }
        catch
        {
            // Fallback to native FFmpeg AAC encoder
        }

        return "aac";
    }

    private string ResolveFfmpegPath()
    {
        if (!string.IsNullOrWhiteSpace(_mediaEncoder.EncoderPath) && File.Exists(_mediaEncoder.EncoderPath))
        {
            return _mediaEncoder.EncoderPath;
        }

        if (OperatingSystem.IsLinux() && File.Exists("/usr/lib/jellyfin-ffmpeg/ffmpeg"))
        {
            return "/usr/lib/jellyfin-ffmpeg/ffmpeg";
        }

        return "ffmpeg";
    }

    /// <summary>
    /// Returns the media offset (in seconds) of an already-running shared session for this channel &amp; segment,
    /// so joining viewers can sync closed captions accurately without starting FFmpeg prematurely.
    /// </summary>
    public double? GetActiveSessionBaseOffset(string channelId, bool commercialsEnabled, string segmentKey)
    {
        var chKey = BuildChannelKey(channelId, commercialsEnabled);
        if (_activeByChannel.TryGetValue(chKey, out var session)
            && !session.IsDisposed
            && !session.HasFailed
            && string.Equals(session.Target.SegmentKey, segmentKey, StringComparison.Ordinal))
        {
            return session.Target.MediaOffsetSec;
        }

        return null;
    }

    /// <summary>
    /// Ensures a shared HLS session is running for the channel's current broadcast segment and returns
    /// a wall-clock-synchronized live HLS playlist (.m3u8) with signed relative segment URLs.
    /// </summary>
    public async Task<(string? Playlist, double BaseOffsetSec)> GetLivePlaylistAsync(
        string channelId,
        bool commercialsEnabled,
        string? expectedSegmentKey,
        string querySuffix,
        CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return (null, 0);
        }

        // If a viewer is polling the tail end of a segment that just crossed into a break,
        // serve its finishing playlist (with #EXT-X-ENDLIST) from the grace-period session rather than
        // resetting MEDIA-SEQUENCE mid-stream on the same player instance.
        if (!string.IsNullOrWhiteSpace(expectedSegmentKey))
        {
            var matching = _sessionsById.Values.FirstOrDefault(s =>
                !s.IsDisposed
                && !s.HasFailed
                && string.Equals(s.ChannelKey, BuildChannelKey(channelId, commercialsEnabled), StringComparison.OrdinalIgnoreCase)
                && string.Equals(s.Target.SegmentKey, expectedSegmentKey, StringComparison.Ordinal));
            if (matching is not null)
            {
                matching.Touch();
                var readyExisting = await WaitForFirstSegmentAsync(matching, cancellationToken).ConfigureAwait(false);
                if (readyExisting)
                {
                    return (BuildWallClockPlaylist(matching, querySuffix, DateTime.UtcNow), matching.Target.MediaOffsetSec);
                }
            }
        }

        var nowUtc = DateTime.UtcNow;
        var target = _schedule.ResolveSharedStreamTarget(channelId, nowUtc, commercialsEnabled);
        if (target is null || string.IsNullOrWhiteSpace(target.FilePath) || !File.Exists(target.FilePath))
        {
            return (null, 0);
        }

        var session = await GetOrStartSessionAsync(channelId, commercialsEnabled, target, cancellationToken).ConfigureAwait(false);
        if (session is null)
        {
            return (null, 0);
        }

        session.Touch();

        // Wait up to 9s for FFmpeg to produce init.mp4 + at least 1 segment (returns immediately for 2nd+ viewers!)
        var ready = await WaitForFirstSegmentAsync(session, cancellationToken).ConfigureAwait(false);
        if (cancellationToken.IsCancellationRequested)
        {
            if (!session.EverServedPlaylist)
            {
                session.MarkRetired();
            }
            return (null, 0);
        }

        if (!ready && session.UsedVaapi && !session.TriedSoftwareFallback)
        {
            // VAAPI failed on this file (e.g., unusual pixel format/decoder); immediately retry with software libx264
            _logger.LogWarning("Shared Live TV VAAPI stream failed for {Channel} ({File}); retrying with libx264.", channelId, target.FilePath);
            session = await RestartWithSoftwareFallbackAsync(channelId, commercialsEnabled, target, session, cancellationToken).ConfigureAwait(false);
            if (session is not null)
            {
                ready = await WaitForFirstSegmentAsync(session, cancellationToken).ConfigureAwait(false);
            }
        }

        if (!ready || session is null)
        {
            return (null, 0);
        }

        session.Touch();
        session.MarkServedPlaylist();
        var playlist = BuildWallClockPlaylist(session, querySuffix, DateTime.UtcNow);
        return (playlist, session.Target.MediaOffsetSec);
    }

    /// <summary>
    /// Resolves a segment or init file path for an active/grace-period session with strict filename validation.
    /// </summary>
    public string? TryGetSegmentPath(string sessionId, string fileName)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        if (!SafeSegmentFileRegex.IsMatch(fileName))
        {
            return null;
        }

        if (!_sessionsById.TryGetValue(sessionId, out var session) || session.IsDisposed)
        {
            return null;
        }

        session.Touch();
        var fullPath = Path.Combine(session.WorkDir, fileName);
        return File.Exists(fullPath) ? fullPath : null;
    }

    private static string BuildChannelKey(string channelId, bool commercialsEnabled) =>
        $"{channelId}|{(commercialsEnabled ? "ads" : "noads")}";

    private async Task<ChannelSession?> GetOrStartSessionAsync(
        string channelId,
        bool commercialsEnabled,
        BroadcastScheduleService.SharedStreamTarget target,
        CancellationToken ct)
    {
        var chKey = BuildChannelKey(channelId, commercialsEnabled);

        // Fast lock-free reuse path for 2nd+ viewers joining an active channel
        if (_activeByChannel.TryGetValue(chKey, out var existing)
            && IsSessionUsableFor(existing, target))
        {
            existing.Touch();
            return existing;
        }

        var gate = _channelLocks.GetOrAdd(chKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_activeByChannel.TryGetValue(chKey, out existing)
                && IsSessionUsableFor(existing, target))
            {
                existing.Touch();
                return existing;
            }

            if (existing is not null)
            {
                existing.MarkRetired();
            }

            var preferVaapi = _vaapiDevicePresent && !target.IsH264CopySafe;
            var created = StartSession(chKey, target, useVaapi: preferVaapi, isSoftwareFallback: false);
            if (created is null)
            {
                return null;
            }

            _activeByChannel[chKey] = created;
            _sessionsById[created.SessionId] = created;
            return created;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<ChannelSession?> RestartWithSoftwareFallbackAsync(
        string channelId,
        bool commercialsEnabled,
        BroadcastScheduleService.SharedStreamTarget target,
        ChannelSession failedSession,
        CancellationToken ct)
    {
        var chKey = BuildChannelKey(channelId, commercialsEnabled);
        var gate = _channelLocks.GetOrAdd(chKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_activeByChannel.TryGetValue(chKey, out var current)
                && current != failedSession
                && IsSessionUsableFor(current, target))
            {
                return current;
            }

            failedSession.MarkRetired();
            var fallback = StartSession(chKey, target, useVaapi: false, isSoftwareFallback: true);
            if (fallback is null)
            {
                return null;
            }

            _activeByChannel[chKey] = fallback;
            _sessionsById[fallback.SessionId] = fallback;
            return fallback;
        }
        finally
        {
            gate.Release();
        }
    }

    private static bool IsSessionUsableFor(ChannelSession session, BroadcastScheduleService.SharedStreamTarget target)
    {
        if (session.IsDisposed || session.HasFailed)
        {
            return false;
        }

        if (!string.Equals(session.Target.SegmentKey, target.SegmentKey, StringComparison.Ordinal))
        {
            return false;
        }

        // If FFmpeg exited prematurely without writing #EXT-X-ENDLIST, restart it
        if (session.HasExited && !session.ReachedEndList)
        {
            return false;
        }

        return true;
    }

    private ChannelSession? StartSession(
        string channelKey,
        BroadcastScheduleService.SharedStreamTarget target,
        bool useVaapi,
        bool isSoftwareFallback)
    {
        var sessionId = Guid.NewGuid().ToString("N")[..12];
        EnforceSessionCap();
        var workDir = Path.Combine(_rootTempDir, sessionId);
        Directory.CreateDirectory(workDir);

        var ffmpegPath = ResolveFfmpegPath();
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            WorkingDirectory = workDir,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = false,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        BuildFfmpegArguments(psi.ArgumentList, target, workDir, useVaapi);

        try
        {
            var proc = Process.Start(psi);
            if (proc is null)
            {
                TryDeleteDirectory(workDir);
                return null;
            }

            var session = new ChannelSession(sessionId, channelKey, target, workDir, proc, useVaapi, isSoftwareFallback);

            // Drain stderr asynchronously so FFmpeg never blocks on a full pipe buffer
            _ = Task.Run(async () =>
            {
                try
                {
                    var lastLines = new Queue<string>(8);
                    while (await proc.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
                    {
                        if (lastLines.Count >= 8) lastLines.Dequeue();
                        lastLines.Enqueue(line);
                    }

                    await proc.WaitForExitAsync().ConfigureAwait(false);
                    var exitCode = proc.ExitCode;
                    session.MarkExited(exitCode);
                    if (exitCode != 0 && !session.IsStopping && !session.IsDisposed)
                    {
                        _logger.LogWarning(
                            "Shared Live TV FFmpeg exited with code {Code} for {Channel} ({File}): {Tail}",
                            exitCode,
                            target.ChannelId,
                            Path.GetFileName(target.FilePath),
                            string.Join(" | ", lastLines));
                    }
                }
                catch
                {
                    session.MarkExited(-1);
                }
            });

            return session;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start shared Live TV FFmpeg for {Channel}", target.ChannelId);
            TryDeleteDirectory(workDir);
            return null;
        }
    }

    private void BuildFfmpegArguments(
        IList<string> args,
        BroadcastScheduleService.SharedStreamTarget target,
        string workDir,
        bool useVaapi)
    {
        args.Add("-hide_banner");
        args.Add("-loglevel");
        args.Add("warning");
        args.Add("-analyzeduration");
        args.Add("100M");
        args.Add("-probesize");
        args.Add("250M");

        // Fast 4s initial burst for <1s startup, then tight 1.05x real-time pacing so disk/GPU stay minimal
        args.Add("-readrate_initial_burst");
        args.Add("4");
        args.Add("-readrate");
        args.Add("1.05");

        if (target.MediaOffsetSec > 0.25)
        {
            args.Add("-ss");
            args.Add(target.MediaOffsetSec.ToString("F3", CultureInfo.InvariantCulture));
        }

        // Only use VAAPI hardware decoding for codecs AMD VAAPI reliably decodes (8-bit H.264 & 8/10-bit HEVC)
        var canVaapiHwDecode = useVaapi
            && !target.IsH264CopySafe
            && (target.VideoCodec is "hevc" or "h265" || ((target.VideoCodec is "h264" or "avc") && !target.Is10BitVideo));

        if (useVaapi && !target.IsH264CopySafe)
        {
            args.Add("-init_hw_device");
            args.Add("vaapi=va:/dev/dri/renderD128");
            args.Add("-filter_hw_device");
            args.Add("va");
            if (canVaapiHwDecode)
            {
                args.Add("-hwaccel");
                args.Add("vaapi");
                args.Add("-hwaccel_output_format");
                args.Add("vaapi");
            }
        }

        args.Add("-fflags");
        args.Add("+genpts");
        args.Add("-noautorotate");
        args.Add("-i");
        args.Add(target.FilePath);

        // Stop encoding shortly after this broadcast segment ends so breaks don't overrun
        if (target.RemainingSec > 1)
        {
            var maxEncodeSec = Math.Min(target.RemainingSec + 10.0, 14400.0);
            args.Add("-t");
            args.Add(maxEncodeSec.ToString("F2", CultureInfo.InvariantCulture));
        }

        args.Add("-map_metadata");
        args.Add("-1");
        args.Add("-map_chapters");
        args.Add("-1");

        // Explicit internal video + selected English/primary audio mapping (type-relative ordinals immune to external .srt index offsets)
        args.Add("-map");
        args.Add(target.VideoStreamIndex.HasValue ? $"0:v:{target.VideoStreamIndex.Value}" : "0:v:0");
        args.Add("-map");
        args.Add(target.AudioStreamIndex.HasValue ? $"0:a:{target.AudioStreamIndex.Value}?" : "0:a:0?");
        args.Add("-sn");

        // Video encoding / copy strategy (always H.264 8-bit output so iOS, Android, tablets & Desktop share 1 stream!)
        var targetBitrate = target.NeedsBitrateCap ? "2500k" : "3500k";
        var targetBufsize = target.NeedsBitrateCap ? "5000k" : "7000k";
        var (scaleW, scaleH) = ComputeScaledDimensions(target.VideoWidth, target.VideoHeight, maxWidth: target.NeedsBitrateCap ? 1280 : 1920);

        if (target.IsH264CopySafe)
        {
            args.Add("-c:v");
            args.Add("copy");
        }
        else if (useVaapi)
        {
            var vfParts = new List<string>();
            if (!canVaapiHwDecode)
            {
                if (scaleW > 0 && scaleH > 0)
                {
                    vfParts.Add($"scale={scaleW}:{scaleH}");
                }
                else
                {
                    vfParts.Add("scale='trunc(min(1920,iw)/2)*2':-2");
                }
                vfParts.Add("format=nv12");
                vfParts.Add("hwupload");
            }
            else
            {
                if (target.IsHdr)
                {
                    vfParts.Add("setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709");
                }

                vfParts.Add(scaleW > 0 && scaleH > 0
                    ? $"scale_vaapi=w={scaleW}:h={scaleH}:format=nv12"
                    : "scale_vaapi=format=nv12");
            }

            args.Add("-vf");
            args.Add(string.Join(",", vfParts));
            args.Add("-c:v");
            args.Add("h264_vaapi");
            args.Add("-rc_mode");
            args.Add("VBR");
            args.Add("-b:v");
            args.Add(targetBitrate);
            args.Add("-maxrate");
            args.Add(targetBitrate);
            args.Add("-bufsize");
            args.Add(targetBufsize);
            args.Add("-force_key_frames");
            args.Add("expr:gte(t,n_forced*1)");
        }
        else
        {
            args.Add("-vf");
            args.Add(scaleW > 0 && scaleH > 0
                ? $"scale={scaleW}:{scaleH},format=yuv420p"
                : "scale='trunc(min(1920,iw)/2)*2':-2,format=yuv420p");
            args.Add("-c:v");
            args.Add("libx264");
            args.Add("-preset");
            args.Add("veryfast");
            args.Add("-tune");
            args.Add("zerolatency");
            args.Add("-profile:v");
            args.Add("high");
            args.Add("-level:v");
            args.Add("4.1");
            args.Add("-b:v");
            args.Add(targetBitrate);
            args.Add("-maxrate");
            args.Add(targetBitrate);
            args.Add("-bufsize");
            args.Add(targetBufsize);
            args.Add("-force_key_frames");
            args.Add("expr:gte(t,n_forced*1)");
        }

        // Server-side broadcast audio equalizer + loudness normalizer (identical punchy TV audio on iOS, Android & Desktop!)
        args.Add("-ac");
        args.Add("2");
        args.Add("-ar");
        args.Add("48000");
        args.Add("-af");
        args.Add(BroadcastAudioFilter);
        args.Add("-c:a");
        args.Add(_aacEncoder);
        args.Add("-b:a");
        args.Add("192k");

        args.Add("-max_muxing_queue_size");
        args.Add("2048");

        // 1-second CMAF fMP4 HLS output (works natively in iOS AVPlayer AND hls.js!)
        args.Add("-f");
        args.Add("hls");
        args.Add("-hls_time");
        args.Add("1");
        args.Add("-hls_segment_type");
        args.Add("fmp4");
        args.Add("-hls_fmp4_init_filename");
        args.Add("init.mp4");
        args.Add("-hls_playlist_type");
        args.Add("event");
        args.Add("-hls_list_size");
        args.Add("0");
        args.Add("-hls_flags");
        args.Add("independent_segments+temp_file");
        args.Add("-hls_segment_options");
        args.Add("movflags=+frag_discont+skip_sidx");
        args.Add("-hls_segment_filename");
        args.Add(Path.Combine(workDir, "seg%d.mp4"));
        args.Add("-y");
        args.Add(Path.Combine(workDir, "index.m3u8"));
    }

    private static (int Width, int Height) ComputeScaledDimensions(int srcW, int srcH, int maxWidth)
    {
        if (srcW <= 0 || srcH <= 0 || srcW <= maxWidth)
        {
            return (0, 0);
        }

        var w = maxWidth & ~1;
        var h = (int)Math.Round(srcH * (w / (double)srcW));
        h = Math.Max(2, h & ~1);
        return (w, h);
    }

    private static async Task<bool> WaitForFirstSegmentAsync(ChannelSession session, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(9);
        var initPath = Path.Combine(session.WorkDir, "init.mp4");
        var m3u8Path = Path.Combine(session.WorkDir, "index.m3u8");

        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            if (session.IsDisposed || session.HasFailed)
            {
                return false;
            }

            if (File.Exists(initPath) && File.Exists(m3u8Path))
            {
                var parsed = ParseMasterIndex(m3u8Path);
                if (parsed.Segments.Count >= 1)
                {
                    return true;
                }
            }

            if (session.HasExited)
            {
                // Process ended before writing a single segment
                var parsed = File.Exists(m3u8Path) ? ParseMasterIndex(m3u8Path) : default;
                return File.Exists(initPath) && parsed.Segments is { Count: >= 1 };
            }

            try
            {
                await Task.Delay(60, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        return false;
    }

    private static string? BuildWallClockPlaylist(ChannelSession session, string querySuffix, DateTime nowUtc)
    {
        var m3u8Path = Path.Combine(session.WorkDir, "index.m3u8");
        if (!File.Exists(m3u8Path))
        {
            return null;
        }

        var parsed = ParseMasterIndex(m3u8Path);
        if (parsed.Segments.Count == 0)
        {
            return null;
        }

        if (parsed.HasEndList)
        {
            session.MarkReachedEndList();
        }

        // Advance the live head smoothly with wall-clock time so 2nd+ viewers join at the exact live second!
        var elapsedSec = Math.Max(0, (nowUtc - session.StartedUtc).TotalSeconds);
        var targetHeadTime = elapsedSec + 3.0;

        var headIdx = 0;
        for (var i = 0; i < parsed.Segments.Count; i++)
        {
            headIdx = i;
            if (parsed.Segments[i].EndSec >= targetHeadTime)
            {
                break;
            }
        }

        // Keep at least 2 segments when available so AVPlayer / hls.js always has an immediate playable buffer
        if (headIdx < 1 && parsed.Segments.Count >= 2)
        {
            headIdx = 1;
        }

        // Sliding window of up to 10 segments ending at headIdx
        const int windowSize = 10;
        var startIdx = Math.Max(0, headIdx - windowSize + 1);
        var slice = parsed.Segments.GetRange(startIdx, headIdx - startIdx + 1);

        session.UpdateMinServedSeq(slice[0].Seq);

        var maxDur = Math.Max(1, (int)Math.Ceiling(slice.Max(s => s.Duration)));
        var sb = new StringBuilder(1024);
        sb.AppendLine("#EXTM3U");
        sb.AppendLine("#EXT-X-VERSION:7");
        sb.AppendLine("#EXT-X-INDEPENDENT-SEGMENTS");
        sb.Append("#EXT-X-TARGETDURATION:").AppendLine(maxDur.ToString(CultureInfo.InvariantCulture));
        sb.Append("#EXT-X-MEDIA-SEQUENCE:").AppendLine(slice[0].Seq.ToString(CultureInfo.InvariantCulture));
        sb.Append("#EXT-X-MAP:URI=\"").Append(session.SessionId).Append("/init.mp4").Append(querySuffix).AppendLine("\"");

        foreach (var seg in slice)
        {
            sb.Append("#EXTINF:").Append(seg.Duration.ToString("F6", CultureInfo.InvariantCulture)).AppendLine(",");
            sb.Append(session.SessionId).Append('/').Append(seg.FileName).AppendLine(querySuffix);
        }

        // Signal end of stream once FFmpeg finished AND the live window reached the final segment
        if (parsed.HasEndList && headIdx >= parsed.Segments.Count - 1)
        {
            sb.AppendLine("#EXT-X-ENDLIST");
        }

        return sb.ToString();
    }

    private readonly record struct ParsedSegment(int Seq, double Duration, double EndSec, string FileName);

    private readonly record struct ParsedIndex(List<ParsedSegment> Segments, bool HasEndList);

    private static ParsedIndex ParseMasterIndex(string m3u8Path)
    {
        var segments = new List<ParsedSegment>();
        var hasEndList = false;

        try
        {
            string[] lines;
            using (var fs = new FileStream(m3u8Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8))
            {
                lines = sr.ReadToEnd().Split('\n');
            }

            var seq = 0;
            double pendingDur = 0;
            double cumSec = 0;

            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (line.Length == 0) continue;

                if (line.StartsWith("#EXT-X-MEDIA-SEQUENCE:", StringComparison.Ordinal))
                {
                    if (int.TryParse(line["#EXT-X-MEDIA-SEQUENCE:".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedSeq))
                    {
                        seq = parsedSeq;
                    }
                }
                else if (line.StartsWith("#EXTINF:", StringComparison.Ordinal))
                {
                    var val = line["#EXTINF:".Length..];
                    var comma = val.IndexOf(',');
                    if (comma >= 0) val = val[..comma];
                    double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out pendingDur);
                }
                else if (line.Equals("#EXT-X-ENDLIST", StringComparison.Ordinal))
                {
                    hasEndList = true;
                }
                else if (!line.StartsWith('#'))
                {
                    var fileName = Path.GetFileName(line);
                    if (SafeSegmentFileRegex.IsMatch(fileName))
                    {
                        var dur = pendingDur > 0 ? pendingDur : 1.0;
                        cumSec += dur;
                        segments.Add(new ParsedSegment(seq++, dur, cumSec, fileName));
                        pendingDur = 0;
                    }
                }
            }
        }
        catch
        {
            // Transient file swap while FFmpeg atomically replaces index.m3u8
        }

        return new ParsedIndex(segments, hasEndList);
    }

    private void EnforceSessionCap()
    {
        // Hard cap on concurrent FFmpeg processes so rapid channel surfing can never exhaust RAM/GPU/disk
        while (_sessionsById.Count >= MaxConcurrentSessions)
        {
            var victim = _sessionsById.Values
                .Where(s => !s.IsDisposed)
                .OrderByDescending(s => s.RetiredUtc.HasValue)
                .ThenBy(s => s.LastAccessUtc)
                .FirstOrDefault();
            if (victim is null) break;

            _sessionsById.TryRemove(victim.SessionId, out _);
            if (_activeByChannel.TryGetValue(victim.ChannelKey, out var cur) && ReferenceEquals(cur, victim))
            {
                _activeByChannel.TryRemove(victim.ChannelKey, out _);
            }

            victim.Dispose();
            TryDeleteDirectory(victim.WorkDir);
        }
    }

    private void CleanupTick(object? state)
    {
        if (_disposed) return;

        var now = DateTime.UtcNow;
        foreach (var kvp in _sessionsById)
        {
            var session = kvp.Value;
            var idleExceeded = (now - session.LastAccessUtc) > IdleShutdownTimeout;
            var retiredExpired = session.RetiredUtc.HasValue && (now - session.RetiredUtc.Value) > RetiredGracePeriod;

            if (idleExceeded || retiredExpired)
            {
                _sessionsById.TryRemove(kvp.Key, out _);
                if (_activeByChannel.TryGetValue(session.ChannelKey, out var cur) && ReferenceEquals(cur, session))
                {
                    _activeByChannel.TryRemove(session.ChannelKey, out _);
                }

                session.Dispose();
                TryDeleteDirectory(session.WorkDir);
                continue;
            }

            // Prune old segments >16 segments behind the oldest currently-served live window
            session.PruneOldSegments();
        }

        // Every ~60s sweep temp root for any orphaned folders not tracked by an active session
        if (++_cleanupTickCount % 12 == 0)
        {
            try
            {
                if (Directory.Exists(_rootTempDir))
                {
                    foreach (var dir in Directory.GetDirectories(_rootTempDir))
                    {
                        var name = Path.GetFileName(dir);
                        if (!string.IsNullOrEmpty(name) && !_sessionsById.ContainsKey(name))
                        {
                            TryDeleteDirectory(dir);
                        }
                    }
                }
            }
            catch
            {
                // Best-effort orphan sweep
            }
        }
    }

    private void CleanupStaleTempRoot()
    {
        try
        {
            if (Directory.Exists(_rootTempDir))
            {
                Directory.Delete(_rootTempDir, recursive: true);
            }

            Directory.CreateDirectory(_rootTempDir);
        }
        catch
        {
            // Ignore temp cleanup errors at startup
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cleanupTimer.Dispose();

        foreach (var kvp in _sessionsById)
        {
            kvp.Value.Dispose();
        }

        _sessionsById.Clear();
        _activeByChannel.Clear();
        TryDeleteDirectory(_rootTempDir);
    }

    private sealed class ChannelSession : IDisposable
    {
        private readonly Process _process;
        private long _lastAccessTicks;
        private int _minServedSeq;
        private int _prunedUpToSeq;
        private volatile bool _hasExited;
        private volatile bool _hasFailed;
        private volatile bool _reachedEndList;
        private volatile bool _everServedPlaylist;
        private volatile bool _isStopping;
        private volatile bool _disposed;

        public ChannelSession(
            string sessionId,
            string channelKey,
            BroadcastScheduleService.SharedStreamTarget target,
            string workDir,
            Process process,
            bool usedVaapi,
            bool triedSoftwareFallback)
        {
            SessionId = sessionId;
            ChannelKey = channelKey;
            Target = target;
            WorkDir = workDir;
            _process = process;
            UsedVaapi = usedVaapi;
            TriedSoftwareFallback = triedSoftwareFallback;
            StartedUtc = DateTime.UtcNow;
            _lastAccessTicks = StartedUtc.Ticks;
        }

        public string SessionId { get; }
        public string ChannelKey { get; }
        public BroadcastScheduleService.SharedStreamTarget Target { get; }
        public string WorkDir { get; }
        public DateTime StartedUtc { get; }
        public bool UsedVaapi { get; }
        public bool TriedSoftwareFallback { get; }
        public DateTime? RetiredUtc { get; private set; }
        public DateTime LastAccessUtc => new(Interlocked.Read(ref _lastAccessTicks), DateTimeKind.Utc);
        public bool HasExited => _hasExited;
        public bool HasFailed => _hasFailed;
        public bool ReachedEndList => _reachedEndList;
        public bool EverServedPlaylist => _everServedPlaylist;
        public bool IsStopping => _isStopping;
        public bool IsDisposed => _disposed;

        public void Touch() => Interlocked.Exchange(ref _lastAccessTicks, DateTime.UtcNow.Ticks);

        public void MarkServedPlaylist() => _everServedPlaylist = true;

        public void MarkRetired() => RetiredUtc ??= DateTime.UtcNow;

        public void MarkReachedEndList() => _reachedEndList = true;

        public void MarkExited(int exitCode)
        {
            _hasExited = true;
            if (exitCode != 0 && !_isStopping)
            {
                _hasFailed = true;
            }
        }

        public void UpdateMinServedSeq(int seq)
        {
            var prev = Volatile.Read(ref _minServedSeq);
            if (seq > prev)
            {
                Interlocked.CompareExchange(ref _minServedSeq, seq, prev);
            }
        }

        public void PruneOldSegments()
        {
            if (_disposed) return;
            var safeDeleteBefore = Volatile.Read(ref _minServedSeq) - 16;
            if (safeDeleteBefore <= _prunedUpToSeq) return;

            for (var seq = _prunedUpToSeq; seq < safeDeleteBefore; seq++)
            {
                var segPath = Path.Combine(WorkDir, $"seg{seq}.mp4");
                try
                {
                    if (File.Exists(segPath))
                    {
                        File.Delete(segPath);
                    }
                }
                catch
                {
                    // Ignore in-use segment
                }
            }

            _prunedUpToSeq = safeDeleteBefore;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _isStopping = true;

            try
            {
                if (!_process.HasExited)
                {
                    try
                    {
                        _process.StandardInput.WriteLine("q");
                        _process.StandardInput.Flush();
                    }
                    catch
                    {
                        // Ignore stdin pipe errors
                    }

                    if (!_process.WaitForExit(1200))
                    {
                        _process.Kill(entireProcessTree: true);
                    }
                }
            }
            catch
            {
                // Ignore process teardown race
            }
            finally
            {
                try { _process.Dispose(); } catch { /* ignore */ }
            }
        }
    }
}
