using System.Collections.Concurrent;
using System.Globalization;

namespace Jellyfin.Plugin.StreamUI.Services.Scheduling;

/// <summary>How a line-up is made from a catalog.</summary>
/// <param name="CardsWithoutClips">With breaks on but nothing to play: a short card between shows instead of no breaks.</param>
internal sealed record LineupOptions(
    ScheduleClock Clock, bool Breaks, bool CardsWithoutClips, int MaxBreakSeconds, bool SeasonalProgramming);

/// <summary>One broadcast day: the channels in the order of their numbers, and their schedules by id.</summary>
/// <param name="ShowPlaces">
/// Where the channels for a single show are in their series at the end of the day. They share this, because a show moves to
/// another channel number when it gets more or fewer episodes than others.
/// </param>
internal sealed record DayPlan(
    DateTime Date,
    IReadOnlyList<VirtualChannel> Channels,
    IReadOnlyDictionary<string, ChannelDay> Schedules,
    IReadOnlyDictionary<Guid, ArcState> ShowPlaces);

/// <summary>
/// Plans what all channels of a catalog show, one broadcast day at a time. That is only how the work is divided: each day
/// goes on where the one before ended, so a viewer sees one line-up without end. A day follows from the catalog, the options,
/// the date and where the day before left each channel. <see cref="LineupStore"/> keeps the days for the next server start.
/// </summary>
internal sealed class LineupPlanner
{
    // After a longer time without viewers the days in between are left out, which nobody can tell
    private const int MaxDaysToCatchUp = 3;

    // When more of the clips and trailers are gone, new breaks are planned instead of showing cards all day
    private const double FewClips = 0.2;

    private readonly ChannelCatalog _catalog;
    private readonly LineupOptions _options;
    private readonly BreakPlanner _regular;
    private readonly BreakPlanner _kids;
    private readonly BreakPlanner _premium;
    private readonly LineupStore? _store;
    private readonly ConcurrentDictionary<DateTime, DayPlan> _days = new();
    private readonly Lock _buildLock = new();
    private bool _isReplaced;

    public LineupPlanner(ChannelCatalog catalog, LineupOptions options, LineupStore? store = null)
    {
        _catalog = catalog;
        _options = options;
        _store = store;
        _regular = CreateBreakPlanner(kids: false, premium: false);
        _kids = CreateBreakPlanner(kids: true, premium: false);
        _premium = CreateBreakPlanner(kids: false, premium: true);
    }

    public LineupOptions Options => _options;

    private string MadeWith => FormattableString.Invariant(
        $"{_catalog.MadeWith} {_options.Clock.ZoneId} {_options.Breaks} {_options.CardsWithoutClips} {_options.MaxBreakSeconds} {_options.SeasonalProgramming}");

    /// <summary>
    /// A planner for after a server start. It takes the day as it was saved and follows what happened to the library since
    /// then, as <see cref="ContinueWith"/> does. With other settings or another library, only the start of the day counts.
    /// </summary>
    public static LineupPlanner AfterRestart(ChannelCatalog catalog, LineupOptions options, LineupStore? store, DateTime nowUtc)
    {
        var planner = new LineupPlanner(catalog, options, store);
        if (store?.Load(options.Breaks, options.Clock.BroadcastDate(nowUtc)) is not { } saved
            || saved.MadeWith != planner.MadeWith
            || Math.Abs(catalog.Items.Count - saved.LibrarySize) > saved.LibrarySize * ChannelCatalog.VeryDifferent)
        {
            return planner;
        }

        var day = planner.WithShows(planner.WithClipNumbers(saved.Day));
        planner._days[day.Date] = day;
        planner._days[saved.Before.Date] = planner.WithClipNumbers(saved.Before) with { Channels = day.Channels };
        return planner.ContinueWith(catalog, nowUtc);
    }

