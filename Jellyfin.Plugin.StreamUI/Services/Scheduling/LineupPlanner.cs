using System.Collections.Concurrent;

namespace Jellyfin.Plugin.StreamUI.Services.Scheduling;

/// <summary>How a line-up is made from a catalog.</summary>
/// <param name="CardsWithoutClips">With breaks on but nothing to play: a short card between shows instead of no breaks.</param>
internal sealed record LineupOptions(
    ScheduleClock Clock, bool Breaks, bool CardsWithoutClips, int MaxBreakSeconds, bool SeasonalProgramming);

/// <summary>All channels' schedules for one broadcast day.</summary>
internal sealed record DayPlan(DateTime Date, IReadOnlyDictionary<string, ChannelDay> Channels);

/// <summary>
/// Plans broadcast days for all channels of a catalog. The same catalog, options and date always give the same plan, and
/// a day never depends on earlier ones: where a channel's day starts and ends follows from the date alone.
/// </summary>
internal sealed class LineupPlanner
{
    // More distinct lengths than this never make a stretch of time fillable that wasn't already
    private const int MaxDistinctSlots = 400;

    private const int HourSeconds = 3600;

    // Only the last hours of a day may have to choose shows by their length
    private const int FlexibleHours = 6;

    private readonly ChannelCatalog _catalog;
    private readonly Dictionary<string, VirtualChannel> _channels;
    private readonly LineupOptions _options;
    private readonly BreakPlanner _regular;
    private readonly BreakPlanner _kids;
    private readonly BreakPlanner _premium;
    private readonly ConcurrentDictionary<DateTime, Lazy<DayPlan>> _days = new();
    private readonly ConcurrentDictionary<(string ChannelId, SeasonFlags Season), Lazy<ShowLoop?>> _loops = new();

    public LineupPlanner(ChannelCatalog catalog, LineupOptions options)
    {
        _catalog = catalog;
        _channels = catalog.Channels.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
        _options = options;
        _regular = CreateBreakPlanner(kids: false, premium: false);
        _kids = CreateBreakPlanner(kids: true, premium: false);
        _premium = CreateBreakPlanner(kids: false, premium: true);
    }

    public LineupOptions Options => _options;

    public DayPlan GetDay(DateTime date)
    {
        // Lazy makes concurrent first requests (guide, tune and stream arrive together on a zap) share one build
        var day = _days.GetOrAdd(date, d => new Lazy<DayPlan>(() => BuildDay(d)));
        try
        {
            return day.Value;
        }
        catch
        {
            // Lazy keeps exceptions; drop the entry so the next request tries again
            _days.TryRemove(new KeyValuePair<DateTime, Lazy<DayPlan>>(date, day));
            throw;
        }
        finally
        {
            foreach (var old in _days.Keys)
            {
                if (old < date.AddDays(-2)) _days.TryRemove(old, out _);
            }
        }
    }

    /// <summary>The channel's day that a moment belongs to.</summary>
    public ChannelDay? GetChannelDay(string channelId, DateTime utc)
    {
        var date = _options.Clock.BroadcastDate(utc);
        if (!GetDay(date).Channels.TryGetValue(channelId, out var day)) return null;

        // Some channels hand over after 6 AM, when the last programme of the day before is over
        return utc >= day.StartUtc ? day : GetDay(date.AddDays(-1)).Channels.GetValueOrDefault(channelId);
    }

    public ScheduleSegment? SegmentAt(string channelId, DateTime utc) => GetChannelDay(channelId, utc)?.SegmentAt(utc);

    /// <summary>The programmes on air at some point between two moments, in order.</summary>
    public IEnumerable<ScheduledProgram> ProgramsBetween(string channelId, DateTime fromUtc, DateTime toUtc)
    {
        for (var at = fromUtc; at < toUtc;)
        {
            if (GetChannelDay(channelId, at) is not { } day || day.EndUtc <= at) yield break;

            foreach (var program in day.Programs)
            {
                if (program.EndUtc > at && program.StartUtc < toUtc) yield return program;
            }

            at = day.EndUtc;
        }
    }

    private DayPlan BuildDay(DateTime date)
    {
        var season = SeasonInfo.For(date);
        var onAir = new OnAirTimes();
        var channels = new Dictionary<string, ChannelDay>(StringComparer.OrdinalIgnoreCase);

        // Loops have no choice, so they go first. Then channels with the smallest, most specific pools, so niche and 24/7
        // channels get priority and larger channels route around them.
        var ordered = _catalog.Channels
            .Select(c => (Channel: c.For(season), Loop: GetLoop(c, season)))
            .OrderBy(c => c.Loop is null)
            .ThenBy(c => c.Channel.Pool.Count)
            .ThenBy(c => c.Channel.Number);
        foreach (var (channel, loop) in ordered)
        {
            var start = DayStart(channel.Id, date);
            var end = DayStart(channel.Id, date.AddDays(1));
            channels[channel.Id] = new ChannelDayBuilder(_catalog, _options, channel, date, onAir, DayBreaks(channel), _regular)
                .Build(start, end, loop);
        }

        return new DayPlan(date, channels);
    }

    private BreakPlanner DayBreaks(VirtualChannel channel)
        => channel.IsPremium ? _premium : channel.IsKids ? _kids : _regular;

    private BreakPlanner CreateBreakPlanner(bool kids, bool premium)
    {
        if (!_options.Breaks) return BreakPlanner.WithoutBreaks;

        var supply = new BreakSupply(BreakClips(kids, premium), _options.MaxBreakSeconds);
        if (supply.IsEmpty && !_options.CardsWithoutClips) return BreakPlanner.WithoutBreaks;

        return premium ? BreakPlanner.ForPremiumChannel(supply) : BreakPlanner.ForChannel(supply);
    }

