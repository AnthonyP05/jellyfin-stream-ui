using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Jellyfin.Plugin.StreamUI.Services.Scheduling;

[Flags]
internal enum SeasonFlags
{
    None = 0,
    Holiday = 1 << 0,
    Halloween = 1 << 1,
    Autumn = 1 << 2,
    Spring = 1 << 3,
    Summer = 1 << 4,
    Winter = 1 << 5
}

internal sealed record SeasonInfo(string Label, string CallSign, string ChannelName, string Color, SeasonFlags Flag)
{
    /// <summary>Every season, for channels that need a version for each.</summary>
    public static IReadOnlyList<SeasonInfo> All { get; } =
    [
        new("Holiday Season", "XMAS", "Holiday Countdown HD", "#22c55e", SeasonFlags.Holiday),
        new("Halloween Season", "SPOOK", "October Fright Fest HD", "#f97316", SeasonFlags.Halloween),
        new("Fall Season", "FALL", "Autumn & Cozy Classics", "#d97706", SeasonFlags.Autumn),
        new("Spring Season", "SPRG", "Spring Cinema & Fresh Picks", "#4ade80", SeasonFlags.Spring),
        new("Summer Season", "SUMR", "Summer Blockbuster HD", "#facc15", SeasonFlags.Summer),
        new("Winter Season", "WNTR", "Winter & Award Season HD", "#38bdf8", SeasonFlags.Winter)
    ];

    /// <summary>The season of a broadcast day. It changes at 6 AM like everything else in the line-up.</summary>
    public static SeasonInfo For(DateTime broadcastDate)
    {
        var flag = (broadcastDate.Month, broadcastDate.Day) switch
        {
            (11, >= 25) or (12, _) => SeasonFlags.Holiday,
            (10, _) => SeasonFlags.Halloween,
            (9, _) or (11, _) => SeasonFlags.Autumn,
            ( >= 3 and <= 5, _) => SeasonFlags.Spring,
            ( >= 6 and <= 8, _) => SeasonFlags.Summer,
            _ => SeasonFlags.Winter
        };
        return All.First(s => s.Flag == flag);
    }
}

internal enum DaypartFlipKind
{
    None = 0,
    ToonLateNight = 1,
    KidsRetroNite = 2
}

/// <summary>A movie or episode as the scheduler sees it.</summary>
internal sealed class ProgramItem
{
    public Guid Id { get; init; }
    public Guid SeriesId { get; init; }
    public bool IsEpisode { get; init; }
    public int SeasonNumber { get; init; }
    public int EpisodeNumber { get; init; }
    public string Title { get; init; } = string.Empty;
    public string EpisodeTitle { get; init; } = string.Empty;
    public string EpisodeCode { get; init; } = string.Empty;
    public string Overview { get; init; } = string.Empty;
    public int? Year { get; init; }
    public string OfficialRating { get; init; } = string.Empty;
    public float? CommunityRating { get; init; }
    public List<string> Genres { get; init; } = [];
    public List<string> Studios { get; init; } = [];
    public bool IsKidsFriendly { get; init; }
    public bool IsAnime { get; init; }
    public SeasonFlags SeasonFlags { get; init; }
    public long RuntimeTicks { get; init; }

    /// <summary>Recently-aired key: the series for episodes, the item itself for movies.</summary>
    public Guid RecencyKey => IsEpisode ? SeriesId : Id;
}