    /// <summary>
    /// A planner for a changed library that leaves the day viewers are watching as it is, down to channel names and
    /// numbers. Only what can't be played any more is replaced, together with the rest of that channel's day. New titles
    /// join in after 6 AM.
    /// </summary>
    public LineupPlanner ContinueWith(ChannelCatalog catalog, DateTime nowUtc)
    {
        var next = new LineupPlanner(catalog, _options, _store);
        var date = _options.Clock.BroadcastDate(nowUtc);
        DayPlan? planned;
        lock (_buildLock)
        {
            // A request may be planning the day right now
            _days.TryGetValue(date, out planned);
            _isReplaced = true;
        }

        var today = planned is null ? null : next.WithCards(planned, nowUtc);

        // What is on now may still belong to yesterday. When that is replaced, today starts at another time.
        var newStarts = new Dictionary<string, ChannelState>();
        if (LatestBefore(date) is { } before)
        {
            before = next.WithCards(before, nowUtc);
            var changed = next._days[before.Date] = next.ReplaceMissing(before, newStarts, nowUtc);
            foreach (var channel in today?.Channels ?? [])
            {
                // After a change of the time zone, today didn't start at the end of yesterday
                if (before.Schedules.TryGetValue(channel.Id, out var old)
                    && changed.Schedules.TryGetValue(channel.Id, out var replaced)
                    && !ReferenceEquals(replaced, old)
                    && today!.Schedules.GetValueOrDefault(channel.Id)?.StartUtc == old.EndUtc)
                {
                    newStarts[channel.Id] = WithShowPlace(replaced.Next, channel, changed.ShowPlaces);
                }
            }
        }

        if (today is not null)
        {
            today = next._days[date] = next.ReplaceMissing(today, newStarts, nowUtc);
            if (!ReferenceEquals(today, planned)) next.Save(today, next.LatestBefore(date));
        }

        return next;
    }

    private DayPlan? LatestBefore(DateTime date) => _days.Values.Where(d => d.Date < date).MaxBy(d => d.Date);

    /// <param name="newStarts">The channels on which the day before now ends differently.</param>
    private DayPlan ReplaceMissing(DayPlan day, Dictionary<string, ChannelState> newStarts, DateTime nowUtc)
    {
        var canPlay = PlayableNow();
        var firstMissing = new Dictionary<string, DateTime>();
        foreach (var (id, schedule) in day.Schedules)
        {
            if (newStarts.TryGetValue(id, out var start))
            {
                firstMissing[id] = start.AtUtc;
                continue;
            }

            var missing = schedule.Segments.FirstOrDefault(s => s.ProgramEndUtc > nowUtc && !canPlay(s));
            if (missing is not null) firstMissing[id] = missing.ProgramStartUtc;
        }

        if (firstMissing.Count == 0) return day;

        var onAir = new OnAirTimes();
        AddTo(onAir, day, (id, s) => s.ProgramStartUtc < firstMissing.GetValueOrDefault(id, DateTime.MaxValue));

        var channels = new List<VirtualChannel>();
        var schedules = new Dictionary<string, ChannelDay>(day.Schedules, StringComparer.OrdinalIgnoreCase);
        foreach (var channel in day.Channels)
        {
            if (!firstMissing.TryGetValue(channel.Id, out var from))
            {
                channels.Add(channel);
                continue;
            }

            var pool = Remaining(channel.Pool);
            var nightPool = Remaining(channel.NightPool);
            if (pool.Count == 0)
            {
                // Nothing left to show, so the channel closes
                schedules.Remove(channel.Id);
                continue;
            }

            var earlier = day.Schedules[channel.Id];
            var version = channel.WithPools(pool, nightPool.Count > 0 ? nightPool : pool, Remaining(channel.LateNightPool));
            var isNew = newStarts.TryGetValue(channel.Id, out var start);
            var builder = new ChannelDayBuilder(
                _catalog, _options, version, day.Date, start ?? earlier.Start, onAir, DayBreaks(version), _regular);
            var rest = isNew ? builder.Build() : builder.GoOnAfter(earlier, from).Build();
            channels.Add(version);
            schedules[channel.Id] = isNew ? rest : new ChannelDay(
                earlier.Start,
                rest.Next,
                [.. earlier.Programs.Where(p => p.StartUtc < from), .. rest.Programs],
                [.. earlier.Segments.Where(s => s.StartUtc < from), .. rest.Segments]);
        }

        return new DayPlan(day.Date, channels, schedules, PlacesAfter(day.ShowPlaces, channels, schedules));

        List<ProgramItem> Remaining(List<ProgramItem> pool)
            => pool.Select(p => _catalog.Items.GetValueOrDefault(p.Id)).OfType<ProgramItem>().ToList();
    }

