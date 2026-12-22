using System.Reflection;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.StreamUI.Tests;

/// <summary>
/// An invented library behind a stub ILibraryManager: only the calls the scheduler makes are answered.
/// Everything is derived from small integers, so it is the same on every machine.
/// </summary>
public sealed class ScheduleTestLibrary
{
    private readonly Dictionary<Guid, BaseItem> _byId = [];
    private int _moviesAdded;
    private int _episodesAdded;

    public ScheduleTestLibrary()
    {
        Manager = DispatchProxy.Create<ILibraryManager, LibraryManagerStub>();
        ((LibraryManagerStub)(object)Manager).Library = this;
        // BaseItem.GetExtras asks this static for local trailers
        BaseItem.LibraryManager = Manager;
    }

    public ILibraryManager Manager { get; }

    public List<Movie> Movies { get; } = [];

    public List<Series> Series { get; } = [];

    public List<Episode> Episodes { get; } = [];

    public Dictionary<Guid, List<BaseItem>> Trailers { get; } = [];

    public int ItemQueries { get; private set; }

    public bool FailQueries { get; set; }

    /// <summary>The media streams of every item.</summary>
    public IReadOnlyList<MediaStream> Streams { get; set; } =
    [
        new() { Type = MediaStreamType.Video, Index = 0, Codec = "h264", Width = 1280, Height = 720, BitRate = 2_000_000 },
        new() { Type = MediaStreamType.Audio, Index = 1, Codec = "aac", Channels = 2, Language = "eng" }
    ];

    /// <summary>Runs before each library query, to hold it up.</summary>
    public Action? BeforeQuery { get; set; }

    /// <summary>
    /// 40 movies and 10 shows (two seasons of eight episodes each) with mixed genres, ratings, years and runtimes
    /// that don't fall on whole seconds.
    /// </summary>
    public static ScheduleTestLibrary CreateDefault()
    {
        string[][] movieGenres =
        [
            ["Action", "Science Fiction"], ["Comedy"], ["Drama", "Crime"], ["Thriller", "Mystery"], ["Family", "Animation"],
            ["Horror"], ["Documentary"], ["Romance", "Comedy"], ["History", "War"], ["Adventure", "Fantasy"]
        ];
        string[] movieRatings = ["PG-13", "R", "PG", "G", "R"];

        var lib = new ScheduleTestLibrary();
        for (var i = 0; i < 40; i++)
        {
            lib.AddMovie(
                $"Movie {i + 1:00}",
                TimeSpan.FromSeconds(4800 + (i * 1777 % 4300)) + TimeSpan.FromTicks(i * 1_234_567),
                movieGenres[i % movieGenres.Length],
                movieRatings[i % movieRatings.Length],
                1972 + (i * 7 % 52),
                5.5f + (i * 13 % 35 / 10f));
        }

        (string[] Genres, string Rating, int Seconds)[] shows =
        [
            (["Comedy"], "TV-PG", 1310), (["Drama", "Crime"], "TV-14", 2590), (["Animation", "Family"], "TV-Y7", 1335),
            (["Science Fiction", "Drama"], "TV-14", 2655), (["Comedy", "Family"], "TV-G", 1290), (["Animation", "Anime"], "TV-14", 1420),
            (["Reality"], "TV-PG", 2540), (["Documentary", "History"], "TV-G", 3120), (["Mystery", "Thriller"], "TV-MA", 3310),
            (["Animation", "Comedy"], "TV-Y", 660)
        ];
        for (var s = 0; s < shows.Length; s++)
        {
            var series = lib.AddSeries($"Show {(char)('A' + s)}", shows[s].Genres, shows[s].Rating, year: 1995 + (s * 3));
            for (var e = 0; e < 16; e++)
            {
                lib.AddEpisode(
                    series,
                    season: 1 + (e / 8),
                    number: 1 + (e % 8),
                    TimeSpan.FromSeconds(shows[s].Seconds + (e * 37 % 90)) + TimeSpan.FromTicks(e * 3_456_789));
            }
        }

        return lib;
    }

    public Movie AddMovie(string name, TimeSpan runtime, string[] genres, string officialRating, int year, float rating)
    {
        var movie = new TestMovie(this)
        {
            Id = MakeId(1, _moviesAdded++),
            Name = name,
            RunTimeTicks = runtime.Ticks,
            Genres = genres,
            OfficialRating = officialRating,
            ProductionYear = year,
            CommunityRating = rating
        };
        Movies.Add(movie);
        _byId[movie.Id] = movie;
        return movie;
    }

