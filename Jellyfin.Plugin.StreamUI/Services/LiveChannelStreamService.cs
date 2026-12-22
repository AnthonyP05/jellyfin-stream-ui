using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Plugins;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamUI.Services;

/// <summary>
/// Manages on-demand shared per-channel Live TV HLS streams with real-time server-side
/// broadcast audio equalization (highpass + 2.4kHz vocal clarity + dynaudnorm leveling + limiter).
/// Each active channel runs at most ONE FFmpeg process shared by all concurrent viewers: 2nd+ viewers join the
/// running session, and a session is stopped once nobody has requested it for 28 seconds (checked every 5 seconds).
/// At most <see cref="MaxConcurrentSessions"/> sessions run at once. A new channel may take the slot of a session
/// nobody is watching any more, never that of a watched one: when all slots are being watched the request is answered
/// "try again", and the browser plays that programme through Jellyfin's own per-viewer stream instead.
/// </summary>
public sealed class LiveChannelStreamService : IDisposable
{
    internal const int MaxConcurrentSessions = 6;

    // dynaudnorm has to level by the average (r), which its low value makes the limit that counts. Leveling by the peaks (p)
    // makes a cartoon much louder than a drama. Ears find high tones louder, so they are raised while it measures and lowered
    // again after it. The result is about -23 LUFS, the usual loudness of TV. The player's own equalizer aims at the same.
    // Stereo comes first, so that the voices in the center channel of 5.1 sound count as they will be heard.
    private const string BroadcastAudioFilter =
        "aformat=channel_layouts=stereo,highpass=f=65,equalizer=f=2400:t=q:w=1.1:g=2.5,"
        + "treble=g=4:f=1500:t=q:w=0.7,dynaudnorm=f=150:g=15:p=0.95:m=12:r=0.09:s=12,treble=g=-4:f=1500:t=q:w=0.7,"
        + "alimiter=limit=0.7:attack=2:release=40:level=disabled";

    private static readonly Regex SafeSegmentFileRegex = new(@"^(?:init\.mp4|seg\d+\.mp4)$", RegexOptions.Compiled);
    private static readonly TimeSpan IdleShutdownTimeout = TimeSpan.FromSeconds(28);

    // For sessions that a newer one replaced and for sessions that never played: nobody is likely to come back to them
    private static readonly TimeSpan ShortIdleTimeout = TimeSpan.FromSeconds(6);

    // Viewers give up on a stream that hasn't started after about seven seconds
    private static readonly TimeSpan SlowStartAfter = TimeSpan.FromSeconds(6);

    // How far ahead of the moment on air a playlist reaches
    private const double LiveHeadSec = 3;

    // Guards _sessions and the request/retired state of the sessions in it. Never held while a process starts or stops.
    private readonly object _sync = new();
    private readonly Dictionary<string, ChannelSession> _sessions = new(StringComparer.OrdinalIgnoreCase);

    private readonly Func<string, DateTime, bool, BroadcastScheduleService.SharedStreamTarget?> _resolveTarget;
    private readonly Func<bool> _isEnabled;
    private readonly Func<string> _ffmpegPath;
    private readonly TimeProvider _time;
    private readonly ILogger<LiveChannelStreamService> _logger;
    private readonly string _rootTempDir;
    private readonly bool _vaapiDevicePresent;
    private readonly VaapiHealth _vaapiHealth = new();
    private readonly string _aacEncoder;
    private readonly bool _canToneMap;
    private readonly Timer _cleanupTimer;
    private readonly Plugin? _plugin;
    private int _cleanupTickCount;
    private int _cleanupRunning;
    private volatile bool _disposed;

    public LiveChannelStreamService(
        BroadcastScheduleService schedule,
        IMediaEncoder mediaEncoder,
        IApplicationPaths applicationPaths,
        ILogger<LiveChannelStreamService> logger)
        : this(
            (channelId, utcNow, commercialsEnabled) => schedule.ResolveSharedStreamTarget(channelId, utcNow, commercialsEnabled),
            () => Plugin.Config.EnableLiveTvMode,
            () => ResolveFfmpegPath(mediaEncoder),
            DetectAacEncoder(mediaEncoder),
            DetectToneMapping(mediaEncoder),
            OperatingSystem.IsLinux() && File.Exists("/dev/dri/renderD128"),
            Path.Combine(applicationPaths.TempDirectory, "sui-live-channels"),
            TimeProvider.System,
            logger)
    {
        // Stream UI 2.0.0.0 and earlier kept live segments in "nf-live-channels"
        TryDeleteDirectory(Path.Combine(applicationPaths.TempDirectory, "nf-live-channels"));

        _plugin = Plugin.Instance;
        if (_plugin is not null)
        {
            _plugin.ConfigurationChanged += OnConfigurationChanged;
        }
    }

