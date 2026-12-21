using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.StreamUI.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.StreamUI.Services;

/// <summary>
/// Retro satellite TV broadcast scheduler.
/// Features:
/// - Themed satellite lineup (Broadcast, Entertainment, Comedy, Sci-Fi, Crime &amp; Docs,
///   Kids &amp; Cartoons with daytime-to-nighttime flips, Premium cinema without mid-movie breaks, Seasonal Ch 239, and 24/7 Shows)
/// - Optional JSON channel overrides in Dashboard settings so admins can customize callsigns, names, and studio affinities
/// - Broadcast days run from 6:00 AM to 6:00 AM server-local time; each day starts at 6:00 AM even when the
///   previous day's last program runs past it
/// - Evenly distributed mid-episode &amp; mid-movie commercial breaks, with program slots ending on :00/:30
/// - Cross-channel de-duplication within a broadcast day: channels avoid airing the same movie or episode at the
///   same time (the last-resort pick tier allows it when every pool item is busy)
/// - Kids vs General commercial pools; ads on and ads off are separate day plans with different line-ups
/// - Daily seeded randomization &amp; seasonal/holiday programming boosts.
/// </summary>
public class BroadcastScheduleService
{
    // Shown in the guide's season banner; also boosted by the seasonal weighting
    private const int SeasonalChannelNumber = 239;

    // Dedicated 24/7 series channels are numbered from here on (the first one is 601)
    private const int SeriesChannelsFrom = 600;

    // Videos at or below this bitrate may be stream-copied; above it they are transcoded with a bitrate cap
    private const int RemuxBitrateCap = 5_000_000;

    private static readonly string[] SupportedCommercialExtensions = [".mp4", ".m4v", ".webm", ".mov"];
    private static readonly JsonSerializerOptions OverrideJsonOptions = new() { PropertyNameCaseInsensitive = true };

