using System.Collections.Concurrent;

namespace Jellyfin.Plugin.StreamUI.Services.Scheduling;

/// <summary>One break: whole clips first, then a silent "Station Break" card for the rest. Either can be zero.</summary>
internal readonly record struct PlannedBreak(long ClipTicks, long CardTicks)
{
    public long Ticks => ClipTicks + CardTicks;
}

/// <summary>A programme's slot: the item in one or more acts, a break between acts, and one after the show.</summary>
internal sealed record SlotPlan(long SlotTicks, IReadOnlyList<PlannedBreak> MidBreaks, PlannedBreak EndBreak)
{
    public IEnumerable<PlannedBreak> Breaks => MidBreaks.Append(EndBreak);
}

/// <summary>
/// Decides how many ad breaks a programme gets and how long they are. It first works out what the clips can
/// really fill and then sizes the breaks, so there is never a long silent card or an over-long last break.
/// All slots and breaks are whole seconds, given in ticks.
/// </summary>
internal sealed class BreakPlanner
{
    /// <summary>From this length on, acts last at least <see cref="MinActLong"/>.</summary>
    public static readonly TimeSpan LongItem = TimeSpan.FromMinutes(50);

    public static readonly TimeSpan MinActShort = TimeSpan.FromMinutes(7);
    public static readonly TimeSpan MinActLong = TimeSpan.FromMinutes(12);

    /// <summary>Breaks take at most this share of a slot.</summary>
    public const double MaxBreakShare = 0.27;

    /// <summary>Break length when a slot can't end on a clock mark anyway.</summary>
    public const int UsualBreakSeconds = 75;

    /// <summary>Longest silent card. Without any clips it is the whole break between two shows.</summary>
    public const int MaxCardSeconds = 30;

    /// <summary>Card between shows when it doesn't help to reach a clock mark.</summary>
    public const int UsualCardSeconds = 15;

    /// <summary>After a break the show resumes this much before the point it stopped at.</summary>
    public const int RecapSeconds = 2;

    /// <summary>A card shorter than this would only flash.</summary>
    public const int MinCardSeconds = 5;

    public const int MinMidBreakSeconds = 15;

    private const int MaxMidBreaks = 25;

    // Without clip-sized steps to respect, act lengths aim for these when the slot ends unaligned
    private static readonly TimeSpan UsualActShort = TimeSpan.FromMinutes(12);
    private static readonly TimeSpan UsualActLong = TimeSpan.FromMinutes(22);

    private readonly BreakSupply _supply;
    private readonly bool _breaks;
    private readonly bool _allowMidBreaks;
    private readonly int _markMinutes;

    // _fewestMids[x] = the fewest mid-show breaks with which x seconds on top of the item work, or -1
    private readonly int[] _fewestMids;
    private readonly ConcurrentDictionary<long, SlotLengths> _lengths = new();

    private BreakPlanner(BreakSupply supply, bool breaks, bool allowMidBreaks, int markMinutes)
    {
        _supply = supply;
        _breaks = breaks;
        _allowMidBreaks = allowMidBreaks && !supply.IsEmpty;
        _markMinutes = markMinutes;
        _fewestMids = breaks ? FindFewestMids() : [0];
    }

    /// <summary>What plays in the breaks.</summary>
    public BreakSupply Supply => _supply;

    /// <summary>Shows run back to back.</summary>
    public static BreakPlanner WithoutBreaks { get; } = new(new BreakSupply([], 0), breaks: false, allowMidBreaks: false, 30);

    /// <summary>Breaks between and inside shows, preferring slots that end on :00 or :30.</summary>
    public static BreakPlanner ForChannel(BreakSupply supply) => new(supply, breaks: true, allowMidBreaks: true, 30);

    /// <summary>Premium channels: one break after the film, preferring slots that end on a quarter hour.</summary>
    public static BreakPlanner ForPremiumChannel(BreakSupply supply) => new(supply, breaks: true, allowMidBreaks: false, 15);

    /// <summary>The airtime of an item without breaks: its runtime rounded up to a whole second.</summary>
    public static int AirSeconds(long runtimeTicks)
        => (int)((runtimeTicks + TimeSpan.TicksPerSecond - 1) / TimeSpan.TicksPerSecond);

    /// <summary>The shortest act allowed for an item of this length.</summary>
    public static TimeSpan MinAct(long runtimeTicks) => runtimeTicks < LongItem.Ticks ? MinActShort : MinActLong;

    /// <summary>The preferred slot for an item that starts at a given moment.</summary>
    public SlotPlan Plan(long runtimeTicks, DateTime startUtc, ScheduleClock clock)
        => PlanAligned(runtimeTicks, startUtc, clock) ?? PlanUsual(runtimeTicks);

    /// <summary>The shortest slot that ends on a clock mark, or null if the rules rule out every one.</summary>
    public SlotPlan? PlanAligned(long runtimeTicks, DateTime startUtc, ScheduleClock clock)
    {
        if (!_breaks) return null;

        var showEnd = startUtc.AddSeconds(AirSeconds(runtimeTicks));
        var toMark = (int)((clock.Ceiling(showEnd, _markMinutes) - showEnd).Ticks / TimeSpan.TicksPerSecond);
        var allowed = MaxExtraSeconds(runtimeTicks);
        for (var extra = toMark; extra <= allowed; extra += _markMinutes * 60)
        {
            if (Plan(runtimeTicks, extra) is { } aligned) return aligned;
        }

        return null;
    }