    // Everything the service needs from Jellyfin, replaceable in tests
    internal LiveChannelStreamService(
        Func<string, DateTime, bool, BroadcastScheduleService.SharedStreamTarget?> resolveTarget,
        Func<bool> isEnabled,
        Func<string> ffmpegPath,
        string aacEncoder,
        bool canToneMap,
        bool vaapiDevicePresent,
        string rootTempDir,
        TimeProvider time,
        ILogger<LiveChannelStreamService> logger)
    {
        _resolveTarget = resolveTarget;
        _isEnabled = isEnabled;
        _ffmpegPath = ffmpegPath;
        _aacEncoder = aacEncoder;
        _canToneMap = canToneMap;
        _vaapiDevicePresent = vaapiDevicePresent;
        _rootTempDir = rootTempDir;
        _time = time;
        _logger = logger;

        CleanupStaleTempRoot();
        _cleanupTimer = new Timer(CleanupTick, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    internal enum PlaylistStatus
    {
        /// <summary>The playlist is in <see cref="LivePlaylist.Content"/>.</summary>
        Ready,

        /// <summary>There is nothing to play here: no such programme, or its file cannot be streamed.</summary>
        NotAvailable,

        /// <summary>The stream is still starting, or every session slot is taken by a watched channel.</summary>
        TryAgain
    }

    internal readonly record struct LivePlaylist(PlaylistStatus Status, string? Content = null);

    /// <summary>Gets a value indicating whether Live TV is turned on in the plugin settings.</summary>
    internal bool IsEnabled => _isEnabled();

    /// <summary>Gets the number of registered sessions, including replaced ones that still have viewers.</summary>
    internal int SessionCount
    {
        get
        {
            lock (_sync)
            {
                return _sessions.Count;
            }
        }
    }

    private DateTime UtcNow => _time.GetUtcNow().UtcDateTime;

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

    // Jellyfin's own FFmpeg has this filter, others don't
    private static bool DetectToneMapping(IMediaEncoder encoder)
    {
        try
        {
            return encoder.SupportsFilter("tonemapx");
        }
        catch
        {
            return false;
        }
    }

    private static string ResolveFfmpegPath(IMediaEncoder encoder)
    {
        if (!string.IsNullOrWhiteSpace(encoder.EncoderPath) && File.Exists(encoder.EncoderPath))
        {
            return encoder.EncoderPath;
        }

        if (OperatingSystem.IsLinux() && File.Exists("/usr/lib/jellyfin-ffmpeg/ffmpeg"))
        {
            return "/usr/lib/jellyfin-ffmpeg/ffmpeg";
        }

        return "ffmpeg";
    }

    /// <summary>
    /// The media offset (in seconds) at which the running shared session for this channel &amp; segment started, or null
    /// when there is none. For tests.
    /// </summary>
    internal double? GetSessionOffset(string channelId, bool commercialsEnabled, string segmentKey)
    {
        lock (_sync)
        {
            return FindSession(BuildChannelKey(channelId, commercialsEnabled), segmentKey)?.Target.MediaOffsetSec;
        }
    }

    /// <summary>
    /// Ensures a shared HLS session is running for the broadcast segment the viewer was tuned to and returns
    /// a wall-clock-synchronized live HLS playlist (.m3u8) with signed relative segment URLs.
    /// </summary>
    internal async Task<LivePlaylist> GetLivePlaylistAsync(
        string channelId,
        bool commercialsEnabled,
        string segmentKey,
        string querySuffix,
        CancellationToken cancellationToken)
    {
        var chKey = BuildChannelKey(channelId, commercialsEnabled);

        // The second round is for a file VAAPI failed on (e.g. an unusual pixel format): libx264 gets it then
        for (var round = 0; round < 2; round++)
        {
            if (!IsEnabled)
            {
                return new LivePlaylist(PlaylistStatus.NotAvailable);
            }

            // A running session keeps serving its segment to the end, so a viewer polling the tail of a segment that just
            // crossed into a break still gets its finishing playlist (with #EXT-X-ENDLIST).
            var session = JoinRunningSession(chKey, segmentKey);
            if (session is null)
            {
                // A new session starts only for the segment that is on air right now. Once another one is, the viewer
                // has to tune again; a playlist of the next segment would reset MEDIA-SEQUENCE in the running player.
                var onAirUtc = UtcNow;
                var target = _resolveTarget(channelId, onAirUtc, commercialsEnabled);
                if (target is null
                    || !string.Equals(target.SegmentKey, segmentKey, StringComparison.Ordinal)
                    || string.IsNullOrWhiteSpace(target.FilePath)
                    || !File.Exists(target.FilePath))
                {
                    return new LivePlaylist(PlaylistStatus.NotAvailable);
                }

                session = JoinOrStartSession(chKey, target, onAirUtc);
                if (session is null)
                {
                    return new LivePlaylist(PlaylistStatus.TryAgain);
                }
            }

            ParsedIndex? ready = null;
            try
            {
                // Up to 9s for FFmpeg to produce init.mp4 + at least 1 segment (returns immediately for 2nd+ viewers!)
                ready = await WaitForFirstSegmentAsync(session, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                LeaveSession(session, played: ready is not null);
            }

            if (ready is { } index)
            {
                if (session.UsesVaapi)
                {
                    _vaapiHealth.ReportSuccess();
                }

                return new LivePlaylist(PlaylistStatus.Ready, BuildWallClockPlaylist(session, index, querySuffix, UtcNow));
            }

            // Slow once can be a sleeping disk; the second time the same file gets nowhere, VAAPI is taken to be stuck
            if (session.UsesVaapi
                && !session.HasFailed
                && UtcNow - session.StartedUtc >= SlowStartAfter
                && _vaapiHealth.IsSlowAgain(session.Target.FilePath, session.SessionId))
            {
                ReportVaapiFailure(session);
                session.MarkFailed();
            }

            if (session.HasFailed)
            {
                StopSession(session);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            if (!session.HasFailed)
            {
                // The session keeps starting, and asking again finds it further along
                return new LivePlaylist(PlaylistStatus.TryAgain);
            }

            if (!session.UsesVaapi)
            {
                break;
            }
        }

        return new LivePlaylist(PlaylistStatus.NotAvailable);
    }

    /// <summary>
    /// Opens an init or media segment of a running session, or returns null when the session does not belong to this
    /// channel, ads setting and broadcast segment, or no longer has the file.
    /// </summary>
    internal FileStream? OpenSegment(
        string channelId,
        bool commercialsEnabled,
        string segmentKey,
        string sessionId,
        string fileName)
    {
        if (!SafeSegmentFileRegex.IsMatch(fileName))
        {
            return null;
        }

        string workDir;
        lock (_sync)
        {
            if (!_sessions.TryGetValue(sessionId, out var session)
                || !string.Equals(session.ChannelKey, BuildChannelKey(channelId, commercialsEnabled), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(session.Target.SegmentKey, segmentKey, StringComparison.Ordinal))
            {
                return null;
            }

            session.LastAccessUtc = UtcNow;
            workDir = session.WorkDir;
        }

        try
        {
            // Opened here rather than handed out as a path: the cleanup may delete the file at any moment
            return new FileStream(
                Path.Combine(workDir, fileName),
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static string BuildChannelKey(string channelId, bool commercialsEnabled) =>
        $"{channelId}|{(commercialsEnabled ? "ads" : "noads")}";

    // The channel's usable session for a segment, the current one before one it replaced. Callers hold _sync.
    private ChannelSession? FindSession(string chKey, string segmentKey)
    {
        ChannelSession? found = null;
        foreach (var session in _sessions.Values)
        {
            if (!session.HasFailed
                && string.Equals(session.ChannelKey, chKey, StringComparison.OrdinalIgnoreCase)
                && string.Equals(session.Target.SegmentKey, segmentKey, StringComparison.Ordinal)
                && (found is null || found.IsRetired))
            {
                found = session;
            }
        }

        return found;
    }

    // Joining counts the request, so the session is neither stopped nor evicted while someone waits for it.
    // Every join is paired with LeaveSession().
    private ChannelSession? JoinRunningSession(string chKey, string segmentKey)
    {
        lock (_sync)
        {
            var session = FindSession(chKey, segmentKey);
            session?.Join(UtcNow);
            return session;
        }
    }

    private void LeaveSession(ChannelSession session, bool played)
    {
        lock (_sync)
        {
            session.Leave(UtcNow, played);
        }
    }

    // `onAirUtc` is the time `target` was resolved for. Returns null when no slot is free. The new session is registered
    // before its process starts, so concurrent requests join it, the slot count stays right, and the orphan sweep knows
    // its folder.
    private ChannelSession? JoinOrStartSession(string chKey, BroadcastScheduleService.SharedStreamTarget target, DateTime onAirUtc)
    {
        ChannelSession session;
        lock (_sync)
        {
            // Checked under the lock: once StopAllSessions() has run for a switched-off Live TV, nothing starts any more
            if (_disposed || !IsEnabled)
            {
                return null;
            }

            var now = UtcNow;
            if (FindSession(chKey, target.SegmentKey) is { } running)
            {
                running.Join(now);
                return running;
            }

            foreach (var previous in _sessions.Values.Where(s => string.Equals(s.ChannelKey, chKey, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                previous.IsRetired = true;
                if (previous.HasFailed)
                {
                    StopSession(previous);
                }
            }

            if (!TryFreeSlot(now))
            {
                _logger.LogInformation(
                    "All {Count} shared Live TV streams are being watched; {Channel} is not started.",
                    MaxConcurrentSessions,
                    target.ChannelId);
                return null;
            }

            var sessionId = Guid.NewGuid().ToString("N")[..12];
            var useVaapi = _vaapiDevicePresent && !target.IsH264CopySafe && _vaapiHealth.CanUse(target.FilePath, now);
            session = new ChannelSession(sessionId, chKey, target, Path.Combine(_rootTempDir, sessionId), useVaapi, onAirUtc);
            session.Join(now);
            _sessions[sessionId] = session;
        }

        StartEncoder(session);
        return session;
    }

    private void StartEncoder(ChannelSession session)
    {
        try
        {
            Directory.CreateDirectory(session.WorkDir);
            var psi = new ProcessStartInfo
            {
                FileName = _ffmpegPath(),
                WorkingDirectory = session.WorkDir,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = false,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            BuildFfmpegArguments(psi.ArgumentList, session.Target, session.WorkDir, session.UsesVaapi);

            var process = Process.Start(psi) ?? throw new InvalidOperationException("The FFmpeg process did not start.");
            var exitWatch = WatchEncoderAsync(session, process);
            if (!session.TryAttach(process, exitWatch))
            {
                // The session was stopped while its process was starting
                _ = Task.Run(async () =>
                {
                    await ChannelSession.EndProcessAsync(process, exitWatch).ConfigureAwait(false);
                    TryDeleteDirectory(session.WorkDir);
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start shared Live TV FFmpeg for {Channel}", session.Target.ChannelId);
            session.MarkFailed();
            StopSession(session);
        }
    }

    // Drains stderr so FFmpeg never blocks on a full pipe buffer, and records how the process ended
    private async Task WatchEncoderAsync(ChannelSession session, Process process)
    {
        try
        {
            var lastLines = new Queue<string>(8);
            while (await process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (lastLines.Count >= 8) lastLines.Dequeue();
                lastLines.Enqueue(line);
            }

            await process.WaitForExitAsync().ConfigureAwait(false);
            var exitCode = process.ExitCode;
            if (exitCode != 0 && !session.IsStopped)
            {
                _logger.LogWarning(
                    "Shared Live TV FFmpeg exited with code {Code} for {Channel} ({File}): {Tail}",
                    exitCode,
                    session.Target.ChannelId,
                    Path.GetFileName(session.Target.FilePath),
                    string.Join(" | ", lastLines));
                if (session.UsesVaapi)
                {
                    // Before MarkExited(): a request that sees the failure retries at once and must not pick VAAPI again
                    ReportVaapiFailure(session);
                }
            }

            session.MarkExited(exitCode);
        }
        catch
        {
            session.MarkExited(-1);
        }
    }

    private void ReportVaapiFailure(ChannelSession session)
    {
        if (_vaapiHealth.ReportFailure(session.Target.FilePath, UtcNow))
        {
            _logger.LogWarning(
                "VAAPI encoding failed for several files in a row; shared Live TV streams use libx264 for the next {Minutes} minutes.",
                VaapiHealth.PauseLength.TotalMinutes);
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

        // Fast 4s initial burst for <1s startup, then tight 1.05x real-time pacing so disk/GPU stay minimal.
        // Copied video can only be cut at its own key frames, often 10s apart. The next segment has to be complete before
        // the one on air ends, so it needs a longer head start, which costs next to nothing without encoding.
        args.Add("-readrate_initial_burst");
        args.Add(target.IsH264CopySafe ? "20" : "4");
        args.Add("-readrate");
        args.Add("1.05");

        if (target.MediaOffsetSec > 0.25)
        {
            args.Add("-ss");
            args.Add(target.MediaOffsetSec.ToString("F3", CultureInfo.InvariantCulture));
        }

        // Callers only set useVaapi for targets that need re-encoding (never for IsH264CopySafe).
        // Only use VAAPI hardware decoding for codecs VAAPI reliably decodes (8-bit H.264 & 8/10-bit HEVC)
        var canVaapiHwDecode = useVaapi
            && (target.VideoCodec is "hevc" or "h265" || ((target.VideoCodec is "h264" or "avc") && !target.Is10BitVideo));

        if (useVaapi)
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
            args.Add("-t");
            args.Add((target.RemainingSec + 10.0).ToString("F2", CultureInfo.InvariantCulture));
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
        var targetBitrate = target.VideoBitrate.ToString(CultureInfo.InvariantCulture);
        var targetBufsize = (2L * target.VideoBitrate).ToString(CultureInfo.InvariantCulture);
        var (scaleW, scaleH) = ComputeScaledDimensions(target.VideoWidth, target.VideoHeight, LiveVideoQuality.MaxWidth(target.VideoBitrate));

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

                vfParts.Add(ToSdr(target, "nv12"));
                vfParts.Add("hwupload");
            }
            else if (target.IsHdr && _canToneMap)
            {
                // Only the colors are converted without the GPU, once the picture is small. Doing that on the GPU as well
                // takes Vulkan, which makes some of them hang.
                vfParts.Add(scaleW > 0 && scaleH > 0
                    ? $"scale_vaapi=w={scaleW}:h={scaleH}:format=p010"
                    : "scale_vaapi=format=p010");
                vfParts.Add("hwdownload");
                vfParts.Add("format=p010");
                vfParts.Add(ToSdr(target, "nv12"));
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
        }
        else
        {
            args.Add("-vf");
            args.Add((scaleW > 0 && scaleH > 0 ? $"scale={scaleW}:{scaleH}," : "scale='trunc(min(1920,iw)/2)*2':-2,") + ToSdr(target, "yuv420p"));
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
        }

        // Shared rate control and 1-second keyframes for both re-encode paths (VAAPI and libx264)
        if (!target.IsH264CopySafe)
        {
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

    // 8-bit video in the colors of a normal screen. Without tone mapping HDR looks pale and gray.
    private string ToSdr(BroadcastScheduleService.SharedStreamTarget target, string pixelFormat) => target.IsHdr && _canToneMap
        ? $"setparams=color_primaries=bt2020:color_trc={target.HdrTransfer}:colorspace=bt2020nc,"
            + $"tonemapx=tonemap=bt2390:desat=0:peak=100:t=bt709:m=bt709:p=bt709:format={pixelFormat}"
        : $"format={pixelFormat}";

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

    // Returns the parsed index once init.mp4 and at least one segment exist, or null when that does not happen within 9 s,
    // the session ends first or the request is cancelled.
    private async Task<ParsedIndex?> WaitForFirstSegmentAsync(ChannelSession session, CancellationToken ct)
    {
        var deadline = UtcNow.AddSeconds(9);
        var initPath = Path.Combine(session.WorkDir, "init.mp4");

        while (UtcNow < deadline && !ct.IsCancellationRequested)
        {
            if (session.IsStopped || session.HasFailed)
            {
                return null;
            }

            // Read before looking at the files: what a finished process wrote is complete
            var exited = session.HasExited;
            if (File.Exists(initPath))
            {
                var parsed = ReadPlaylistIndex(session);
                if (parsed.Segments.Count >= 1 && (exited || IsEnoughToStart(session, parsed)))
                {
                    return parsed;
                }
            }

            if (exited)
            {
                // Process ended without writing a single segment
                session.MarkFailed();
                return null;
            }

            try
            {
                await Task.Delay(60, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        return null;
    }

    // The first segment of copied video can be so short that it is over before the player asks for the playlist again.
    // The segments after it follow within moments.
    private static bool IsEnoughToStart(ChannelSession session, ParsedIndex parsed)
        => !session.Target.IsH264CopySafe || parsed.HasEndList || parsed.Segments[^1].EndSec >= LiveHeadSec;

    // `parsed` is the index returned by WaitForFirstSegmentAsync for this request; it has at least one segment.
    private static string BuildWallClockPlaylist(ChannelSession session, ParsedIndex parsed, string querySuffix, DateTime nowUtc)
    {
        // Advance the live head smoothly with wall-clock time so 2nd+ viewers join at the exact live second!
        var elapsedSec = Math.Max(0, (nowUtc - session.StartedUtc).TotalSeconds);
        var targetHeadTime = elapsedSec + LiveHeadSec;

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

        var maxDur = Math.Max(1, (int)Math.Ceiling(slice.Max(s => s.Duration)));
        session.UpdateServedWindow(slice[0].Seq, maxDur);

        var sb = new StringBuilder(1024);
        sb.AppendLine("#EXTM3U");
        sb.AppendLine("#EXT-X-VERSION:7");
        sb.AppendLine("#EXT-X-INDEPENDENT-SEGMENTS");
        sb.Append("#EXT-X-TARGETDURATION:").AppendLine(maxDur.ToString(CultureInfo.InvariantCulture));
        sb.Append("#EXT-X-MEDIA-SEQUENCE:").AppendLine(slice[0].Seq.ToString(CultureInfo.InvariantCulture));
        sb.Append("#EXT-X-MAP:URI=\"").Append(session.SessionId).Append("/init.mp4").Append(querySuffix).AppendLine("\"");

        // When the first segment of the window is on air. A player's own clock starts wherever it joined the stream, so
        // the client needs this date to know its position in the programme and time the captions.
        var firstSegmentUtc = session.StartedUtc.AddSeconds(slice[0].EndSec - slice[0].Duration);
        sb.Append("#EXT-X-PROGRAM-DATE-TIME:")
            .AppendLine(firstSegmentUtc.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));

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

    // Shared between concurrent playlist requests through the session cache: never mutate Segments.
    private readonly record struct ParsedIndex(List<ParsedSegment> Segments, bool HasEndList);

    private sealed record CachedPlaylistIndex(long Length, DateTime LastWriteUtc, ParsedIndex Index);

    /// <summary>
    /// Reads and parses the session's index.m3u8. FFmpeg replaces the file about once per second while every
    /// viewer polls the playlist about once per second, so the last parse is reused while the opened file's
    /// length and last write time are unchanged.
    /// </summary>
    private static ParsedIndex ReadPlaylistIndex(ChannelSession session)
    {
        var m3u8Path = Path.Combine(session.WorkDir, "index.m3u8");
        if (!File.Exists(m3u8Path))
        {
            return new ParsedIndex([], false);
        }

        try
        {
            using var fs = new FileStream(m3u8Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = fs.Length;
            var lastWriteUtc = File.GetLastWriteTimeUtc(fs.SafeFileHandle);
            if (session.CachedIndex is { } cached && cached.Length == length && cached.LastWriteUtc == lastWriteUtc)
            {
                return cached.Index;
            }

            string content;
            using (var sr = new StreamReader(fs, Encoding.UTF8))
            {
                content = sr.ReadToEnd();
            }

            var parsed = ParsePlaylistIndex(content);
            session.CachedIndex = new CachedPlaylistIndex(length, lastWriteUtc, parsed);
            return parsed;
        }
        catch
        {
            // Transient file swap while FFmpeg atomically replaces index.m3u8
            return new ParsedIndex([], false);
        }
    }

    // Parses FFmpeg's index.m3u8, an EVENT media playlist (not a master playlist).
    private static ParsedIndex ParsePlaylistIndex(string content)
    {
        var segments = new List<ParsedSegment>();
        var hasEndList = false;
        var seq = 0;
        double pendingDur = 0;
        double cumSec = 0;

        foreach (var rawLine in content.Split('\n'))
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

        return new ParsedIndex(segments, hasEndList);
    }

    // Hard cap on concurrent FFmpeg processes so rapid channel surfing can never exhaust RAM/GPU/disk. Makes room by
    // stopping sessions nobody is watching, replaced ones first. Returns false when every slot is being watched.
    // Callers hold _sync.
    private bool TryFreeSlot(DateTime now)
    {
        while (_sessions.Count >= MaxConcurrentSessions)
        {
            var victim = _sessions.Values
                .Where(s => !s.IsWatched(now))
                .OrderByDescending(s => s.IsRetired)
                .ThenBy(s => s.LastAccessUtc)
                .FirstOrDefault();
            if (victim is null)
            {
                return false;
            }

            StopSession(victim);
        }

        return true;
    }

    // Unregisters a session and stops its process in the background: that can take over a second, which must not
    // hold up a request, the cleanup timer or the lock.
    private void StopSession(ChannelSession session)
    {
        lock (_sync)
        {
            if (!_sessions.Remove(session.SessionId))
            {
                return;
            }

            session.IsStopped = true;
        }

        _ = Task.Run(() => TearDownAsync(session));
    }

    private void OnConfigurationChanged(object? sender, BasePluginConfiguration configuration)
    {
        if (!IsEnabled)
        {
            StopAllSessions();
        }
    }

    internal void StopAllSessions()
    {
        lock (_sync)
        {
            foreach (var session in _sessions.Values.ToList())
            {
                StopSession(session);
            }
        }
    }

    private static async Task TearDownAsync(ChannelSession session)
    {
        await session.EndProcessAsync().ConfigureAwait(false);
        TryDeleteDirectory(session.WorkDir);
    }

    private void CleanupTick(object? state)
    {
        // The timer fires again even while a slow run is still going
        if (_disposed || Interlocked.Exchange(ref _cleanupRunning, 1) == 1) return;

        try
        {
            RunCleanup();

            // Every ~60s sweep temp root for any orphaned folders not tracked by an active session
            if (++_cleanupTickCount % 12 == 0)
            {
                SweepOrphanedFolders();
            }
        }
        catch (Exception ex)
        {
            // An exception that leaves a timer callback would end the server process
            _logger.LogWarning(ex, "Shared Live TV cleanup failed; it runs again in a few seconds.");
        }
        finally
        {
            Volatile.Write(ref _cleanupRunning, 0);
        }
    }

    /// <summary>Stops the sessions nobody uses any more and deletes segments that viewers have moved past.</summary>
    internal void RunCleanup()
    {
        if (!IsEnabled)
        {
            // Normally done by OnConfigurationChanged already
            StopAllSessions();
            return;
        }

        List<ChannelSession> remaining;
        lock (_sync)
        {
            var now = UtcNow;
            foreach (var idle in _sessions.Values.Where(s => s.IsIdle(now)).ToList())
            {
                StopSession(idle);
            }

            remaining = [.. _sessions.Values];
        }

        foreach (var session in remaining)
        {
            // Prune old segments >16 segments behind the oldest currently-served live window
            session.PruneOldSegments();
        }
    }

    internal void SweepOrphanedFolders()
    {
        try
        {
            if (!Directory.Exists(_rootTempDir))
            {
                return;
            }

            // Sessions are registered before their folder is created, so an unknown folder is never one being started
            foreach (var dir in Directory.GetDirectories(_rootTempDir))
            {
                bool known;
                lock (_sync)
                {
                    known = _sessions.ContainsKey(Path.GetFileName(dir));
                }

                if (!known)
                {
                    TryDeleteDirectory(dir);
                }
            }
        }
        catch
        {
            // Best-effort orphan sweep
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
        List<ChannelSession> sessions;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            sessions = [.. _sessions.Values];
            _sessions.Clear();
            sessions.ForEach(s => s.IsStopped = true);
        }

        _cleanupTimer.Dispose();
        if (_plugin is not null)
        {
            _plugin.ConfigurationChanged -= OnConfigurationChanged;
        }

        // The server is shutting down: end all processes at the same time, but don't leave before they are gone
        Task.Run(() => Task.WhenAll(sessions.Select(TearDownAsync))).Wait(TimeSpan.FromSeconds(5));
        TryDeleteDirectory(_rootTempDir);
    }

    private sealed class ChannelSession
    {
        private readonly object _processLock = new();
        private Process? _process;
        private Task _exitWatch = Task.CompletedTask;
        private bool _ending;
        private int _pendingRequests;
        private bool _everPlayed;
        private int _targetDurationSec;
        private int _minServedSeq;
        private int _prunedUpToSeq;
        private volatile bool _hasExited;
        private volatile bool _hasFailed;
        private volatile bool _isStopped;
        private volatile CachedPlaylistIndex? _cachedIndex;

        public ChannelSession(
            string sessionId,
            string channelKey,
            BroadcastScheduleService.SharedStreamTarget target,
            string workDir,
            bool usesVaapi,
            DateTime startedUtc)
        {
            SessionId = sessionId;
            ChannelKey = channelKey;
            Target = target;
            WorkDir = workDir;
            UsesVaapi = usesVaapi;
            StartedUtc = startedUtc;
            LastAccessUtc = startedUtc;
        }

        public string SessionId { get; }
        public string ChannelKey { get; }
        public BroadcastScheduleService.SharedStreamTarget Target { get; }
        public string WorkDir { get; }

        /// <summary>Gets the moment the stream's first frame (<c>Target.MediaOffsetSec</c>) is on air.</summary>
        public DateTime StartedUtc { get; }

        public bool UsesVaapi { get; }

        // Request bookkeeping: read and written only while the service's lock is held
        public DateTime LastAccessUtc { get; set; }

        /// <summary>Gets or sets a value indicating whether a newer session of the same channel replaced this one.</summary>
        public bool IsRetired { get; set; }

        public bool HasExited => _hasExited;
        public bool HasFailed => _hasFailed;

        /// <summary>Gets or sets a value indicating whether the service let go of this session; its process is ending.</summary>
        public bool IsStopped
        {
            get => _isStopped;
            set => _isStopped = value;
        }

        public CachedPlaylistIndex? CachedIndex
        {
            get => _cachedIndex;
            set => _cachedIndex = value;
        }

        // Players ask for the playlist about once per target duration, which is long when the video is copied and
        // its key frames are far apart
        private TimeSpan PollWindow => TimeSpan.FromSeconds(Math.Max(ShortIdleTimeout.TotalSeconds, (2 * _targetDurationSec) + 3));

        public void Join(DateTime now)
        {
            _pendingRequests++;
            LastAccessUtc = now;
        }

        public void Leave(DateTime now, bool played)
        {
            _pendingRequests--;
            _everPlayed |= played;
            LastAccessUtc = now;
        }

        public bool IsWatched(DateTime now) => _pendingRequests > 0 || (_everPlayed && now - LastAccessUtc <= PollWindow);

        public bool IsIdle(DateTime now)
        {
            if (_pendingRequests > 0)
            {
                return false;
            }

            var timeout = !IsRetired && _everPlayed && IdleShutdownTimeout > PollWindow ? IdleShutdownTimeout : PollWindow;
            return now - LastAccessUtc > timeout;
        }

        public void MarkFailed() => _hasFailed = true;

        public void MarkExited(int exitCode)
        {
            if (exitCode != 0 && !_isStopped)
            {
                _hasFailed = true;
            }

            _hasExited = true;
        }

        public void UpdateServedWindow(int firstSeq, int targetDurationSec)
        {
            Volatile.Write(ref _targetDurationSec, targetDurationSec);
            var prev = Volatile.Read(ref _minServedSeq);
            if (firstSeq > prev)
            {
                Interlocked.CompareExchange(ref _minServedSeq, firstSeq, prev);
            }
        }

        public void PruneOldSegments()
        {
            if (_isStopped) return;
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

        /// <summary>Hands the started process to the session, or returns false when the session has already ended.</summary>
        public bool TryAttach(Process process, Task exitWatch)
        {
            lock (_processLock)
            {
                if (_ending) return false;
                _process = process;
                _exitWatch = exitWatch;
                return true;
            }
        }

        public Task EndProcessAsync()
        {
            lock (_processLock)
            {
                if (_ending) return Task.CompletedTask;
                _ending = true;
                return _process is null ? Task.CompletedTask : EndProcessAsync(_process, _exitWatch);
            }
        }

        // Asks FFmpeg to finish, and ends it when it doesn't within 1.2 s
        public static async Task EndProcessAsync(Process process, Task exitWatch)
        {
            try
            {
                if (!process.HasExited)
                {
                    try
                    {
                        await process.StandardInput.WriteLineAsync("q").ConfigureAwait(false);
                        await process.StandardInput.FlushAsync().ConfigureAwait(false);
                    }
                    catch
                    {
                        // Ignore stdin pipe errors
                    }

                    using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(1.2));
                    try
                    {
                        await process.WaitForExitAsync(patience.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }

                // Let the exit watcher finish reading before the process object goes away
                await exitWatch.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
                // Ignore process teardown race
            }
            finally
            {
                process.Dispose();
            }
        }
    }
}
