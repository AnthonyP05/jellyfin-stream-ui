namespace Jellyfin.Plugin.StreamUI.Services.Scheduling;

/// <summary>
/// Hands out clips for one channel's breaks: whole clips that add up exactly to a break's length, those that
/// haven't played for the longest time first, and never one twice in a break.
/// </summary>
internal sealed class BreakDeck
{
    // Looking at this many clips is nearly always enough; the rest of the deck is only a fallback
    private const int UsualWindow = 40;

    // A break shorter than this isn't worth suggesting
    private const int MinSuggestedSeconds = 40;

    private readonly BreakSupply _supply;
    private readonly List<BreakClip> _preferred;
    private readonly List<BreakClip> _fallback;
    private readonly Random _rng;

    // For each number of seconds: the clip that first reached it, and the seconds without that clip
    private readonly int[] _via;
    private readonly int[] _before;
    private BreakClip? _last;

    public BreakDeck(BreakSupply supply, int seed)
    {
        _supply = supply;
        _rng = new Random(seed);
        _preferred = supply.Clips.Where(c => !c.IsFallback).ToList();
        _fallback = supply.Clips.Where(c => c.IsFallback).ToList();
        Shuffle(_preferred);
        Shuffle(_fallback);
        _via = new int[supply.MaxBreakSeconds + 1];
        _before = new int[supply.MaxBreakSeconds + 1];
    }

    private BreakDeck(BreakDeck other, int seed)
        : this(other._supply, seed)
    {
        _preferred = [.. other._preferred];
        _fallback = [.. other._fallback];
        _last = other._last;
    }

    /// <summary>
    /// The planner's slot for an item, except that ending on a clock mark isn't worth playing a clip twice within a show.
    /// </summary>
    public SlotPlan PlanSlot(BreakPlanner planner, long runtimeTicks, DateTime startUtc, ScheduleClock clock)
    {
        var aligned = planner.PlanAligned(runtimeTicks, startUtc, clock);
        if (aligned is not null && !RepeatsAClip(Copy().Draw(aligned, planner))) return aligned;

        // The lengths that the clips whose turn it is add up to. Asking for the usual length every time would play the
        // same one or two clips in every break.
        var next = Copy();
        var lengths = new int[planner.UsualBreaks(runtimeTicks)];
        for (var i = 0; i < lengths.Length; i++)
        {
            lengths[i] = next.SuggestLength();
            next.Take(lengths[i]);
        }

        var usual = planner.PlanUsual(runtimeTicks, lengths);
        return aligned is not null && RepeatsAClip(Copy().Draw(usual, planner)) ? aligned : usual;
    }

    /// <summary>
    /// The clips for all breaks of a slot. The slot and the number of breaks are as planned, but break time may move
    /// between them when that gives a clip that has just played a rest.
    /// </summary>
    public List<BreakClip>[] Draw(SlotPlan plan, BreakPlanner planner)
    {
        var planned = plan.Breaks.Select(b => (int)(b.ClipTicks / TimeSpan.TicksPerSecond)).ToArray();
        if (!RepeatsAClip(Copy().TakeAll(planned)))
        {
            return TakeAll(planned);
        }

        var breaks = new List<BreakClip>[planned.Length];
        var left = (int)(plan.Breaks.Sum(b => b.Ticks) / TimeSpan.TicksPerSecond);
        for (var i = 0; i < breaks.Length; i++)
        {
            var after = breaks.Length - i - 1;
            var length = after > 0 ? MidLength(left, after, planner) : EndLength(left, planner);
            breaks[i] = Take(length);
            left -= length;
        }

        return breaks;
    }

    private BreakDeck Copy() => new(this, seed: 0);

    private List<BreakClip>[] TakeAll(int[] lengths) => Array.ConvertAll(lengths, Take);

    // Within the breaks of one show, or in the break right after the one it last played in
    private bool RepeatsAClip(List<BreakClip>[] breaks)
    {
        var clips = breaks.SelectMany(b => b).ToList();
        return clips.Distinct().Count() < clips.Count || (_last is not null && breaks[0].Contains(_last));
    }