    private Func<ScheduleSegment, bool> PlayableNow()
    {
        var clips = _catalog.Clips.Select(c => c.Index).ToHashSet();
        var trailers = _catalog.Trailers.Select(t => t.TrailerId).ToHashSet();
        return s => s.CommercialKind switch
        {
            "file" => clips.Contains(s.CommercialFileIndex),
            "trailer" => trailers.Contains(s.TrailerItemId),
            "bumper" => true,
            _ => _catalog.Items.ContainsKey(s.ItemId)
        };
    }

    /// <summary>
    /// Shows station cards in place of clips and trailers that are gone, which isn't worth changing the shows for. Only when
    /// many are gone, the shows after the one that is on now are left to <see cref="ReplaceMissing"/>.
    /// </summary>
    private DayPlan WithCards(DayPlan day, DateTime nowUtc)
    {
        var canPlay = PlayableNow();
        var ads = day.Schedules.Values.SelectMany(d => d.Segments).Where(s => s.CommercialKind is "file" or "trailer").ToList();
        var gone = ads.Where(s => !canPlay(s)).Select(Clip).ToHashSet();
        if (gone.Count == 0) return day;

        var until = gone.Count > ads.Select(Clip).Distinct().Count() * FewClips ? nowUtc : DateTime.MaxValue;
        return WithSegments(day, s => s.ProgramStartUtc <= until && s.CommercialKind is "file" or "trailer" && gone.Contains(Clip(s))
            ? s with { CommercialKind = "bumper", CommercialFileIndex = -1, TrailerItemId = Guid.Empty, PromoItemId = Guid.Empty }
            : s);

        static (int, Guid, string) Clip(ScheduleSegment s)
            => (s.CommercialFileIndex, s.TrailerItemId, s.CommercialKind == "file" ? s.EpisodeTitle : string.Empty);
    }

    private static DayPlan WithSegments(DayPlan day, Func<ScheduleSegment, ScheduleSegment> change) => day with
    {
        Schedules = day.Schedules.ToDictionary(
            c => c.Key, c => c.Value with { Segments = [.. c.Value.Segments.Select(change)] }, StringComparer.OrdinalIgnoreCase)
    };

    /// <summary>
    /// The plan for a broadcast day. The first one asked for should be today's, because the line-up only goes on from there.
    /// </summary>
    public DayPlan GetDay(DateTime date)
    {
        if (_days.TryGetValue(date, out var known)) return known;

        // First requests (guide, tune and stream arrive together on a zap) share one build
        lock (_buildLock)
        {
            if (_days.TryGetValue(date, out known)) return known;

            var before = LatestBefore(date);
            if (IsTooOld(before)
                && _store?.Load(_options.Breaks, date)?.Before is { } saved
                && (before is null || saved.Date > before.Date))
            {
                before = Restore(saved);
                _days[before.Date] = before;
            }

            if (before is null || IsTooOld(before)) return Add(date, before);

            while (before.Date < date)
            {
                before = Add(before.Date.AddDays(1), before);
            }

            return before;
        }

        bool IsTooOld(DayPlan? day) => day is null || date - day.Date > TimeSpan.FromDays(MaxDaysToCatchUp);
    }

