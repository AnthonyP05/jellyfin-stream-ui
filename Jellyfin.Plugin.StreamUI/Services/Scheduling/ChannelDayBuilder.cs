using static Jellyfin.Plugin.StreamUI.Services.Scheduling.ProgramMatch;

namespace Jellyfin.Plugin.StreamUI.Services.Scheduling;

/// <summary>
/// Fills one channel's broadcast day with programmes and breaks. Every programme is chosen so that the rest of the day can
/// still be filled exactly, which <see cref="DayFit"/> knows, so the last one ends where the next day starts.
/// </summary>
internal sealed class ChannelDayBuilder
{
    private const long Second = TimeSpan.TicksPerSecond;

    // Larger pools are sampled to bound the cost per pick
    private const int PickSampleSize = 260;

    private const int MaxTailAttempts = 4;
    private const int MaxTailCandidates = 400;

    private readonly ChannelCatalog _catalog;
    private readonly LineupOptions _options;
    private readonly VirtualChannel _channel;
    private readonly DateTime _date;
    private readonly SeasonInfo _season;
    private readonly OnAirTimes _onAir;
    private readonly ShowSource _day;
    private readonly ShowSource? _night;
    private readonly DateTime _nightStartUtc;
    private readonly DateTime _nightEndUtc;

    private readonly Random _rng;
    private readonly Queue<Guid> _recent = new();
    private readonly int _maxRecent;
    private readonly HashSet<Guid> _aired = [];
    private Guid _lastId;
    private readonly Dictionary<Guid, SeriesArcCursor> _arcs = [];
    private readonly List<ScheduledProgram> _programs = [];
    private readonly List<ScheduleSegment> _segments = [];

    private DayFit _fit = null!;
    private int _slack;
    private DateTime _fillUntilUtc;

    public ChannelDayBuilder(
        ChannelCatalog catalog,
        LineupOptions options,
        VirtualChannel channel,
        DateTime date,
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
        _maxRecent = Math.Min(10, Math.Max(1, channel.Pool.Count - 1));

        // Deterministic daily seed per channel: a new line-up each day, the same across server restarts and for all
        // users as long as the library, settings and time zone are unchanged.
        _rng = new Random(StableHash.Seed(date.Year, date.DayOfYear, channel.Number, 20130928));
        _day = new ShowSource(channel.Pool, dayBreaks, Deck(dayBreaks, 7919));
        _nightStartUtc = _nightEndUtc = options.Clock.DayStartUtc(date.AddDays(1));
        if (channel.DaypartFlip != DaypartFlipKind.None)
        {
            _night = new ShowSource(channel.NightPool, nightBreaks, Deck(nightBreaks, 104729));
            _nightStartUtc = options.Clock.ToUtc(date.AddHours(VirtualChannel.NightStartHour));
        }

        BreakDeck Deck(BreakPlanner breaks, int salt)
            => new(breaks.Supply, StableHash.Seed(date.Year, date.DayOfYear, channel.Number, salt));
    }

    /// <param name="loop">The channel's loop, if it plays one.</param>
    public ChannelDay Build(DateTime startUtc, DateTime endUtc, ShowLoop? loop)
    {
        // The night half of a daypart-flip channel is no part of the loop. Neither is a day that starts where another
        // version of the channel ended.
        if (loop is not null && _night is null && loop.NextChange(startUtc) == startUtc)
        {
            foreach (var (start, item, slot) in loop.From(startUtc).TakeWhile(s => s.StartUtc < endUtc))
            {
                AddProgram(item, _day, start, slot, slack: 0);
            }

            return new ChannelDay(startUtc, endUtc, _programs, _segments);
        }

        var filled = FindFit(startUtc, endUtc);
        _fillUntilUtc = startUtc.AddSeconds(filled);
        var cursor = startUtc;
        var attempts = 0;
        while (cursor < _fillUntilUtc)
        {
            if (attempts < MaxTailAttempts && TailSource(cursor) is { } source)
            {
                attempts++;
                if (TryAddTail(source, cursor))
                {
                    cursor = _fillUntilUtc;
                    break;
                }
            }

            cursor = AddShow(cursor);
        }

        if (cursor < endUtc)
        {
            AddRestCard(cursor, endUtc);
        }

        return new ChannelDay(startUtc, endUtc, _programs, _segments);
    }