    private int SuggestLength()
        => Nearest(BreakPlanner.UsualBreakSeconds, MinSuggestedSeconds, RestedSums(), static _ => true)
            ?? _supply.NearestFill(BreakPlanner.UsualBreakSeconds);

    private int MidLength(int left, int after, BreakPlanner planner)
    {
        var even = (left + after) / (after + 1);
        return Nearest(even, Math.Max(BreakPlanner.MinMidBreakSeconds, even / 2), RestedSums(), s => planner.CanSplit(left - s, after - 1))
            ?? _supply.Fill(even);
    }

    private int EndLength(int left, BreakPlanner planner)
    {
        var rested = RestedSums();
        for (var card = 0; card <= Math.Min(left, BreakPlanner.MaxCardSeconds); card++)
        {
            if (card is 0 or >= BreakPlanner.MinCardSeconds && left - card <= _supply.MaxBreakSeconds && rested[left - card])
            {
                return left - card;
            }
        }

        return planner.EndClipSeconds(left);
    }

    private int? Nearest(int wish, int shortest, bool[] sums, Func<int, bool> isUsable)
    {
        for (var distance = 0; distance <= _supply.MaxBreakSeconds; distance++)
        {
            if (IsGood(wish - distance)) return wish - distance;
            if (IsGood(wish + distance)) return wish + distance;
        }

        return null;

        bool IsGood(int s) => s >= shortest && s <= _supply.MaxBreakSeconds && sums[s] && isUsable(s);
    }

    // The break lengths that clips from the half of the deck that hasn't played recently add up to
    private bool[] RestedSums()
    {
        var sums = new bool[_supply.MaxBreakSeconds + 1];
        sums[0] = true;
        foreach (var clip in _preferred.Take(Math.Min(UsualWindow, (_preferred.Count + 1) / 2)))
        {
            for (var s = _supply.MaxBreakSeconds; s >= clip.Seconds; s--)
            {
                sums[s] |= sums[s - clip.Seconds];
            }
        }

        return sums;
    }

    /// <summary>Clips for a break of exactly this length, which must be one <see cref="BreakSupply.Fill"/> returned.</summary>
    public List<BreakClip> Take(int seconds)
    {
        if (seconds == 0) return [];

        for (var window = UsualWindow; ; window *= 8)
        {
            if (Find(seconds, window) is { } clips)
            {
                MoveToEnd(clips);
                Shuffle(clips);
                if (clips.Count > 1 && clips[0] == _last)
                {
                    (clips[0], clips[^1]) = (clips[^1], clips[0]);
                }

                _last = clips[^1];
                return clips;
            }

            if (window >= Math.Max(_preferred.Count, _fallback.Count))
            {
                throw new InvalidOperationException($"No clips add up to {seconds} seconds.");
            }
        }
    }

    // Subset sum over the clips at the front of the deck; clips that come first are used first
    private List<BreakClip>? Find(int seconds, int window)
    {
        var candidates = _preferred.Take(window).Concat(_fallback.Take(window)).ToList();
        Array.Fill(_via, -1);
        for (var i = 0; i < candidates.Count && _via[seconds] < 0; i++)
        {
            var length = candidates[i].Seconds;
            for (var s = seconds; s >= length; s--)
            {
                if (_via[s] < 0 && (s == length || _via[s - length] >= 0))
                {
                    _via[s] = i;
                    _before[s] = s - length;
                }
            }
        }

        if (_via[seconds] < 0) return null;

        var clips = new List<BreakClip>();
        for (var s = seconds; s > 0; s = _before[s])
        {
            clips.Add(candidates[_via[s]]);
        }

        return clips;
    }

    private void MoveToEnd(List<BreakClip> clips)
    {
        foreach (var clip in clips)
        {
            var deck = clip.IsFallback ? _fallback : _preferred;
            deck.Remove(clip);
            deck.Add(clip);
        }
    }

    private void Shuffle(List<BreakClip> clips)
    {
        for (var i = clips.Count - 1; i > 0; i--)
        {
            var j = _rng.Next(i + 1);
            (clips[i], clips[j]) = (clips[j], clips[i]);
        }
    }
}