    /// <summary>How many breaks <see cref="PlanUsual"/> goes for, with the one after the show.</summary>
    public int UsualBreaks(long runtimeTicks)
    {
        var usualAct = runtimeTicks < LongItem.Ticks ? UsualActShort : UsualActLong;
        var acts = Math.Max(2, (int)Math.Round((double)runtimeTicks / usualAct.Ticks, MidpointRounding.AwayFromZero));
        return Math.Min(acts, MidBreakLimit(runtimeTicks) + 1);
    }

    /// <summary>
    /// The slot an item gets when it can't end on a clock mark: modest breaks, the same whatever the time is.
    /// </summary>
    /// <param name="breakSeconds">Lengths to use for the breaks, which clips must be able to fill.</param>
    public SlotPlan PlanUsual(long runtimeTicks, IReadOnlyList<int>? breakSeconds = null)
    {
        if (!_breaks) return ToPlan(runtimeTicks, 0, 0)!;

        var allowed = MaxExtraSeconds(runtimeTicks);
        if (_supply.IsEmpty) return ToPlan(runtimeTicks, Math.Min(UsualCardSeconds, allowed), 0)!;

        breakSeconds ??= Enumerable.Repeat(_supply.NearestFill(UsualBreakSeconds), UsualBreaks(runtimeTicks)).ToArray();
        for (var mids = breakSeconds.Count - 1; mids >= 0; mids--)
        {
            var extra = breakSeconds.Take(mids + 1).Sum() + (mids * RecapSeconds);
            if (extra <= allowed
                && breakSeconds.Take(mids).All(s => s >= MinMidBreakSeconds)
                && Plan(runtimeTicks, extra) is not null)
            {
                return new SlotPlan(
                    (AirSeconds(runtimeTicks) + extra) * TimeSpan.TicksPerSecond,
                    [.. breakSeconds.Take(mids).Select(s => new PlannedBreak(s * TimeSpan.TicksPerSecond, 0))],
                    new PlannedBreak(breakSeconds[mids] * TimeSpan.TicksPerSecond, 0));
            }
        }

        // Too short an item for a usual break: whatever clip still fits, or nothing
        return ToPlan(runtimeTicks, _supply.Fill(allowed), 0)!;
    }

    /// <summary>The slot that takes exactly this many seconds more than the item, or null if the rules rule it out.</summary>
    public SlotPlan? Plan(long runtimeTicks, int extraSeconds)
    {
        if (extraSeconds < 0 || extraSeconds > MaxExtraSeconds(runtimeTicks))
        {
            return null;
        }

        var mids = _fewestMids[extraSeconds];
        return mids < 0 || mids > MidBreakLimit(runtimeTicks) ? null : ToPlan(runtimeTicks, extraSeconds, mids);
    }

    /// <summary>Whether this much break time can be shared by some mid-show breaks and one after the show.</summary>
    public bool CanSplit(int seconds, int midBreaks) => TrySplit(seconds, stackalloc int[midBreaks], out _);

    /// <summary>How much of a break after the show is clips; a card covers the rest.</summary>
    public int EndClipSeconds(int seconds) => TrySplit(seconds, [], out var end) ? end.Clips : 0;

    /// <summary>Every slot length this planner can give an item.</summary>
    public SlotLengths Lengths(long runtimeTicks)
    {
        // The rules count whole seconds, so all runtimes between two seconds have the same slot lengths
        var fraction = runtimeTicks % TimeSpan.TicksPerSecond;
        return _lengths.GetOrAdd(
            fraction == 0 ? runtimeTicks : runtimeTicks - fraction + 1,
            static (ticks, planner) => planner.FindLengths(ticks),
            this);
    }

    /// <summary>
    /// Divides an item into acts of whole seconds (the last one keeps the fraction): never shorter than the minimum,
    /// roughly even, with a somewhat shorter first act.
    /// </summary>
    public static long[] SplitIntoActs(long runtimeTicks, int actCount, Random rng)
    {
        if (actCount <= 1) return [runtimeTicks];

        var weights = new double[actCount];
        for (var i = 0; i < actCount; i++)
        {
            weights[i] = (i == 0 && actCount >= 3 ? 0.78 : 1.0) * (0.9 + (rng.NextDouble() * 0.2));
        }

        var total = weights.Sum();
        var minSeconds = (long)MinAct(runtimeTicks).TotalSeconds;
        var spareSeconds = Math.Max(0, (runtimeTicks / TimeSpan.TicksPerSecond) - (actCount * minSeconds));
        var acts = new long[actCount];
        var left = runtimeTicks;
        for (var i = 0; i < actCount - 1; i++)
        {
            acts[i] = (minSeconds + (long)(spareSeconds * weights[i] / total)) * TimeSpan.TicksPerSecond;
            left -= acts[i];
        }

        acts[^1] = left;
        return acts;
    }