    /// <summary>
    /// Works out how the day can be filled and returns the seconds that can be. That is the whole day, except perhaps when
    /// it starts where another version of the channel ended, like last season's: then cards may have to help.
    /// </summary>
    private int FindFit(DateTime startUtc, DateTime endUtc)
    {
        var span = (int)((endUtc - startUtc).Ticks / Second);
        foreach (var slack in new[] { 0, BreakPlanner.MaxCardSeconds, _options.MaxBreakSeconds })
        {
            _slack = slack;
            var night = _night is null ? null : new NightSlots(
                Slots(_night), SecondsBetween(_nightStartUtc, endUtc), SecondsBetween(_nightEndUtc, endUtc));
            _fit = new DayFit(span, Slots(_day), night);
            if (_fit.CanFill(span)) return span;
        }

        // Day shows may start at any hour, so what they fill doesn't depend on where the filled part ends
        _fit = new DayFit(span, Slots(_day));
        while (!_fit.CanFill(span)) span--;
        return span;

        IEnumerable<SlotLengths> Slots(ShowSource source)
            => LineupPlanner.SlotsOf(source.Pool, source.Breaks).Select(s => s.WithSlack(_slack));
    }

    /// <summary>
    /// The shows to fill the rest of the day from in one go, once it is only a few shows long. That is for channels
    /// without clips only: their slots have no room to give, so picking show by show would often end in a corner where
    /// just one episode fits, again and again. Null when it isn't time yet or clips do the job.
    /// </summary>
    private ShowSource? TailSource(DateTime cursor)
    {
        var source = _night is not null && IsNight(cursor) && _nightEndUtc == _fillUntilUtc ? _night : _day;
        if (_slack > 0 || !source.Breaks.Supply.IsEmpty || (_night is not null && source == _day)) return null;

        var averageSlot = source.Pool.Average(p => p.RuntimeTicks) / Second;
        return SecondsBetween(cursor, _fillUntilUtc) <= Math.Clamp(6 * averageSlot, 4 * 3600, 10 * 3600) ? source : null;
    }

    /// <summary>
    /// Lists the shows the channel would play next, each once, and airs the first ones that together last exactly until the
    /// end of the day.
    /// </summary>
    private bool TryAddTail(ShowSource source, DateTime startUtc)
    {
        var target = SecondsBetween(startUtc, _fillUntilUtc);
        // A card between shows can be this much shorter or longer than usual
        var give = source.Breaks == BreakPlanner.WithoutBreaks ? 0 : BreakPlanner.UsualCardSeconds;
        var longest = target + (give * MaxTailCandidates);

        // For each number of seconds: the show that first reached it, the seconds without it, and how many shows it takes
        var via = new int[longest + 1];
        var before = new int[longest + 1];
        var count = new int[longest + 1];
        Array.Fill(via, -1);
        via[0] = 0;

        var shows = new List<(ProgramItem Item, int Slot)>();
        foreach (var item in TailCandidates(source, startUtc))
        {
            var slot = (int)(source.Breaks.PlanUsual(item.RuntimeTicks).SlotTicks / Second);
            shows.Add((item, slot));
            for (var s = longest; s >= slot; s--)
            {
                if (via[s] < 0 && via[s - slot] >= 0)
                {
                    via[s] = shows.Count - 1;
                    before[s] = s - slot;
                    count[s] = count[s - slot] + 1;
                }
            }

            for (var distance = 0; distance <= longest - target; distance++)
            {
                foreach (var total in new[] { target - distance, target + distance })
                {
                    if (total > 0 && via[total] >= 0 && distance <= give * count[total] && AddTail(total)) return true;
                }
            }
        }

        return false;

        bool AddTail(int total)
        {
            var chosen = new List<(ProgramItem Item, int Slot)>();
            for (var s = total; s > 0; s = before[s])
            {
                chosen.Add(shows[via[s]]);
            }

            chosen.Reverse();
            var missing = target - total;
            for (var i = 0; i < chosen.Count; i++)
            {
                var share = missing / (chosen.Count - i);
                missing -= share;
                chosen[i] = (chosen[i].Item, chosen[i].Slot + share);
            }

            if (chosen.Any(c => !source.Breaks.Lengths(c.Item.RuntimeTicks).Contains(c.Slot))) return false;

            var cursor = startUtc;
            foreach (var (item, slot) in chosen)
            {
                cursor = AddProgram(item, source, cursor, source.Breaks.Plan(item.RuntimeTicks, slot - BreakPlanner.AirSeconds(item.RuntimeTicks))!, 0);
            }

            return true;
        }
    }