    private IEnumerable<BreakClip> BreakClips(bool kids, bool premium)
    {
        var trailers = _catalog.Trailers
            .Where(t => !kids || t.IsKidsSafe)
            .Select(t => new BreakClip(BreakPlanner.AirSeconds(t.RuntimeTicks), t.MovieTitle, TrailerId: t.TrailerId, MovieId: t.MovieId));

        // Premium cinema channels play trailers, not cable ads
        if (premium) return trailers;

        var kidsClips = _catalog.Clips.Where(c => c.IsKids).ToList();
        var otherClips = _catalog.Clips.Where(c => !c.IsKids).ToList();
        var (preferred, fallback) = kids ? (kidsClips, otherClips) : (otherClips, kidsClips);
        if (preferred.Count == 0)
        {
            (preferred, fallback) = (fallback, []);
        }

        var clips = preferred.Select(c => ToBreakClip(c, isFallback: false)).ToList();
        // A handful of kids clips would repeat all day, so other ads may join them; otherwise the other kind only
        // helps out when the preferred clips can't fill one break
        if (kids ? kidsClips.Count < 10 : !CanFillABreak(clips))
        {
            clips.AddRange(fallback.Select(c => ToBreakClip(c, isFallback: true)));
        }

        if (!CanFillABreak(clips))
        {
            var onlyHelp = clips.Count > 0;
            clips.AddRange(trailers.Select(t => t with { IsFallback = onlyHelp }));
        }

        return clips;
    }

    private bool CanFillABreak(List<BreakClip> clips)
        => clips.Where(c => c.Seconds <= _options.MaxBreakSeconds).Sum(c => (long)c.Seconds) >= _options.MaxBreakSeconds;

    private static BreakClip ToBreakClip(AdClip clip, bool isFallback)
        => new(BreakPlanner.AirSeconds(clip.RuntimeTicks), clip.Title, FileIndex: clip.Index, IsFallback: isFallback);

    /// <summary>
    /// When a channel's broadcast day starts, which is also when its day before ends. Both sides must agree on it without
    /// knowing each other, so it only depends on the date.
    /// </summary>
    private DateTime DayStart(string channelId, DateTime date)
    {
        // The day that ends here decides, which matters to a channel that changes with the season
        var season = SeasonInfo.For(date.AddDays(-1));
        var six = _options.Clock.DayStartUtc(date);
        return GetLoop(_channels[channelId], season)?.NextChange(six) ?? six;
    }

    /// <summary>
    /// Channels hand over at 6 AM sharp if their shows can fill any stretch of a few hours to the second, which leaves the
    /// rest of the day free. Others, like a single show whose episodes are all about 22 minutes long, play in a loop and
    /// hand over at the first change of shows after 6 AM. Null means 6 AM sharp.
    /// </summary>
    private ShowLoop? GetLoop(VirtualChannel channel, SeasonInfo season)
        => _loops.GetOrAdd(
            (channel.Id, channel.Seasons is null ? SeasonFlags.None : season.Flag),
            _ => new Lazy<ShowLoop?>(() =>
            {
                var version = channel.For(season);
                var breaks = DayBreaks(version);
                return CanFillAnyDay(version, breaks) ? null : new ShowLoop(version.Pool, breaks, StableHash.Seed(version.Number, 5081));
            })).Value;

    private bool CanFillAnyDay(VirtualChannel channel, BreakPlanner breaks)
    {
        // Without clips, slots have no room to give. A few shows of an odd length don't help much then: they would run
        // again and again to make a day come out even.
        if (breaks.Supply.IsEmpty && channel.DaypartFlip == DaypartFlipKind.None)
        {
            return DayFit.CanFillWithoutRepeats(
                channel.Pool.Select(p => breaks.Lengths(p.RuntimeTicks)), FlexibleHours * HourSeconds, 25 * HourSeconds);
        }

        return new DayFit(25 * HourSeconds, SlotsOf(channel.Pool, breaks), NightSlots(channel, 10 * HourSeconds, 0))
            .CanFillAll(FlexibleHours * HourSeconds, 25 * HourSeconds);
    }

    private NightSlots? NightSlots(VirtualChannel channel, int startsBeforeEnd, int endsBeforeEnd)
        => channel.DaypartFlip == DaypartFlipKind.None
            ? null
            : new NightSlots(SlotsOf(channel.NightPool, _regular), startsBeforeEnd, endsBeforeEnd);

    internal static IEnumerable<SlotLengths> SlotsOf(List<ProgramItem> pool, BreakPlanner breaks)
        => pool.Select(p => breaks.Lengths(p.RuntimeTicks)).Distinct().Take(MaxDistinctSlots);
}

/// <summary>When items and series are on air across all channels of a day, so channels can avoid each other.</summary>
internal sealed class OnAirTimes
{
    private readonly Dictionary<Guid, List<(DateTime Start, DateTime End)>> _times = [];

    public bool IsOnAir(Guid id, DateTime startUtc, DateTime endUtc)
    {
        if (!_times.TryGetValue(id, out var times)) return false;
        foreach (var (start, end) in times)
        {
            if (start < endUtc && end > startUtc) return true;
        }

        return false;
    }

    public void Add(ProgramItem item, DateTime startUtc, DateTime endUtc)
    {
        Add(item.Id, startUtc, endUtc);
        if (item.SeriesId != Guid.Empty) Add(item.SeriesId, startUtc, endUtc);
    }

    private void Add(Guid id, DateTime startUtc, DateTime endUtc)
    {
        if (!_times.TryGetValue(id, out var times))
        {
            _times[id] = times = [];
        }

        times.Add((startUtc, endUtc));
    }
}