    public Series AddSeries(string name, string[] genres, string officialRating, int year)
    {
        var series = new Series
        {
            Id = MakeId(2, Series.Count),
            Name = name,
            Genres = genres,
            OfficialRating = officialRating,
            ProductionYear = year,
            CommunityRating = 7.0f + (Series.Count % 10 / 10f)
        };
        Series.Add(series);
        _byId[series.Id] = series;
        return series;
    }

    public Episode AddEpisode(Series series, int season, int number, TimeSpan runtime)
    {
        var episode = new TestEpisode(this)
        {
            Id = MakeId(3, _episodesAdded++),
            Name = $"Part {((season - 1) * 100) + number}",
            SeriesId = series.Id,
            SeriesName = series.Name,
            ParentIndexNumber = season,
            IndexNumber = number,
            RunTimeTicks = runtime.Ticks
        };
        Episodes.Add(episode);
        _byId[episode.Id] = episode;
        return episode;
    }

    public void AddTrailer(Movie movie, TimeSpan? runtime)
    {
        if (!Trailers.TryGetValue(movie.Id, out var list))
        {
            Trailers[movie.Id] = list = [];
        }

        var trailer = new TestMovie(this) { Id = MakeId(4, _byId.Count), Name = movie.Name + " trailer", RunTimeTicks = runtime?.Ticks };
        list.Add(trailer);
        _byId[trailer.Id] = trailer;
    }

    /// <summary>Gives every item the same (empty) file, so stream targets resolve.</summary>
    public void UseFile(string path)
    {
        foreach (var item in _byId.Values)
        {
            item.Path = path;
        }
    }

    public void Remove(BaseItem item)
    {
        _byId.Remove(item.Id);
        Movies.RemoveAll(m => m.Id == item.Id);
        Episodes.RemoveAll(e => e.Id == item.Id);
    }

    // Spread the ids so that ordering by id is not the order of creation
    private static Guid MakeId(int kind, int index)
        => new((index * 7919) + (kind * 1_000_003), (short)kind, (short)index, [0, 0, 0, 0, 0, 0, 0, 1]);

    private object? Answer(MethodInfo method, object?[] args)
    {
        switch (method.Name)
        {
            case nameof(ILibraryManager.GetItemById) when !method.IsGenericMethod:
                return _byId.GetValueOrDefault((Guid)args[0]!);
            case nameof(ILibraryManager.GetItemList):
                if (FailQueries)
                {
                    throw new InvalidOperationException("The library is not available.");
                }

                var query = (InternalItemsQuery)args[0]!;
                if (query.OwnerIds.Length > 0)
                {
                    return query.OwnerIds.SelectMany(id => Trailers.GetValueOrDefault(id) ?? []).ToList();
                }

                BeforeQuery?.Invoke();
                ItemQueries++;
                return query.IncludeItemTypes[0] switch
                {
                    BaseItemKind.Movie => Movies.ToList<BaseItem>(),
                    BaseItemKind.Series => Series.ToList<BaseItem>(),
                    BaseItemKind.Episode => Episodes.ToList<BaseItem>(),
                    _ => new List<BaseItem>()
                };
            default:
                return method.ReturnType.IsValueType && method.ReturnType != typeof(void)
                    ? Activator.CreateInstance(method.ReturnType)
                    : null;
        }
    }

    public class LibraryManagerStub : DispatchProxy
    {
        internal ScheduleTestLibrary? Library { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => Library!.Answer(targetMethod!, args ?? []);
    }

    private sealed class TestMovie(ScheduleTestLibrary library) : Movie
    {
        protected override Guid[] GetExtraOwnerIds() => [Id];

        public override IReadOnlyList<MediaStream> GetMediaStreams() => library.Streams;

        public override IReadOnlyList<MediaSourceInfo> GetMediaSources(bool enablePathSubstitution) => [];
    }

    private sealed class TestEpisode(ScheduleTestLibrary library) : Episode
    {
        public override IReadOnlyList<MediaStream> GetMediaStreams() => library.Streams;

        public override IReadOnlyList<MediaSourceInfo> GetMediaSources(bool enablePathSubstitution) => [];
    }
}
