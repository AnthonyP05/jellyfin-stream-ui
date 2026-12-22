using static Jellyfin.Plugin.StreamUI.Services.Scheduling.ProgramMatch;

namespace Jellyfin.Plugin.StreamUI.Services.Scheduling;

/// <summary>
/// Puts together one channel's programmes and breaks for a broadcast day, going on from where the day before ended. The
/// last programme starts before 6 AM and runs to its end, which is where the next day goes on.
/// </summary>
internal sealed class ChannelDayBuilder
{
    private const long Second = TimeSpan.TicksPerSecond;

    // Larger pools are sampled to bound the cost per pick
    private const int PickSampleSize = 260;

    private readonly ChannelCatalog _catalog;
    private readonly LineupOptions _options;
    private readonly VirtualChannel _channel;
    private readonly DateTime _date;
    private readonly SeasonInfo _season;
    private readonly OnAirTimes _onAir;
    private readonly ChannelState _start;
    private readonly ShowSource _day;
    private readonly ShowSource? _night;
    private readonly ShowSource? _lateNight;
    private readonly DateTime _nightStartUtc;
    private readonly DateTime _nextDayUtc;
    private readonly long _usualNightSlot;

    private readonly Random _rng;
    private readonly List<Guid> _recent; // the latest one is at the end
    private readonly int _maxRecent;
    private readonly HashSet<Guid> _aired = [];
    private Guid _lastId;
    private DateTime _cursor;
    private readonly Dictionary<Guid, SeriesArcCursor> _arcs = [];
    private readonly List<ScheduledProgram> _programs = [];
    private readonly List<ScheduleSegment> _segments = [];

    /// <param name="start">Where the channel is when the day starts.</param>
    public ChannelDayBuilder(
        ChannelCatalog catalog,
        LineupOptions options,
        VirtualChannel channel,
        DateTime date,
        ChannelState start,
        OnAirTimes onAir,
        BreakPlanner dayBreaks,
        BreakPlanner nightBreaks)
    {
        _catalog = catalog;
        _options = options;
        _channel = channel;
        _date = date;
        _season = SeasonInfo.For(date);
        _onAir = onAir;
        _start = start;
        _cursor = start.AtUtc;
        _lastId = start.LastId;
        _recent = [.. start.Recent];
        _maxRecent = Math.Min(10, Math.Max(1, channel.Pool.Count - 1));

        // Deterministic daily seed per channel: together with the start, the same day comes out after a server restart
        // and for all users as long as the library and settings are unchanged.
        _rng = new Random(StableHash.Seed(date.Year, date.DayOfYear, channel.Number, 20130928));
        _day = new ShowSource(channel.Pool, dayBreaks, Deck(dayBreaks, 7919));
        _nextDayUtc = options.Clock.DayStartUtc(date.AddDays(1));
        if (channel.DaypartFlip != DaypartFlipKind.None)
        {
            _night = new ShowSource(channel.NightPool, nightBreaks, Deck(nightBreaks, 104729));
            if (channel is { DaypartFlip: DaypartFlipKind.ToonLateNight, LateNightPool.Count: > 0 }) _lateNight = new ShowSource(channel.LateNightPool, nightBreaks, _night.Deck);
            _nightStartUtc = options.Clock.ToUtc(date.AddHours(VirtualChannel.NightStartHour));
            _usualNightSlot = channel.NightPool.Select(p => nightBreaks.LongestSlot(p.RuntimeTicks)).Order().ElementAt(channel.NightPool.Count / 2);
        }

        BreakDeck Deck(BreakPlanner breaks, int salt)
            => new(breaks.Supply, StableHash.Seed(date.Year, date.DayOfYear, channel.Number, salt));
    }

    /// <summary>
    /// Takes the programmes of an earlier version of this day that start before <paramref name="untilUtc"/> as aired, so
    /// that <see cref="Build"/> goes on after them.
    /// </summary>
    public ChannelDayBuilder GoOnAfter(ChannelDay earlier, DateTime untilUtc)
    {
        foreach (var show in earlier.Segments.Where(s => s.StartUtc == s.ProgramStartUtc && s.StartUtc < untilUtc))
        {
            if (!_catalog.Items.TryGetValue(show.ItemId, out var item)) continue;

            GetArc(item)?.TakeNext(e => e.Id == item.Id || SourceFor(show.StartUtc).Shows(e), e => e.Id == item.Id);
            Remember(item);
        }

        _cursor = untilUtc;
        return this;
    }

