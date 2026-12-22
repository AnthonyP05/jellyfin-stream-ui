using static Jellyfin.Plugin.StreamUI.Services.Scheduling.ProgramMatch;

namespace Jellyfin.Plugin.StreamUI.Services.Scheduling;

/// <summary>
/// A channel's place in a series. Shows with a story run in order through all seasons, and so does everything on a channel
/// for a single show. Other shows, like sitcoms, play some episodes of a season in order and then go on with another season.
/// </summary>
internal sealed class SeriesArcCursor
{
    private const int MaxLookAhead = 12;

    private readonly List<List<ProgramItem>> _seasons;
    private readonly bool _inOrder;
    private readonly int _seed;
    private (int Season, int Episode, int AiredInArc, int Arc) _at;

    private SeriesArcCursor(List<List<ProgramItem>> seasons, bool inOrder, int seed)
    {
        _seasons = seasons;
        EpisodeCount = seasons.Sum(s => s.Count);
        _inOrder = inOrder;
        _seed = seed;
    }

    public int EpisodeCount { get; }

    public ArcState State => new(_seasons[_at.Season][_at.Episode].Id, _at.Season, _at.Episode, _at.AiredInArc, _at.Arc);

    /// <param name="from">Where the channel left off, or null if it hasn't shown the series yet.</param>
    public static SeriesArcCursor Create(
        ProgramItem sample,
        List<List<ProgramItem>> seasons,
        int channelNumber,
        bool isSeriesChannel,
        int daysSinceEpoch,
        ArcState? from = null)
    {
        var isEpisodic = (sample.IsKidsFriendly || HasGenre(sample, "Comedy", "Animation", "Family", "Reality"))
            && !sample.IsAnime
            && !HasGenre(sample, "Drama", "Crime", "Mystery", "Thriller");
        var seed = StableHash.Seed(channelNumber, StableHash.Of(sample.SeriesId), 20140519);
        var cursor = new SeriesArcCursor(seasons, inOrder: isSeriesChannel || !isEpisodic, seed);
        cursor._at = from is null ? cursor.FirstPlace(daysSinceEpoch) : cursor.Find(from);
        return cursor;
    }

    /// <summary>
    /// The next of the channel's episodes that is usable now, skipping up to a dozen that aren't. When none is, the show
    /// keeps its place and the result is null.
    /// </summary>
    /// <param name="isShown">Whether the channel shows an episode at all.</param>
    public ProgramItem? TakeNext(Func<ProgramItem, bool> isShown, Func<ProgramItem, bool> isUsable)
    {
        var before = _at;
        var skipped = 0;
        for (var step = 0; step < EpisodeCount && skipped < MaxLookAhead; step++)
        {
            var ep = _seasons[_at.Season][_at.Episode];
            Advance();
            if (!isShown(ep)) continue;
            if (isUsable(ep))
            {
                return ep;
            }

            skipped++;
        }

        _at = before;
        return null;
    }

    // Channels that share a show start in different seasons, and not always with the first episode
    private (int Season, int Episode, int AiredInArc, int Arc) FirstPlace(int daysSinceEpoch)
    {
        var season = new Random(_seed).Next(_seasons.Count);
        var skip = daysSinceEpoch * 4 % EpisodeCount;
        while (skip >= _seasons[season].Count)
        {
            skip -= _seasons[season].Count;
            season = (season + 1) % _seasons.Count;
        }

        return (season, skip, 0, daysSinceEpoch);
    }

    private (int Season, int Episode, int AiredInArc, int Arc) Find(ArcState from)
    {
        for (var season = 0; season < _seasons.Count; season++)
        {
            var episode = _seasons[season].FindIndex(e => e.Id == from.NextId);
            if (episode >= 0) return (season, episode, from.AiredInArc, from.Arc);
        }

        // That episode is gone: go on with the one that took its place, or with the next season
        return from.Season < _seasons.Count && from.Episode < _seasons[from.Season].Count
            ? (from.Season, from.Episode, from.AiredInArc, from.Arc)
            : (from.Season + 1 < _seasons.Count ? from.Season + 1 : 0, 0, 0, from.Arc);
    }

    private void Advance()
    {
        _at.Episode++;
        _at.AiredInArc++;

        var seasonFinished = _at.Episode >= _seasons[_at.Season].Count;
        var inOrder = _inOrder || _seasons.Count == 1;
        if (!seasonFinished && (inOrder || _at.AiredInArc < ArcRandom().Next(6, 13))) return;

        _at.AiredInArc = 0;
        _at.Arc++;
        if (inOrder)
        {
            _at.Season = (_at.Season + 1) % _seasons.Count;
            _at.Episode = 0;
            return;
        }

        // Not always from the start of a season, or its later episodes would never have their turn
        var random = ArcRandom();
        var next = random.Next(_seasons.Count);
        _at.Season = next == _at.Season ? (_at.Season + 1) % _seasons.Count : next;
        _at.Episode = random.Next((_seasons[_at.Season].Count + 5) / 6) * 6;
    }

    private Random ArcRandom() => new(StableHash.Seed(_seed, _at.Arc));
}