    /// <summary>Fits the end of a saved day to the library as it is now. It gets its channels from the day after it.</summary>
    private DayPlan Restore(DayPlan saved)
    {
        var day = WithCards(WithClipNumbers(saved), DateTime.MaxValue);
        return day with
        {
            Channels = [],
            Schedules = day.Schedules.ToDictionary(
                c => c.Key,
                c => c.Value.Segments.Any(s => !s.IsCommercial && !_catalog.Items.ContainsKey(s.ItemId)) ? WithoutShow(c.Value) : c.Value,
                StringComparer.OrdinalIgnoreCase)
        };

        // The show that was on at 6 AM is gone, so the day starts on time
        ChannelDay WithoutShow(ChannelDay day)
        {
            var next = day.Next with { AtUtc = _options.Clock.DayStartUtc(saved.Date.AddDays(1)) };
            return new ChannelDay(next, next, [], []);
        }
    }

    // Clips get new numbers at every server start, so they are looked up by name
    private DayPlan WithClipNumbers(DayPlan saved)
    {
        var clips = _catalog.Clips.GroupBy(c => (c.Title, BreakPlanner.AirSeconds(c.RuntimeTicks))).ToDictionary(g => g.Key, g => g.First().Index);
        return WithSegments(saved, s => s.CommercialKind == "file"
            ? s with { CommercialFileIndex = clips.GetValueOrDefault((s.EpisodeTitle, (int)(s.EndUtc - s.StartUtc).TotalSeconds), -1) }
            : s);
    }

    /// <summary>
    /// Gives the channels of a saved day the shows they can pick from when something has to be replaced. A channel that has
    /// none left closes.
    /// </summary>
    private DayPlan WithShows(DayPlan saved)
    {
        var channels = new List<VirtualChannel>();
        foreach (var channel in saved.Channels)
        {
            var shown = saved.Schedules[channel.Id].Segments
                .Select(s => _catalog.Items.GetValueOrDefault(s.ItemId)).OfType<ProgramItem>().DistinctBy(p => p.Id).ToList();
            var (pool, nightPool) = (shown, shown);
            List<ProgramItem> lateNightPool = [];
            if (channel.IsForOneShow)
            {
                // The channel with this number may be for another show by now
                if (shown.Count > 0 && _catalog.SeriesSeasons.TryGetValue(shown[0].SeriesId, out var seasons)) pool = nightPool = [.. seasons.SelectMany(s => s)];
            }
            else if (_catalog.Channels.FirstOrDefault(c => c.Id == channel.Id)?.For(SeasonInfo.For(saved.Date)) is { } current)
            {
                (pool, nightPool, lateNightPool) = (current.Pool, current.NightPool, current.LateNightPool);
            }

            if (pool.Count > 0) channels.Add(channel.WithPools(pool, nightPool, lateNightPool));
        }

        var ids = channels.Select(c => c.Id).ToHashSet();
        return saved with
        {
            Channels = channels,
            Schedules = saved.Schedules.Where(s => ids.Contains(s.Key)).ToDictionary(StringComparer.OrdinalIgnoreCase)
        };
    }

    private DayPlan Add(DateTime date, DayPlan? before)
    {
        var day = BuildDay(date, before);
        Save(day, before);

        _days[date] = day;
        // Read from disk, a day has no channels of its own
        if (before is { Channels.Count: 0 }) _days[before.Date] = before with { Channels = day.Channels };
        foreach (var old in _days.Keys)
        {
            if (old < date.AddDays(-2)) _days.TryRemove(old, out _);
        }

        return day;
    }

    private void Save(DayPlan day, DayPlan? before)
    {
        // Requests that were under way when the next planner took over must not overwrite its days
        if (!_isReplaced) _store?.Save(_options.Breaks, day, before, MadeWith, _catalog.Items.Count);
    }

    /// <summary>
    /// The channel with an id or number at a moment. One that is gone from today's line-up can finish its last programme.
    /// </summary>
    public VirtualChannel? FindChannel(string idOrNumber, DateTime utc)
    {
        var date = _options.Clock.BroadcastDate(utc);
        return Find(GetDay(date)) ?? Find(_days.GetValueOrDefault(date.AddDays(-1)));

        VirtualChannel? Find(DayPlan? day) => day?.Channels.FirstOrDefault(c =>
            string.Equals(c.Id, idOrNumber, StringComparison.OrdinalIgnoreCase)
            || c.Number.ToString(CultureInfo.InvariantCulture) == idOrNumber);
    }

