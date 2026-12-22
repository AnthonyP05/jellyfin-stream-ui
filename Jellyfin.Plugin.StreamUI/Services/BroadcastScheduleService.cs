using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.StreamUI.Configuration;
using Jellyfin.Plugin.StreamUI.Services.Scheduling;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using static Jellyfin.Plugin.StreamUI.Services.Scheduling.ProgramMatch;

namespace Jellyfin.Plugin.StreamUI.Services;

/// <summary>
/// Retro satellite TV broadcast scheduler.
/// Features:
/// - Themed satellite lineup (Broadcast, Entertainment, Comedy, Sci-Fi, Crime &amp; Docs,
///   Kids &amp; Cartoons with daytime-to-nighttime flips, Premium cinema without mid-movie breaks, Seasonal Ch 239, and 24/7 Shows)
/// - Optional JSON channel overrides in Dashboard settings so admins can customize callsigns, names, and studio affinities
/// - One line-up without end: shows follow each other day and night and series go on with their next episode, also after a
///   server restart. New titles join in after 6 AM in the Live TV time zone (see LineupPlanner)
/// - Ad breaks sized by what the clips and trailers can fill, with program slots ending on :00/:30 where that works
/// - Cross-channel de-duplication within a broadcast day: channels avoid airing the same movie or episode at the
///   same time (the last-resort pick tier allows it when every pool item is busy)
/// - Kids vs General commercial pools; ads on and ads off are separate plans with different line-ups
/// - Seeded randomization &amp; seasonal/holiday programming boosts.
/// </summary>
public class BroadcastScheduleService
{
    // Shown in the guide's season banner; also boosted by the seasonal weighting
    internal const int SeasonalChannelNumber = 239;

    // Dedicated 24/7 series channels are numbered from here on (the first one is 601)
    internal const int SeriesChannelsFrom = 600;

    private const long MinRuntimeTicks = 8 * TimeSpan.TicksPerSecond;