    private static readonly Regex KidsCommercialHint = new(
        @"cartoon|animation|toy|toys|cereal|kids|junior|preschool|family|plush|playset|board\s*game",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex HolidayHint = new(
        @"christmas|xmas|santa\b|claus|\belf\b|scrooge|nutcracker|jingle|mistletoe|north pole|reindeer|\bnoel\b|holiday|festive|winter wonderland|stocking|sleigh|new year",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex HalloweenHint = new(
        @"halloween|pumpkin|ghost|haunted|witch|vampire|zombie|monster|spooky|nightmare|frankenstein|dracula|trick or treat|slasher|werewolf|october",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AutumnHint = new(
        @"autumn|thanksgiving|turkey|harvest|november|october|september|football|boarding school|cozy|small town|new england|back to school",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SpringHint = new(
        @"spring|easter|bloom|garden|flower|april|may\b|baseball|wedding|blossom|renewal|bunny|st\.?\s*patrick",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SummerHint = new(
        @"summer|vacation|beach|camp\b|island|road trip|pool|surf|tropical|july|august|heatwave|amusement park|waterpark|fourth of july",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex WinterHint = new(
        @"winter|snow|blizzard|arctic|alaska|ice\b|january|february|valentine|ski\b|avalanche|cold|frost",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AnimeHint = new(
        @"anime|shonen|seinen|isekai|mecha|shojo|josei|\bova\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly ILibraryManager _libraryManager;
    private readonly object _cacheLock = new();
    private DateTime _catalogCachedAt = DateTime.MinValue;
    private List<VirtualChannel> _cachedChannels = [];
    private Dictionary<Guid, List<List<ProgramItem>>> _seriesSeasonsMap = new();
    private List<LocalTrailerRef> _cachedLocalTrailers = [];
    private List<CommercialClip> _allCommercials = [];
    private List<CommercialClip> _generalCommercials = [];
    private List<CommercialClip> _kidsCommercials = [];
    private string _cachedCommercialFolder = string.Empty;
    private string _cachedChannelOverrides = string.Empty;
    private readonly ConcurrentDictionary<string, Lazy<DayBroadcastPlan>> _dayPlanCache = new();

    public BroadcastScheduleService(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    public CommercialClip? GetCommercialByIndex(int index)
    {
        EnsureCatalogFresh();
        List<CommercialClip> commercials;
        lock (_cacheLock)
        {
            commercials = _allCommercials;
        }
        if (index < 0 || index >= commercials.Count)
        {
            return null;
        }

        return commercials[index];
    }

    public object GetGuideResponse(DateTime utcNow, int windowHours, bool? commercialsOverride)
    {
        EnsureCatalogFresh();
        var cfg = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var enableCommercials = commercialsOverride ?? cfg.EnableCommercialBreaks;
        List<VirtualChannel> channels;
        int allCommCount;
        int genCommCount;
        int kidsCommCount;
        lock (_cacheLock)
        {
            channels = _cachedChannels;
            allCommCount = _allCommercials.Count;
            genCommCount = _generalCommercials.Count;
            kidsCommCount = _kidsCommercials.Count;
        }
        var windowStart = FloorToHalfHour(utcNow);
        var windowEnd = windowStart.AddHours(Math.Clamp(windowHours, 2, 8));
        var localNow = ToLocalBroadcastTime(utcNow);
        var season = GetCurrentSeasonInfo(localNow);

        var guideChannels = new List<object>(channels.Count);
        foreach (var ch in channels)
        {
            var segments = GetSegmentsInRange(ch, windowStart, windowEnd, enableCommercials);
            var programs = CollapseProgramsForEpg(segments, windowStart, windowEnd);
            var currentSeg = FindSegmentAt(segments, utcNow);
            var (dynCall, dynName) = ResolveDynamicIdentity(ch, localNow);

            guideChannels.Add(new
            {
                id = ch.Id,
                number = ch.Number,
                callSign = dynCall,
                name = dynName,
                category = ch.Category,
                badgeColor = ch.BadgeColor,
                isKidsChannel = ch.IsKidsChannelNow(localNow),
                isPremium = ch.IsPremium,
                isCommercialNow = currentSeg?.IsCommercial ?? false,
                nowPlaying = currentSeg is null ? null : FormatSegmentSummary(currentSeg, utcNow),
                programs
            });
        }

        return new
        {
            serverUtc = utcNow.ToString("O"),
            windowStartUtc = windowStart.ToString("O"),
            windowEndUtc = windowEnd.ToString("O"),
            commercialsEnabled = enableCommercials,
            season = new
            {
                id = season.Id,
                label = season.Label,
                channelNumber = SeasonalChannelNumber,
                channelCallSign = season.CallSign,
                color = season.Color,
                enabled = cfg.EnableSeasonalProgramming
            },
            commercialClipCount = allCommCount,
            generalCommercialCount = genCommCount,
            kidsCommercialCount = kidsCommCount,
            channels = guideChannels
        };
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
        bool IsHdr,
        int VideoWidth,
        int VideoHeight,
        bool IsH264CopySafe,
        bool NeedsBitrateCap);

    public SharedStreamTarget? ResolveSharedStreamTarget(string channelId, DateTime utcNow, bool? commercialsOverride)
    {
        EnsureCatalogFresh();
        var cfg = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var enableCommercials = commercialsOverride ?? cfg.EnableCommercialBreaks;
        List<VirtualChannel> channels;
        List<CommercialClip> commercials;
        lock (_cacheLock)
        {
            channels = _cachedChannels;
            commercials = _allCommercials;
        }

        var ch = FindChannel(channels, channelId);
        if (ch is null)
        {
            return null;
        }

        var segments = GetSegmentsInRange(ch, utcNow.AddHours(-3), utcNow.AddHours(6), enableCommercials);
        var current = FindSegmentAt(segments, utcNow);
        if (current is null)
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
            if (current.CommercialKind == "file"
                && current.CommercialFileIndex >= 0
                && current.CommercialFileIndex < commercials.Count)
            {
                var clip = commercials[current.CommercialFileIndex];
                if (!string.IsNullOrWhiteSpace(clip.FilePath) && File.Exists(clip.FilePath))
                {
                    return CommercialTarget(ch.Id, segmentKey, clip.FilePath, commOffset, remainingSec);
                }
            }
            else if (current.CommercialKind == "trailer" && current.TrailerItemId != Guid.Empty)
            {
                var trailerItem = _libraryManager.GetItemById(current.TrailerItemId);
                if (trailerItem is not null && !string.IsNullOrWhiteSpace(trailerItem.Path) && File.Exists(trailerItem.Path))
                {
                    return CommercialTarget(ch.Id, segmentKey, trailerItem.Path, commOffset, remainingSec);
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
        var internalVideos = streams
            .Where(s => s.Type == MediaStreamType.Video && !s.IsExternal)
            .OrderBy(s => s.Index)
            .ToList();
        var internalAudios = streams
            .Where(s => s.Type == MediaStreamType.Audio && !s.IsExternal)
            .OrderBy(s => s.Index)
            .ToList();

        var video = internalVideos.FirstOrDefault(s =>
                !((s.Codec ?? string.Empty).ToLowerInvariant() is "mjpeg" or "png" or "bmp" or "gif" or "webp"))
            ?? internalVideos.FirstOrDefault();
        var preferredAudio = SelectPreferredAudioStream(item, internalAudios);
        int? videoOrdinal = video is not null ? internalVideos.IndexOf(video) : null;
        int? audioOrdinal = preferredAudio is not null ? internalAudios.IndexOf(preferredAudio) : null;

        var (vCodec, is10Bit, is8BitH264) = ClassifyVideo(video);
        var colorTransfer = (video?.ColorTransfer ?? string.Empty).ToLowerInvariant();
        var isHdr = video?.VideoRange == VideoRange.HDR
            || colorTransfer is "smpte2084" or "arib-std-b67";

        // The media sources are only needed when the video stream carries no bitrate
        var effectiveBitrate = video?.BitRate
            ?? (item as IHasMediaSources)?.GetMediaSources(false)?.FirstOrDefault()?.Bitrate
            ?? 0;
        var withinRemuxCap = effectiveBitrate <= RemuxBitrateCap;
        var vWidth = video?.Width ?? 0;
        var vHeight = video?.Height ?? 0;
        var isH264CopySafe = is8BitH264 && withinRemuxCap && !isResumeAfterBreak && !isHdr && vWidth <= 1920;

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
            isHdr,
            vWidth,
            vHeight,
            isH264CopySafe,
            NeedsBitrateCap: effectiveBitrate > RemuxBitrateCap);
    }

    // Commercial clips and trailers are not probed: never stream-copied, always bitrate-capped.
    private static SharedStreamTarget CommercialTarget(string channelId, string segmentKey, string filePath, double offsetSec, double remainingSec)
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
            IsHdr: false,
            VideoWidth: 0,
            VideoHeight: 0,
            IsH264CopySafe: false,
            NeedsBitrateCap: true);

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

    private static VirtualChannel? FindChannel(List<VirtualChannel> channels, string channelId)
        => channels.FirstOrDefault(c =>
            string.Equals(c.Id, channelId, StringComparison.OrdinalIgnoreCase)
            || c.Number.ToString() == channelId);

    public object? TuneChannel(
        string channelId,
        DateTime utcNow,
        Func<int, (long Exp, string Sig)> signCommercial,
        bool? commercialsOverride,
        Func<string, bool, string, (string Url, double? ActiveBaseOffset)> buildSharedStream)
    {
        EnsureCatalogFresh();
        var cfg = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var enableCommercials = commercialsOverride ?? cfg.EnableCommercialBreaks;
        List<VirtualChannel> channels;
        lock (_cacheLock)
        {
            channels = _cachedChannels;
        }
        var ch = FindChannel(channels, channelId);

        if (ch is null)
        {
            return null;
        }

        var segments = GetSegmentsInRange(ch, utcNow.AddHours(-3), utcNow.AddHours(6), enableCommercials);
        var current = FindSegmentAt(segments, utcNow);
        if (current is null)
        {
            return null;
        }

        var localNow = ToLocalBroadcastTime(utcNow);
        var (dynCall, dynName) = ResolveDynamicIdentity(ch, localNow);

        var currentIdx = segments.IndexOf(current);
        var nextProgram = segments
            .Skip(currentIdx + 1)
            .FirstOrDefault(s => !s.IsCommercial && s.ProgramStartUtc >= current.ProgramEndUtc.AddSeconds(-5))
            ?? segments.Skip(currentIdx + 1).FirstOrDefault(s => !s.IsCommercial && s.ItemId != current.ItemId && s.ProgramStartUtc > current.ProgramStartUtc);
        var nextSegment = currentIdx + 1 < segments.Count ? segments[currentIdx + 1] : null;

        // Commercial segments never set MediaStartOffsetSec, so for them this is the offset into the clip.
        var offsetSec = Math.Max(0, (utcNow - current.StartUtc).TotalSeconds + current.MediaStartOffsetSec);
        var remainingSec = Math.Max(0.5, (current.EndUtc - utcNow).TotalSeconds);
        var programSec = Math.Max(1, (current.ProgramEndUtc - current.ProgramStartUtc).TotalSeconds);

        object? playback = null;
        if (!current.IsCommercial && current.ItemId != Guid.Empty)
        {
            var baseItem = _libraryManager.GetItemById(current.ItemId);
            playback = ResolvePlaybackInfo(baseItem, offsetSec);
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
                isKidsAd = current.IsKidsCommercial,
                trailerItemId = current.TrailerItemId != Guid.Empty ? current.TrailerItemId.ToString("N") : null,
                offsetSec,
                durationSec = Math.Max(4, (current.EndUtc - current.StartUtc).TotalSeconds),
                promoTitle = current.PromoTitle,
                promoYear = current.PromoYear,
                promoItemId = current.PromoItemId != Guid.Empty ? current.PromoItemId.ToString("N") : null
            };
        }

        var sharedSegmentKey = SharedSegmentKey(current);
        object? sharedStream = null;
        if (sharedSegmentKey is not null)
        {
            var (url, activeBaseOffset) = buildSharedStream(ch.Id, enableCommercials, sharedSegmentKey);
            sharedStream = new
            {
                url,
                segmentKey = sharedSegmentKey,
                baseOffsetSec = activeBaseOffset ?? offsetSec,
                serverAudioEq = true
            };
        }

        return new
        {
            serverUtc = utcNow.ToString("O"),
            channel = new
            {
                id = ch.Id,
                number = ch.Number,
                callSign = dynCall,
                name = dynName,
                category = ch.Category,
                badgeColor = ch.BadgeColor,
                isKidsChannel = ch.IsKidsChannelNow(localNow),
                isPremium = ch.IsPremium
            },
            current = new
            {
                isCommercial = current.IsCommercial,
                isMidRoll = current.IsMidRollCommercial,
                isResumeAfterBreak = !current.IsCommercial && current.MediaStartOffsetSec > 0.5,
                itemId = current.ItemId != Guid.Empty ? current.ItemId.ToString("N") : null,
                seriesId = current.SeriesId != Guid.Empty ? current.SeriesId.ToString("N") : null,
                title = current.Title,
                episodeTitle = current.EpisodeTitle,
                episodeCode = current.EpisodeCode,
                overview = current.Overview,
                year = current.Year,
                officialRating = current.OfficialRating,
                communityRating = current.CommunityRating,
                startUtc = current.StartUtc.ToString("O"),
                endUtc = current.EndUtc.ToString("O"),
                programStartUtc = current.ProgramStartUtc.ToString("O"),
                programEndUtc = current.ProgramEndUtc.ToString("O"),
                offsetSec,
                remainingSec,
                durationSec = programSec,
                progressPct = Math.Clamp((utcNow - current.ProgramStartUtc).TotalSeconds / programSec * 100.0, 0, 100),
                playback,
                sharedStream
            },
            nextSegmentRemainingSec = nextSegment is null ? remainingSec : Math.Max(0.5, (nextSegment.StartUtc - utcNow).TotalSeconds),
            nextIsCommercial = nextSegment?.IsCommercial ?? false,
            upNext = nextProgram is null ? null : new
            {
                title = nextProgram.Title,
                episodeTitle = nextProgram.EpisodeTitle,
                episodeCode = nextProgram.EpisodeCode,
                startUtc = nextProgram.ProgramStartUtc.ToString("O"),
                endUtc = nextProgram.ProgramEndUtc.ToString("O"),
                year = nextProgram.Year,
                officialRating = nextProgram.OfficialRating
            }
        };
    }

    private static DateTime ToLocalBroadcastTime(DateTime utc)
    {
        try
        {
            return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), TimeZoneInfo.Local);
        }
        catch
        {
            return utc.AddHours(-5);
        }
    }

    /// <summary>
    /// Broadcast day anchor: a day runs from 6:00 AM to the next day's 6:00 AM in the server's local time zone,
    /// so the day boundary falls in the early morning instead of at midnight.
    /// </summary>
    private static DateTime GetBroadcastDayLocalDate(DateTime utc)
    {
        var local = ToLocalBroadcastTime(utc);
        return local.Hour < 6 ? local.Date.AddDays(-1) : local.Date;
    }

    private static DateTime BroadcastDayStartUtc(DateTime localBroadcastDate)
    {
        try
        {
            var local6Am = DateTime.SpecifyKind(localBroadcastDate.Date.AddHours(6), DateTimeKind.Unspecified);
            var tz = TimeZoneInfo.Local;
            if (tz.IsInvalidTime(local6Am)) local6Am = local6Am.AddHours(1);
            return TimeZoneInfo.ConvertTimeToUtc(local6Am, tz);
        }
        catch
        {
            return DateTime.SpecifyKind(localBroadcastDate.Date.AddHours(11), DateTimeKind.Utc);
        }
    }

    private static (string CallSign, string Name) ResolveDynamicIdentity(VirtualChannel ch, DateTime localNow)
    {
        if (ch.DaypartFlip == DaypartFlipKind.ToonLateNight)
        {
            if (IsNightHour(localNow.Hour))
            {
                var isLateBlock = (localNow.DayOfWeek == DayOfWeek.Saturday && localNow.Hour >= 23)
                    || (localNow.DayOfWeek == DayOfWeek.Sunday && localNow.Hour < 4);
                return isLateBlock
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

    // Night half of the daypart-flip channels (296, 299): 8 PM to 6 AM server-local time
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

    private object ResolvePlaybackInfo(BaseItem? item, double offsetSec)
    {
        if (item is null)
        {
            return new { kind = "none", directPlay = false, offsetSec = 0 };
        }

        var ext = Path.GetExtension(item.Path ?? string.Empty).ToLowerInvariant();
        var streams = item.GetMediaStreams() ?? [];
        var video = streams.FirstOrDefault(s => s.Type == MediaStreamType.Video);
        var audioStreams = streams.Where(s => s.Type == MediaStreamType.Audio).ToList();
        var preferredAudio = SelectPreferredAudioStream(item, streams);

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
        // WAN-friendly remux threshold: files at or below 5 Mbps can be stream-copied without transcoding;
        // heavier files (e.g. 4K or Blu-ray remuxes) are transcoded down to a 2.5 Mbps ceiling.
        var withinRemuxCap = effectiveBitrate <= RemuxBitrateCap;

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

        // If browser direct-play would exceed our 5 Mbps WAN remux threshold or play a non-English track 0,
        // route through Jellyfin live.m3u8 HLS instead (remux at or below 5 Mbps, 2.5 Mbps transcode above).
        var directPlay = webSafeContainer && webSafeVideo && webSafeAudio && !needsAudioSelect && withinRemuxCap;
        var iosDirectPlay = iosSafeContainer && iosSafeVideo && iosSafeAudio && !needsAudioSelect && withinRemuxCap;
        var needsBitrateCap = effectiveBitrate > RemuxBitrateCap;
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
                language = s.Language ?? "und",
                title = string.IsNullOrWhiteSpace(s.DisplayTitle) ? (s.Title ?? s.Language ?? "Subtitles") : s.DisplayTitle,
                codec = s.Codec ?? string.Empty,
                isText = s.IsTextSubtitleStream,
                isDefault = s.IsDefault,
                isForced = s.IsForced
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
            needsBitrateCap,
            videoBitrate = effectiveBitrate,
            audioStreamIndex = preferredAudio?.Index,
            audioLanguage = preferredAudio?.Language ?? "und",
            offsetSec,
            offsetTicks,
            container = ext,
            videoCodec = vCodec,
            audioCodec = aCodec,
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

    private void EnsureCatalogFresh()
    {
        var cfg = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var commercialsPath = (cfg.CommercialsFolderPath ?? string.Empty).Trim();
        var channelOverrides = (cfg.ChannelOverridesJson ?? string.Empty).Trim();

        lock (_cacheLock)
        {
            var expired = (DateTime.UtcNow - _catalogCachedAt) > TimeSpan.FromMinutes(5);
            if (!expired && _cachedChannels.Count > 0 && _cachedCommercialFolder == commercialsPath && _cachedChannelOverrides == channelOverrides)
            {
                return;
            }

            _cachedCommercialFolder = commercialsPath;
            _cachedChannelOverrides = channelOverrides;
            ScanCommercialFolder(commercialsPath);
            RebuildChannels(cfg);
            _dayPlanCache.Clear();
            _catalogCachedAt = DateTime.UtcNow;
        }
    }

    private static Dictionary<int, ChannelOverride> ParseChannelOverrides(string? rawJson)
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
        catch
        {
            // Ignore malformed override JSON so the guide never breaks
        }

        return map;
    }

    private void ScanCommercialFolder(string folderPath)
    {
        var all = new List<CommercialClip>();
        var general = new List<CommercialClip>();
        var kids = new List<CommercialClip>();

        if (!string.IsNullOrWhiteSpace(folderPath) && Directory.Exists(folderPath))
        {
            try
            {
                var files = Directory.EnumerateFiles(folderPath, "*.*", SearchOption.AllDirectories)
                    .Where(f => !f.Contains("_quarantine", StringComparison.OrdinalIgnoreCase)
                        && SupportedCommercialExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .Take(2000);

                var idx = 0;
                foreach (var file in files)
                {
                    var rel = Path.GetRelativePath(folderPath, file);
                    var isKids = rel.StartsWith("kids" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        || rel.StartsWith("kids/", StringComparison.OrdinalIgnoreCase)
                        || rel.Contains(Path.DirectorySeparatorChar + "kids" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        || KidsCommercialHint.IsMatch(Path.GetFileNameWithoutExtension(file));

                    var dur = TryReadMp4DurationSeconds(file);
                    var clip = new CommercialClip
                    {
                        Index = idx++,
                        FilePath = file,
                        Title = CleanCommercialTitle(Path.GetFileNameWithoutExtension(file)),
                        DurationSec = dur is >= 4 and <= 300 ? dur.Value : 30,
                        IsKids = isKids
                    };

                    all.Add(clip);
                    if (isKids) kids.Add(clip);
                    else general.Add(clip);
                }
            }
            catch
            {
                // Ignore unreadable paths safely
            }
        }

        _allCommercials = all;
        _generalCommercials = general.Count > 0 ? general : all;
        _kidsCommercials = kids;
    }

    private static string CleanCommercialTitle(string raw)
        => raw.Replace('_', ' ').Trim();

    private static double? TryReadMp4DurationSeconds(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return FindMvhdDuration(fs, 0, fs.Length, 0);
        }
        catch
        {
            return null;
        }
    }

    private static double? FindMvhdDuration(FileStream fs, long start, long end, int depth)
    {
        if (depth > 4) return null;
        var pos = start;
        var header = new byte[8];

        while (pos + 8 <= end)
        {
            fs.Position = pos;
            if (fs.Read(header, 0, 8) < 8) break;

            long size = ((long)header[0] << 24) | ((long)header[1] << 16) | ((long)header[2] << 8) | header[3];
            var type = System.Text.Encoding.ASCII.GetString(header, 4, 4);
            var headerLen = 8L;

            if (size == 1 && pos + 16 <= end)
            {
                var ext = new byte[8];
                if (fs.Read(ext, 0, 8) < 8) break;
                size = 0;
                for (var i = 0; i < 8; i++) size = (size << 8) | ext[i];
                headerLen = 16;
            }
            else if (size == 0)
            {
                size = end - pos;
            }

            if (size < headerLen || pos + size > end) break;

            if (type == "moov")
            {
                var found = FindMvhdDuration(fs, pos + headerLen, pos + size, depth + 1);
                if (found.HasValue) return found;
            }
            else if (type == "mvhd")
            {
                var buf = new byte[32];
                fs.Position = pos + headerLen;
                if (fs.Read(buf, 0, buf.Length) >= 20)
                {
                    var version = buf[0];
                    if (version == 0)
                    {
                        var timescale = ReadUInt32BE(buf, 12);
                        var duration = ReadUInt32BE(buf, 16);
                        if (timescale > 0 && duration > 0) return (double)duration / timescale;
                    }
                    else if (version == 1 && buf.Length >= 32)
                    {
                        var timescale = ReadUInt32BE(buf, 20);
                        var duration = ReadUInt64BE(buf, 24);
                        if (timescale > 0 && duration > 0) return (double)duration / timescale;
                    }
                }
            }

            pos += size;
        }

        return null;
    }

    private static uint ReadUInt32BE(byte[] b, int o)
        => ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3];

    private static ulong ReadUInt64BE(byte[] b, int o)
        => ((ulong)ReadUInt32BE(b, o) << 32) | ReadUInt32BE(b, o + 4);

    private static int StableSeed(params int[] parts)
    {
        unchecked
        {
            uint h = 2166136261u;
            foreach (var p in parts)
            {
                h ^= (uint)p;
                h *= 16777619u;
                h ^= h >> 16;
            }
            h ^= h >> 13;
            h *= 0x85ebca6bu;
            h ^= h >> 16;
            return (int)(h & 0x7fffffffu);
        }
    }

    private static int StableGuidHash(Guid g)
    {
        var bytes = g.ToByteArray();
        unchecked
        {
            uint h = 2166136261u;
            for (var i = 0; i < bytes.Length; i++)
            {
                h ^= bytes[i];
                h *= 16777619u;
            }
            return (int)(h & 0x7fffffffu);
        }
    }

    private void RebuildChannels(PluginConfiguration cfg)
    {
        var allMovies = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Movie],
            Recursive = true,
            IsVirtualItem = false
        }).OfType<Movie>()
        .Where(m => m.RunTimeTicks.GetValueOrDefault() > 0)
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
        .Where(e => e.RunTimeTicks.GetValueOrDefault() > 0 && (e.ParentIndexNumber ?? 1) > 0 && e.SeriesId != Guid.Empty)
        .OrderBy(e => e.Id)
        .ToList();

        var localTrailers = new List<LocalTrailerRef>();
        foreach (var movie in allMovies.Take(120))
        {
            var extras = movie.GetExtras([ExtraType.Trailer]);
            foreach (var tr in extras)
            {
                if (tr is null) continue;
                var sec = Math.Clamp((tr.RunTimeTicks ?? 200_000_000L) / 10_000_000.0, 10, 150);
                localTrailers.Add(new LocalTrailerRef(tr.Id, movie.Id, movie.Name, movie.ProductionYear, sec));
            }
        }
        _cachedLocalTrailers = localTrailers;

        var movies = allMovies.Select(ToProgramItem).ToList();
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
        _seriesSeasonsMap = seriesEpisodes.ToDictionary(
            kv => kv.Key,
            kv => kv.Value
                .GroupBy(e => e.SeasonNumber)
                .Select(sg => sg.ToList())
                .ToList());

        var maxChannels = Math.Clamp(cfg.MaxVirtualChannels, 8, 120);
        var channelOverrides = ParseChannelOverrides(cfg.ChannelOverridesJson);
        var channels = new List<VirtualChannel>();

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
            if (channels.Count >= maxChannels) return;

            string? nightCallSign = null;
            string? nightName = null;
            string? lateNightCallSign = null;
            string? lateNightName = null;
            string[] effectiveStudios = [];
            var effectivePool = pool;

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
            }

            if (effectivePool.Count < minItems) return;

            channels.Add(new VirtualChannel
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
                PreferredStudios = effectiveStudios,
                IsKids = isKids,
                IsPremium = isPremium,
                PreferDoubleRuns = doubleRuns,
                DaypartFlip = daypartFlip
            });
        }

        var kidsStrict = all.Where(x => x.IsKidsFriendly && !IsHardAdult(x)).ToList();
        var preschoolPool = all.Where(x => x.OfficialRating is "TV-Y" or "G" or "TV-G").ToList();
        var animAll = all.Where(x => HasGenre(x, "Animation", "Anime")).ToList();
        var animKids = animAll.Where(x => !IsHardAdult(x)).ToList();
        var adultAnim = animAll.Where(x => IsHardAdult(x) || x.OfficialRating is "TV-14" or "PG-13" || x.IsAnime).ToList();
        var animePool = all.Where(x => x.IsAnime).ToList();
        var comedyEps = FilterGenres(episodes, "Comedy");
        var comedyAll = FilterGenres(all, "Comedy");
        var sitcomEps = comedyEps.Where(x => x.DurationSec <= 2100).ToList();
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
        if (cfg.EnableSeasonalProgramming)
        {
            var season = GetCurrentSeasonInfo(ToLocalBroadcastTime(DateTime.UtcNow));
            var seasonalExact = all.Where(x => (x.SeasonFlags & season.Flag) != 0).ToList();
            var seasonalPool = seasonalExact.Count >= 3
                ? seasonalExact
                : BuildSeasonalFallbackPool(all, season);

            AddCh(SeasonalChannelNumber, season.CallSign, season.ChannelName, "Seasonal", season.Color,
                seasonalPool,
                isKids: season.Flag == SeasonFlags.Holiday,
                doubleRuns: true);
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

        if (animePool.Count >= 2)
        {
            AddCh(308, "ANIM", "Anime Zone HD", "Kids & Cartoons", "#f43f5e",
                animePool, doubleRuns: true, minItems: 2);
        }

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
        var primePool = all.Where(x => (x.CommunityRating ?? 0) >= 7.6f).ToList();
        AddCh(501, "CINE", "Cinema Prime HD", "Premium", "#ffffff",
            primePool.Count > 0 ? primePool : all, isPremium: true);

        AddCh(502, "CIN2", "Cinema Prime 2 HD", "Premium", "#cbd5e1",
            all.Where(x => (x.CommunityRating ?? 0) >= 7.2f).ToList(),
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

        _cachedChannels = channels.OrderBy(c => c.Number).ToList();
    }

    // Plain loops over a params span: these run for every pool item and every pick candidate,
    // and the LINQ form allocated an array and two closures per call.
    private static bool HasGenre(ProgramItem item, params ReadOnlySpan<string> genres)
    {
        foreach (var g in item.Genres)
        {
            foreach (var t in genres)
            {
                if (g.Equals(t, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }

        return false;
    }

    private static bool HasStudio(ProgramItem item, params ReadOnlySpan<string> studios)
    {
        foreach (var s in item.Studios)
        {
            foreach (var t in studios)
            {
                if (s.Contains(t, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }

        return false;
    }

    private static bool IsHardAdult(ProgramItem item)
        => item.OfficialRating.Equals("TV-MA", StringComparison.OrdinalIgnoreCase)
            || item.OfficialRating.Equals("R", StringComparison.OrdinalIgnoreCase)
            || item.OfficialRating.Equals("NC-17", StringComparison.OrdinalIgnoreCase);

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
        var genres = m.Genres?.ToList() ?? [];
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
            SeasonFlags = ComputeSeasonFlags(m.Name, m.Overview, genres, m.Tags),
            DurationSec = Math.Max(8, m.RunTimeTicks.GetValueOrDefault() / 10_000_000.0)
        };
    }

    private static ProgramItem ToProgramItem(Episode e, Series? parent)
    {
        var sNum = e.ParentIndexNumber ?? 1;
        var eNum = e.IndexNumber ?? 1;
        var rating = !string.IsNullOrWhiteSpace(e.OfficialRating) ? e.OfficialRating : (parent?.OfficialRating ?? string.Empty);
        var genres = (parent?.Genres?.Length > 0 ? parent.Genres : e.Genres)?.ToList() ?? [];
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
            SeasonFlags = ComputeSeasonFlags($"{title} {epTitle}", overview, genres, tags),
            DurationSec = Math.Max(8, e.RunTimeTicks.GetValueOrDefault() / 10_000_000.0)
        };
    }

    private static SeasonFlags ComputeSeasonFlags(string? title, string? overview, List<string> genres, string[]? tags)
    {
        var flags = SeasonFlags.None;
        var text = $"{title} {overview} {(tags is { Length: > 0 } ? string.Join(' ', tags) : string.Empty)}";

        if (HolidayHint.IsMatch(text)) flags |= SeasonFlags.Holiday | SeasonFlags.Winter;
        if (HalloweenHint.IsMatch(text) || genres.Any(g => g.Equals("Horror", StringComparison.OrdinalIgnoreCase))) flags |= SeasonFlags.Halloween | SeasonFlags.Autumn;
        if (AutumnHint.IsMatch(text) || genres.Any(g => g.Equals("Mystery", StringComparison.OrdinalIgnoreCase))) flags |= SeasonFlags.Autumn;
        if (SpringHint.IsMatch(text) || genres.Any(g => g.Equals("Romance", StringComparison.OrdinalIgnoreCase) || g.Equals("Family", StringComparison.OrdinalIgnoreCase))) flags |= SeasonFlags.Spring;
        if (SummerHint.IsMatch(text) || genres.Any(g => g.Equals("Action", StringComparison.OrdinalIgnoreCase) || g.Equals("Adventure", StringComparison.OrdinalIgnoreCase))) flags |= SeasonFlags.Summer;
        if (WinterHint.IsMatch(text)) flags |= SeasonFlags.Winter;

        return flags;
    }

    private static SeasonInfo GetCurrentSeasonInfo(DateTime localNow)
    {
        var m = localNow.Month;
        var d = localNow.Day;

        if ((m == 11 && d >= 25) || m == 12)
            return new SeasonInfo("holiday", "Holiday Season", "XMAS", "Holiday Countdown HD", "#22c55e", SeasonFlags.Holiday);
        if (m == 10)
            return new SeasonInfo("halloween", "Halloween Season", "SPOOK", "October Fright Fest HD", "#f97316", SeasonFlags.Halloween);
        if (m == 9 || (m == 11 && d < 25))
            return new SeasonInfo("autumn", "Fall Season", "FALL", "Autumn & Cozy Classics", "#d97706", SeasonFlags.Autumn);
        if (m is >= 3 and <= 5)
            return new SeasonInfo("spring", "Spring Season", "SPRG", "Spring Cinema & Fresh Picks", "#4ade80", SeasonFlags.Spring);
        if (m is >= 6 and <= 8)
            return new SeasonInfo("summer", "Summer Season", "SUMR", "Summer Blockbuster HD", "#facc15", SeasonFlags.Summer);

        return new SeasonInfo("winter", "Winter Season", "WNTR", "Winter & Award Season HD", "#38bdf8", SeasonFlags.Winter);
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

    private List<ScheduleSegment> GetSegmentsInRange(VirtualChannel ch, DateTime startUtc, DateTime endUtc, bool enableCommercials)
    {
        var result = new List<ScheduleSegment>();
        var firstLocalDay = GetBroadcastDayLocalDate(startUtc);
        var lastLocalDay = GetBroadcastDayLocalDate(endUtc);

        var day = firstLocalDay;
        while (day <= lastLocalDay)
        {
            var plan = GetOrBuildDayPlan(day, enableCommercials);
            if (plan.ChannelSchedules.TryGetValue(ch.Id, out var daySegments))
            {
                foreach (var seg in daySegments)
                {
                    if (seg.EndUtc > startUtc && seg.StartUtc < endUtc)
                    {
                        result.Add(seg);
                    }
                }
            }
            day = day.AddDays(1);
        }

        return result;
    }

    private DayBroadcastPlan GetOrBuildDayPlan(DateTime localBroadcastDate, bool enableCommercials)
    {
        var cfg = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var key = $"{localBroadcastDate:yyyyMMdd}:{_cachedChannels.Count}:{enableCommercials}:{cfg.CommercialBreakSeconds}:{_allCommercials.Count}:{cfg.EnableSeasonalProgramming}";

        // Prune stale past-day schedules so RAM stays flat on 24/7 servers
        if (_dayPlanCache.Count > 6)
        {
            var cutoff = localBroadcastDate.AddDays(-1).ToString("yyyyMMdd");
            foreach (var existingKey in _dayPlanCache.Keys)
            {
                if (existingKey.Length >= 8 && string.CompareOrdinal(existingKey[..8], cutoff) < 0)
                {
                    _dayPlanCache.TryRemove(existingKey, out _);
                }
            }
        }

        // Lazy makes concurrent first requests (guide, tune and stream arrive together on a zap) share one
        // build instead of each building every channel. Plans are deterministic, so the result is the same.
        var lazyPlan = _dayPlanCache.GetOrAdd(key, _ => new Lazy<DayBroadcastPlan>(() => BuildCoordinatedDayPlan(localBroadcastDate, cfg, enableCommercials)));
        try
        {
            return lazyPlan.Value;
        }
        catch
        {
            // Lazy caches exceptions; drop the failed entry so the next request retries the build
            _dayPlanCache.TryRemove(new KeyValuePair<string, Lazy<DayBroadcastPlan>>(key, lazyPlan));
            throw;
        }
    }

    /// <summary>
    /// Builds all channels for one local 6:00 AM -> 6:00 AM broadcast day together. Channels share the
    /// occupancy maps, so each one avoids movies, episodes and series that channels scheduled before it
    /// air at the same time (see the pick tiers in PickUniqueSpontaneousItem).
    /// </summary>
    private DayBroadcastPlan BuildCoordinatedDayPlan(DateTime localBroadcastDate, PluginConfiguration cfg, bool enableCommercials)
    {
        var plan = new DayBroadcastPlan();
        var occupiedItems = new Dictionary<Guid, List<(DateTime Start, DateTime End)>>();
        var occupiedSeries = new Dictionary<Guid, List<(DateTime Start, DateTime End)>>();

        // Schedule channels with smallest/most specific pools first so niche & 24/7 channels get priority
        // and larger channels route around them.
        var orderedChannels = _cachedChannels
            .OrderBy(c => c.Pool.Count)
            .ThenBy(c => c.Number)
            .ToList();

        foreach (var ch in orderedChannels)
        {
            var segments = BuildChannelDaySchedule(ch, localBroadcastDate, cfg, enableCommercials, occupiedItems, occupiedSeries);
            plan.ChannelSchedules[ch.Id] = segments;
        }

        return plan;
    }

    private static bool IsOccupied(Dictionary<Guid, List<(DateTime Start, DateTime End)>> map, Guid id, DateTime start, DateTime end)
    {
        if (id == Guid.Empty || !map.TryGetValue(id, out var spans)) return false;
        foreach (var s in spans)
        {
            if (s.Start < end && s.End > start) return true;
        }
        return false;
    }

    // Estimated airtime of an item including breaks, used for the cross-channel occupancy checks.
    // Keep the expression exactly as is: it steers picks, so any rounding change would change schedules.
    private static double SlotSpanSec(ProgramItem p) => Math.Max(45, p.DurationSec * 1.38 + 30);

    private static void MarkOccupied(Dictionary<Guid, List<(DateTime Start, DateTime End)>> map, Guid id, DateTime start, DateTime end)
    {
        if (id == Guid.Empty) return;
        if (!map.TryGetValue(id, out var list))
        {
            list = [];
            map[id] = list;
        }
        list.Add((start, end));
    }

    /// <summary>
    /// Computes the cable-style act count, evenly distributed mid-program break durations and the slot end
    /// (:00 / :30, or a quarter hour on premium channels), so shows end on the clock without piling
    /// 10+ minutes of ads at the end. The caller fills the post-program break up to the slot end.
    /// </summary>
    private static (int ActCount, int[] MidBreakSecs, DateTime SlotEnd) ComputeBroadcastTiming(
        ProgramItem item,
        DateTime cursorUtc,
        VirtualChannel ch,
        bool enableCommercials,
        int targetBreakSec,
        Random rng)
    {
        var isShortSample = item.DurationSec < 120;
        var allowMidRoll = enableCommercials && !ch.IsPremium;

        if (!enableCommercials)
        {
            var end = cursorUtc.AddSeconds(item.DurationSec);
            return (1, [], end);
        }

        if (isShortSample)
        {
            if (!allowMidRoll)
            {
                var end = cursorUtc.AddSeconds(item.DurationSec);
                return (1, [], end.AddSeconds(12));
            }
            var mid = 8;
            var post = 8;
            return (2, [mid], cursorUtc.AddSeconds(item.DurationSec + mid + post));
        }

        if (ch.IsPremium)
        {
            // Premium cinema channels: zero mid-rolls, brief trailer/bumper to next :15/:30/:45/:00
            var rawEnd = cursorUtc.AddSeconds(item.DurationSec);
            var quarterEnd = CeilToQuarterHour(rawEnd.AddSeconds(25));
            var gap = (int)Math.Round((quarterEnd - rawEnd).TotalSeconds);
            // quarterEnd is at least 25 s after rawEnd, so only the upper bound can fail
            var post = gap <= 360 ? gap : Math.Clamp(targetBreakSec, 30, 120);
            return (1, [], rawEnd.AddSeconds(post));
        }

        // Basic cable act counts:
        // - ~22m sitcom/cartoon -> 3 acts (2 mid-episode breaks + 1 post-show break)
        // - ~44m hour drama -> 4-5 acts (3-4 mid-episode breaks + 1 post-show break)
        // - ~90m+ movie -> 1 break every ~17 min (5-7 acts + 1 post-movie break)
        var actCount = item.DurationSec >= 4000
            ? Math.Clamp((int)Math.Round(item.DurationSec / 1020.0), 4, 8)
            : item.DurationSec >= 1980
                ? (rng.NextDouble() < 0.55 ? 5 : 4)
                : item.DurationSec >= 600
                    ? 3
                    : 2;

        var midCount = Math.Max(1, actCount - 1);

        // Compute cable ad headroom (~22%-28% for TV episodes, ~18%-24% for movies), then snap to :00/:30
        var minTotalAds = Math.Max(midCount * 60 + 45, (int)Math.Round(item.DurationSec * (item.IsEpisode ? 0.24 : 0.18)));
        var desiredEnd = cursorUtc.AddSeconds(item.DurationSec + minTotalAds);
        var slotEnd = CeilToHalfHour(desiredEnd);
        var totalAdBudget = (int)Math.Round((slotEnd - cursorUtc).TotalSeconds - item.DurationSec);

        // Guardrail: if budget somehow exceeds reasonable cable load, keep realistic breaks.
        // (slotEnd >= desiredEnd, so the budget is never below minTotalAds.)
        var maxReasonableAds = Math.Max(midCount * 210 + 180, (int)Math.Round(item.DurationSec * 0.45));
        if (totalAdBudget > maxReasonableAds)
        {
            var perBreak = Math.Clamp(targetBreakSec, 60, 180);
            var midsFallback = new int[midCount];
            for (var i = 0; i < midCount; i++) midsFallback[i] = perBreak;
            var postFallback = Math.Clamp(perBreak, 45, 150);
            return (actCount, midsFallback, cursorUtc.AddSeconds(item.DurationSec + midCount * perBreak + postFallback));
        }

        // Distribute totalAdBudget evenly across mid-rolls + post-show break (post-show capped at ~22%-30% of budget, max 3m)
        var postBreak = Math.Clamp((int)Math.Round(totalAdBudget / (double)(midCount + 1)), 45, 180);
        var remainingForMids = Math.Max(midCount * 30, totalAdBudget - postBreak);
        var baseMid = remainingForMids / midCount;
        var midBreaks = new int[midCount];
        var usedMid = 0;

        for (var i = 0; i < midCount; i++)
        {
            var jitter = (i < midCount - 1) ? rng.Next(-12, 13) : (remainingForMids - usedMid - baseMid);
            var val = Math.Max(30, baseMid + jitter);
            midBreaks[i] = val;
            usedMid += val;
        }

        // The post-show break is not returned: the caller fills the gap up to slotEnd exactly.
        return (actCount, midBreaks, slotEnd);
    }

    private List<ScheduleSegment> BuildChannelDaySchedule(
        VirtualChannel ch,
        DateTime localBroadcastDate,
        PluginConfiguration cfg,
        bool enableCommercials,
        Dictionary<Guid, List<(DateTime Start, DateTime End)>> occupiedItems,
        Dictionary<Guid, List<(DateTime Start, DateTime End)>> occupiedSeries)
    {
        // AddCh never emits a channel with an empty pool (minItems >= 1), so every draw below has items.
        var segments = new List<ScheduleSegment>();

        // Deterministic daily seed per channel: a new lineup each day, the same across server restarts and for all
        // users as long as the library, settings and server time zone are unchanged.
        var seed = StableSeed(localBroadcastDate.Year, localBroadcastDate.DayOfYear, ch.Number, 20130928);
        var rng = new Random(seed);

        var dayStartUtc = BroadcastDayStartUtc(localBroadcastDate);
        var dayEndUtc = BroadcastDayStartUtc(localBroadcastDate.AddDays(1));
        var cursor = dayStartUtc;

        var recentKeys = new Queue<Guid>();
        var maxRecent = Math.Min(10, Math.Max(1, ch.Pool.Count - 1));
        var targetBreakSec = Math.Clamp(cfg.CommercialBreakSeconds, 15, 240);
        var seasonalEnabled = cfg.EnableSeasonalProgramming;
        var season = GetCurrentSeasonInfo(localBroadcastDate.AddHours(12));

        var generalDeck = new CommercialShuffleDeck(_generalCommercials, StableSeed(localBroadcastDate.Year, localBroadcastDate.DayOfYear, ch.Number, 7919));
        var kidsDeck = new CommercialShuffleDeck(_kidsCommercials, StableSeed(localBroadcastDate.Year, localBroadcastDate.DayOfYear, ch.Number, 104729));
        var seriesCursors = new Dictionary<Guid, SeriesArcCursor>();
        var daysSinceEpoch = Math.Max(0, (int)(localBroadcastDate.Date - new DateTime(2026, 1, 1)).TotalDays);

        while (cursor < dayEndUtc)
        {
            var localTime = ToLocalBroadcastTime(cursor);
            var activePool = ch.GetActivePool(localTime);
            var isKidsNow = ch.IsKidsChannelNow(localTime);
            var picked = PickUniqueSpontaneousItem(ch, activePool, cursor, localTime, season, seasonalEnabled, rng, recentKeys, occupiedItems, occupiedSeries);

            // Sequential season cycles and pivots:
            // Each show on a channel tracks its own in-order episode cursor across the day & week,
            // playing a run of episodes from one season in order before pivoting to another season.
            var blockItems = new List<ProgramItem>();
            if (picked.IsEpisode && _seriesSeasonsMap.TryGetValue(picked.SeriesId, out var seasons))
            {
                if (!seriesCursors.TryGetValue(picked.SeriesId, out var arc))
                {
                    arc = SeriesArcCursor.Create(picked, seasons, ch.Number, daysSinceEpoch);
                    seriesCursors[picked.SeriesId] = arc;
                }

                var roll = rng.NextDouble();
                var totalEps = seasons.Sum(s => s.Count);
                var blockLen = ch.Number >= SeriesChannelsFrom
                    ? Math.Min(3, totalEps)
                    : (ch.PreferDoubleRuns && roll < 0.42 ? 2 : (roll < 0.18 ? Math.Min(3, totalEps) : 1));

                for (var k = 0; k < blockLen; k++)
                {
                    var nextEp = arc.TakeNext(occupiedItems, cursor, k == 0);
                    if (nextEp is not null) blockItems.Add(nextEp);
                }
            }

            if (blockItems.Count == 0)
            {
                blockItems.Add(picked);
            }

            var blockIndex = 0;
            foreach (var item in blockItems)
            {
                if (cursor >= dayEndUtc) break;

                // Slot timing comes BEFORE the collision check so follow-up episodes are checked against their
                // full slot. Its RNG draws happen even when the item is then skipped; keep this order.
                var (actCount, midBreaks, slotEnd) = ComputeBroadcastTiming(
                    item, cursor, ch, enableCommercials, targetBreakSec, rng);

                if (blockIndex > 0 && IsOccupied(occupiedItems, item.Id, cursor, slotEnd))
                {
                    // Skip a colliding follow-up episode in a double-run and let the loop pick a new show.
                    break;
                }
                blockIndex++;

                var recencyKey = RecencyKey(item);
                if (!recentKeys.Contains(recencyKey))
                {
                    recentKeys.Enqueue(recencyKey);
                    while (recentKeys.Count > maxRecent) recentKeys.Dequeue();
                }

                var programStart = cursor;
                var programEnd = enableCommercials ? slotEnd : cursor.AddSeconds(item.DurationSec);

                // Register occupation so channels scheduled later avoid this movie/episode and series in this slot
                MarkOccupied(occupiedItems, item.Id, programStart, programEnd);
                if (item.SeriesId != Guid.Empty)
                {
                    MarkOccupied(occupiedSeries, item.SeriesId, programStart, programEnd);
                }

                var actDurations = SplitIntoActs(item.DurationSec, actCount, rng);
                var mediaOffset = 0.0;

                for (var act = 0; act < actCount && cursor < dayEndUtc; act++)
                {
                    var actDur = actDurations[act];
                    var actEnd = cursor.AddSeconds(actDur);
                    segments.Add(new ScheduleSegment
                    {
                        IsCommercial = false,
                        ItemId = item.Id,
                        SeriesId = item.SeriesId,
                        Title = item.Title,
                        EpisodeTitle = item.EpisodeTitle,
                        EpisodeCode = item.EpisodeCode,
                        Overview = item.Overview,
                        Year = item.Year,
                        OfficialRating = item.OfficialRating,
                        CommunityRating = item.CommunityRating,
                        StartUtc = cursor,
                        EndUtc = actEnd,
                        ProgramStartUtc = programStart,
                        ProgramEndUtc = programEnd,
                        // Acts after the first seek back 2.5 s for a short recap. mediaOffset is not shifted, so only the
                        // first resume overlaps the previous act; later acts continue where the previous one stopped.
                        MediaStartOffsetSec = act == 0 ? 0.0 : Math.Max(0.0, mediaOffset - 2.5)
                    });
                    cursor = actEnd;
                    mediaOffset += actDur;

                    // Evenly distributed mid-episode / mid-movie commercial break
                    if (act < midBreaks.Length && midBreaks[act] >= 10 && cursor < dayEndUtc)
                    {
                        cursor = AppendCommercialBreak(
                            segments, cursor, midBreaks[act], ch, isKidsNow, isMidRoll: true,
                            rng, generalDeck, kidsDeck, programStart, programEnd, item.Title, item.EpisodeCode);
                    }
                }

                // Post-program commercial / promo break filling the slot up to programEnd
                if (enableCommercials && cursor < programEnd && cursor < dayEndUtc)
                {
                    var exactPostSec = (programEnd - cursor).TotalSeconds;
                    if (exactPostSec >= 1.0)
                    {
                        cursor = AppendCommercialBreak(
                            segments, cursor, exactPostSec, ch, isKidsNow, isMidRoll: false,
                            rng, generalDeck, kidsDeck, programStart, programEnd, item.Title, item.EpisodeCode);
                    }
                    else
                    {
                        cursor = programEnd;
                    }
                }
            }
        }

        return segments;
    }

    private static double[] SplitIntoActs(double totalSec, int actCount, Random rng)
    {
        if (actCount <= 1) return [totalSec];
        var weights = new double[actCount];
        var sum = 0.0;
        for (var i = 0; i < actCount; i++)
        {
            // TV pacing: shorter first act on 3+ act programs, random ±10% variation per act
            var baseW = (actCount >= 3 && i == 0) ? 0.78 : 1.0;
            weights[i] = baseW * (1.0 + (rng.NextDouble() * 0.2 - 0.1));
            sum += weights[i];
        }
        var durs = new double[actCount];
        for (var i = 0; i < actCount; i++) durs[i] = totalSec * (weights[i] / sum);
        return durs;
    }

    private DateTime AppendCommercialBreak(
        List<ScheduleSegment> segments,
        DateTime startUtc,
        double totalBreakSec,
        VirtualChannel ch,
        bool isKidsNow,
        bool isMidRoll,
        Random rng,
        CommercialShuffleDeck generalDeck,
        CommercialShuffleDeck kidsDeck,
        DateTime programStart,
        DateTime programEnd,
        string hostShowTitle,
        string hostEpisodeCode)
    {
        // Callers pass breaks of at least 1 s (mid-rolls >= 10 s, post breaks >= 1 s)
        var cursor = startUtc;
        var targetEnd = startUtc.AddSeconds(totalBreakSec);

        // Premium cinema channels play trailers & station promos, not cable ads
        var useCommercialFiles = !ch.IsPremium && _allCommercials.Count > 0;
        var hostLabel = !string.IsNullOrWhiteSpace(hostEpisodeCode) ? $"{hostShowTitle} ({hostEpisodeCode})" : hostShowTitle;

        if (useCommercialFiles)
        {
            // Whole-ad subset bin-packing: select full commercials whose durations sum as closely as possible
            // to totalBreakSec without cutting an ad off.
            var primaryDeck = (isKidsNow && _kidsCommercials.Count > 0) ? kidsDeck : generalDeck;
            var secondaryDeck = (isKidsNow && _kidsCommercials.Count > 0) ? generalDeck : kidsDeck;
            var packed = primaryDeck.DrawWholePack(totalBreakSec, rng);

            // If primary pool left >= 12s unused (e.g. small pool), top off with whole clips from secondary pool
            var packedSum = packed.Sum(c => c.DurationSec);
            var leftover = totalBreakSec - packedSum;
            if (leftover >= 12.0 && (!isKidsNow || _kidsCommercials.Count < 10))
            {
                var extra = secondaryDeck.DrawWholePack(leftover, rng);
                if (extra.Count > 0) packed.AddRange(extra);
            }

            foreach (var clip in packed)
            {
                var dur = Math.Max(3.0, clip.DurationSec);
                var segEnd = cursor.AddSeconds(dur);
                segments.Add(new ScheduleSegment
                {
                    IsCommercial = true,
                    IsMidRollCommercial = isMidRoll,
                    IsKidsCommercial = clip.IsKids,
                    CommercialKind = "file",
                    CommercialFileIndex = clip.Index,
                    Title = isMidRoll ? $"Commercial Break • {hostShowTitle}" : "Commercial Break",
                    EpisodeTitle = clip.Title,
                    Overview = isMidRoll
                        ? $"Commercial break — returning to {hostLabel} on {ch.Name} shortly."
                        : $"Commercial break on {ch.Name}. Next program starts shortly.",
                    StartUtc = cursor,
                    EndUtc = segEnd,
                    ProgramStartUtc = programStart,
                    ProgramEndUtc = programEnd
                });
                cursor = segEnd;
            }

            // For mid-roll breaks, return right after the last whole commercial (no bumper); the difference
            // to the planned break length moves into the post-show break.
            if (isMidRoll && packed.Count > 0)
            {
                return cursor;
            }
        }
        else
        {
            while ((targetEnd - cursor).TotalSeconds >= 8.0)
            {
                var remaining = (targetEnd - cursor).TotalSeconds;
                if (_cachedLocalTrailers.Count > 0 && rng.NextDouble() < 0.72)
                {
                    var tr = _cachedLocalTrailers[rng.Next(_cachedLocalTrailers.Count)];
                    if (tr.DurationSec <= remaining + 2.0)
                    {
                        var dur = Math.Min(remaining, Math.Max(8.0, tr.DurationSec));
                        var segEnd = cursor.AddSeconds(dur);
                        segments.Add(new ScheduleSegment
                        {
                            IsCommercial = true,
                            IsMidRollCommercial = isMidRoll,
                            CommercialKind = "trailer",
                            TrailerItemId = tr.TrailerId,
                            PromoItemId = tr.MovieId,
                            PromoTitle = tr.MovieTitle,
                            PromoYear = tr.Year,
                            Title = $"Preview: {tr.MovieTitle}",
                            EpisodeTitle = $"Featured on {ch.CallSign}",
                            Overview = $"Coming up on {ch.Name}.",
                            StartUtc = cursor,
                            EndUtc = segEnd,
                            ProgramStartUtc = programStart,
                            ProgramEndUtc = programEnd
                        });
                        cursor = segEnd;
                        continue;
                    }
                }
                break;
            }
        }

        // For post-show breaks (or when no files matched), pad the remaining tail with a station bumper card
        if ((targetEnd - cursor).TotalSeconds > 0.25)
        {
            var promoPick = ch.Pool[rng.Next(ch.Pool.Count)];
            segments.Add(new ScheduleSegment
            {
                IsCommercial = true,
                IsMidRollCommercial = isMidRoll,
                CommercialKind = "bumper",
                PromoItemId = promoPick.SeriesId != Guid.Empty ? promoPick.SeriesId : promoPick.Id,
                PromoTitle = promoPick.Title,
                PromoYear = promoPick.Year,
                Title = ch.IsPremium ? $"{ch.CallSign} Feature Intermission" : "Station Break",
                EpisodeTitle = $"{ch.Name}",
                Overview = $"You're watching {ch.Name}. Programming resumes in a moment.",
                StartUtc = cursor,
                EndUtc = targetEnd,
                ProgramStartUtc = programStart,
                ProgramEndUtc = programEnd
            });
            return targetEnd;
        }

        return cursor;
    }

    /// <summary>
    /// Fisher-Yates shuffle-bag deck per channel with exact whole-ad subset bin-packing:
    /// packs full commercials whose real durations sum closely to the break budget without
    /// ever cutting an ad off mid-spot, while still rotating through the full ad pool.
    /// </summary>
    private sealed class CommercialShuffleDeck
    {
        private readonly List<CommercialClip> _source;
        private readonly Random _rng;
        private readonly List<CommercialClip> _deck = [];
        private int _lastIndex = -1;

        public CommercialShuffleDeck(List<CommercialClip> source, int seed)
        {
            _source = source;
            _rng = new Random(seed);
            TopUpDeck();
        }

        public List<CommercialClip> DrawWholePack(double targetSec, Random rng)
        {
            var chosen = new List<CommercialClip>();
            if (_source.Count == 0 || targetSec < 5.0) return chosen;

            // Ensure a healthy shuffled candidate window so diverse durations (10s, 15s, 20s, 30s, 45s, 60s) are available
            if (_deck.Count < Math.Min(36, _source.Count))
            {
                TopUpDeck();
            }

            var cap = Math.Clamp((int)Math.Floor(targetSec + 0.75), 1, 600);
            var windowLen = Math.Min(_deck.Count, 40);
            if (windowLen == 0) return chosen;

            // Classic 0/1 subset-sum DP over candidate window: maximizes packed whole-ad seconds <= cap
            var dpReach = new bool[cap + 1];
            var dpPrevSum = new int[cap + 1];
            var dpUsedIdx = new int[cap + 1];
            Array.Fill(dpPrevSum, -1);
            Array.Fill(dpUsedIdx, -1);
            dpReach[0] = true;

            var weights = new int[windowLen];
            for (var i = 0; i < windowLen; i++)
            {
                weights[i] = Math.Max(4, (int)Math.Round(_deck[i].DurationSec));
            }

            var bestSum = 0;
            for (var i = 0; i < windowLen; i++)
            {
                var w = weights[i];
                if (w > cap) continue;
                for (var s = cap; s >= w; s--)
                {
                    if (!dpReach[s] && dpReach[s - w])
                    {
                        dpReach[s] = true;
                        dpPrevSum[s] = s - w;
                        dpUsedIdx[s] = i;
                        if (s > bestSum) bestSum = s;
                    }
                }
                if (bestSum >= cap - 1) break;
            }

            if (bestSum == 0) return chosen;

            var pickedIndices = new List<int>();
            var cur = bestSum;
            while (cur > 0 && dpUsedIdx[cur] >= 0)
            {
                pickedIndices.Add(dpUsedIdx[cur]);
                cur = dpPrevSum[cur];
            }

            // Remove chosen clips from _deck (descending index order) so unchosen clips stay in rotation
            pickedIndices.Sort((a, b) => b.CompareTo(a));
            foreach (var idx in pickedIndices)
            {
                chosen.Add(_deck[idx]);
                _deck.RemoveAt(idx);
            }

            // Shuffle playback order of the packed ads and avoid repeating the very last clip played
            for (var i = chosen.Count - 1; i > 0; i--)
            {
                var j = rng.Next(i + 1);
                (chosen[i], chosen[j]) = (chosen[j], chosen[i]);
            }
            if (chosen.Count > 1 && chosen[0].Index == _lastIndex)
            {
                (chosen[0], chosen[^1]) = (chosen[^1], chosen[0]);
            }
            if (chosen.Count > 0)
            {
                _lastIndex = chosen[^1].Index;
            }

            return chosen;
        }

        private void TopUpDeck()
        {
            if (_source.Count == 0) return;
            var existing = new HashSet<int>(_deck.Select(c => c.Index));
            var fresh = _source.Where(c => !existing.Contains(c.Index)).ToList();
            if (fresh.Count == 0) fresh = [.. _source];
            for (var i = fresh.Count - 1; i > 0; i--)
            {
                var j = _rng.Next(i + 1);
                (fresh[i], fresh[j]) = (fresh[j], fresh[i]);
            }
            if (_deck.Count == 0 && fresh.Count > 1 && fresh[0].Index == _lastIndex)
            {
                (fresh[0], fresh[^1]) = (fresh[^1], fresh[0]);
            }
            _deck.AddRange(fresh);
        }
    }

    /// <summary>
    /// Tracks a show's sequential in-order episode progression on a specific channel.
    /// Plays episodes in order from one season across non-consecutive slots and days,
    /// then pivots cleanly to another season (episodic sitcoms/cartoons) or advances to the next season (serialized dramas/anime).
    /// </summary>
    private sealed class SeriesArcCursor
    {
        private readonly List<List<ProgramItem>> _seasons;
        private readonly bool _isSerialized;
        private readonly Random _pivotRng;
        private int _seasonIdx;
        private int _epIdx;
        private int _airedInArc;
        private int _arcLimit;

        private SeriesArcCursor(List<List<ProgramItem>> seasons, bool isSerialized, int seed, int startSeason, int startEp)
        {
            _seasons = seasons;
            _isSerialized = isSerialized;
            _pivotRng = new Random(seed);
            // Create always passes in-range indexes
            _seasonIdx = startSeason;
            _epIdx = startEp;
            _airedInArc = 0;
            _arcLimit = isSerialized ? int.MaxValue : _pivotRng.Next(6, 13);
        }

        public static SeriesArcCursor Create(ProgramItem sample, List<List<ProgramItem>> seasons, int channelNumber, int daysSinceEpoch)
        {
            var isEpisodic = sample.IsKidsFriendly
                || HasGenre(sample, "Comedy", "Animation", "Family", "Reality")
                && !sample.IsAnime
                && !HasGenre(sample, "Drama", "Crime", "Mystery", "Thriller");
            var isSerialized = !isEpisodic;

            var baseSeed = StableSeed(channelNumber, StableGuidHash(sample.SeriesId), 20140519);
            var initRng = new Random(baseSeed);

            // Each channel sharing a show gets its own deterministic start season
            var startSeason = seasons.Count > 1 ? initRng.Next(seasons.Count) : 0;
            // Advance across calendar days (4 episodes/day, 12 on 24/7 channels) so the next day continues in order
            var totalAdvances = daysSinceEpoch * (channelNumber >= SeriesChannelsFrom ? 12 : 4);
            var curSeason = startSeason;
            var curEp = 0;

            if (isSerialized)
            {
                // Seasons come from GroupBy and are never empty, so flatTotal >= 1
                var flatTotal = seasons.Sum(s => s.Count);
                var offset = totalAdvances % flatTotal;
                for (var s = 0; s < seasons.Count; s++)
                {
                    var idx = (startSeason + s) % seasons.Count;
                    if (offset < seasons[idx].Count)
                    {
                        curSeason = idx;
                        curEp = offset;
                        break;
                    }
                    offset -= seasons[idx].Count;
                }
            }
            else
            {
                // Episodic show: advance through season arcs (8 episodes per arc -> pivot season)
                var arcSize = 8;
                var completedArcs = totalAdvances / arcSize;
                curSeason = seasons.Count > 1 ? (startSeason + completedArcs * 3 + completedArcs) % seasons.Count : 0;
                curEp = (totalAdvances % arcSize) % seasons[curSeason].Count;
            }

            return new SeriesArcCursor(seasons, isSerialized, StableSeed(baseSeed, daysSinceEpoch), curSeason, curEp);
        }

        public ProgramItem? TakeNext(Dictionary<Guid, List<(DateTime Start, DateTime End)>> occupiedItems, DateTime cursorUtc, bool allowFallback)
        {
            var maxSteps = Math.Min(12, _seasons.Sum(s => s.Count));
            for (var step = 0; step < maxSteps; step++)
            {
                var ep = _seasons[_seasonIdx][_epIdx];
                Advance();

                if (!IsOccupied(occupiedItems, ep.Id, cursorUtc, cursorUtc.AddSeconds(SlotSpanSec(ep))))
                {
                    return ep;
                }
            }

            return allowFallback ? _seasons[_seasonIdx][_epIdx] : null;
        }

        private void Advance()
        {
            _epIdx++;
            _airedInArc++;

            var seasonFinished = _epIdx >= _seasons[_seasonIdx].Count;
            var arcFinished = !_isSerialized && _airedInArc >= _arcLimit;

            if (seasonFinished || arcFinished)
            {
                _airedInArc = 0;
                if (_seasons.Count > 1)
                {
                    if (_isSerialized)
                    {
                        _seasonIdx = (_seasonIdx + 1) % _seasons.Count;
                    }
                    else
                    {
                        // Pivot to a different season for episodic shows
                        var nextSeason = _pivotRng.Next(_seasons.Count);
                        if (nextSeason == _seasonIdx) nextSeason = (_seasonIdx + 1) % _seasons.Count;
                        _seasonIdx = nextSeason;
                        _arcLimit = _pivotRng.Next(6, 13);
                    }
                }
                _epIdx = 0;
            }
        }
    }

    // Recently-aired key: the series for episodes, the item itself for movies
    private static Guid RecencyKey(ProgramItem p) => p.IsEpisode ? p.SeriesId : p.Id;

    private static ProgramItem PickUniqueSpontaneousItem(
        VirtualChannel ch,
        List<ProgramItem> pool,
        DateTime cursorUtc,
        DateTime localTime,
        SeasonInfo season,
        bool seasonalEnabled,
        Random rng,
        Queue<Guid> recentKeys,
        Dictionary<Guid, List<(DateTime Start, DateTime End)>> occupiedItems,
        Dictionary<Guid, List<(DateTime Start, DateTime End)>> occupiedSeries)
    {
        // Pools over 260 items are sampled with the channel RNG to bound the cost per pick
        var workingPool = pool;
        if (pool.Count > 260)
        {
            var sampled = new List<ProgramItem>(260);
            for (var s = 0; s < 260; s++)
            {
                sampled.Add(pool[rng.Next(pool.Count)]);
            }
            workingPool = sampled;
        }

        var estEnd = cursorUtc.AddSeconds(1800);

        // Tier 1: Not recently aired here AND neither exact ItemId nor SeriesId currently airing on any other channel
        var candidates = workingPool.Where(p =>
        {
            return !recentKeys.Contains(RecencyKey(p))
                && !IsOccupied(occupiedItems, p.Id, cursorUtc, cursorUtc.AddSeconds(SlotSpanSec(p)))
                && (p.SeriesId == Guid.Empty || !IsOccupied(occupiedSeries, p.SeriesId, cursorUtc, estEnd));
        }).ToList();

        // Tier 2: Allow the same SeriesId (e.g. a 24/7 channel and a genre channel) only for a different episode (ItemId not occupied)
        if (candidates.Count == 0)
        {
            candidates = workingPool.Where(p =>
                !IsOccupied(occupiedItems, p.Id, cursorUtc, cursorUtc.AddSeconds(SlotSpanSec(p))))
                .ToList();
        }

        // Tier 3: Last-resort fallback if library is tiny and every item in this channel is busy
        if (candidates.Count == 0)
        {
            candidates = workingPool;
        }

        var localHour = localTime.Hour;
        var isWeekend = localTime.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        var weights = new double[candidates.Count];
        var total = 0.0;

        for (var i = 0; i < candidates.Count; i++)
        {
            var item = candidates[i];
            var w = 1.0;

            // Strong Studio affinity when configured via channel overrides
            if (ch.PreferredStudios.Length > 0 && HasStudio(item, ch.PreferredStudios))
            {
                w *= 12.0;
            }

            // Seasonal / holiday programming boost (strongest on Ch 239 / Family Nights / Cozy Cinema, weaker elsewhere)
            if (seasonalEnabled && (item.SeasonFlags & season.Flag) != 0)
            {
                var isHolidayPush = season.Flag is SeasonFlags.Holiday or SeasonFlags.Halloween;
                var isHolidayHome = ch.Number is SeasonalChannelNumber or 311 or 312;
                w *= isHolidayHome ? 14.0 : (isHolidayPush ? 6.5 : 2.8);
            }

            // Daypart programming mood (probabilistic weights, not a fixed grid)
            if (localHour is >= 6 and < 12)
            {
                // Morning cartoons / sitcom reruns / lighter fare (boosted more on weekend mornings)
                if (item.IsKidsFriendly || HasGenre(item, "Animation", "Comedy", "Family")) w *= isWeekend ? 3.0 : 2.2;
                if (HasGenre(item, "Horror")) w *= 0.15;
                if (!item.IsEpisode && ch.Category is "Entertainment" or "Comedy") w *= 0.45;
            }
            else if (localHour is >= 12 and < 18)
            {
                // Daytime syndicated TV episodes & weekend afternoon movies
                if (item.IsEpisode && !isWeekend) w *= 1.8;
                if (!item.IsEpisode && isWeekend) w *= 1.6;
            }
            else if (localHour is >= 19 and < 23)
            {
                // Prime Time (7 PM - 11 PM): marquee dramas, blockbuster movies, high-rated shows
                if ((item.CommunityRating ?? 0) >= 7.6f) w *= 2.4;
                if (!item.IsEpisode && ch.Category is "Entertainment" or "Movies" or "Premium") w *= 1.7;
            }
            else if (localHour >= 23 || localHour < 6)
            {
                // Late night: adult animation / anime / horror / thrillers / crime / sci-fi
                if (HasGenre(item, "Thriller", "Horror", "Crime", "Science Fiction", "Animation", "Anime")) w *= 2.3;
            }

            // Spontaneous daily randomness factor
            w *= 0.50 + rng.NextDouble() * 1.15;
            weights[i] = w;
            total += w;
        }

        var pick = rng.NextDouble() * total;
        var acc = 0.0;
        for (var i = 0; i < candidates.Count; i++)
        {
            acc += weights[i];
            if (pick <= acc) return candidates[i];
        }

        return candidates[^1];
    }

    private static ScheduleSegment? FindSegmentAt(List<ScheduleSegment> segments, DateTime utcNow)
        => segments.FirstOrDefault(s => s.StartUtc <= utcNow && s.EndUtc > utcNow) ?? segments.FirstOrDefault();

    private static List<object> CollapseProgramsForEpg(List<ScheduleSegment> segments, DateTime windowStart, DateTime windowEnd)
    {
        var raw = new List<ScheduleSegment>();
        var seenPrograms = new HashSet<string>();

        foreach (var seg in segments)
        {
            if (seg.IsCommercial) continue;
            var key = $"{seg.ItemId:N}:{seg.ProgramStartUtc.Ticks}";
            if (!seenPrograms.Add(key)) continue;
            if (seg.ProgramEndUtc <= windowStart || seg.ProgramStartUtc >= windowEnd) continue;
            raw.Add(seg);
        }

        var programs = new List<object>();
        DateTime? lastVisualEnd = null;

        for (var i = 0; i < raw.Count; i++)
        {
            var seg = raw[i];
            var start = seg.ProgramStartUtc < windowStart ? windowStart : seg.ProgramStartUtc;
            var nextStart = (i + 1 < raw.Count) ? raw[i + 1].ProgramStartUtc : seg.ProgramEndUtc;
            var end = (nextStart > seg.ProgramEndUtc && (nextStart - seg.ProgramEndUtc).TotalMinutes <= 10)
                ? nextStart
                : seg.ProgramEndUtc;
            if (end > windowEnd) end = windowEnd;
            if (end <= start) continue;

            if (lastVisualEnd.HasValue && start < lastVisualEnd.Value)
            {
                start = lastVisualEnd.Value;
                if (end <= start) continue;
            }

            // Never stretch a tiny leftover tail at windowStart by +30m (which shifts the actual airing show off the NOW line):
            // if a finishing show has < 90 seconds left at the left edge of the guide, drop the sliver so the next show aligns cleanly.
            if (start == windowStart && (end - start).TotalSeconds < 90 && i + 1 < raw.Count)
            {
                continue;
            }

            lastVisualEnd = end;

            programs.Add(new
            {
                itemId = seg.ItemId.ToString("N"),
                seriesId = seg.SeriesId != Guid.Empty ? seg.SeriesId.ToString("N") : null,
                title = seg.Title,
                episodeTitle = seg.EpisodeTitle,
                episodeCode = seg.EpisodeCode,
                overview = seg.Overview,
                year = seg.Year,
                officialRating = seg.OfficialRating,
                communityRating = seg.CommunityRating,
                startUtc = seg.ProgramStartUtc.ToString("O"),
                endUtc = seg.ProgramEndUtc.ToString("O"),
                clampedStartUtc = start.ToString("O"),
                clampedEndUtc = end.ToString("O")
            });

            if (programs.Count >= 20) break;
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
            isMidRoll = seg.IsMidRollCommercial,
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

    private static DateTime FloorToHalfHour(DateTime dt)
        => new(dt.Year, dt.Month, dt.Day, dt.Hour, dt.Minute < 30 ? 0 : 30, 0, DateTimeKind.Utc);

    private static DateTime CeilToHalfHour(DateTime dt)
    {
        var floored = FloorToHalfHour(dt);
        return dt > floored ? floored.AddMinutes(30) : floored;
    }

    private static DateTime CeilToQuarterHour(DateTime dt)
    {
        var q = (dt.Minute / 15) * 15;
        var floored = new DateTime(dt.Year, dt.Month, dt.Day, dt.Hour, q, 0, DateTimeKind.Utc);
        return dt > floored ? floored.AddMinutes(15) : floored;
    }

    [Flags]
    private enum SeasonFlags
    {
        None = 0,
        Holiday = 1 << 0,
        Halloween = 1 << 1,
        Autumn = 1 << 2,
        Spring = 1 << 3,
        Summer = 1 << 4,
        Winter = 1 << 5
    }

    private sealed record SeasonInfo(string Id, string Label, string CallSign, string ChannelName, string Color, SeasonFlags Flag);

    private enum DaypartFlipKind
    {
        None = 0,
        ToonLateNight = 1,
        KidsRetroNite = 2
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
    }

    private sealed class DayBroadcastPlan
    {
        public Dictionary<string, List<ScheduleSegment>> ChannelSchedules { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class VirtualChannel
    {
        public string Id { get; init; } = string.Empty;
        public int Number { get; init; }
        public string CallSign { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string? NightCallSign { get; init; }
        public string? NightName { get; init; }
        public string? LateNightCallSign { get; init; }
        public string? LateNightName { get; init; }
        public string Category { get; init; } = string.Empty;
        public string BadgeColor { get; init; } = "#38bdf8";
        public string[] PreferredStudios { get; init; } = [];
        public bool IsKids { get; init; }
        public bool IsPremium { get; init; }
        public bool PreferDoubleRuns { get; init; }
        public DaypartFlipKind DaypartFlip { get; init; }
        public List<ProgramItem> Pool { get; init; } = [];
        public List<ProgramItem> NightPool { get; init; } = [];

        public bool IsKidsChannelNow(DateTime localTime)
        {
            if (DaypartFlip != DaypartFlipKind.None)
            {
                return !IsNightHour(localTime.Hour);
            }
            return IsKids;
        }

        public List<ProgramItem> GetActivePool(DateTime localTime)
        {
            if (DaypartFlip != DaypartFlipKind.None && IsNightHour(localTime.Hour))
            {
                // AddCh sets NightPool to the day pool when no night pool is given
                return NightPool;
            }
            return Pool;
        }
    }

    private sealed class ProgramItem
    {
        public Guid Id { get; init; }
        public Guid SeriesId { get; init; }
        public bool IsEpisode { get; init; }
        public int SeasonNumber { get; init; }
        public int EpisodeNumber { get; init; }
        public string Title { get; init; } = string.Empty;
        public string EpisodeTitle { get; init; } = string.Empty;
        public string EpisodeCode { get; init; } = string.Empty;
        public string Overview { get; init; } = string.Empty;
        public int? Year { get; init; }
        public string OfficialRating { get; init; } = string.Empty;
        public float? CommunityRating { get; init; }
        public List<string> Genres { get; init; } = [];
        public List<string> Studios { get; init; } = [];
        public bool IsKidsFriendly { get; init; }
        public bool IsAnime { get; init; }
        public SeasonFlags SeasonFlags { get; init; }
        public double DurationSec { get; init; }
    }

    private sealed class ScheduleSegment
    {
        public bool IsCommercial { get; init; }
        public bool IsMidRollCommercial { get; init; }
        public bool IsKidsCommercial { get; init; }
        public string CommercialKind { get; init; } = string.Empty;
        public int CommercialFileIndex { get; init; } = -1;
        public Guid TrailerItemId { get; init; }
        public Guid PromoItemId { get; init; }
        public string PromoTitle { get; init; } = string.Empty;
        public int? PromoYear { get; init; }
        public Guid ItemId { get; init; }
        public Guid SeriesId { get; init; }
        public string Title { get; init; } = string.Empty;
        public string EpisodeTitle { get; init; } = string.Empty;
        public string EpisodeCode { get; init; } = string.Empty;
        public string Overview { get; init; } = string.Empty;
        public int? Year { get; init; }
        public string OfficialRating { get; init; } = string.Empty;
        public float? CommunityRating { get; init; }
        public DateTime StartUtc { get; init; }
        public DateTime EndUtc { get; init; }
        public DateTime ProgramStartUtc { get; init; }
        public DateTime ProgramEndUtc { get; init; }
        public double MediaStartOffsetSec { get; init; }
    }

    public sealed class CommercialClip
    {
        public int Index { get; init; }
        public string FilePath { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public double DurationSec { get; init; }
        public bool IsKids { get; init; }
    }

    private sealed record LocalTrailerRef(Guid TrailerId, Guid MovieId, string MovieTitle, int? Year, double DurationSec);
}