    private IEnumerable<ProgramItem> TailCandidates(ShowSource source, DateTime startUtc)
    {
        var listed = new HashSet<Guid>();
        var shows = new HashSet<Guid>();
        while (listed.Count < MaxTailCandidates)
        {
            var free = source.Pool.Where(IsFree).ToList();
            if (free.Count == 0) yield break;

            // Different shows first; on a channel with one show, its episodes in order
            var fresh = free.Where(p => !shows.Contains(p.RecencyKey) && !_recent.Contains(p.RecencyKey)).ToList();
            var item = PickWeighted(fresh.Count > 0 ? fresh : free, startUtc);
            if (GetArc(item) is { } arc)
            {
                item = arc.TakeNext(IsFree) ?? item;
            }

            listed.Add(item.Id);
            shows.Add(item.RecencyKey);
            yield return item;
        }

        bool IsFree(ProgramItem p) => !listed.Contains(p.Id) && !_aired.Contains(p.Id) && !_onAir.IsOnAir(p.Id, startUtc, _fillUntilUtc);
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
        var run = IsSeriesChannel ? 3 : _channel.PreferDoubleRuns && roll < 0.42 ? 2 : roll < 0.18 ? 3 : 1;
        run = Math.Min(run, arc.EpisodeCount);
        var startedAtNight = IsNight(cursor);
        for (var i = 0; i < run && cursor < _fillUntilUtc && IsNight(cursor) == startedAtNight; i++)
        {
            // Only the first episode has a stand-in (the picked one); a run just ends early
            var episode = arc.TakeNext(e => e.Id != _lastId && FitsAt(e, source, cursor) && !IsOnAirElsewhere(e, source, cursor));
            if (episode is null && i > 0) break;

            cursor = AddProgram(episode ?? picked, source, cursor);
        }

        return cursor;
    }

    private bool IsSeriesChannel => _channel.Number >= BroadcastScheduleService.SeriesChannelsFrom;

    // Each show on a channel tracks its own in-order episode cursor across the day and week, playing a run of
    // episodes from one season in order before pivoting to another season.
    private SeriesArcCursor? GetArc(ProgramItem item)
    {
        if (!item.IsEpisode || !_catalog.SeriesSeasons.TryGetValue(item.SeriesId, out var seasons)) return null;

        if (!_arcs.TryGetValue(item.SeriesId, out var arc))
        {
            var daysSinceEpoch = Math.Max(0, (int)(_date - new DateTime(2026, 1, 1)).TotalDays);
            _arcs[item.SeriesId] = arc = SeriesArcCursor.Create(item, seasons, _channel.Number, IsSeriesChannel, daysSinceEpoch);
        }

        return arc;
    }

    private DateTime AddProgram(ProgramItem item, ShowSource source, DateTime startUtc)
    {
        var (plan, slack) = PlanSlot(item, source, startUtc);
        return AddProgram(item, source, startUtc, plan, slack);
    }