    public ChannelDay Build()
    {
        while (_cursor < _nextDayUtc)
        {
            _cursor = AddShow(_cursor);
        }

        var arcs = new Dictionary<Guid, ArcState>(_start.Arcs);
        foreach (var (series, arc) in _arcs)
        {
            arcs[series] = arc.State;
        }

        _catalog.ForgetGoneShows(arcs);
        return new ChannelDay(_start, new ChannelState(_cursor, _lastId, [.. _recent], arcs), _programs, _segments);
    }

    /// <summary>Adds one show: a movie, or one or more episodes of a series in order.</summary>
    private DateTime AddShow(DateTime cursor)
    {
        var (picked, source) = Pick(cursor);
        if (GetArc(picked) is not { } arc)
        {
            return AddProgram(picked, source, cursor);
        }

        var roll = _rng.NextDouble();
        var run = _channel.IsForOneShow ? 3 : _channel.PreferDoubleRuns && roll < 0.42 ? 2 : roll < 0.18 ? 3 : 1;
        run = Math.Min(run, arc.EpisodeCount);
        var sourceAtStart = SourceAt(cursor);
        for (var i = 0; i < run && cursor < _nextDayUtc && SourceAt(cursor) == sourceAtStart; i++)
        {
            // Preferably one that hasn't been on today. Only the first has a stand-in (the picked one); a run just ends early
            var episode = arc.TakeNext(source.Shows, e => IsUsable(e) && !_aired.Contains(e.Id)) ?? arc.TakeNext(source.Shows, IsUsable);
            if (episode is null && i > 0) break;

            cursor = AddProgram(episode ?? picked, source, cursor);
        }

        return cursor;

        bool IsUsable(ProgramItem e) => e.Id != _lastId && IsOverInTime(e, source, cursor)
            && (_channel.IsForOneShow || !IsOnAirElsewhere(e, source, cursor));
    }

    // Each show on a channel has its own place in its episodes, which it keeps from day to day
    private SeriesArcCursor? GetArc(ProgramItem item)
    {
        if (!item.IsEpisode || !_catalog.SeriesSeasons.TryGetValue(item.SeriesId, out var seasons)) return null;

        if (!_arcs.TryGetValue(item.SeriesId, out var arc))
        {
            var daysSinceEpoch = Math.Max(0, (int)(_date - new DateTime(2026, 1, 1)).TotalDays);
            _arcs[item.SeriesId] = arc = SeriesArcCursor.Create(
                item, seasons, _channel.Number, _channel.IsForOneShow, daysSinceEpoch, _start.Arcs.GetValueOrDefault(item.SeriesId));
        }

        return arc;
    }

    private DateTime AddProgram(ProgramItem item, ShowSource source, DateTime startUtc)
    {
        var plan = source.Deck.PlanSlot(source.Breaks, item.RuntimeTicks, startUtc, _options.Clock);
        var endUtc = startUtc.AddTicks(plan.SlotTicks);
        _onAir.Add(item, startUtc, endUtc, _channel.IsForOneShow);
        var program = new ScheduledProgram(item.Title, item.EpisodeCode, startUtc, endUtc);
        _programs.Add(program);
        Remember(item);

        var breaks = source.Deck.Draw(plan, source.Breaks);
        var acts = BreakPlanner.SplitIntoActs(item.RuntimeTicks, plan.MidBreaks.Count + 1, _rng);
        var cursor = startUtc;
        var position = 0L;
        for (var act = 0; act < acts.Length; act++)
        {
            // After a break the show steps back a little. The act is that much longer, so nothing is lost at its end.
            var recap = act == 0 ? 0 : BreakPlanner.RecapSeconds * Second;
            var actEnd = cursor.AddTicks(recap + (BreakPlanner.AirSeconds(acts[act]) * Second));
            _segments.Add(new ScheduleSegment
            {
                ItemId = item.Id,
                Title = item.Title,
                EpisodeTitle = item.EpisodeTitle,
                EpisodeCode = item.EpisodeCode,
                Overview = item.Overview,
                Year = item.Year,
                OfficialRating = item.OfficialRating,
                CommunityRating = item.CommunityRating,
                StartUtc = cursor,
                EndUtc = actEnd,
                ProgramStartUtc = startUtc,
                ProgramEndUtc = endUtc,
                MediaStartOffsetSec = (double)(position - recap) / Second
            });
            position += acts[act];
            cursor = AddClips(breaks[act], program, actEnd, isMidShow: act < acts.Length - 1);
        }

        if (cursor < endUtc)
        {
            AddCard(cursor, endUtc, program, source.Pool[_rng.Next(source.Pool.Count)]);
        }

        return endUtc;
    }

