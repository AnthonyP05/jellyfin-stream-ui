using Jellyfin.Plugin.StreamUI.Services.Scheduling;

namespace Jellyfin.Plugin.StreamUI.Tests;

public class ScheduleLineupPlannerTests
{
    private static readonly DateTime Day = new(2026, 5, 4);

    /// <summary>Pools that can't fill a day of exactly 24 hours are the hard case for the 6 AM hand-over.</summary>
    [Theory]
    // runtimes in seconds, clip lengths in seconds
    [InlineData("1320", "")]
    [InlineData("1320", "30 30 30 60")]
    [InlineData("1320", "300")]
    [InlineData("7201", "")]
    [InlineData("7201", "15")]
    [InlineData("1320 2640", "")]
    [InlineData("1311 2652 5411", "")]
    [InlineData("1311 2652 5411", "30 45")]
    [InlineData("41000", "")]
    [InlineData("41000", "20 30")]
    [InlineData("60", "10")]
    public void DaysAreFilledExactly(string runtimes, string clips)
    {
        foreach (var kind in new[] { "regular", "premium", "flip" })
        {
            foreach (var cards in new[] { true, false })
            {
                var catalog = Catalog(Numbers(runtimes), Numbers(clips), kind);
                foreach (var ads in new[] { true, false })
                {
                    var planner = new LineupPlanner(catalog, Options(ads, cards));
                    CheckDays(planner, catalog, days: 4, allowRestCard: false);
                }
            }
        }
    }

    [Fact]
    public void ADayNeverDependsOnEarlierDays()
    {
        var catalog = Catalog([1320, 1321, 5411], [30, 45, 60], "regular");
        var chained = new LineupPlanner(catalog, Options(true));
        var direct = new LineupPlanner(catalog, Options(true));
        for (var i = 0; i < 4; i++)
        {
            chained.GetDay(Day.AddDays(i));
        }

        var expected = chained.GetDay(Day.AddDays(4)).Schedules["ch-1"];
        var actual = direct.GetDay(Day.AddDays(4)).Schedules["ch-1"];

        Assert.Equal(expected.StartUtc, actual.StartUtc);
        Assert.Equal(expected.Programs, actual.Programs);
        Assert.Equal(expected.Segments.Select(s => (s.StartUtc, s.ItemId, s.CommercialFileIndex)), actual.Segments.Select(s => (s.StartUtc, s.ItemId, s.CommercialFileIndex)));
    }