    private SlotLengths FindLengths(long runtimeTicks)
    {
        var airSeconds = AirSeconds(runtimeTicks);
        var limit = MaxExtraSeconds(runtimeTicks);
        var midLimit = MidBreakLimit(runtimeTicks);
        var ranges = new List<(int From, int To)>();
        for (var extra = 0; extra <= limit; extra++)
        {
            if (_fewestMids[extra] < 0 || _fewestMids[extra] > midLimit)
            {
                continue;
            }

            if (ranges.Count > 0 && ranges[^1].To == airSeconds + extra - 1)
            {
                ranges[^1] = (ranges[^1].From, airSeconds + extra);
            }
            else
            {
                ranges.Add((airSeconds + extra, airSeconds + extra));
            }
        }

        return new SlotLengths(airSeconds, [.. ranges]);
    }

    private int MaxExtraSeconds(long runtimeTicks)
    {
        if (!_breaks)
        {
            return 0;
        }

        // breaks <= share * (item + breaks)
        var seconds = runtimeTicks / TimeSpan.TicksPerSecond;
        return (int)Math.Min(seconds * MaxBreakShare / (1 - MaxBreakShare), _fewestMids.Length - 1);
    }

    private int MidBreakLimit(long runtimeTicks)
        => _allowMidBreaks ? (int)Math.Clamp((runtimeTicks / MinAct(runtimeTicks).Ticks) - 1, 0, MaxMidBreaks) : 0;

    private int[] FindFewestMids()
    {
        var most = _allowMidBreaks ? MaxMidBreaks : 0;
        var fewest = new int[((most + 1) * _supply.MaxBreakSeconds) + (most * RecapSeconds) + 1];
        Span<int> fills = stackalloc int[MaxMidBreaks];
        for (var extra = 0; extra < fewest.Length; extra++)
        {
            fewest[extra] = -1;
            for (var mids = 0; mids <= most && fewest[extra] < 0; mids++)
            {
                if (TrySplit(extra - (mids * RecapSeconds), fills[..mids], out _))
                {
                    fewest[extra] = mids;
                }
            }
        }

        return fewest;
    }

    // Shares the break time evenly. What whole clips leave over in one break moves on to the next ones.
    private bool TrySplit(int seconds, Span<int> midFills, out (int Clips, int Card) end)
    {
        end = default;
        if (seconds < 0 || seconds > (midFills.Length + 1) * _supply.MaxBreakSeconds)
        {
            return false;
        }

        for (var i = 0; i < midFills.Length; i++)
        {
            var breaksLeft = midFills.Length - i + 1;
            midFills[i] = _supply.Fill((seconds + breaksLeft - 1) / breaksLeft);
            if (midFills[i] < MinMidBreakSeconds)
            {
                return false;
            }

            seconds -= midFills[i];
        }

        if (seconds > _supply.MaxBreakSeconds)
        {
            return false;
        }

        var clips = _supply.Fill(seconds);
        if (seconds - clips is > 0 and < MinCardSeconds && seconds - _supply.Fill(seconds - MinCardSeconds) <= MaxCardSeconds)
        {
            // Rather leave out a clip than flash a card for a moment
            clips = _supply.Fill(seconds - MinCardSeconds);
        }

        end = (clips, seconds - clips);
        return end.Card <= MaxCardSeconds;
    }

    private SlotPlan? ToPlan(long runtimeTicks, int extraSeconds, int mids)
    {
        Span<int> fills = stackalloc int[mids];
        if (!TrySplit(extraSeconds - (mids * RecapSeconds), fills, out var end))
        {
            return null;
        }

        var midBreaks = new PlannedBreak[mids];
        for (var i = 0; i < mids; i++)
        {
            midBreaks[i] = new PlannedBreak(fills[i] * TimeSpan.TicksPerSecond, 0);
        }

        return new SlotPlan(
            (AirSeconds(runtimeTicks) + extraSeconds) * TimeSpan.TicksPerSecond,
            midBreaks,
            new PlannedBreak(end.Clips * TimeSpan.TicksPerSecond, end.Card * TimeSpan.TicksPerSecond));
    }
}

/// <summary>All slot lengths an item can get, as inclusive ranges of whole seconds in ascending order.</summary>
internal sealed record SlotLengths(int AirSeconds, (int From, int To)[] Ranges)
{
    public int Longest => Ranges[^1].To;

    public bool Contains(int seconds)
    {
        foreach (var (from, to) in Ranges)
        {
            if (seconds >= from && seconds <= to) return true;
        }

        return false;
    }

    /// <summary>The same lengths, each with up to this much more time after the show.</summary>
    public SlotLengths WithSlack(int seconds)
    {
        if (seconds == 0) return this;

        var merged = new List<(int From, int To)>();
        foreach (var (from, to) in Ranges)
        {
            if (merged.Count > 0 && from <= merged[^1].To + 1)
            {
                merged[^1] = (merged[^1].From, to + seconds);
            }
            else
            {
                merged.Add((from, to + seconds));
            }
        }

        return new SlotLengths(AirSeconds, [.. merged]);
    }
}