    private void Remember(ProgramItem item)
    {
        _recent.Remove(item.RecencyKey);
        _recent.Add(item.RecencyKey);
        while (_recent.Count > _maxRecent) _recent.RemoveAt(0);

        _aired.Add(item.Id);
        _lastId = item.Id;
    }

    private DateTime AddClips(List<BreakClip> clips, ScheduledProgram host, DateTime startUtc, bool isMidShow)
    {
        var cursor = startUtc;
        var hostLabel = string.IsNullOrWhiteSpace(host.EpisodeCode) ? host.Title : $"{host.Title} ({host.EpisodeCode})";
        var title = isMidShow ? $"Commercial Break • {host.Title}" : "Commercial Break";
        var overview = isMidShow
            ? $"Commercial break — returning to {hostLabel} on {_channel.Name} shortly."
            : $"Commercial break on {_channel.Name}. Next program starts shortly.";

        foreach (var clip in clips)
        {
            var isTrailer = clip.TrailerId != Guid.Empty;
            var end = cursor.AddSeconds(clip.Seconds);
            _segments.Add(new ScheduleSegment
            {
                IsCommercial = true,
                CommercialKind = isTrailer ? "trailer" : "file",
                CommercialFileIndex = clip.FileIndex,
                TrailerItemId = clip.TrailerId,
                PromoItemId = clip.MovieId,
                Title = isTrailer ? $"Preview: {clip.Title}" : title,
                EpisodeTitle = isTrailer ? $"Featured on {_channel.CallSign}" : clip.Title,
                Overview = isTrailer ? $"Coming up on {_channel.Name}." : overview,
                StartUtc = cursor,
                EndUtc = end,
                ProgramStartUtc = host.StartUtc,
                ProgramEndUtc = host.EndUtc
            });
            cursor = end;
        }

        return cursor;
    }

    private void AddCard(DateTime startUtc, DateTime endUtc, ScheduledProgram host, ProgramItem promo)
        => _segments.Add(new ScheduleSegment
        {
            IsCommercial = true,
            CommercialKind = "bumper",
            PromoItemId = promo.SeriesId != Guid.Empty ? promo.SeriesId : promo.Id,
            Title = _channel.IsPremium ? $"{_channel.CallSign} Feature Intermission" : "Station Break",
            EpisodeTitle = _channel.Name,
            Overview = $"You're watching {_channel.Name}. Programming resumes in a moment.",
            StartUtc = startUtc,
            EndUtc = endUtc,
            ProgramStartUtc = host.StartUtc,
            ProgramEndUtc = host.EndUtc
        });

    /// <summary>
    /// Weighted random pick. Nothing recently aired here and nothing that another channel airs at the same time (neither
    /// the item nor another episode of its series), then relaxed step by step.
    /// </summary>
    private (ProgramItem Item, ShowSource Source) Pick(DateTime cursor)
    {
        var source = SourceFor(cursor);
        var sample = source.Pool;
        if (sample.Count > PickSampleSize)
        {
            sample = new List<ProgramItem>(PickSampleSize);
            for (var i = 0; i < PickSampleSize; i++)
            {
                sample.Add(source.Pool[_rng.Next(source.Pool.Count)]);
            }
        }

        // With a handful of shows, all of them have aired recently. They take turns then, or the longest one is on most of the day.
        var justAired = _recent.TakeLast(source.SeriesCount / 2).ToHashSet();

        Func<ProgramItem, bool>[] tiers =
        [
            p => !_aired.Contains(p.Id) && IsFresh(p),
            IsFresh,
            p => justAired.Count > 0 && p.IsEpisode && !justAired.Contains(p.SeriesId) && !_aired.Contains(p.Id) && !IsOnAirElsewhere(p, source, cursor),
            p => !_aired.Contains(p.Id) && !IsOnAirElsewhere(p, source, cursor),
            p => p.Id != _lastId && !IsOnAirElsewhere(p, source, cursor),
            p => p.Id != _lastId,
            _ => true
        ];
        foreach (var tier in tiers)
        {
            foreach (var pool in ReferenceEquals(sample, source.Pool) ? [sample] : new[] { sample, source.Pool })
            {
                var candidates = pool.Where(p => IsOverInTime(p, source, cursor) && tier(p)).ToList();
                if (candidates.Count > 0)
                {
                    return (PickWeighted(candidates, cursor), source);
                }
            }
        }

        throw new InvalidOperationException($"{_channel.Id} has nothing to show at {cursor:O}.");

        bool IsFresh(ProgramItem p) => !_recent.Contains(p.RecencyKey) && !IsOnAirElsewhere(p, source, cursor)
            && (p.SeriesId == Guid.Empty || !_onAir.IsOnAir(p.SeriesId, cursor, cursor.AddMinutes(30)));
    }

