namespace Jellyfin.Plugin.StreamUI.Services.Scheduling;

/// <summary>Something that can play in an ad break: an ad clip from the folder, or a local trailer.</summary>
/// <param name="Seconds">Airtime: the clip's length rounded up to a whole second, so it is never cut.</param>
/// <param name="IsFallback">Only for breaks the preferred clips can't fill.</param>
internal sealed record BreakClip(
    int Seconds,
    string Title,
    int FileIndex = -1,
    Guid TrailerId = default,
    Guid MovieId = default,
    bool IsFallback = false);

/// <summary>
/// The clips one kind of channel can play in a break, and which break lengths they really add up to.
/// A clip plays at most once per break and is never cut.
/// </summary>
internal sealed class BreakSupply
{
    /// <summary>Shorter clips are ignored: a player can't switch that fast.</summary>
    public const int MinClipSeconds = 3;

    // _fill[b] = the most seconds of whole clips that fit into b seconds
    private readonly int[] _fill;

    public BreakSupply(IEnumerable<BreakClip> clips, int maxBreakSeconds)
    {
        MaxBreakSeconds = maxBreakSeconds;
        Clips = clips.Where(c => c.Seconds >= MinClipSeconds && c.Seconds <= maxBreakSeconds).ToList();

        var reachable = new bool[maxBreakSeconds + 1];
        reachable[0] = true;
        foreach (var clip in Clips)
        {
            for (var s = maxBreakSeconds; s >= clip.Seconds; s--)
            {
                reachable[s] |= reachable[s - clip.Seconds];
            }
        }

        _fill = new int[maxBreakSeconds + 1];
        for (var s = 1; s <= maxBreakSeconds; s++)
        {
            _fill[s] = reachable[s] ? s : _fill[s - 1];
        }
    }

    public IReadOnlyList<BreakClip> Clips { get; }

    public int MaxBreakSeconds { get; }

    public bool IsEmpty => Clips.Count == 0;

    /// <summary>The most airtime whole clips can fill in a break of this many seconds.</summary>
    public int Fill(int breakSeconds) => _fill[Math.Clamp(breakSeconds, 0, MaxBreakSeconds)];

    /// <summary>The break length closest to a wish that clips can fill exactly, or 0 without clips.</summary>
    public int NearestFill(int wishSeconds)
    {
        var below = Fill(wishSeconds);
        for (var above = wishSeconds + 1; above <= MaxBreakSeconds; above++)
        {
            if (_fill[above] == above)
            {
                return below == 0 || above - wishSeconds < wishSeconds - below ? above : below;
            }
        }

        return below;
    }
}