    [Fact]
    public void ChannelsStartAtSixSharpWhenTheirShowsAllowIt()
    {
        // 60 different lengths add up to any day length
        var catalog = Catalog(Enumerable.Range(0, 60).Select(i => 1300 + (i * 17)).ToArray(), [], "regular");
        var planner = new LineupPlanner(catalog, Options(true));

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(Day.AddDays(i).AddHours(6), planner.GetDay(Day.AddDays(i)).Schedules["ch-1"].StartUtc);
        }
    }

    [Fact]
    public void ChannelsThatCannotStartAtSixStartSoonAfter()
    {
        var planner = new LineupPlanner(Catalog([1320], [], "regular"), Options(true));

        for (var i = 0; i < 10; i++)
        {
            var late = planner.GetDay(Day.AddDays(i)).Schedules["ch-1"].StartUtc - Day.AddDays(i).AddHours(6);
            Assert.InRange(late, TimeSpan.Zero, TimeSpan.FromSeconds(1319));
        }
    }

    [Fact]
    public void NightShowsAreOverBySix()
    {
        var clock = new ScheduleClock(TimeZoneInfo.Utc);
        var catalog = Catalog([1311, 1502, 2652, 5411], [30, 45], "flip");
        var nightIds = catalog.Channels[0].NightPool.Select(p => p.Id).ToHashSet();
        var planner = new LineupPlanner(catalog, Options(true));
        for (var i = 0; i < 6; i++)
        {
            var programs = planner.GetDay(Day.AddDays(i)).Schedules["ch-1"].Segments.Where(s => nightIds.Contains(s.ItemId)).ToList();
            Assert.NotEmpty(programs);
            Assert.All(programs, p =>
            {
                Assert.True(clock.ToLocal(p.ProgramStartUtc).Hour is >= 20 or < 6);
                Assert.True(p.ProgramEndUtc <= Day.AddDays(i + 1).AddHours(6));
            });
        }
    }

    [Fact]
    public void SeasonChangesWithTheBroadcastDay()
    {
        // The seasonal channel's pools can't add up to a common grid, so the day of the change may need a card
        ProgramItem[] spring = [Item(1, 1320)];
        ProgramItem[] summer = [Item(2, 1500)];
        var catalog = new ChannelCatalog
        {
            Channels =
            [
                new VirtualChannel
                {
                    Id = "ch-1",
                    Number = 1,
                    Seasons = SeasonInfo.All.ToDictionary(
                        s => s.Flag,
                        s => new VirtualChannel { Id = "ch-1", Number = 1, Name = s.ChannelName, Pool = [.. s.Flag == SeasonFlags.Summer ? summer : spring] })
                }
            ]
        };
        var planner = new LineupPlanner(catalog, Options(false));

        CheckDays(planner, catalog, days: 40, allowRestCard: true, spring.Concat(summer));

        DayItems(new DateTime(2026, 5, 31), spring[0].Id);
        DayItems(new DateTime(2026, 6, 1), summer[0].Id);

        void DayItems(DateTime date, Guid only)
            => Assert.All(planner.GetDay(date).Schedules["ch-1"].Segments.Where(s => !s.IsCommercial), s => Assert.Equal(only, s.ItemId));
    }

    [Theory]
    [InlineData("2026-11-24", "Fall Season")]
    [InlineData("2026-11-25", "Holiday Season")]
    [InlineData("2026-12-31", "Holiday Season")]
    [InlineData("2027-01-01", "Winter Season")]
    [InlineData("2026-03-01", "Spring Season")]
    [InlineData("2026-08-31", "Summer Season")]
    [InlineData("2026-09-01", "Fall Season")]
    [InlineData("2026-10-01", "Halloween Season")]
    public void SeasonOfADate(string date, string label) => Assert.Equal(label, SeasonInfo.For(DateTime.Parse(date)).Label);

    [Fact]
    public void KidsChannelsGetKidsClipsAndSafeTrailersOnly()
    {
        var item = Item(1, 1320);
        var catalog = new ChannelCatalog
        {
            Channels =
            [
                new VirtualChannel { Id = "kids", Number = 1, IsKids = true, Pool = [item, Item(2, 1500)] },
                new VirtualChannel { Id = "general", Number = 2, Pool = [item, Item(2, 1500)] }
            ],
            Clips =
            [
                .. Enumerable.Range(0, 12).Select(i => new AdClip(i, $"Kids {i}", 30 * TimeSpan.TicksPerSecond, IsKids: true)),
                .. Enumerable.Range(12, 12).Select(i => new AdClip(i, $"General {i}", 30 * TimeSpan.TicksPerSecond, IsKids: false))
            ],
            Trailers = Trailers()
        };
        var day = new LineupPlanner(catalog, Options(true)).GetDay(Day);
        Assert.All(Breaks("kids"), s => Assert.InRange(s.CommercialFileIndex, 0, 11));
        Assert.All(Breaks("general"), s => Assert.InRange(s.CommercialFileIndex, 12, 23));

        // Without ad clips, trailers take over; a kids channel only shows trailers of kids films
        var trailersOnly = new ChannelCatalog { Channels = catalog.Channels, Trailers = catalog.Trailers };
        day = new LineupPlanner(trailersOnly, Options(true)).GetDay(Day);
        Assert.Equal(["Kids film"], Breaks("kids").Select(s => s.Title["Preview: ".Length..]).Distinct());
        Assert.Contains(Breaks("general"), s => s.Title == "Preview: Grown-up film");

        List<ScheduleSegment> Breaks(string id)
        {
            var breaks = day.Schedules[id].Segments.Where(s => s.IsCommercial && s.CommercialKind != "bumper").ToList();
            Assert.NotEmpty(breaks);
            return breaks;
        }

        static LocalTrailer[] Trailers() =>
        [
            new(Guid.NewGuid(), Guid.NewGuid(), "Kids film", 60 * TimeSpan.TicksPerSecond, IsKidsSafe: true),
            new(Guid.NewGuid(), Guid.NewGuid(), "Grown-up film", 60 * TimeSpan.TicksPerSecond, IsKidsSafe: false)
        ];
    }

    [Fact]
    public void TrailersTakeTurns()
    {
        var catalog = new ChannelCatalog
        {
            Channels = [new VirtualChannel { Id = "ch-1", Number = 1, Pool = [.. Enumerable.Range(0, 30).Select(i => Item(i, 2600 + (i * 7)))] }],
            Trailers = [.. Enumerable.Range(0, 20).Select(i => new LocalTrailer(
                new Guid(i + 1, 1, 0, [0, 0, 0, 0, 0, 0, 0, 1]), Guid.NewGuid(), $"Film {i}", (60 + (i * 3)) * TimeSpan.TicksPerSecond, IsKidsSafe: true))]
        };

        var played = new LineupPlanner(catalog, Options(true)).GetDay(Day).Schedules["ch-1"].Segments
            .Where(s => s.CommercialKind == "trailer").ToList();

        Assert.True(played.Select(s => s.TrailerItemId).Distinct().Count() >= 15);
        Assert.All(played.GroupBy(s => s.ProgramStartUtc), show => Assert.Equal(show.Count(), show.Select(s => s.TrailerItemId).Distinct().Count()));
    }

    [Theory]
    // Every length different, and nearly all the same: both make it hard to end a day on time
    [InlineData(60, 7, true)]
    [InlineData(60, 7, false)]
    [InlineData(120, 0, true)]
    [InlineData(120, 0, false)]
    public void TheSameShowHardlyEverRunsTwiceInARow(int shows, int step, bool ads)
    {
        var runtimes = Enumerable.Range(0, shows).Select(i => 1290 + (step == 0 && i % 40 == 0 ? 33 : i * step)).ToArray();
        var planner = new LineupPlanner(Catalog(runtimes, [30, 45], "regular"), Options(ads));

        var repeats = Enumerable.Range(0, 20)
            .Select(i => planner.GetDay(Day.AddDays(i)).Schedules["ch-1"].Programs)
            .Sum(programs => programs.Zip(programs.Skip(1)).Count(pair => pair.First.Title == pair.Second.Title));

        Assert.InRange(repeats, 0, 3);
    }

    [Fact]
    public void TrailersPlayInFullAndNeverPastTheirEnd()
    {
        var trailer = new LocalTrailer(Guid.NewGuid(), Guid.NewGuid(), "Film", (long)(93.4 * TimeSpan.TicksPerSecond), IsKidsSafe: true);
        var tooLong = new LocalTrailer(Guid.NewGuid(), Guid.NewGuid(), "Long", 200 * TimeSpan.TicksPerSecond, IsKidsSafe: true);
        var catalog = new ChannelCatalog
        {
            Channels = [new VirtualChannel { Id = "ch-1", Number = 1, IsPremium = true, Pool = [Item(1, 5000), Item(2, 6000)] }],
            Trailers = [trailer, tooLong]
        };

        var breaks = new LineupPlanner(catalog, Options(true)).GetDay(Day).Schedules["ch-1"].Segments.Where(s => s.CommercialKind == "trailer").ToList();

        Assert.NotEmpty(breaks);
        Assert.All(breaks, s => Assert.Equal((trailer.TrailerId, 94.0), (s.TrailerItemId, (s.EndUtc - s.StartUtc).TotalSeconds)));
    }

    [Fact]
    public void AShowOfEqualEpisodesRunsInOrderAcrossDays()
    {
        var series = Guid.NewGuid();
        var pool = Enumerable.Range(0, 100).Select(i => new ProgramItem
        {
            Id = new Guid(i + 1, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1]),
            SeriesId = series,
            IsEpisode = true,
            Title = "Show",
            EpisodeCode = $"E{i}",
            RuntimeTicks = (1320 + (i % 3)) * TimeSpan.TicksPerSecond
        }).ToList();
        var catalog = new ChannelCatalog { Channels = [new VirtualChannel { Id = "ch-1", Number = 601, Pool = pool }] };
        var planner = new LineupPlanner(catalog, Options(false));

        var episodes = Enumerable.Range(0, 7)
            .SelectMany(i => planner.GetDay(Day.AddDays(i)).Schedules["ch-1"].Programs)
            .Select(p => int.Parse(p.EpisodeCode[1..]))
            .ToList();

        Assert.True(episodes.Count > 400);
        Assert.All(episodes.Zip(episodes.Skip(1)), pair => Assert.Equal((pair.First + 1) % 100, pair.Second));
    }

    private static void CheckDays(
        LineupPlanner planner, ChannelCatalog catalog, int days, bool allowRestCard, IEnumerable<ProgramItem>? items = null)
    {
        var runtimes = (items ?? catalog.Channels[0].Pool.Concat(catalog.Channels[0].NightPool)).ToDictionary(p => p.Id, p => p.RuntimeTicks);
        ChannelDay? before = null;
        for (var i = 0; i < days; i++)
        {
            var day = planner.GetDay(Day.AddDays(i)).Schedules["ch-1"];
            Assert.True(day.EndUtc > day.StartUtc);
            if (before is not null) Assert.Equal(before.EndUtc, day.StartUtc);
            before = day;

            Assert.Equal(day.StartUtc, day.Segments[0].StartUtc);
            Assert.Equal(day.EndUtc, day.Segments[^1].EndUtc);
            Assert.All(day.Segments.Zip(day.Segments.Skip(1)), pair => Assert.Equal(pair.First.EndUtc, pair.Second.StartUtc));
            Assert.All(day.Programs.Zip(day.Programs.Skip(1)), pair => Assert.Equal(pair.First.EndUtc, pair.Second.StartUtc));
            Assert.Equal(day.Programs.Select(p => (p.StartUtc, p.EndUtc)), day.Segments.Select(s => (s.ProgramStartUtc, s.ProgramEndUtc)).Distinct());

            foreach (var programme in day.Segments.GroupBy(s => s.ProgramStartUtc))
            {
                var acts = programme.Where(s => !s.IsCommercial).ToList();
                if (acts.Count == 0)
                {
                    Assert.True(allowRestCard && programme.Key == day.Programs[^1].StartUtc, "a card without a show");
                    continue;
                }

                var aired = acts.Sum(a => (a.EndUtc - a.StartUtc).Ticks) - ((acts.Count - 1) * 2 * TimeSpan.TicksPerSecond);
                Assert.InRange(aired, runtimes[acts[0].ItemId], runtimes[acts[0].ItemId] + TimeSpan.TicksPerSecond - 1);
                foreach (var seconds in BreakLengths(programme)) Assert.InRange(seconds, 0, 180);
            }
        }
    }

    // Back-to-back break segments are one break to a viewer
    private static List<double> BreakLengths(IEnumerable<ScheduleSegment> programme)
    {
        var lengths = new List<double> { 0 };
        foreach (var segment in programme)
        {
            if (segment.IsCommercial) lengths[^1] += (segment.EndUtc - segment.StartUtc).TotalSeconds;
            else lengths.Add(0);
        }

        return lengths;
    }

    private static ChannelCatalog Catalog(int[] runtimes, int[] clips, string kind)
    {
        var pool = runtimes.Select((r, i) => Item(i, r)).ToList();
        return new ChannelCatalog
        {
            Channels =
            [
                new VirtualChannel
                {
                    Id = "ch-1",
                    Number = 1,
                    Name = "Test",
                    IsPremium = kind == "premium",
                    IsKids = kind == "flip",
                    DaypartFlip = kind == "flip" ? DaypartFlipKind.ToonLateNight : DaypartFlipKind.None,
                    Pool = pool,
                    NightPool = kind == "flip" ? runtimes.Select((r, i) => Item(100 + i, r + 7)).ToList() : []
                }
            ],
            Clips = clips.Select((c, i) => new AdClip(i, $"Clip {i}", c * TimeSpan.TicksPerSecond, IsKids: false)).ToList(),
            Trailers = clips.Select((c, i) => new LocalTrailer(Guid.NewGuid(), Guid.NewGuid(), $"Film {i}", c * TimeSpan.TicksPerSecond, IsKidsSafe: true)).ToList()
        };
    }

    private static ProgramItem Item(int index, int seconds) => new()
    {
        Id = new Guid(index + 1, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1]),
        Title = $"Film {index}",
        // Runtimes rarely end on a whole second
        RuntimeTicks = (seconds * TimeSpan.TicksPerSecond) - (index * 1_234_567 % TimeSpan.TicksPerSecond)
    };

    private static LineupOptions Options(bool ads, bool cards = true)
        => new(new ScheduleClock(TimeZoneInfo.Utc), ads, cards, 180, SeasonalProgramming: true);

    private static int[] Numbers(string list)
        => list.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
}
