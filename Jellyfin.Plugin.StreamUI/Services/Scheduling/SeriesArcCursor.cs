using static Jellyfin.Plugin.StreamUI.Services.Scheduling.ProgramMatch;

namespace Jellyfin.Plugin.StreamUI.Services.Scheduling;

/// <summary>
/// Tracks a show's sequential in-order episode progression on a specific channel.
/// Plays episodes in order from one season across non-consecutive slots and days,
/// then pivots cleanly to another season (episodic sitcoms/cartoons) or advances to the next season (serialized dramas/anime).
/// </summary>
internal sealed class SeriesArcCursor
{
    private const int MaxLookAhead = 12;

    private readonly List<List<ProgramItem>> _seasons;
    private readonly bool _isSerialized;
    private readonly Random _pivotRng;
    private (int Season, int Episode, int AiredInArc) _at;
    private int _arcLimit;

    private SeriesArcCursor(List<List<ProgramItem>> seasons, bool isSerialized, int seed, int startSeason, int startEp)
    {
        _seasons = seasons;
        EpisodeCount = seasons.Sum(s => s.Count);
        _isSerialized = isSerialized;
        _pivotRng = new Random(seed);
        _at = (startSeason, startEp, 0);
        _arcLimit = isSerialized ? int.MaxValue : _pivotRng.Next(6, 13);
    }

    public int EpisodeCount { get; }

    public static SeriesArcCursor Create(ProgramItem sample, List<List<ProgramItem>> seasons, int channelNumber, bool isSeriesChannel, int daysSinceEpoch)
    {
        var isEpisodic = sample.IsKidsFriendly
            || HasGenre(sample, "Comedy", "Animation", "Family", "Reality")
            && !sample.IsAnime
            && !HasGenre(sample, "Drama", "Crime", "Mystery", "Thriller");
        var isSerialized = !isEpisodic;

        var baseSeed = StableHash.Seed(channelNumber, StableHash.Of(sample.SeriesId), 20140519);

        // Each channel sharing a show gets its own deterministic start season
        var startSeason = seasons.Count > 1 ? new Random(baseSeed).Next(seasons.Count) : 0;
        // Advance across calendar days (4 episodes/day, 12 on 24/7 channels) so the next day continues in order
        var totalAdvances = daysSinceEpoch * (isSeriesChannel ? 12 : 4);
        var curSeason = startSeason;
        var curEp = 0;

        if (isSerialized)
        {
            // Seasons come from GroupBy and are never empty, so there is at least one episode
            var offset = totalAdvances % seasons.Sum(s => s.Count);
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

        return new SeriesArcCursor(seasons, isSerialized, StableHash.Seed(baseSeed, daysSinceEpoch), curSeason, curEp);
    }

    /// <summary>
    /// The next episode that is usable now, skipping up to a dozen that aren't. When none is, the show keeps its
    /// place and the result is null.
    /// </summary>
    public ProgramItem? TakeNext(Func<ProgramItem, bool> isUsable)
    {
        var before = _at;
        for (var step = 0; step < Math.Min(MaxLookAhead, EpisodeCount); step++)
        {
            var ep = _seasons[_at.Season][_at.Episode];
            Advance();
            if (isUsable(ep))
            {
                return ep;
            }
        }

        _at = before;
        return null;
    }

    private void Advance()
    {
        _at.Episode++;
        _at.AiredInArc++;

        var seasonFinished = _at.Episode >= _seasons[_at.Season].Count;
        var arcFinished = !_isSerialized && _at.AiredInArc >= _arcLimit;
        if (!seasonFinished && !arcFinished) return;

        _at.AiredInArc = 0;
        _at.Episode = 0;
        if (_seasons.Count <= 1) return;

        if (_isSerialized)
        {
            _at.Season = (_at.Season + 1) % _seasons.Count;
        }
        else
        {
            // Pivot to a different season for episodic shows
            var nextSeason = _pivotRng.Next(_seasons.Count);
            _at.Season = nextSeason == _at.Season ? (_at.Season + 1) % _seasons.Count : nextSeason;
            _arcLimit = _pivotRng.Next(6, 13);
        }
    }
}