    private DateTime AddProgram(ProgramItem item, ShowSource source, DateTime startUtc, SlotPlan plan, int slack)
    {
        if (!_recent.Contains(item.RecencyKey))
        {
            _recent.Enqueue(item.RecencyKey);
            while (_recent.Count > _maxRecent) _recent.Dequeue();
        }

        var endUtc = startUtc.AddTicks(plan.SlotTicks).AddSeconds(slack);
        _onAir.Add(item, startUtc, endUtc);
        var program = new ScheduledProgram(item.Title, item.EpisodeCode, startUtc, endUtc);
        _programs.Add(program);

        _aired.Add(item.Id);
        _lastId = item.Id;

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

    /// <summary>
    /// The planner's preferred slot, or the closest one that lets the day end on time, and the seconds a card has to
    /// add to it (see <see cref="FindFit"/>).
    /// </summary>
    private (SlotPlan Plan, int Slack) PlanSlot(ProgramItem item, ShowSource source, DateTime startUtc)
    {
        var remaining = SecondsBetween(startUtc, _fillUntilUtc);
        var preferred = source.Deck.PlanSlot(source.Breaks, item.RuntimeTicks, startUtc, _options.Clock);
        var preferredSeconds = (int)(preferred.SlotTicks / Second);
        var slot = _fit.NearestSlot(
            source.Breaks.Lengths(item.RuntimeTicks).WithSlack(_slack), remaining, preferredSeconds, KeepSeconds(source));
        if (slot == preferredSeconds) return (preferred, 0);

        // Without slack the first try succeeds. An item without any breaks is always possible, so the last one does.
        var extra = slot - BreakPlanner.AirSeconds(item.RuntimeTicks);
        for (var slack = 0; ; slack++)
        {
            if (source.Breaks.Plan(item.RuntimeTicks, extra - slack) is { } plan
                && (plan.EndBreak.Ticks + (slack * Second) <= _options.MaxBreakSeconds * Second || slack == extra))
            {
                return (plan, slack);
            }
        }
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
    /// Last resort for a day that starts at an odd time (see <see cref="FindFit"/>) on a channel with hardly any different
    /// lengths: no combination of shows ends on time, so a card covers the rest.
    /// </summary>
    private void AddRestCard(DateTime startUtc, DateTime endUtc)
    {
        var card = new ScheduledProgram("Station Break", string.Empty, startUtc, endUtc);
        _programs.Add(card);
        AddCard(startUtc, endUtc, card, _channel.Pool[_rng.Next(_channel.Pool.Count)]);
    }

    /// <summary>
    /// Weighted random pick. Nothing recently aired here and nothing that another channel airs at the same time (neither
    /// the item nor another episode of its series), then relaxed step by step. The rest of the day must stay fillable, always.
    /// </summary>
    private (ProgramItem Item, ShowSource Source) Pick(DateTime cursor)
    {
        // At night the day's shows only stand in when no night show can end the day on time
        var sources = _night is not null && IsNight(cursor) ? new[] { _night, _day } : [_day];
        foreach (var source in sources)
        {
            var sample = source.Pool;
            if (sample.Count > PickSampleSize)
            {
                sample = new List<ProgramItem>(PickSampleSize);
                for (var i = 0; i < PickSampleSize; i++)
                {
                    sample.Add(source.Pool[_rng.Next(source.Pool.Count)]);
                }
            }

            Func<ProgramItem, bool>[] tiers =
            [
                p => !_recent.Contains(p.RecencyKey) && !IsOnAirElsewhere(p, source, cursor)
                    && (p.SeriesId == Guid.Empty || !_onAir.IsOnAir(p.SeriesId, cursor, cursor.AddMinutes(30))),
                p => !_aired.Contains(p.Id) && !IsOnAirElsewhere(p, source, cursor),
                p => p.Id != _lastId && !IsOnAirElsewhere(p, source, cursor),
                p => p.Id != _lastId,
                _ => true
            ];
            foreach (var tier in tiers)
            {
                // Near the end of the day a sample often has nothing of the right length, but the whole pool does
                foreach (var pool in ReferenceEquals(sample, source.Pool) ? [sample] : new[] { sample, source.Pool })
                {
                    var candidates = pool.Where(p => FitsAt(p, source, cursor) && tier(p)).ToList();
                    if (candidates.Count > 0)
                    {
                        return (PickWeighted(candidates, cursor), source);
                    }
                }
            }
        }

        throw new InvalidOperationException($"No show fits on {_channel.Id} at {cursor:O}.");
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

    private bool FitsAt(ProgramItem item, ShowSource source, DateTime cursor)
        => _fit.Fits(
            source.Breaks.Lengths(item.RuntimeTicks).WithSlack(_slack),
            SecondsBetween(cursor, _fillUntilUtc),
            KeepSeconds(source));

    private bool IsOnAirElsewhere(ProgramItem item, ShowSource source, DateTime cursor)
        => _onAir.IsOnAir(item.Id, cursor, cursor.AddSeconds(source.Breaks.Lengths(item.RuntimeTicks).Longest));

    private bool IsNight(DateTime utc) => utc >= _nightStartUtc && utc < _nightEndUtc;

    // Night shows must be over by 6 AM, when the channel is a kids channel again
    private int KeepSeconds(ShowSource source)
        => source == _night ? Math.Max(0, SecondsBetween(_nightEndUtc, _fillUntilUtc)) : 0;

    private static int SecondsBetween(DateTime from, DateTime to) => (int)((to - from).Ticks / Second);

    /// <summary>A pool of shows with the breaks that go with it: kids shows get kids breaks at any hour.</summary>
    private sealed record ShowSource(List<ProgramItem> Pool, BreakPlanner Breaks, BreakDeck Deck);
}