    /// <summary>The channel's day that a moment belongs to.</summary>
    public ChannelDay? GetChannelDay(string channelId, DateTime utc)
    {
        var date = _options.Clock.BroadcastDate(utc);
        if (GetDay(date).Schedules.TryGetValue(channelId, out var day) && utc >= day.StartUtc) return day;

        // A channel's day starts when the programme that is on at 6 AM is over
        return _days.GetValueOrDefault(date.AddDays(-1))?.Schedules.GetValueOrDefault(channelId);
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

    private DayPlan BuildDay(DateTime date, DayPlan? before)
    {
        var season = SeasonInfo.For(date);
        var sixUtc = _options.Clock.DayStartUtc(date);
        var onAir = new OnAirTimes();
        if (before is not null) AddTo(onAir, before, (_, s) => s.ProgramEndUtc > sixUtc);

        // Channels with the smallest, most specific pools go first, so niche and 24/7 channels get priority and larger
        // channels route around them.
        var channels = _catalog.Channels.Select(c => c.For(season)).ToList();
        var schedules = new Dictionary<string, ChannelDay>(StringComparer.OrdinalIgnoreCase);
        foreach (var channel in channels.OrderBy(c => c.Pool.Count).ThenBy(c => c.Number))
        {
            var last = before?.Schedules.GetValueOrDefault(channel.Id);
            var start = last?.Next ?? ChannelState.New(sixUtc);
            if (start.AtUtc < sixUtc || start.AtUtc >= _options.Clock.DayStartUtc(date.AddDays(1)) || last?.Programs is [.., { } show] && show.StartUtc >= sixUtc)
            {
                // Days were left out, or the time zone setting changed
                start = start with { AtUtc = sixUtc };
            }

            if (before is not null) start = WithShowPlace(start, channel, before.ShowPlaces);

            schedules[channel.Id] = new ChannelDayBuilder(_catalog, _options, channel, date, start, onAir, DayBreaks(channel), _regular).Build();
        }

        return new DayPlan(date, channels, schedules, PlacesAfter(before?.ShowPlaces, channels, schedules));
    }

    // Yesterday a channel for a single show may have had another one
    private static ChannelState WithShowPlace(ChannelState start, VirtualChannel channel, IReadOnlyDictionary<Guid, ArcState> places)
        => channel.IsForOneShow
            ? start with { Arcs = places.Where(p => p.Key == channel.Pool[0].SeriesId).ToDictionary() }
            : start;

    private Dictionary<Guid, ArcState> PlacesAfter(
        IReadOnlyDictionary<Guid, ArcState>? before, List<VirtualChannel> channels, Dictionary<string, ChannelDay> schedules)
    {
        var places = before is null ? [] : new Dictionary<Guid, ArcState>(before);
        foreach (var channel in channels.Where(c => c.IsForOneShow))
        {
            var series = channel.Pool[0].SeriesId;
            if (schedules.TryGetValue(channel.Id, out var day) && day.Next.Arcs.TryGetValue(series, out var place)) places[series] = place;
        }

        _catalog.ForgetGoneShows(places);
        return places;
    }

    private void AddTo(OnAirTimes onAir, DayPlan day, Func<string, ScheduleSegment, bool> isIncluded)
    {
        var forOneShow = day.Channels.Where(c => c.IsForOneShow).Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, schedule) in day.Schedules)
        {
            foreach (var s in schedule.Segments.Where(s => !s.IsCommercial && isIncluded(id, s)))
            {
                if (_catalog.Items.TryGetValue(s.ItemId, out var item)) onAir.Add(item, s.ProgramStartUtc, s.ProgramEndUtc, forOneShow.Contains(id));
            }
        }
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

    /// <param name="isForOneShow">On a 24/7 channel. The series is always on there, which must not keep it off all others.</param>
    public void Add(ProgramItem item, DateTime startUtc, DateTime endUtc, bool isForOneShow)
    {
        Add(item.Id, startUtc, endUtc);
        if (item.SeriesId != Guid.Empty && !isForOneShow) Add(item.SeriesId, startUtc, endUtc);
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
