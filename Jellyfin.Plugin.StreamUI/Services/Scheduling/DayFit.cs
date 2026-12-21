namespace Jellyfin.Plugin.StreamUI.Services.Scheduling;

/// <summary>
/// Knows which stretches of time before the end of a broadcast day whole slots can fill to the second. Choosing only
/// slots that leave such a stretch makes every day end exactly where the next one starts, without cutting a show.
/// </summary>
internal sealed class DayFit
{
    // _count[r + 1] = how many stretches of 0 to r seconds can be filled
    private readonly int[] _count;

    /// <param name="spanSeconds">The longest stretch to look at.</param>
    /// <param name="slots">Slot lengths available at any time.</param>
    /// <param name="night">Slot lengths that may only start and end within the night window, if any.</param>
    public DayFit(int spanSeconds, IEnumerable<SlotLengths> slots, NightSlots? night = null)
    {
        var anyTime = slots.OrderBy(s => s.AirSeconds).ToArray();
        var atNight = night?.Slots.OrderBy(s => s.AirSeconds).ToArray() ?? [];
        _count = new int[spanSeconds + 2];
        _count[1] = 1;
        for (var r = 1; r <= spanSeconds; r++)
        {
            var fits = AnyFits(anyTime, r, 0)
                || (night is not null && r > night.EndsBeforeEnd && r <= night.StartsBeforeEnd && AnyFits(atNight, r, night.EndsBeforeEnd));
            _count[r + 1] = _count[r] + (fits ? 1 : 0);
        }
    }

    /// <summary>Whether a stretch of this many seconds can be filled exactly.</summary>
    public bool CanFill(int seconds) => CanFillAny(seconds, seconds);

    /// <summary>Whether every stretch in an inclusive range can be filled exactly.</summary>
    public bool CanFillAll(int from, int to) => _count[to + 1] - _count[from] == to - from + 1;

    /// <summary>
    /// Whether an item can go on air with this much time left, in one of its slot lengths, so that the rest can
    /// still be filled. <paramref name="keepSeconds"/> is a stretch at the end the slot must stay out of.
    /// </summary>
    public bool Fits(SlotLengths item, int remainingSeconds, int keepSeconds = 0)
    {
        foreach (var (from, to) in item.Ranges)
        {
            if (from > remainingSeconds)
            {
                return false;
            }

            if (CanFillAny(Math.Max(remainingSeconds - to, keepSeconds), remainingSeconds - from))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The usable slot length closest to a preferred one, for an item that <see cref="Fits"/>.</summary>
    public int NearestSlot(SlotLengths item, int remainingSeconds, int preferredSlot, int keepSeconds = 0)
    {
        for (var distance = 0; distance <= Math.Max(preferredSlot, item.Longest); distance++)
        {
            if (IsUsable(preferredSlot - distance)) return preferredSlot - distance;
            if (IsUsable(preferredSlot + distance)) return preferredSlot + distance;
        }

        throw new InvalidOperationException("The item has no slot length that fits.");

        bool IsUsable(int slot) => remainingSeconds - slot >= keepSeconds && item.Contains(slot) && CanFill(remainingSeconds - slot);
    }

    /// <summary>Whether items used at most once each can fill every stretch in an inclusive range exactly.</summary>
    public static bool CanFillWithoutRepeats(IEnumerable<SlotLengths> items, int from, int to)
    {
        // One bit per number of seconds that some of the items so far can fill
        var filled = new ulong[(to / 64) + 1];
        var shifted = new ulong[filled.Length];
        filled[0] = 1;
        foreach (var item in items)
        {
            Array.Clear(shifted);
            foreach (var (shortest, longest) in item.Ranges)
            {
                for (var length = shortest; length <= longest; length++)
                {
                    OrShifted(filled, length, shifted);
                }
            }

            var missing = false;
            for (var i = 0; i < filled.Length; i++)
            {
                filled[i] |= shifted[i];
            }

            for (var s = from; s <= to && !missing; s++)
            {
                missing = (filled[s / 64] & (1UL << (s % 64))) == 0;
            }

            if (!missing) return true;
        }

        return false;
    }

    private static void OrShifted(ulong[] source, int bits, ulong[] target)
    {
        var (words, rest) = (bits / 64, bits % 64);
        for (var i = target.Length - 1; i >= words; i--)
        {
            target[i] |= source[i - words] << rest;
            if (rest > 0 && i > words) target[i] |= source[i - words - 1] >> (64 - rest);
        }
    }

    private bool CanFillAny(int from, int to) => from <= to && _count[to + 1] - _count[from] > 0;

    private bool AnyFits(SlotLengths[] items, int remainingSeconds, int keepSeconds)
    {
        foreach (var item in items)
        {
            if (item.AirSeconds > remainingSeconds) break;
            if (Fits(item, remainingSeconds, keepSeconds)) return true;
        }

        return false;
    }
}

/// <summary>
/// Slots for a night window, given as seconds before the end of the stretch: they start after
/// <see cref="StartsBeforeEnd"/> and are over by <see cref="EndsBeforeEnd"/>.
/// </summary>
internal sealed record NightSlots(IEnumerable<SlotLengths> Slots, int StartsBeforeEnd, int EndsBeforeEnd);
