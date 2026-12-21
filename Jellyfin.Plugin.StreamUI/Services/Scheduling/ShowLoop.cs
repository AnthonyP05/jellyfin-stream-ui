namespace Jellyfin.Plugin.StreamUI.Services.Scheduling;

/// <summary>
/// A channel's shows played round and round since a fixed date, each once per round, with nothing left to chance: what
/// is on at any moment follows from the clock alone. A single show's episodes run in order, anything else in a new order
/// every round.
/// </summary>
internal sealed class ShowLoop
{
    // Any fixed moment does
    private static readonly DateTime Epoch = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly (ProgramItem Item, SlotPlan Slot)[] _shows;
    private readonly bool _inOrder;
    private readonly int _seed;
    private readonly long _roundTicks;

    public ShowLoop(List<ProgramItem> pool, BreakPlanner breaks, int seed)
    {
        _shows = pool.Select(p => (p, breaks.PlanUsual(p.RuntimeTicks))).ToArray();
        _inOrder = pool[0].IsEpisode && pool.All(p => p.SeriesId == pool[0].SeriesId);
        _seed = seed;
        _roundTicks = _shows.Sum(s => s.Slot.SlotTicks);
    }

    /// <summary>The first moment from <paramref name="utc"/> on at which one show ends and the next one starts.</summary>
    public DateTime NextChange(DateTime utc)
    {
        foreach (var (start, _, _) in From(utc))
        {
            if (start >= utc) return start;
        }

        throw new InvalidOperationException("The loop is empty.");
    }

    /// <summary>The shows from the one on air at a moment on, forever.</summary>
    public IEnumerable<(DateTime StartUtc, ProgramItem Item, SlotPlan Slot)> From(DateTime utc)
    {
        for (var round = (long)Math.Floor((double)(utc - Epoch).Ticks / _roundTicks); ; round++)
        {
            var start = Epoch.AddTicks(round * _roundTicks);
            foreach (var i in Order(round))
            {
                var end = start.AddTicks(_shows[i].Slot.SlotTicks);
                if (end > utc) yield return (start, _shows[i].Item, _shows[i].Slot);
                start = end;
            }
        }
    }

    private int[] Order(long round)
    {
        var order = Shuffled(round);
        // Not the same show at the end of one round and the start of the next
        if (!_inOrder && order.Length > 1 && Shuffled(round - 1)[^1] == order[0])
        {
            (order[0], order[^1]) = (order[^1], order[0]);
        }

        return order;
    }

    private int[] Shuffled(long round)
    {
        var order = Enumerable.Range(0, _shows.Length).ToArray();
        if (!_inOrder) new Random(StableHash.Seed(_seed, (int)round)).Shuffle(order);
        return order;
    }
}