/// <summary>Tests the line-up and the picker share.</summary>
internal static class ProgramMatch
{
    // Plain loops over a params span: these run for every pool item and every pick candidate,
    // and the LINQ form allocated an array and two closures per call.
    public static bool HasGenre(ProgramItem item, params ReadOnlySpan<string> genres)
    {
        foreach (var g in item.Genres)
        {
            foreach (var t in genres)
            {
                if (g.Equals(t, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// TMDb gives series combined genres where movies have separate ones. This adds the separate ones, so a channel's
    /// genres find both. "War &amp; Politics" stays as it is, because most of it doesn't belong on a history channel.
    /// </summary>
    public static List<string> SplitGenres(IEnumerable<string>? genres)
    {
        var split = new List<string>();
        foreach (var genre in genres ?? [])
        {
            split.Add(genre);
            if (genre.Equals("Action & Adventure", StringComparison.OrdinalIgnoreCase)) split.AddRange(["Action", "Adventure"]);
            if (genre.Equals("Sci-Fi & Fantasy", StringComparison.OrdinalIgnoreCase)) split.AddRange(["Sci-Fi", "Science Fiction", "Fantasy"]);
        }

        return split;
    }

    public static bool HasStudio(ProgramItem item, params ReadOnlySpan<string> studios)
    {
        foreach (var s in item.Studios)
        {
            foreach (var t in studios)
            {
                if (s.Contains(t, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }

        return false;
    }

    public static bool IsHardAdult(ProgramItem item)
        => item.OfficialRating.Equals("TV-MA", StringComparison.OrdinalIgnoreCase)
            || item.OfficialRating.Equals("R", StringComparison.OrdinalIgnoreCase)
            || item.OfficialRating.Equals("NC-17", StringComparison.OrdinalIgnoreCase);
}

internal sealed class VirtualChannel
{
    /// <summary>The daypart-flip channels are kids channels until this local hour, and again from 6 AM.</summary>
    public const int NightStartHour = 20;

    public string Id { get; init; } = string.Empty;
    public int Number { get; init; }
    public string CallSign { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? NightCallSign { get; init; }
    public string? NightName { get; init; }
    public string? LateNightCallSign { get; init; }
    public string? LateNightName { get; init; }
    public string Category { get; init; } = string.Empty;
    public string BadgeColor { get; init; } = "#38bdf8";
    public string[] PreferredStudios { get; init; } = [];
    public bool IsKids { get; init; }
    public bool IsPremium { get; init; }
    public bool PreferDoubleRuns { get; init; }
    public DaypartFlipKind DaypartFlip { get; init; }
    public List<ProgramItem> Pool { get; init; } = [];

    /// <summary>What a daypart-flip channel airs at night.</summary>
    public List<ProgramItem> NightPool { get; init; } = [];

    /// <summary>What it airs in the late block, if that differs from the rest of the night.</summary>
    public List<ProgramItem> LateNightPool { get; init; } = [];

    /// <summary>The channel's version for each season, if it follows them.</summary>
    public IReadOnlyDictionary<SeasonFlags, VirtualChannel>? Seasons { get; init; }

    /// <summary>Whether this is one of the round-the-clock channels for a single show.</summary>
    public bool IsForOneShow => Number >= BroadcastScheduleService.SeriesChannelsFrom;

    /// <summary>The late block of <see cref="DaypartFlipKind.ToonLateNight"/>: Saturday 11 PM to 4 AM.</summary>
    public static bool IsLateNight(DateTime local)
        => local is { DayOfWeek: DayOfWeek.Saturday, Hour: >= 23 } or { DayOfWeek: DayOfWeek.Sunday, Hour: < 4 };

    public VirtualChannel For(SeasonInfo season) => Seasons is null ? this : Seasons[season.Flag];

    /// <summary>The same channel with other shows.</summary>
    public VirtualChannel WithPools(List<ProgramItem> pool, List<ProgramItem> nightPool, List<ProgramItem>? lateNightPool = null) => new()
    {
        Id = Id,
        Number = Number,
        CallSign = CallSign,
        Name = Name,
        NightCallSign = NightCallSign,
        NightName = NightName,
        LateNightCallSign = LateNightCallSign,
        LateNightName = LateNightName,
        Category = Category,
        BadgeColor = BadgeColor,
        PreferredStudios = PreferredStudios,
        IsKids = IsKids,
        IsPremium = IsPremium,
        PreferDoubleRuns = PreferDoubleRuns,
        DaypartFlip = DaypartFlip,
        Pool = pool,
        NightPool = nightPool,
        LateNightPool = lateNightPool ?? []
    };
}

/// <summary>A local trailer file of a movie in the library.</summary>
internal sealed record LocalTrailer(Guid TrailerId, Guid MovieId, string MovieTitle, long RuntimeTicks, bool IsKidsSafe);

/// <summary>An ad clip from the commercials folder.</summary>
internal sealed record AdClip(int Index, string Title, long RuntimeTicks, bool IsKids);

/// <summary>Everything a schedule is made from. Never changes once built.</summary>
internal sealed class ChannelCatalog
{
    public IReadOnlyList<VirtualChannel> Channels { get; init; } = [];

    /// <summary>Every movie and episode by id.</summary>
    public IReadOnlyDictionary<Guid, ProgramItem> Items { get; init; } = new Dictionary<Guid, ProgramItem>();

    /// <summary>Each series' seasons in order, with their episodes in order.</summary>
    public IReadOnlyDictionary<Guid, List<List<ProgramItem>>> SeriesSeasons { get; init; } = new Dictionary<Guid, List<List<ProgramItem>>>();

    public IReadOnlyList<AdClip> Clips { get; init; } = [];

    public IReadOnlyList<LocalTrailer> Trailers { get; init; } = [];

    /// <summary>The settings it was made with, as text.</summary>
    public string MadeWith { get; init; } = string.Empty;

    /// <summary>Drops the places in series that are gone. A show may be missing only for a while, but not dozens of them.</summary>
    public void ForgetGoneShows(Dictionary<Guid, ArcState> places)
    {
        if (places.Count <= SeriesSeasons.Count + 50) return;

        foreach (var gone in places.Keys.Where(id => !SeriesSeasons.ContainsKey(id)).ToList()) places.Remove(gone);
    }

    /// <summary>The same for two catalogs exactly when they have the same shows, clips and trailers.</summary>
    public string Fingerprint()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var i in Items.Values.OrderBy(i => i.Id))
        {
            Add(FormattableString.Invariant($"{i.Id:N}|{i.SeriesId:N}|{i.SeasonNumber}|{i.EpisodeNumber}|{i.RuntimeTicks}|{i.Year}|{i.CommunityRating}|{i.IsKidsFriendly}|{i.IsAnime}|{(int)i.SeasonFlags}"));
            Add(i.Title);
            Add(i.EpisodeTitle);
            Add(i.Overview);
            Add(i.OfficialRating);
            Add(string.Join('|', i.Genres));
            Add(string.Join('|', i.Studios));
        }

        foreach (var c in Clips) Add($"{c.Index}|{c.RuntimeTicks}|{c.IsKids}|{c.Title}");
        foreach (var t in Trailers) Add($"{t.TrailerId:N}|{t.MovieId:N}|{t.RuntimeTicks}|{t.IsKidsSafe}|{t.MovieTitle}");
        return Convert.ToHexString(hash.GetHashAndReset());

        void Add(string text)
        {
            hash.AppendData(MemoryMarshal.AsBytes(text.AsSpan()));
            hash.AppendData("\n"u8);
        }
    }

    /// <summary>The share of a library that has to come or go to make it another one.</summary>
    public const double VeryDifferent = 0.2;

    /// <summary>
    /// Whether so much came or went that it is another library rather than an update, for example while a new server is still
    /// scanning.
    /// </summary>
    public bool IsVeryDifferentFrom(ChannelCatalog other)
    {
        var changed = Items.Keys.Count(id => !other.Items.ContainsKey(id)) + other.Items.Keys.Count(id => !Items.ContainsKey(id));
        return changed > other.Items.Count * VeryDifferent;
    }
}

/// <summary>A programme's place in a channel's day: the item, its breaks and the break after it.</summary>
internal sealed record ScheduledProgram(string Title, string EpisodeCode, DateTime StartUtc, DateTime EndUtc);

/// <summary>What a channel sends between two moments: one act, one clip or one station card.</summary>
internal sealed record ScheduleSegment
{
    public bool IsCommercial { get; init; }
    public string CommercialKind { get; init; } = string.Empty;
    public int CommercialFileIndex { get; init; } = -1;
    public Guid TrailerItemId { get; init; }
    public Guid PromoItemId { get; init; }
    public Guid ItemId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string EpisodeTitle { get; init; } = string.Empty;
    public string EpisodeCode { get; init; } = string.Empty;
    public string Overview { get; init; } = string.Empty;
    public int? Year { get; init; }
    public string OfficialRating { get; init; } = string.Empty;
    public float? CommunityRating { get; init; }
    public DateTime StartUtc { get; init; }
    public DateTime EndUtc { get; init; }
    public DateTime ProgramStartUtc { get; init; }
    public DateTime ProgramEndUtc { get; init; }
    public double MediaStartOffsetSec { get; init; }
}

/// <summary>
/// Where a channel is between two programmes: all that its next one depends on, apart from the library and the settings.
/// Made of ids only, so it still holds after a library change or a server restart.
/// </summary>
/// <param name="AtUtc">When the next programme starts.</param>
/// <param name="LastId">The item that has just aired.</param>
/// <param name="Recent">The series and movies that aired last, oldest first.</param>
/// <param name="Arcs">The channel's place in each series it has shown.</param>
internal sealed record ChannelState(
    DateTime AtUtc, Guid LastId, IReadOnlyList<Guid> Recent, IReadOnlyDictionary<Guid, ArcState> Arcs)
{
    /// <summary>The state of a channel that has never aired anything.</summary>
    public static ChannelState New(DateTime atUtc) => new(atUtc, Guid.Empty, [], new Dictionary<Guid, ArcState>());
}

/// <summary>A place in a series, see <see cref="SeriesArcCursor"/>.</summary>
/// <param name="NextId">The episode that is up next.</param>
/// <param name="Season">The index of its season.</param>
/// <param name="Episode">Its index in the season.</param>
/// <param name="AiredInArc">How many episodes in a row have aired from this season.</param>
/// <param name="Arc">Counts the changes of season.</param>
internal sealed record ArcState(Guid NextId, int Season, int Episode, int AiredInArc, int Arc);

/// <summary>
/// One channel's broadcast day. Segments and programmes are in order and touch each other: each one starts where the
/// previous one ends, from <see cref="StartUtc"/> to <see cref="EndUtc"/>, which is where the next day starts. That is
/// when the first programme after 6 AM starts.
/// </summary>
internal sealed record ChannelDay(
    ChannelState Start, ChannelState Next, IReadOnlyList<ScheduledProgram> Programs, IReadOnlyList<ScheduleSegment> Segments)
{
    public DateTime StartUtc => Start.AtUtc;

    public DateTime EndUtc => Next.AtUtc;

    /// <summary>The segment on air at a moment within the day.</summary>
    public ScheduleSegment? SegmentAt(DateTime utc)
    {
        int low = 0, high = Segments.Count - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (Segments[middle].EndUtc <= utc) low = middle + 1;
            else if (Segments[middle].StartUtc > utc) high = middle - 1;
            else return Segments[middle];
        }

        return null;
    }
}

/// <summary>Seeds that are the same on every machine and after every restart.</summary>
internal static class StableHash
{
    public static int Seed(params ReadOnlySpan<int> parts)
    {
        unchecked
        {
            var h = 2166136261u;
            foreach (var p in parts)
            {
                h ^= (uint)p;
                h *= 16777619u;
                h ^= h >> 16;
            }

            h ^= h >> 13;
            h *= 0x85ebca6bu;
            h ^= h >> 16;
            return (int)(h & 0x7fffffffu);
        }
    }

    public static int Of(Guid g)
    {
        unchecked
        {
            var h = 2166136261u;
            foreach (var b in g.ToByteArray())
            {
                h ^= b;
                h *= 16777619u;
            }

            return (int)(h & 0x7fffffffu);
        }
    }
}