    // How often to look for changes in the library and the commercials folder, and how soon again after a failure or
    // when there was nothing to show, which is normal while a new server is still scanning
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);

    // Longer items can't be scheduled: a show that starts before 6 AM has to be over by the next 6 AM
    private static readonly long MaxRuntimeTicks = TimeSpan.FromHours(12).Ticks;

    // Only bounds the response when a channel airs nothing but very short items
    private const int MaxGuideProgramsPerChannel = 96;

    private static readonly JsonSerializerOptions OverrideJsonOptions = new() { PropertyNameCaseInsensitive = true };

    private static readonly Regex HolidayHint = new(
        @"christmas|\bx-?mas\b|\bsanta\b(?! (?:ana|anna|barbara|clara|clarita|cruz|fe|maria|monica|muerte|rosa|teresa)\b)|\bmrs\.? claus\b|\bgrinch\b|krampus|jingle bell|winter wonderland|c?hanukkah|chrismukkah|kwanzaa|holiday (?:season|special|(?:office )?party|shopping|cards?|lights|songs?)|(?:happy|the) holidays",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // As a tag it is on every movie with one such scene
    private static readonly Regex NewYearHint = new(
        @"new year['\u2019]?s\b|happy new year",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex HalloweenHint = new(
        @"halloween|pumpkin|ghost|haunted|witch|vampire|zombie|monster|spooky|nightmare|frankenstein|dracula|trick or treat|slasher|werewolf|october",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex AutumnHint = new(
        @"autumn|thanksgiving|turkey|harvest|november|october|september|football|boarding school|cozy|small town|new england|back to school",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SpringHint = new(
        @"spring|easter|bloom|garden|flower|april|may\b|baseball|wedding|blossom|renewal|bunny|st\.?\s*patrick",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SummerHint = new(
        @"summer|vacation|beach|camp\b|island|road trip|pool|surf|tropical|july|august|heatwave|amusement park|waterpark|fourth of july",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex WinterHint = new(
        @"winter|snow|blizzard|arctic|alaska|ice\b|january|february|valentine|ski\b|avalanche|cold|frost",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex AnimeHint = new(
        @"anime|shonen|seinen|isekai|mecha|shojo|josei|\bova\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<BroadcastScheduleService> _logger;
    private readonly Func<PluginConfiguration> _config;
    private readonly ClipFolder _clipFolder;
    private readonly LineupStore? _store;
    private volatile ZoneClock? _zoneClock;
    private readonly TimeProvider _time;
    private readonly object _buildLock = new();
    private readonly object _refreshLock = new();
    private volatile Snapshot? _snapshot;
    private DateTimeOffset _refreshAt;
    private string? _reportedOverrides;

    public BroadcastScheduleService(
        ILibraryManager libraryManager, IApplicationPaths applicationPaths, ILogger<BroadcastScheduleService> logger)
        : this(
            libraryManager,
            logger,
            () => Plugin.Config,
            store: new LineupStore(Path.Combine(applicationPaths.DataPath, "stream-ui", "live-tv"), logger))
    {
    }

    internal BroadcastScheduleService(
        ILibraryManager libraryManager,
        ILogger<BroadcastScheduleService> logger,
        Func<PluginConfiguration> config,
        TimeProvider? time = null,
        LineupStore? store = null)
    {
        _store = store;
        _time = time ?? TimeProvider.System;
        _libraryManager = libraryManager;
        _logger = logger;
        _config = config;
        _clipFolder = new ClipFolder(logger);
    }

    public CommercialClip? GetCommercialByIndex(int index) => _clipFolder.Get(index);

    /// <summary>Gets the line-ups with and without ads ready, so that no viewer has to wait for them.</summary>
    internal void Prepare()
    {
        var now = _time.GetUtcNow().UtcDateTime;
        GetGuideResponse(now, 4, commercialsOverride: null);
        GetGuideResponse(now, 4, commercialsOverride: false);
    }

    /// <summary>What is in the ad clips folder at this moment, for the settings page.</summary>
    internal ClipFolderStatus GetClipFolderStatus()
    {
        var cfg = _config();
        var folder = CatalogSettings.From(cfg).ClipFolder;
        var clips = _clipFolder.Scan(folder);
        var playable = clips.Where(c => FitsIntoBreak(c.RuntimeTicks, cfg.GetMaxCommercialBreakSeconds())).ToList();
        return new ClipFolderStatus(
            IsSet: folder.Length > 0,
            IsFound: folder.Length > 0 && Directory.Exists(folder),
            Playable: playable.Count,
            ForKids: playable.Count(c => c.IsKids),
            WrongLength: clips.Count - playable.Count);
    }

    public object GetGuideResponse(DateTime utcNow, int windowHours, bool? commercialsOverride)
    {
        var (cfg, clock, breaks, planner) = OpenLineup(commercialsOverride);
        var windowStart = clock.Floor(utcNow, 30);
        var windowEnd = windowStart.AddHours(Math.Clamp(windowHours, 2, 8));
        var localNow = clock.ToLocal(utcNow);
        var season = SeasonInfo.For(clock.BroadcastDate(utcNow));

        var channels = planner.GetDay(clock.BroadcastDate(utcNow)).Channels;
        var guideChannels = new List<object>(channels.Count);
        foreach (var ch in channels)
        {
            var currentSeg = planner.SegmentAt(ch.Id, utcNow);
            var (dynCall, dynName) = ResolveDynamicIdentity(ch, localNow);

            guideChannels.Add(new
            {
                id = ch.Id,
                number = ch.Number,
                callSign = dynCall,
                name = dynName,
                category = ch.Category,
                badgeColor = ch.BadgeColor,
                nowPlaying = currentSeg is null ? null : FormatSegmentSummary(currentSeg, utcNow),
                programs = FormatGuidePrograms(planner.ProgramsBetween(ch.Id, windowStart, windowEnd), windowStart, windowEnd, utcNow)
            });
        }

        return new
        {
            windowStartUtc = windowStart.ToString("O"),
            windowEndUtc = windowEnd.ToString("O"),
            season = new
            {
                label = season.Label,
                channelNumber = SeasonalChannelNumber,
                color = season.Color,
                enabled = cfg.EnableSeasonalProgramming
            },
            breaks = new
            {
                on = breaks.On,
                available = breaks.Available,
                viewerToggle = breaks.ViewerToggle
            },
            channels = guideChannels
        };
    }

    /// <summary>
    /// Everything a request needs, taken once so that it can't mix two versions of the settings or the catalog. Guide, tune
    /// and stream targets all get their line-up here, so they always agree.
    /// </summary>
    /// <param name="commercialsOverride">The viewer's Ads button: false when they turned ads off.</param>
    /// <param name="isFinal">The value was resolved earlier, when a stream link was made, and must not be resolved again.</param>
    private OpenedLineup OpenLineup(bool? commercialsOverride, bool isFinal = false)
    {
        var cfg = _config();
        var clock = GetClock(cfg);
        var snapshot = GetSnapshot(cfg);
        var breaks = ResolveBreaks(cfg, snapshot.Catalog, commercialsOverride);
        var options = new LineupOptions(
            clock,
            isFinal && commercialsOverride is { } on ? on : breaks.On,
            CardsWithoutClips: cfg.GetEffectiveCommercialBreakMode() == "On",
            cfg.GetMaxCommercialBreakSeconds(),
            cfg.EnableSeasonalProgramming);
        return new OpenedLineup(cfg, clock, breaks, snapshot.PlannerFor(options, _time.GetUtcNow().UtcDateTime));
    }

    private static BreakState ResolveBreaks(PluginConfiguration cfg, ChannelCatalog catalog, bool? viewerChoice)
    {
        var available = cfg.GetEffectiveCommercialBreakMode() switch
        {
            "On" => true,
            "Auto" => HasSomethingToPlay(catalog, cfg.GetMaxCommercialBreakSeconds()),
            _ => false
        };
        var viewerToggle = cfg.AllowViewerAdsToggle && available;
        return new BreakState(available && !(viewerToggle && viewerChoice == false), available, viewerToggle);
    }

    private static bool HasSomethingToPlay(ChannelCatalog catalog, int maxBreakSeconds)
        => catalog.Clips.Select(c => c.RuntimeTicks).Concat(catalog.Trailers.Select(t => t.RuntimeTicks))
            .Any(ticks => FitsIntoBreak(ticks, maxBreakSeconds));

    // Clips that are longer than the longest break never play
    private static bool FitsIntoBreak(long runtimeTicks, int maxBreakSeconds)
        => BreakPlanner.AirSeconds(runtimeTicks) is >= BreakSupply.MinClipSeconds and var seconds && seconds <= maxBreakSeconds;

    /// <param name="IsSet">Whether the administrator entered a folder at all.</param>
    /// <param name="IsFound">Whether Jellyfin can see that folder.</param>
    /// <param name="Playable">Clips that can play in a break.</param>
    /// <param name="ForKids">How many of those play on the kids channels.</param>
    /// <param name="WrongLength">Clips that are too long or too short for a break.</param>
    internal sealed record ClipFolderStatus(bool IsSet, bool IsFound, int Playable, int ForKids, int WrongLength);

    /// <summary>Whether a request gets ad breaks, whether there are any to get, and whether viewers may turn them off.</summary>
    private readonly record struct BreakState(bool On, bool Available, bool ViewerToggle);

    private readonly record struct OpenedLineup(
        PluginConfiguration Config, ScheduleClock Clock, BreakState Breaks, LineupPlanner Planner);

    /// <summary>The settings a catalog is made with. Changing one takes effect at once, unlike a library change.</summary>
    private sealed record CatalogSettings(string ClipFolder, string ChannelOverrides, int MaxChannels, bool SeasonalProgramming)
    {
        public static CatalogSettings From(PluginConfiguration cfg) => new(
            (cfg.CommercialsFolderPath ?? string.Empty).Trim(),
            (cfg.ChannelOverridesJson ?? string.Empty).Trim(),
            Math.Clamp(cfg.MaxVirtualChannels, 8, 120),
            cfg.EnableSeasonalProgramming);
    }

    /// <summary>A catalog with the plans made from it. Requests take one and work with it to the end.</summary>
    private sealed class Snapshot(ChannelCatalog catalog, CatalogSettings settings, LineupStore? store)
    {
        private readonly ConcurrentDictionary<LineupOptions, LineupPlanner> _planners = new();

        public ChannelCatalog Catalog => catalog;

        public CatalogSettings Settings => settings;

        public string Fingerprint { get; } = catalog.Fingerprint();

        public LineupPlanner PlannerFor(LineupOptions options, DateTime nowUtc)
        {
            if (_planners.TryGetValue(options, out var planner)) return planner;

            // First requests share the saved line-up instead of each reading it
            lock (_planners)
            {
                if (_planners.TryGetValue(options, out planner)) return planner;

                // Ads on and off are in use at the same time; anything beyond that is left over from earlier settings, and
                // must not save its line-up any more
                foreach (var earlier in _planners.Keys.Where(o => o.Breaks == options.Breaks)) _planners.TryRemove(earlier, out _);
                return _planners[options] = LineupPlanner.AfterRestart(catalog, options, store, nowUtc);
            }
        }

        /// <summary>The next snapshot after a library change, with today's line-ups ready for use.</summary>
        public Snapshot Next(ChannelCatalog changed, DateTime nowUtc)
        {
            var next = new Snapshot(changed, settings, store);
            var startOver = changed.IsVeryDifferentFrom(catalog);
            foreach (var (options, planner) in _planners)
            {
                // Without a library until now, the server has just started
                var nextPlanner = catalog.Items.Count == 0 ? LineupPlanner.AfterRestart(changed, options, store, nowUtc)
                    : startOver ? new LineupPlanner(changed, options, store)
                    : planner.ContinueWith(changed, nowUtc);
                nextPlanner.GetDay(options.Clock.BroadcastDate(nowUtc));
                next._planners[options] = nextPlanner;
            }

            return next;
        }
    }

    public sealed record SharedStreamTarget(
        string ChannelId,
        string SegmentKey,
        string FilePath,
        double MediaOffsetSec,
        double RemainingSec,
        int? VideoStreamIndex,
        int? AudioStreamIndex,
        string VideoCodec,
        bool Is10BitVideo,
        string HdrTransfer,
        int VideoWidth,
        int VideoHeight,
        bool IsH264CopySafe,
        int VideoBitrate)
    {
        /// <summary>Gets a value indicating whether the colors are HDR; <c>HdrTransfer</c> is empty otherwise.</summary>
        public bool IsHdr => HdrTransfer.Length > 0;
    }

    public SharedStreamTarget? ResolveSharedStreamTarget(string channelId, DateTime utcNow, bool? commercialsOverride)
    {
        // The flag comes from a stream link and was resolved when the viewer tuned in
        var (cfg, _, _, planner) = OpenLineup(commercialsOverride, isFinal: true);
        if (planner.FindChannel(channelId, utcNow) is not { } ch || planner.SegmentAt(ch.Id, utcNow) is not { } current)
        {
            return null;
        }

        var segmentKey = SharedSegmentKey(current);
        if (segmentKey is null)
        {
            // Built-in HTML station bumper card needs no FFmpeg stream
            return null;
        }

        var remainingSec = Math.Max(0.5, (current.EndUtc - utcNow).TotalSeconds);

        if (current.IsCommercial)
        {
            var commOffset = Math.Max(0, (utcNow - current.StartUtc).TotalSeconds);
            if (current.CommercialKind == "file" && GetCommercialByIndex(current.CommercialFileIndex) is { } clip)
            {
                if (!string.IsNullOrWhiteSpace(clip.FilePath) && File.Exists(clip.FilePath))
                {
                    return CommercialTarget(ch.Id, segmentKey, clip.FilePath, commOffset, remainingSec, LiveVideoQuality.ClipBitrate(cfg.DefaultMaxStreamingBitrate));
                }
            }
            else if (current.CommercialKind == "trailer" && current.TrailerItemId != Guid.Empty)
            {
                var trailerItem = _libraryManager.GetItemById(current.TrailerItemId);
                if (trailerItem is not null && !string.IsNullOrWhiteSpace(trailerItem.Path) && File.Exists(trailerItem.Path))
                {
                    return CommercialTarget(ch.Id, segmentKey, trailerItem.Path, commOffset, remainingSec, LiveVideoQuality.ClipBitrate(cfg.DefaultMaxStreamingBitrate));
                }
            }

            return null;
        }

        // A program segment with a key always has a library item id
        var item = _libraryManager.GetItemById(current.ItemId);
        if (item is null || string.IsNullOrWhiteSpace(item.Path) || !File.Exists(item.Path))
        {
            return null;
        }

        var offsetSec = Math.Max(0, (utcNow - current.StartUtc).TotalSeconds + current.MediaStartOffsetSec);
        var isResumeAfterBreak = current.MediaStartOffsetSec > 0.5;
        var streams = item.GetMediaStreams() ?? [];
        // External sidecar subtitles (.srt/.ass) shift Jellyfin's MediaStream.Index values ahead of
        // the container's embedded FFmpeg stream indexes. Always compute 0-based type-relative ordinals
        // over internal streams only so FFmpeg maps 0:v:{n} and 0:a:{n}? accurately.
        var internalVideos = InternalStreams(streams, MediaStreamType.Video);
        var internalAudios = InternalStreams(streams, MediaStreamType.Audio);
        var video = MainVideo(internalVideos);
        var preferredAudio = SelectPreferredAudioStream(item, internalAudios);
        int? videoOrdinal = video is not null ? internalVideos.IndexOf(video) : null;
        int? audioOrdinal = preferredAudio is not null ? internalAudios.IndexOf(preferredAudio) : null;

        var (vCodec, is10Bit, is8BitH264) = ClassifyVideo(video);
        var colorTransfer = (video?.ColorTransfer ?? string.Empty).ToLowerInvariant();
        var hdrTransfer = colorTransfer is "smpte2084" or "arib-std-b67" ? colorTransfer
            : video?.VideoRange == VideoRange.HDR ? "smpte2084"
            : string.Empty;

        // The media sources are only needed when the video stream carries no bitrate
        var effectiveBitrate = video?.BitRate
            ?? (item as IHasMediaSources)?.GetMediaSources(false)?.FirstOrDefault()?.Bitrate
            ?? 0;
        var vWidth = video?.Width ?? 0;
        var vHeight = video?.Height ?? 0;
        var isH264CopySafe = is8BitH264
            && effectiveBitrate <= LiveVideoQuality.Limit(cfg.DefaultMaxStreamingBitrate)
            && !isResumeAfterBreak
            && hdrTransfer.Length == 0
            && vWidth <= 1920;

        return new SharedStreamTarget(
            ch.Id,
            segmentKey,
            item.Path,
            offsetSec,
            remainingSec,
            videoOrdinal,
            audioOrdinal,
            vCodec,
            is10Bit,
            hdrTransfer,
            vWidth,
            vHeight,
            isH264CopySafe,
            LiveVideoQuality.ConvertedBitrate(cfg.DefaultMaxStreamingBitrate, effectiveBitrate, vCodec, vWidth));
    }

    // Commercial clips and trailers are not probed, so they are never stream-copied
    private static SharedStreamTarget CommercialTarget(string channelId, string segmentKey, string filePath, double offsetSec, double remainingSec, int bitrate)
        => new(
            channelId,
            segmentKey,
            filePath,
            offsetSec,
            remainingSec,
            VideoStreamIndex: null,
            AudioStreamIndex: null,
            VideoCodec: string.Empty,
            Is10BitVideo: false,
            HdrTransfer: string.Empty,
            VideoWidth: 0,
            VideoHeight: 0,
            IsH264CopySafe: false,
            VideoBitrate: bitrate);

    /// <summary>
    /// Key of the shared FFmpeg session for a segment, or null for segments without a media file
    /// (station bumper cards). The key travels inside the stream URL and LiveChannelStreamService
    /// compares it ordinally, so ResolveSharedStreamTarget and TuneChannel must both build it here.
    /// </summary>
    private static string? SharedSegmentKey(ScheduleSegment s)
    {
        if (!s.IsCommercial)
        {
            return s.ItemId != Guid.Empty ? $"v:{s.ItemId:N}:{s.StartUtc.Ticks}" : null;
        }

        if (s.CommercialKind == "file" && s.CommercialFileIndex >= 0)
        {
            return $"c:{s.CommercialFileIndex}:{s.StartUtc.Ticks}";
        }

        if (s.CommercialKind == "trailer" && s.TrailerItemId != Guid.Empty)
        {
            return $"t:{s.TrailerItemId:N}:{s.StartUtc.Ticks}";
        }

        return null;
    }

    public object? TuneChannel(
        string channelId,
        DateTime utcNow,
        Func<int, (long Exp, string Sig)> signCommercial,
        bool? commercialsOverride,
        Func<string, bool, string, string> buildSharedStreamUrl)
    {
        var (cfg, clock, breaks, planner) = OpenLineup(commercialsOverride);
        if (planner.FindChannel(channelId, utcNow) is not { } ch || planner.SegmentAt(ch.Id, utcNow) is not { } current)
        {
            return null;
        }

        var (dynCall, dynName) = ResolveDynamicIdentity(ch, clock.ToLocal(utcNow));

        // Segments and programmes touch, so what follows is whatever is on air when the current one ends
        var nextSegment = planner.SegmentAt(ch.Id, current.EndUtc);
        var nextProgram = planner.SegmentAt(ch.Id, current.ProgramEndUtc);

        // Commercial segments never set MediaStartOffsetSec, so for them this is the offset into the clip.
        var offsetSec = Math.Max(0, (utcNow - current.StartUtc).TotalSeconds + current.MediaStartOffsetSec);
        var remainingSec = Math.Max(0.5, (current.EndUtc - utcNow).TotalSeconds);
        var programSec = Math.Max(1, (current.ProgramEndUtc - current.ProgramStartUtc).TotalSeconds);

        object? playback = null;
        if (!current.IsCommercial && current.ItemId != Guid.Empty)
        {
            var baseItem = _libraryManager.GetItemById(current.ItemId);
            playback = ResolvePlaybackInfo(baseItem, offsetSec, cfg.DefaultMaxStreamingBitrate);
        }
        else if (current.IsCommercial)
        {
            long commExp = 0;
            string commSig = string.Empty;
            if (current.CommercialKind == "file" && current.CommercialFileIndex >= 0)
            {
                (commExp, commSig) = signCommercial(current.CommercialFileIndex);
            }

            playback = new
            {
                kind = current.CommercialKind, // "file" | "trailer" | "bumper"
                commercialIndex = current.CommercialFileIndex,
                commercialExp = commExp,
                commercialSig = commSig,
                trailerItemId = current.TrailerItemId != Guid.Empty ? current.TrailerItemId.ToString("N") : null,
                offsetSec,
                promoItemId = current.PromoItemId != Guid.Empty ? current.PromoItemId.ToString("N") : null
            };
        }

        var sharedSegmentKey = SharedSegmentKey(current);
        object? sharedStream = null;
        if (sharedSegmentKey is not null)
        {
            sharedStream = new { url = buildSharedStreamUrl(ch.Id, breaks.On, sharedSegmentKey) };
        }

        return new
        {
            channel = new
            {
                id = ch.Id,
                number = ch.Number,
                callSign = dynCall,
                name = dynName,
                badgeColor = ch.BadgeColor
            },
            current = new
            {
                isCommercial = current.IsCommercial,
                isResumeAfterBreak = !current.IsCommercial && current.MediaStartOffsetSec > 0.5,
                title = current.Title,
                episodeTitle = current.EpisodeTitle,
                episodeCode = current.EpisodeCode,
                overview = current.Overview,
                year = current.Year,
                officialRating = current.OfficialRating,
                communityRating = current.CommunityRating,
                endUtc = current.EndUtc.ToString("O"),
                programStartUtc = current.ProgramStartUtc.ToString("O"),
                programEndUtc = current.ProgramEndUtc.ToString("O"),
                remainingSec,
                progressPct = Math.Clamp((utcNow - current.ProgramStartUtc).TotalSeconds / programSec * 100.0, 0, 100),
                playback,
                sharedStream
            },
            nextIsCommercial = nextSegment?.IsCommercial ?? false,
            upNext = nextProgram is null ? null : new
            {
                title = nextProgram.Title,
                episodeCode = nextProgram.EpisodeCode,
                startUtc = nextProgram.ProgramStartUtc.ToString("O")
            }
        };
    }

    // Resolving a zone id is slow enough to keep, and an unknown id should be logged once, not per request
    private ScheduleClock GetClock(PluginConfiguration cfg)
    {
        var zoneId = (cfg.LiveTvTimeZone ?? string.Empty).Trim();
        var cached = _zoneClock;
        if (cached?.ZoneId != zoneId)
        {
            _zoneClock = cached = new ZoneClock(zoneId, ScheduleClock.ForZone(zoneId, ex => _logger.LogWarning(
                ex,
                "Unknown Live TV time zone \"{ZoneId}\"; using the server's time zone {ServerZone} instead.",
                zoneId,
                TimeZoneInfo.Local.Id)));
        }

        return cached.Clock;
    }

    private sealed record ZoneClock(string ZoneId, ScheduleClock Clock);

    private static (string CallSign, string Name) ResolveDynamicIdentity(VirtualChannel ch, DateTime localNow)
    {
        if (ch.DaypartFlip == DaypartFlipKind.ToonLateNight)
        {
            if (IsNightHour(localNow.Hour))
            {
                return VirtualChannel.IsLateNight(localNow)
                    ? (ch.LateNightCallSign ?? "MDNT", ch.LateNightName ?? "Midnight Anime")
                    : (ch.NightCallSign ?? "LATE", ch.NightName ?? "Late Night HD");
            }
            return (ch.CallSign, ch.Name);
        }

        if (ch.DaypartFlip == DaypartFlipKind.KidsRetroNite)
        {
            return IsNightHour(localNow.Hour)
                ? (ch.NightCallSign ?? "NITE", ch.NightName ?? "Retro Nite HD")
                : (ch.CallSign, ch.Name);
        }

        return (ch.CallSign, ch.Name);
    }

    // Night half of the daypart-flip channels (296, 299): 8 PM to 6 AM local time
    private static bool IsNightHour(int localHour) => localHour >= 20 || localHour < 6;

    private MediaStream? SelectPreferredAudioStream(BaseItem item, IReadOnlyList<MediaStream> streams)
    {
        var audioStreams = streams.Where(s => s.Type == MediaStreamType.Audio).ToList();
        if (audioStreams.Count == 0)
        {
            return null;
        }

        var itemPathLower = (item.Path ?? string.Empty).ToLowerInvariant();
        var parentSeries = item is Episode epItem && epItem.SeriesId != Guid.Empty
            ? _libraryManager.GetItemById(epItem.SeriesId)
            : null;
        var isAnimeItem = itemPathLower.Contains("/anime") || itemPathLower.Contains("\\anime")
            || (item.Genres ?? []).Any(g => g.Equals("Anime", StringComparison.OrdinalIgnoreCase))
            || (parentSeries?.Genres ?? []).Any(g => g.Equals("Anime", StringComparison.OrdinalIgnoreCase))
            || (parentSeries?.Tags ?? []).Any(t => t.Equals("Anime", StringComparison.OrdinalIgnoreCase))
            || ((item.Genres ?? []).Concat(parentSeries?.Genres ?? []).Any(g => g.Equals("Animation", StringComparison.OrdinalIgnoreCase))
                && audioStreams.Any(IsJapaneseStream));

        // Prefer English main audio; for anime, prefer Japanese over any other non-English track.
        var preferredAudio = audioStreams
            .OrderByDescending(s =>
            {
                var isEn = IsEnglishStream(s);
                var isJp = IsJapaneseStream(s);
                var isForeign = IsExplicitNonEnglish(s) && !(isAnimeItem && isJp);
                var isSecondary = IsSecondaryAudio(s);
                var codec = (s.Codec ?? string.Empty).ToLowerInvariant();
                var webFriendly = codec is "aac" or "mp3" or "opus" or "ac3" or "eac3";
                return (isEn && !isSecondary ? 600 : 0)
                    + (isEn ? 150 : 0)
                    + (isAnimeItem && isJp && !isSecondary ? 350 : 0)
                    + (isAnimeItem && isJp ? 80 : 0)
                    + (isForeign ? -350 : 0)
                    + (!isSecondary ? 80 : -200)
                    + (s.IsDefault && !isSecondary && !isForeign ? 30 : 0)
                    + (webFriendly ? 10 : 0);
            })
            .FirstOrDefault();

        // Catch mistagged dual-audio releases where Track 1 and Track 2 share a non-English language tag
        // with Track 1 marked Default=1 and original English mistakenly tagged identically with Default=0.
        var mainAudioStreams = audioStreams.Where(s => !IsSecondaryAudio(s)).ToList();
        if (mainAudioStreams.Count >= 2 && !mainAudioStreams.Any(IsEnglishStream))
        {
            var distinctLangs = mainAudioStreams
                .Select(NormalizedLanguage)
                .Where(l => !IsUndeterminedLanguage(l))
                .Distinct()
                .ToList();

            if (distinctLangs.Count == 1 && !(isAnimeItem && IsJapaneseCode(distinctLangs[0])))
            {
                preferredAudio = mainAudioStreams.FirstOrDefault(s => !s.IsDefault) ?? mainAudioStreams[1];
            }
        }

        return preferredAudio;
    }

    private static string NormalizedLanguage(MediaStream s) => (s.Language ?? string.Empty).Trim().ToLowerInvariant();

    private static string LowerTitles(MediaStream s) => $"{s.Title} {s.DisplayTitle}".ToLowerInvariant();

    private static bool IsUndeterminedLanguage(string l) => string.IsNullOrEmpty(l) || l == "und";

    private static bool IsEnglishCode(string l) => l is "eng" or "en" or "en-us" or "en-gb" or "english";

    private static bool IsJapaneseCode(string l) => l is "jpn" or "ja" or "jp" or "japanese";

    private static bool IsEnglishStream(MediaStream s)
    {
        var l = NormalizedLanguage(s);
        if (IsEnglishCode(l)) return true;
        if (IsUndeterminedLanguage(l))
        {
            var t = LowerTitles(s);
            if (t.Contains("english") || t.Contains("eng ")) return true;
        }
        return false;
    }

    private static bool IsJapaneseStream(MediaStream s)
    {
        var l = NormalizedLanguage(s);
        if (IsJapaneseCode(l)) return true;
        if (IsUndeterminedLanguage(l))
        {
            var t = LowerTitles(s);
            if (t.Contains("japanese") || t.Contains("jpn")) return true;
        }
        return false;
    }

    private static bool IsExplicitNonEnglish(MediaStream s)
    {
        if (IsEnglishStream(s)) return false;
        if (!IsUndeterminedLanguage(NormalizedLanguage(s)))
            return true;
        var t = LowerTitles(s);
        return t.Contains("russian") || t.Contains("german") || t.Contains("deutsch")
            || t.Contains("spanish") || t.Contains("español") || t.Contains("espanol")
            || t.Contains("french") || t.Contains("français") || t.Contains("italian")
            || t.Contains("portuguese") || t.Contains("japanese") || t.Contains("korean")
            || t.Contains("chinese") || t.Contains("polish") || t.Contains("turkish")
            || t.Contains("ukrainian") || t.Contains("dubbed");
    }

    private static bool IsSecondaryAudio(MediaStream s)
    {
        var text = LowerTitles(s);
        return text.Contains("commentary") || text.Contains("descriptive")
            || text.Contains("description") || text.Contains("narration")
            || text.Contains("director");
    }

    /// <summary>The streams of one type that are in the media file itself, in the file's order.</summary>
    private static List<MediaStream> InternalStreams(IReadOnlyList<MediaStream> streams, MediaStreamType type)
        => streams.Where(s => s.Type == type && !s.IsExternal).OrderBy(s => s.Index).ToList();

    /// <summary>The film itself rather than cover art, which files carry as another video stream.</summary>
    private static MediaStream? MainVideo(List<MediaStream> videos)
        => videos.FirstOrDefault(s => !((s.Codec ?? string.Empty).ToLowerInvariant() is "mjpeg" or "png" or "bmp" or "gif" or "webp"))
            ?? videos.FirstOrDefault();

    private object ResolvePlaybackInfo(BaseItem? item, double offsetSec, int qualitySetting)
    {
        if (item is null)
        {
            return new { kind = "none", directPlay = false, offsetSec = 0 };
        }

        var ext = Path.GetExtension(item.Path ?? string.Empty).ToLowerInvariant();
        var streams = item.GetMediaStreams() ?? [];
        // The same choice as for the shared stream, so both describe the same picture and sound
        var video = MainVideo(InternalStreams(streams, MediaStreamType.Video));
        var audioStreams = InternalStreams(streams, MediaStreamType.Audio);
        if (audioStreams.Count == 0) audioStreams = streams.Where(s => s.Type == MediaStreamType.Audio).ToList();
        var preferredAudio = SelectPreferredAudioStream(item, audioStreams);

        var firstAudio = audioStreams.FirstOrDefault();
        var needsAudioSelect = preferredAudio is not null
            && firstAudio is not null
            && audioStreams.Count > 1
            && preferredAudio.Index != firstAudio.Index;

        var (vCodec, is10BitVideo, is8BitH264) = ClassifyVideo(video);
        var vCodecTag = (video?.CodecTag ?? string.Empty).ToLowerInvariant();
        var isHevcVideo = vCodec is "hevc" or "h265";
        var isUnsupportedDv = video?.DvProfile == 7;
        var aCodec = (preferredAudio?.Codec ?? string.Empty).ToLowerInvariant();
        var primaryMediaSource = (item as IHasMediaSources)?
            .GetMediaSources(false)?.FirstOrDefault();
        var mediaSourceId = primaryMediaSource?.Id ?? item.Id.ToString("N");
        var effectiveBitrate = video?.BitRate ?? primaryMediaSource?.Bitrate ?? 0;
        var limit = LiveVideoQuality.Limit(qualitySetting);
        var withinLimit = effectiveBitrate <= limit;

        var webSafeContainer = ext is ".mp4" or ".m4v" or ".mov" or ".webm";
        var webSafeVideo = is8BitH264 || vCodec is "vp8" or "vp9";
        var webSafeAudio = string.IsNullOrEmpty(aCodec) || aCodec is "aac" or "mp3" or "opus" or "vorbis";

        // Raw MP4 Direct Play on iOS only works reliably for 8-bit H.264 + stereo AAC/MP3.
        var iosSafeContainer = ext is ".mp4" or ".m4v" or ".mov";
        var iosSafeVideo = is8BitH264;
        var iosSafeAudio = string.IsNullOrEmpty(aCodec) || ((aCodec is "aac" or "mp3") && (preferredAudio?.Channels ?? 2) <= 2);

        // On iOS fMP4 HLS (live.m3u8), FFmpeg stream-copying 'hev1'-tagged MP4s with
        // '-tag:v:0 hvc1' writes 0-byte global headers (empty hvcC box), which Apple AVPlayer silently refuses to play.
        // 10-bit H.264 (Hi10P), Dolby Vision Profile 7, and non-H.264/HEVC codecs also fail hardware decode on iOS.
        // Force an H.264 transcode for these on iPhone/iPad.
        var iosNeedsTranscode = (isHevcVideo && vCodecTag == "hev1")
            || ((vCodec is "h264" or "avc") && is10BitVideo)
            || isUnsupportedDv
            || (!is8BitH264 && !isHevcVideo);

        // If browser direct-play would exceed the limit or play a non-English track 0, route through Jellyfin live.m3u8
        // HLS instead. Within the limit it may copy the video, which needs a bitrate no lower than the file's.
        var directPlay = webSafeContainer && webSafeVideo && webSafeAudio && !needsAudioSelect && withinLimit;
        var iosDirectPlay = iosSafeContainer && iosSafeVideo && iosSafeAudio && !needsAudioSelect && withinLimit;
        var videoBitrate = withinLimit
            ? limit
            : LiveVideoQuality.ConvertedBitrate(qualitySetting, effectiveBitrate, vCodec, video?.Width ?? 0);
        // offsetSec is already clamped to >= 0 by the caller
        var offsetTicks = (long)(offsetSec * 10_000_000L);

        var subtitles = streams
            .Where(s => s.Type == MediaStreamType.Subtitle)
            .OrderByDescending(s =>
            {
                var isEn = IsEnglishStream(s);
                return (isEn && !s.IsForced ? 200 : 0)
                    + (s.IsTextSubtitleStream ? 100 : 0)
                    + (isEn ? 50 : 0)
                    + (s.IsDefault && !s.IsForced ? 20 : 0)
                    + (!s.IsForced ? 10 : 0);
            })
            .Select(s => new
            {
                index = s.Index,
                title = string.IsNullOrWhiteSpace(s.DisplayTitle) ? (s.Title ?? s.Language ?? "Subtitles") : s.DisplayTitle,
                isText = s.IsTextSubtitleStream
            })
            .ToList();

        return new
        {
            kind = "video",
            itemId = item.Id.ToString("N"),
            mediaSourceId,
            directPlay,
            iosDirectPlay,
            iosNeedsTranscode,
            videoBitrate,
            audioStreamIndex = preferredAudio?.Index,
            offsetSec,
            offsetTicks,
            subtitles
        };
    }

    private static (string Codec, bool Is10Bit, bool Is8BitH264) ClassifyVideo(MediaStream? video)
    {
        var codec = (video?.Codec ?? string.Empty).ToLowerInvariant();
        var profile = (video?.Profile ?? string.Empty).ToLowerInvariant();
        var is10Bit = (video?.BitDepth ?? 8) > 8 || profile.Contains("10");
        return (codec, is10Bit, (codec is "h264" or "avc") && !is10Bit);
    }

    /// <summary>
    /// The current catalog. Only the first request and the first one after a settings change wait for it to be built.
    /// Later changes are picked up in the background while requests go on with what there is.
    /// </summary>
    private Snapshot GetSnapshot(PluginConfiguration cfg)
    {
        var settings = CatalogSettings.From(cfg);
        if (_snapshot is { } snapshot && snapshot.Settings == settings)
        {
            StartRefreshIfDue(snapshot);
            return snapshot;
        }

        lock (_buildLock)
        {
            if (_snapshot is { } built && built.Settings == settings) return built;

            try
            {
                snapshot = new Snapshot(BuildCatalog(settings), settings, _store);
                ScheduleRefresh(snapshot.Catalog.Channels.Count > 0 ? RefreshInterval : RetryInterval);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Couldn't read the library for the Live TV line-up. Trying again in {Seconds} seconds.", RetryInterval.TotalSeconds);
                snapshot = new Snapshot(_snapshot?.Catalog ?? new ChannelCatalog(), settings, _store);
                ScheduleRefresh(RetryInterval);
            }

            _snapshot = snapshot;
            return snapshot;
        }
    }

    /// <summary>The refresh that is running or ran last.</summary>
    internal Task Refresh { get; private set; } = Task.CompletedTask;

    private void StartRefreshIfDue(Snapshot snapshot)
    {
        lock (_refreshLock)
        {
            if (Refresh.IsCompleted && _time.GetUtcNow() >= _refreshAt)
            {
                Refresh = Task.Run(() => RefreshCatalog(snapshot));
            }
        }
    }

    private void ScheduleRefresh(TimeSpan delay)
    {
        lock (_refreshLock)
        {
            _refreshAt = _time.GetUtcNow() + delay;
        }
    }

    private void RefreshCatalog(Snapshot before)
    {
        var delay = RetryInterval;
        try
        {
            var catalog = BuildCatalog(before.Settings);
            if (catalog.Channels.Count > 0) delay = RefreshInterval;
            if (catalog.Fingerprint() == before.Fingerprint) return;

            var next = before.Next(catalog, _time.GetUtcNow().UtcDateTime);
            lock (_buildLock)
            {
                // A request may have built a newer one for changed settings meanwhile
                if (_snapshot == before) _snapshot = next;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't refresh the Live TV line-up, so it stays as it is for now.");
        }
        finally
        {
            ScheduleRefresh(delay);
        }
    }

    private Dictionary<int, ChannelOverride> ParseChannelOverrides(string? rawJson)
    {
        var map = new Dictionary<int, ChannelOverride>();
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return map;
        }

        try
        {
            var dict = JsonSerializer.Deserialize<Dictionary<string, ChannelOverride>>(rawJson, OverrideJsonOptions);
            if (dict is null) return map;
            foreach (var (key, val) in dict)
            {
                if (val is not null && int.TryParse(key.Trim(), out var num) && num > 0)
                {
                    map[num] = val;
                }
            }
        }
        catch (Exception ex)
        {
            // The guide goes on without them. This runs at every refresh, so say it once per text
            if (Interlocked.Exchange(ref _reportedOverrides, rawJson) != rawJson)
            {
                _logger.LogWarning(ex, "The Live TV channel overrides are not valid JSON, so none of them apply.");
            }
        }

        return map;
    }

    private ChannelCatalog BuildCatalog(CatalogSettings settings)
    {
        var clips = _clipFolder.Scan(settings.ClipFolder);
        var allMovies = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Movie],
            Recursive = true,
            IsVirtualItem = false
        }).OfType<Movie>()
        .Where(m => m.RunTimeTicks.GetValueOrDefault() is > 0 and var ticks && ticks <= MaxRuntimeTicks)
        .OrderBy(m => m.Id)
        .ToList();

        var allSeries = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Series],
            Recursive = true,
            IsVirtualItem = false
        }).OfType<Series>()
        .OrderBy(s => s.Id)
        .ToList();

        var seriesMap = allSeries.ToDictionary(s => s.Id, s => s);

        var allEpisodes = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Episode],
            Recursive = true,
            IsVirtualItem = false
        })
        .OfType<Episode>()
        .Where(e => e.RunTimeTicks.GetValueOrDefault() is > 0 and var ticks && ticks <= MaxRuntimeTicks && (e.ParentIndexNumber ?? 1) > 0 && e.SeriesId != Guid.Empty)
        .OrderBy(e => e.Id)
        .ToList();

        var movies = allMovies.Select(ToProgramItem).ToList();
        var localTrailers = new List<LocalTrailer>();
        foreach (var (movie, item) in allMovies.Zip(movies).Take(120))
        {
            foreach (var trailer in movie.GetExtras([ExtraType.Trailer]))
            {
                // Without a known length it would be cut or leave a gap
                if (trailer?.RunTimeTicks is not > 0) continue;
                localTrailers.Add(new LocalTrailer(trailer.Id, movie.Id, item.Title, trailer.RunTimeTicks.Value, IsKidsSafe(item)));
            }
        }

        var episodes = allEpisodes.Select(e =>
        {
            seriesMap.TryGetValue(e.SeriesId, out var s);
            return ToProgramItem(e, s);
        }).ToList();

        var all = new List<ProgramItem>(movies.Count + episodes.Count);
        all.AddRange(movies);
        all.AddRange(episodes);

        // Index each series' episodes and seasons once for the sequential season arcs
        var seriesEpisodes = episodes
            .GroupBy(e => e.SeriesId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(e => e.SeasonNumber).ThenBy(e => e.EpisodeNumber).ToList());

        // Each list is already ordered by season, then episode, so the season groups come out
        // in ascending order with their episodes in order.
        var seriesSeasons = seriesEpisodes.ToDictionary(
            kv => kv.Key,
            kv => kv.Value
                .GroupBy(e => e.SeasonNumber)
                .Select(sg => sg.ToList())
                .ToList());

        var maxChannels = settings.MaxChannels;
        var channelOverrides = ParseChannelOverrides(settings.ChannelOverrides);
        var channels = new List<VirtualChannel>();

        VirtualChannel? MakeCh(
            int num, string callSign, string name, string category, string color,
            List<ProgramItem> pool,
            bool isKids = false,
            bool isPremium = false,
            bool doubleRuns = false,
            DaypartFlipKind daypartFlip = DaypartFlipKind.None,
            List<ProgramItem>? nightPool = null,
            int minItems = 1)
        {
            string? nightCallSign = null;
            string? nightName = null;
            string? lateNightCallSign = null;
            string? lateNightName = null;
            string[] effectiveStudios = [];
            var effectivePool = pool;
            List<ProgramItem> lateNightPool = [];

            if (channelOverrides.TryGetValue(num, out var ov))
            {
                if (!string.IsNullOrWhiteSpace(ov.CallSign)) callSign = ov.CallSign.Trim();
                if (!string.IsNullOrWhiteSpace(ov.Name)) name = ov.Name.Trim();
                if (!string.IsNullOrWhiteSpace(ov.BadgeColor)) color = ov.BadgeColor.Trim();
                if (!string.IsNullOrWhiteSpace(ov.NightCallSign)) nightCallSign = ov.NightCallSign.Trim();
                if (!string.IsNullOrWhiteSpace(ov.NightName)) nightName = ov.NightName.Trim();
                if (!string.IsNullOrWhiteSpace(ov.LateNightCallSign)) lateNightCallSign = ov.LateNightCallSign.Trim();
                if (!string.IsNullOrWhiteSpace(ov.LateNightName)) lateNightName = ov.LateNightName.Trim();
                if (ov.PreferredStudios is { Length: > 0 })
                {
                    effectiveStudios = ov.PreferredStudios.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToArray();
                    if (effectiveStudios.Length > 0)
                    {
                        // Prefer the studio-matched pool when large enough, otherwise keep the channel's genre pool
                        var studioStrict = all.Where(x => HasStudio(x, effectiveStudios) && (!isKids || !IsHardAdult(x))).ToList();
                        effectivePool = studioStrict.Count >= 3 ? studioStrict : (effectivePool.Count > 0 ? effectivePool : studioStrict);
                    }
                }

                // The channels for a single show stay with it
                if (num < SeriesChannelsFrom)
                {
                    if (ov.Only is not null) nightPool = effectivePool = all.Where(x => FitsAny(x, ov.Only) && (!isKids || !IsHardAdult(x))).ToList();
                    if (ov.NightOnly is not null) nightPool = all.Where(x => FitsAny(x, ov.NightOnly)).ToList();
                    if (ov.LateNightOnly is not null) lateNightPool = all.Where(x => FitsAny(x, ov.LateNightOnly)).ToList();
                    if (ov.Not is not null)
                    {
                        effectivePool = effectivePool.Where(x => !FitsAny(x, ov.Not)).ToList();
                        nightPool = nightPool?.Where(x => !FitsAny(x, ov.Not)).ToList();
                        lateNightPool = lateNightPool.Where(x => !FitsAny(x, ov.Not)).ToList();
                    }
                }
            }

            if (effectivePool.Count < minItems) return null;

            return new VirtualChannel
            {
                Id = $"ch-{num}",
                Number = num,
                CallSign = callSign,
                Name = name,
                NightCallSign = nightCallSign,
                NightName = nightName,
                LateNightCallSign = lateNightCallSign,
                LateNightName = lateNightName,
                Category = category,
                BadgeColor = color,
                Pool = effectivePool,
                NightPool = nightPool is { Count: > 0 } ? nightPool : effectivePool,
                LateNightPool = lateNightPool,
                PreferredStudios = effectiveStudios,
                IsKids = isKids,
                IsPremium = isPremium,
                PreferDoubleRuns = doubleRuns,
                DaypartFlip = daypartFlip
            };
        }

        void AddCh(
            int num, string callSign, string name, string category, string color,
            List<ProgramItem> pool,
            bool isKids = false,
            bool isPremium = false,
            bool doubleRuns = false,
            DaypartFlipKind daypartFlip = DaypartFlipKind.None,
            List<ProgramItem>? nightPool = null,
            int minItems = 1)
        {
            if (channels.Count < maxChannels
                && MakeCh(num, callSign, name, category, color, pool, isKids, isPremium, doubleRuns, daypartFlip, nightPool, minItems) is { } channel)
            {
                channels.Add(channel);
            }
        }

        static bool FitsAny(ProgramItem item, ShowRule?[] rules) => rules.Any(rule => rule?.Fits(item) == true);

        var kidsStrict = all.Where(IsKidsSafe).ToList();
        var preschoolPool = all.Where(x => x.OfficialRating is "TV-Y" or "G" or "TV-G").ToList();
        var animAll = all.Where(x => HasGenre(x, "Animation", "Anime")).ToList();
        var animKids = animAll.Where(x => !IsHardAdult(x)).ToList();
        var adultAnim = animAll.Where(x => IsHardAdult(x) || x.OfficialRating is "TV-14" or "PG-13" || x.IsAnime).ToList();
        var animePool = all.Where(x => x.IsAnime).ToList();
        var comedyEps = FilterGenres(episodes, "Comedy");
        var comedyAll = FilterGenres(all, "Comedy");
        var sitcomEps = comedyEps.Where(x => x.RuntimeTicks <= TimeSpan.FromMinutes(35).Ticks).ToList();
        var docStrict = all.Where(x => HasGenre(x, "Documentary", "History", "Biography", "War") && !HasGenre(x, "Science Fiction", "Fantasy")).ToList();

        // =====================================================================
        // Classic Broadcast Channels (2 - 13)
        // =====================================================================
        // Channels 2 and 4 share one pool (same genre set; pools are never modified after this point)
        var crimeComedyDramaEps = episodes.Where(x => HasGenre(x, "Crime", "Comedy", "Drama") && !IsHardAdult(x)).ToList();
        AddCh(2, "WNET", "Metro 2 HD", "Broadcast", "#38bdf8",
            crimeComedyDramaEps,
            doubleRuns: true, minItems: 2);

        AddCh(4, "KTV4", "Channel 4 HD", "Broadcast", "#facc15",
            crimeComedyDramaEps,
            doubleRuns: true, minItems: 2);

        AddCh(5, "CITY", "City 5 HD", "Broadcast", "#60a5fa",
            episodes.Where(x => HasGenre(x, "Comedy", "Animation", "Crime", "Drama") && !IsHardAdult(x)).ToList(),
            doubleRuns: true, minItems: 2);

        AddCh(7, "PRME", "Prime 7 HD", "Broadcast", "#e2e8f0",
            episodes.Where(x => HasGenre(x, "Drama", "Comedy", "Family", "Mystery") && !IsHardAdult(x)).ToList(),
            doubleRuns: true, minItems: 2);

        AddCh(11, "PULS", "Pulse 11 HD", "Broadcast", "#4ade80",
            episodes.Where(x => HasGenre(x, "Sci-Fi & Fantasy", "Science Fiction", "Fantasy", "Action & Adventure", "Drama") && !IsHardAdult(x)).ToList(),
            minItems: 2);

        AddCh(13, "PUB", "Public TV HD", "Broadcast", "#93c5fd",
            docStrict.Count > 0 ? docStrict : FilterGenres(all, "Documentary", "History"),
            minItems: 2);

        // =====================================================================
        // Seasonal Pop-Up Channel (Ch 239)
        // =====================================================================
        if (settings.SeasonalProgramming && all.Count > 0 && channels.Count < maxChannels)
        {
            // One version per season: which one airs follows from the broadcast day, not from when the catalog was built
            var seasons = SeasonInfo.All.ToDictionary(season => season.Flag, season =>
            {
                var seasonalExact = all.Where(x => (x.SeasonFlags & season.Flag) != 0).ToList();
                return MakeCh(SeasonalChannelNumber, season.CallSign, season.ChannelName, "Seasonal", season.Color,
                    seasonalExact.Count >= 3 ? seasonalExact : BuildSeasonalFallbackPool(all, season),
                    isKids: season.Flag == SeasonFlags.Holiday,
                    doubleRuns: true);
            });
            // The overrides can leave a season without shows
            if (seasons.Values.All(version => version is not null))
            {
                channels.Add(new VirtualChannel { Id = $"ch-{SeasonalChannelNumber}", Number = SeasonalChannelNumber, Seasons = seasons! });
            }
        }

        // =====================================================================
        // Basic Cable & Genre Lineup (237 - 285)
        // =====================================================================
        AddCh(237, "LIFE", "Lifestyle HD", "Entertainment", "#38bdf8",
            FilterGenres(all, "Reality", "Comedy", "Romance"), minItems: 3);

        AddCh(241, "ACTN", "Action Zone HD", "Entertainment", "#f59e0b",
            all.Where(x => HasGenre(x, "Action", "Action & Adventure", "Crime", "Thriller", "War") && !x.IsKidsFriendly).ToList(),
            minItems: 3);

        AddCh(242, "CRME", "Crime & Drama HD", "Entertainment", "#38bdf8",
            all.Where(x => HasGenre(x, "Crime", "Mystery", "Action", "Drama") && !x.IsKidsFriendly).ToList(),
            minItems: 2);

        AddCh(244, "SCFI", "Sci-Fi Zone HD", "Sci-Fi", "#a855f7",
            all.Where(x => HasGenre(x, "Science Fiction", "Sci-Fi", "Sci-Fi & Fantasy", "Fantasy") && !x.IsKidsFriendly).ToList(),
            minItems: 2);

        AddCh(245, "THRL", "Thrill TV HD", "Entertainment", "#f97316",
            all.Where(x => HasGenre(x, "Action", "Adventure", "Crime", "Thriller") && !x.IsKidsFriendly).ToList(),
            minItems: 2);

        AddCh(246, "REAL", "Unscripted HD", "Comedy", "#a3e635",
            FilterGenres(all, "Reality", "Comedy"), doubleRuns: true, minItems: 3);

        var sitcomPool = sitcomEps.Count >= 4 ? sitcomEps.Concat(FilterGenres(movies, "Comedy")).ToList() : comedyAll;
        AddCh(247, "SITM", "Sitcom Central HD", "Comedy", "#06b6d4",
            sitcomPool, doubleRuns: true, minItems: 2);

        AddCh(248, "EDGE", "Edge TV HD", "Entertainment", "#e2e8f0",
            all.Where(x => HasGenre(x, "Crime", "Drama", "Thriller", "Action") && !x.IsKidsFriendly).ToList(),
            minItems: 2);

        var comedyAdultPool = comedyAll.Where(x => !x.IsKidsFriendly).ToList();
        AddCh(249, "LAFF", "Comedy Vault HD", "Comedy", "#facc15",
            comedyAdultPool.Count > 0 ? comedyAdultPool : comedyAll,
            doubleRuns: true, minItems: 2);

        var edge2Pool = all.Where(x => HasGenre(x, "Comedy", "Animation", "Action") && !x.IsKidsFriendly).ToList();
        AddCh(252, "EDG2", "Edge 2 HD", "Comedy", "#94a3b8",
            edge2Pool.Count > 0 ? edge2Pool : comedyAll,
            doubleRuns: true, minItems: 2);

        AddCh(254, "PRST", "Prestige Drama HD", "Drama", "#eab308",
            all.Where(x => HasGenre(x, "Drama", "Crime", "Western", "Horror", "Thriller") && !x.IsKidsFriendly).ToList(),
            minItems: 2);

        var classicPool = movies.Where(m => (m.Year ?? 2020) <= 2005).ToList();
        if (classicPool.Count == 0) classicPool = movies.Where(m => (m.Year ?? 2020) <= 2012).ToList();
        AddCh(256, "CLSC", "Classic Cinema", "Movies", "#f59e0b", classicPool, minItems: 1);

        var modernMoviesPool = movies.Where(m => (m.Year ?? 2000) >= 2005 && HasGenre(m, "Action", "Comedy", "Thriller", "Science Fiction", "Drama")).ToList();
        AddCh(258, "MOVX", "Modern Movies HD", "Movies", "#cbd5e1", modernMoviesPool, minItems: 3);

        AddCh(264, "WDRM", "World Drama HD", "Entertainment", "#ef4444",
            FilterGenres(episodes, "Science Fiction", "Mystery", "Crime", "Drama"),
            minItems: 3);

        AddCh(265, "CASE", "Case Files HD", "Crime & Docs", "#3b82f6",
            all.Where(x => HasGenre(x, "Crime", "Mystery", "Documentary") && !x.IsKidsFriendly).ToList(),
            minItems: 2);

        var histPool = FilterGenres(all, "History", "War", "Biography");
        AddCh(269, "HIST", "History Vault HD", "Crime & Docs", "#d97706",
            histPool.Count > 0 ? histPool : docStrict, minItems: 2);

        AddCh(276, "WRLD", "Wild & World HD", "Crime & Docs", "#facc15",
            FilterGenres(all, "Documentary"), minItems: 2);

        AddCh(278, "EXPL", "Explore HD", "Crime & Docs", "#0284c7",
            FilterGenres(all, "Documentary", "History", "Biography"), minItems: 2);

        AddCh(285, "MYST", "Mystery Files HD", "Crime & Docs", "#ef4444",
            all.Where(x => HasGenre(x, "Crime", "Mystery", "Thriller") && !x.IsKidsFriendly && !HasGenre(x, "Animation")).ToList(),
            minItems: 2);

        // =====================================================================
        // Kids, Animation & Anime Channels (288 - 308)
        // =====================================================================
        // TV-Y, G and TV-G items are never hard-adult, so preschoolPool needs no further filter
        AddCh(288, "EDUC", "Kids Learn HD", "Kids & Cartoons", "#4ade80",
            preschoolPool.Count > 0 ? preschoolPool : kidsStrict,
            isKids: true, doubleRuns: true, minItems: 1);

        AddCh(290, "KIDS", "Kids Family HD", "Kids & Cartoons", "#60a5fa",
            kidsStrict, isKids: true, doubleRuns: true, minItems: 2);

        var kidsActionPool = animKids.Where(x => HasGenre(x, "Action", "Adventure", "Action & Adventure", "Science Fiction", "Fantasy")).ToList();
        AddCh(292, "KACT", "Kids Action HD", "Kids & Cartoons", "#84cc16",
            kidsActionPool.Count >= 3 ? kidsActionPool : animKids,
            isKids: true, doubleRuns: true, minItems: 2);

        var littleStarsPool = kidsStrict.Where(x => x.OfficialRating is "TV-Y" or "TV-Y7" or "G" or "TV-G").ToList();
        AddCh(294, "JR", "Little Stars HD", "Kids & Cartoons", "#f472b6",
            littleStarsPool, isKids: true, minItems: 1);

        // 296: Toon Box HD (6 AM - 8 PM: Kids Animation) -> Late Night HD / Midnight Anime (8 PM - 6 AM)
        var lateNightPool = adultAnim.Count > 0 ? adultAnim : animAll;
        AddCh(296, "TOON", "Toon Box HD", "Kids & Cartoons", "#22d3ee",
            animKids.Count > 0 ? animKids : kidsStrict,
            isKids: true, doubleRuns: true,
            daypartFlip: DaypartFlipKind.ToonLateNight,
            nightPool: lateNightPool, minItems: 1);

        var retroToonPool = animKids.Where(x => (x.Year ?? 2020) <= 2012).ToList();
        AddCh(298, "RTON", "Retro Toons", "Kids & Cartoons", "#38bdf8",
            retroToonPool.Count > 0 ? retroToonPool : animKids,
            isKids: true, doubleRuns: true, minItems: 2);

        // 299: Fun House HD (6 AM - 8 PM: Kids & Family) -> Retro Nite HD (8 PM - 6 AM: classic/family sitcoms)
        var retroNitePool = sitcomEps.Where(x => !IsHardAdult(x)).ToList();
        if (retroNitePool.Count < 3) retroNitePool = comedyEps.Count > 0 ? comedyEps : comedyAll;
        AddCh(299, "FUN", "Fun House HD", "Kids & Cartoons", "#fb923c",
            kidsStrict,
            isKids: true, doubleRuns: true,
            daypartFlip: DaypartFlipKind.KidsRetroNite,
            nightPool: retroNitePool, minItems: 1);

        // Every TV-Y, G and TV-G item is kids-friendly and not hard-adult, so filtering kidsStrict
        // by those ratings gives exactly preschoolPool
        AddCh(301, "TOTS", "Tots TV", "Kids & Cartoons", "#fb7185",
            preschoolPool, isKids: true, minItems: 1);

        AddCh(302, "TBOX", "Toon Mania", "Kids & Cartoons", "#f97316",
            animKids, isKids: true, doubleRuns: true, minItems: 2);

        var teenPool = episodes.Where(x => !IsHardAdult(x)
            && HasGenre(x, "Comedy", "Family", "Drama")
            && x.OfficialRating is "TV-G" or "TV-PG" or "TV-14" or "TV-Y7").ToList();
        AddCh(303, "TEEN", "Teen TV", "Kids & Cartoons", "#c084fc",
            teenPool, isKids: true, doubleRuns: true, minItems: 3);

        var retroTvPool = sitcomEps.Where(x => (x.Year ?? 2020) <= 2012 && !IsHardAdult(x)).ToList();
        if (retroTvPool.Count < 3) retroTvPool = sitcomEps;
        AddCh(304, "RTRV", "Retro TV", "Comedy", "#fbbf24",
            retroTvPool, doubleRuns: true, minItems: 2);

        AddCh(308, "ANIM", "Anime Zone HD", "Kids & Cartoons", "#f43f5e",
            animePool, doubleRuns: true, minItems: 2);

        // =====================================================================
        // Family, Holiday & Music Cable (311 - 335)
        // =====================================================================
        var familyNightsPool = all.Where(x => !IsHardAdult(x) && (HasGenre(x, "Family", "Fantasy", "Romance", "Comedy") || (x.SeasonFlags & (SeasonFlags.Holiday | SeasonFlags.Halloween)) != 0)).ToList();
        AddCh(311, "FAM", "Family Nights HD", "Entertainment", "#c084fc",
            familyNightsPool, minItems: 2);

        var cozyPool = all.Where(x => !IsHardAdult(x) && (HasGenre(x, "Romance", "Family") || (x.SeasonFlags & SeasonFlags.Holiday) != 0)).ToList();
        AddCh(312, "COZY", "Cozy Cinema HD", "Entertainment", "#a78bfa",
            cozyPool, minItems: 2);

        AddCh(331, "MUSC", "Music & Pop HD", "Entertainment", "#f43f5e",
            FilterGenres(all, "Music", "Comedy", "Reality"), minItems: 3);

        AddCh(335, "VIBE", "Classic Music HD", "Entertainment", "#ec4899",
            FilterGenres(all, "Music", "Comedy", "Biography", "Documentary"), minItems: 3);

        // =====================================================================
        // Movie Channels (501 - 560): 501 - 545 are premium (no mid-movie breaks);
        // 555, 557 and 560 are regular channels with mid-roll breaks
        // =====================================================================
        // A series goes by its average, so that a weaker episode doesn't leave a gap in the story
        var seriesRatings = episodes.Where(e => e.CommunityRating is not null).GroupBy(e => e.SeriesId)
            .ToDictionary(g => g.Key, g => g.Average(e => e.CommunityRating!.Value));
        float RatingOf(ProgramItem x) => x.IsEpisode ? seriesRatings.GetValueOrDefault(x.SeriesId) : x.CommunityRating ?? 0;

        var primePool = all.Where(x => RatingOf(x) >= 7.6f).ToList();
        AddCh(501, "CINE", "Cinema Prime HD", "Premium", "#ffffff",
            primePool.Count > 0 ? primePool : all, isPremium: true);

        AddCh(502, "CIN2", "Cinema Prime 2 HD", "Premium", "#cbd5e1",
            all.Where(x => RatingOf(x) >= 7.2f).ToList(),
            isPremium: true, minItems: 2);

        AddCh(515, "MAXM", "Cinema Action HD", "Premium", "#38bdf8",
            FilterGenres(movies, "Action", "Thriller", "Science Fiction", "Crime"),
            isPremium: true, minItems: 1);

        AddCh(525, "STAR", "Starlight HD", "Premium", "#22c55e",
            FilterGenres(movies, "Action", "Adventure", "Science Fiction", "Fantasy"),
            isPremium: true, minItems: 1);

        var vaultPool = movies.Where(m => (m.Year ?? 2020) is >= 1980 and <= 2012).ToList();
        AddCh(535, "ENCR", "Vault Classics HD", "Premium", "#fb923c",
            vaultPool.Count >= 2 ? vaultPool : movies,
            isPremium: true, minItems: 2);

        AddCh(545, "SHOW", "Showcase HD", "Premium", "#ef4444",
            all.Where(x => HasGenre(x, "Drama", "Crime", "Thriller", "Comedy") && !x.IsKidsFriendly).ToList(),
            isPremium: true, minItems: 2);

        AddCh(555, "INDE", "Indie Film HD", "Movies", "#a3e635",
            movies.Where(m => (m.CommunityRating ?? 0) >= 7.3f || HasGenre(m, "Comedy", "Drama", "Thriller", "Mystery")).ToList(),
            minItems: 1);

        AddCh(557, "FEST", "Festival Film HD", "Movies", "#f97316",
            movies.Where(m => HasGenre(m, "Drama", "Crime", "Mystery", "Biography") && (m.CommunityRating ?? 0) >= 7.0f).ToList(),
            minItems: 3);

        AddCh(560, "FRGT", "Fright Night HD", "Sci-Fi", "#dc2626",
            all.Where(x => HasGenre(x, "Horror", "Thriller", "Mystery") && !x.IsKidsFriendly).ToList(),
            minItems: 1);

        AddCh(599, "WILD", "Wild Card Shuffle", "Variety", "#ec4899", all);

        // =====================================================================
        // Dedicated 24/7 Series Channels (601+)
        // =====================================================================
        var bySeries = episodes
            .GroupBy(e => e.SeriesId)
            .OrderByDescending(g => g.Count())
            .ThenByDescending(g => g.First().CommunityRating ?? 0)
            .ToList();

        var chNum = SeriesChannelsFrom + 1;
        foreach (var grp in bySeries)
        {
            if (channels.Count >= maxChannels) break;
            // Same episodes in the same season/episode order as this group sorted again
            var eps = seriesEpisodes[grp.Key];
            var showName = eps[0].Title;
            var isShowKids = eps[0].IsKidsFriendly || (HasGenre(eps[0], "Animation") && !IsHardAdult(eps[0]));
            AddCh(chNum++, MakeCallSign(showName), $"{showName} 24/7", "24/7 Shows", "#38bdf8", eps,
                isKids: isShowKids, doubleRuns: true);
        }

        return new ChannelCatalog
        {
            Channels = channels.OrderBy(c => c.Number).ToList(),
            Items = all.ToDictionary(p => p.Id),
            SeriesSeasons = seriesSeasons,
            Clips = clips,
            Trailers = localTrailers,
            MadeWith = settings.ToString()
        };
    }

    private static bool IsKidsSafe(ProgramItem item) => item.IsKidsFriendly && !IsHardAdult(item);

    private static List<ProgramItem> FilterGenres(List<ProgramItem> items, params string[] genres)
        => items.Where(i => HasGenre(i, genres)).ToList();

    private static string MakeCallSign(string name)
    {
        var words = name.Split([' ', ':', '-', '_'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return "TV";
        if (words.Length == 1)
        {
            var clean = new string(words[0].Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
            return clean.Length <= 4 ? clean : clean[..4];
        }

        var initials = new string(words.Select(w => char.ToUpperInvariant(w[0])).Where(char.IsLetterOrDigit).Take(4).ToArray());
        return initials.Length >= 2 ? initials : name[..Math.Min(4, name.Length)].ToUpperInvariant();
    }

    private static ProgramItem ToProgramItem(Movie m)
    {
        var rating = m.OfficialRating ?? string.Empty;
        var genres = SplitGenres(m.Genres);
        var studios = m.Studios?.ToList() ?? [];
        var isKids = rating is "G" or "PG" or "TV-Y" or "TV-Y7" or "TV-G"
            || (genres.Any(g => g.Equals("Family", StringComparison.OrdinalIgnoreCase)) && !rating.Equals("R", StringComparison.OrdinalIgnoreCase));
        var isAnime = genres.Any(g => g.Equals("Anime", StringComparison.OrdinalIgnoreCase))
            || (genres.Any(g => g.Equals("Animation", StringComparison.OrdinalIgnoreCase))
                && AnimeHint.IsMatch($"{m.Name} {string.Join(' ', studios)} {string.Join(' ', m.Tags ?? [])}"));

        return new ProgramItem
        {
            Id = m.Id,
            SeriesId = Guid.Empty,
            IsEpisode = false,
            Title = m.Name ?? "Untitled",
            EpisodeTitle = string.Empty,
            EpisodeCode = string.Empty,
            Overview = m.Overview ?? string.Empty,
            Year = m.ProductionYear,
            OfficialRating = rating,
            CommunityRating = m.CommunityRating,
            Genres = genres,
            Studios = studios,
            IsKidsFriendly = isKids,
            IsAnime = isAnime,
            SeasonFlags = ComputeSeasonFlags(m.Name, m.Overview, genres, m.Tags) | HolidayFlags(m, m.Name, genres),
            RuntimeTicks = Math.Max(MinRuntimeTicks, m.RunTimeTicks.GetValueOrDefault())
        };
    }

    private static ProgramItem ToProgramItem(Episode e, Series? parent)
    {
        var sNum = e.ParentIndexNumber ?? 1;
        var eNum = e.IndexNumber ?? 1;
        var rating = !string.IsNullOrWhiteSpace(e.OfficialRating) ? e.OfficialRating : (parent?.OfficialRating ?? string.Empty);
        var genres = SplitGenres(parent?.Genres?.Length > 0 ? parent.Genres : e.Genres);
        var studios = (parent?.Studios?.Length > 0 ? parent.Studios : e.Studios)?.ToList() ?? [];
        var isKids = rating is "TV-Y" or "TV-Y7" or "TV-G" or "G" or "PG"
            || (genres.Any(g => g.Equals("Family", StringComparison.OrdinalIgnoreCase)) && !rating.Equals("TV-MA", StringComparison.OrdinalIgnoreCase));
        var overview = !string.IsNullOrWhiteSpace(e.Overview) ? e.Overview : (parent?.Overview ?? string.Empty);
        var title = parent?.Name ?? e.SeriesName ?? e.Name ?? "Series";
        var epTitle = e.Name ?? $"Episode {eNum}";
        var tags = parent?.Tags ?? e.Tags;
        var isAnime = genres.Any(g => g.Equals("Anime", StringComparison.OrdinalIgnoreCase))
            || (genres.Any(g => g.Equals("Animation", StringComparison.OrdinalIgnoreCase))
                && AnimeHint.IsMatch($"{title} {string.Join(' ', studios)} {string.Join(' ', tags ?? [])}"));

        return new ProgramItem
        {
            Id = e.Id,
            SeriesId = e.SeriesId,
            IsEpisode = true,
            SeasonNumber = sNum,
            EpisodeNumber = eNum,
            Title = title,
            EpisodeTitle = epTitle,
            EpisodeCode = $"S{sNum}:E{eNum}",
            Overview = overview,
            Year = e.ProductionYear ?? parent?.ProductionYear,
            OfficialRating = rating,
            CommunityRating = e.CommunityRating ?? parent?.CommunityRating,
            Genres = genres,
            Studios = studios,
            IsKidsFriendly = isKids,
            IsAnime = isAnime,
            // One Christmas episode doesn't make it a Christmas series, so only what the episode itself has counts
            SeasonFlags = ComputeSeasonFlags($"{title} {epTitle}", overview, genres, tags) | HolidayFlags(e, $"{title} {epTitle}", genres),
            RuntimeTicks = Math.Max(MinRuntimeTicks, e.RunTimeTicks.GetValueOrDefault())
        };
    }

    private static SeasonFlags ComputeSeasonFlags(string? title, string? overview, List<string> genres, string[]? tags)
    {
        var flags = SeasonFlags.None;
        var text = $"{title} {overview} {(tags is { Length: > 0 } ? string.Join(' ', tags) : string.Empty)}";

        if (HalloweenHint.IsMatch(text) || genres.Any(g => g.Equals("Horror", StringComparison.OrdinalIgnoreCase))) flags |= SeasonFlags.Halloween | SeasonFlags.Autumn;
        if (AutumnHint.IsMatch(text) || genres.Any(g => g.Equals("Mystery", StringComparison.OrdinalIgnoreCase))) flags |= SeasonFlags.Autumn;
        if (SpringHint.IsMatch(text) || genres.Any(g => g.Equals("Romance", StringComparison.OrdinalIgnoreCase) || g.Equals("Family", StringComparison.OrdinalIgnoreCase))) flags |= SeasonFlags.Spring;
        if (SummerHint.IsMatch(text) || genres.Any(g => g.Equals("Action", StringComparison.OrdinalIgnoreCase) || g.Equals("Adventure", StringComparison.OrdinalIgnoreCase))) flags |= SeasonFlags.Summer;
        if (WinterHint.IsMatch(text)) flags |= SeasonFlags.Winter;

        return flags;
    }

    // Horror stays with Halloween, even at Christmas
    private static SeasonFlags HolidayFlags(BaseItem item, string? title, List<string> genres)
    {
        var text = $"{title} {item.Overview}";
        var isHoliday = (HolidayHint.IsMatch($"{text} {string.Join(' ', item.Tags ?? [])}") || NewYearHint.IsMatch(text))
            && !genres.Exists(g => g.Equals("Horror", StringComparison.OrdinalIgnoreCase));
        return isHoliday ? SeasonFlags.Holiday | SeasonFlags.Winter : SeasonFlags.None;
    }

    private static List<ProgramItem> BuildSeasonalFallbackPool(List<ProgramItem> all, SeasonInfo season)
    {
        var pool = season.Flag switch
        {
            SeasonFlags.Holiday => all.Where(x => (x.SeasonFlags & (SeasonFlags.Holiday | SeasonFlags.Winter)) != 0 || x.IsKidsFriendly || HasGenre(x, "Family", "Comedy", "Fantasy", "Drama")).ToList(),
            SeasonFlags.Halloween => all.Where(x => (x.SeasonFlags & SeasonFlags.Halloween) != 0 || HasGenre(x, "Horror", "Thriller", "Mystery", "Sci-Fi", "Science Fiction")).ToList(),
            SeasonFlags.Autumn => all.Where(x => (x.SeasonFlags & SeasonFlags.Autumn) != 0 || HasGenre(x, "Mystery", "Drama", "Fantasy", "Crime", "Family")).ToList(),
            SeasonFlags.Spring => all.Where(x => (x.SeasonFlags & SeasonFlags.Spring) != 0 || HasGenre(x, "Romance", "Comedy", "Adventure", "Family", "Animation")).ToList(),
            SeasonFlags.Summer => all.Where(x => (x.SeasonFlags & SeasonFlags.Summer) != 0 || HasGenre(x, "Action", "Adventure", "Science Fiction", "Comedy")).ToList(),
            _ => all.Where(x => (x.SeasonFlags & SeasonFlags.Winter) != 0 || (x.CommunityRating ?? 0) >= 7.5f || HasGenre(x, "Drama", "Thriller", "Sci-Fi")).ToList()
        };
        return pool.Count > 0 ? pool : all;
    }

    private static List<object> FormatGuidePrograms(
        IEnumerable<ScheduledProgram> scheduled, DateTime windowStart, DateTime windowEnd, DateTime utcNow)
    {
        var programs = new List<object>();
        foreach (var program in scheduled)
        {
            var start = program.StartUtc < windowStart ? windowStart : program.StartUtc;
            var end = program.EndUtc > windowEnd ? windowEnd : program.EndUtc;

            // A show that ended just after the window started is only a sliver at the left edge
            if (start == windowStart && end <= utcNow && (end - start).TotalSeconds < 90) continue;

            programs.Add(new
            {
                title = program.Title,
                episodeCode = program.EpisodeCode,
                startUtc = program.StartUtc.ToString("O"),
                clampedStartUtc = start.ToString("O"),
                clampedEndUtc = end.ToString("O")
            });

            if (programs.Count >= MaxGuideProgramsPerChannel) break;
        }

        return programs;
    }

    private static object FormatSegmentSummary(ScheduleSegment seg, DateTime utcNow)
    {
        var dur = Math.Max(1, (seg.ProgramEndUtc - seg.ProgramStartUtc).TotalSeconds);
        var pct = Math.Clamp((utcNow - seg.ProgramStartUtc).TotalSeconds / dur * 100.0, 0, 100);
        return new
        {
            isCommercial = seg.IsCommercial,
            title = seg.Title,
            episodeTitle = seg.EpisodeTitle,
            episodeCode = seg.EpisodeCode,
            overview = seg.Overview,
            year = seg.Year,
            officialRating = seg.OfficialRating,
            communityRating = seg.CommunityRating,
            startUtc = seg.ProgramStartUtc.ToString("O"),
            endUtc = seg.ProgramEndUtc.ToString("O"),
            progressPct = Math.Round(pct, 1)
        };
    }

    private sealed class ChannelOverride
    {
        public string? CallSign { get; set; }
        public string? Name { get; set; }
        public string? NightCallSign { get; set; }
        public string? NightName { get; set; }
        public string? LateNightCallSign { get; set; }
        public string? LateNightName { get; set; }
        public string? BadgeColor { get; set; }
        public string[]? PreferredStudios { get; set; }

        /// <summary>The shows the channel picks from, instead of its own choice: those that fit one of the rules.</summary>
        public ShowRule?[]? Only { get; set; }

        /// <summary>The same for the night half of channels 296 and 299.</summary>
        public ShowRule?[]? NightOnly { get; set; }

        /// <summary>The same for the late block of channel 296.</summary>
        public ShowRule?[]? LateNightOnly { get; set; }

        /// <summary>Shows the channel never airs.</summary>
        public ShowRule?[]? Not { get; set; }
    }

    public sealed class CommercialClip
    {
        public int Index { get; init; }
        public string FilePath { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public double DurationSec { get; init; }
    }
}