    private ProgramItem PickWeighted(List<ProgramItem> candidates, DateTime cursor)
    {
        var localTime = _options.Clock.ToLocal(cursor);
        var localHour = localTime.Hour;
        var isWeekend = localTime.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        var weights = new double[candidates.Count];
        var total = 0.0;

        for (var i = 0; i < candidates.Count; i++)
        {
            var item = candidates[i];
            var w = 1.0;

            // Strong Studio affinity when configured via channel overrides
            if (_channel.PreferredStudios.Length > 0 && HasStudio(item, _channel.PreferredStudios))
            {
                w *= 12.0;
            }

            // Seasonal / holiday programming boost (strongest on Ch 239 / Family Nights / Cozy Cinema, weaker elsewhere)
            if (_options.SeasonalProgramming && (item.SeasonFlags & _season.Flag) != 0)
            {
                var isHolidayPush = _season.Flag is SeasonFlags.Holiday or SeasonFlags.Halloween;
                var isHolidayHome = _channel.Number is BroadcastScheduleService.SeasonalChannelNumber or 311 or 312;
                w *= isHolidayHome ? 14.0 : (isHolidayPush ? 6.5 : 2.8);
            }

            // Daypart programming mood (probabilistic weights, not a fixed grid)
            if (localHour is >= 6 and < 12)
            {
                // Morning cartoons / sitcom reruns / lighter fare (boosted more on weekend mornings)
                if (item.IsKidsFriendly || HasGenre(item, "Animation", "Comedy", "Family")) w *= isWeekend ? 3.0 : 2.2;
                if (HasGenre(item, "Horror")) w *= 0.15;
                if (!item.IsEpisode && _channel.Category is "Entertainment" or "Comedy") w *= 0.45;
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
                if (!item.IsEpisode && _channel.Category is "Entertainment" or "Movies" or "Premium") w *= 1.7;
            }
            else if (localHour >= 23 || localHour < 6)
            {
                // Late night: adult animation / anime / horror / thrillers / crime / sci-fi
                if (HasGenre(item, "Thriller", "Horror", "Crime", "Science Fiction", "Animation", "Anime")) w *= 2.3;
            }

            // Spontaneous daily randomness factor
            w *= 0.50 + _rng.NextDouble() * 1.15;
            weights[i] = w;
            total += w;
        }

        var pick = _rng.NextDouble() * total;
        var acc = 0.0;
        for (var i = 0; i < candidates.Count; i++)
        {
            acc += weights[i];
            if (pick <= acc) return candidates[i];
        }

        return candidates[^1];
    }

    // Night shows must be over by 6 AM, when the channel is a kids channel again
    private bool IsOverInTime(ProgramItem item, ShowSource source, DateTime cursor)
        => source == _day || cursor.AddTicks(source.Breaks.LongestSlot(item.RuntimeTicks)) <= _nextDayUtc;

    private bool IsOnAirElsewhere(ProgramItem item, ShowSource source, DateTime cursor)
        => _onAir.IsOnAir(item.Id, cursor, cursor.AddTicks(source.Breaks.LongestSlot(item.RuntimeTicks)));

    // The kids shows of a daypart-flip channel begin a little before 6 AM rather than after a filler
    private ShowSource SourceFor(DateTime utc) => utc.AddTicks(_usualNightSlot) <= _nextDayUtc ? SourceAt(utc) : _day;

    private ShowSource SourceAt(DateTime utc)
    {
        if (_night is null || utc < _nightStartUtc) return _day;
        return _lateNight is not null && VirtualChannel.IsLateNight(_options.Clock.ToLocal(utc)) ? _lateNight : _night;
    }

    /// <summary>A pool of shows with the breaks that go with it: kids shows get kids breaks at any hour.</summary>
    private sealed record ShowSource(List<ProgramItem> Pool, BreakPlanner Breaks, BreakDeck Deck)
    {
        private HashSet<Guid>? _ids;

        public int SeriesCount { get; } = Pool.Where(p => p.IsEpisode).Select(p => p.SeriesId).Distinct().Count();

        public bool Shows(ProgramItem item) => (_ids ??= [.. Pool.Select(p => p.Id)]).Contains(item.Id);
    }
}
