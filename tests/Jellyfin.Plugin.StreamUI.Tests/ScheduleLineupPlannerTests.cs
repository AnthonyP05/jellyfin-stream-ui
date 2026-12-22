using System.IO.Compression;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.StreamUI.Services.Scheduling;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.StreamUI.Tests;

public sealed class ScheduleLineupPlannerTests : IDisposable
{
    private static readonly DateTime Day = new(2026, 5, 4);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "stream-ui-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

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
    public void OneDayGoesOnWhereTheLastOneEnded(string runtimes, string clips)
    {
        foreach (var kind in new[] { "regular", "premium", "flip" })
        {
            foreach (var cards in new[] { true, false })
            {
                var catalog = Catalog(Numbers(runtimes), Numbers(clips), kind);
                foreach (var ads in new[] { true, false })
                {
                    var planner = new LineupPlanner(catalog, Options(ads, cards));
                    CheckDays(planner, catalog, days: 4);
                }
            }
        }
    }

    [Theory]
    [InlineData("regular", true)]
    [InlineData("flip", true)]
    [InlineData("regular", false)]
    [InlineData("flip", false)]
    public void TheLineupIsTheSameAfterARestart(string kind, bool isPlannedAnew)
    {
        var catalog = WithSeries(Catalog([1320, 1321, 5411], [30, 45, 60], kind));
        var before = new LineupPlanner(catalog, Options(true), Store());
        for (var i = 0; i < 5; i++) before.GetDay(Day.AddDays(i));

        var after = isPlannedAnew ? new LineupPlanner(catalog, Options(true), Store()) : Restarted(catalog, Options(true), Day.AddDays(4).AddHours(9));
        after.GetDay(Day.AddDays(4));

        // From the programme that was on at 6 AM, which belongs to the day before
        var six = Day.AddDays(4).AddHours(6);
        var expected = before.ProgramsBetween("ch-1", six, six.AddDays(2)).ToList();
        Assert.True(kind == "flip" || expected[0].StartUtc < six);
        Assert.Equal(expected, after.ProgramsBetween("ch-1", six, six.AddDays(2)));
        for (var at = six; at < six.AddDays(1); at = at.AddMinutes(7))
        {
            Assert.Equal(Describe(before.SegmentAt("ch-1", at)!), Describe(after.SegmentAt("ch-1", at)!));
        }

        static object Describe(ScheduleSegment s) => (s.StartUtc, s.EndUtc, s.ItemId, s.CommercialFileIndex, s.MediaStartOffsetSec);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(40)]
    public void SeriesGoOnAfterTheServerWasOff(int daysOff)
    {
        var catalog = WithSeries(new ChannelCatalog { Channels = [new VirtualChannel { Id = "ch-1", Number = 601 }] });
        var before = new LineupPlanner(catalog, Options(false), Store());
        before.GetDay(Day);
        var last = before.GetDay(Day.AddDays(1)).Schedules["ch-1"].Programs[^1];

        var on = Day.AddDays(1 + daysOff);
        var first = Restarted(catalog, Options(false), on.AddHours(9)).GetDay(on).Schedules["ch-1"].Programs[0];

        Assert.Equal((Episode(last) + 1) % 60, Episode(first));
    }

    [Fact]
    public void ALineupGoesOnWhenTheServerRestartsEveryDay()
    {
        var catalog = WithSeries(new ChannelCatalog { Channels = [new VirtualChannel { Id = "ch-1", Number = 601 }] });

        var days = Enumerable.Range(0, 5)
            .Select(i => new LineupPlanner(catalog, Options(false), Store()).GetDay(Day.AddDays(i)).Schedules["ch-1"]).ToList();

        Assert.All(days.Zip(days.Skip(1)), pair =>
        {
            Assert.Equal(pair.First.EndUtc, pair.Second.StartUtc);
            Assert.Equal((Episode(pair.First.Programs[^1]) + 1) % 60, Episode(pair.Second.Programs[0]));
        });
    }

    [Theory]
    [InlineData("not zipped")]
    [InlineData("cut off")]
    [InlineData("empty")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[]")]
    // What a part of the file is replaced with
    [InlineData("null", "Channels")]
    [InlineData("{}", "Channels")]
    [InlineData("null", "Channels", "ch-1")]
    [InlineData("{}", "Channels", "ch-1")]
    [InlineData("{}", "Channels", "ch-1", "Start")]
    [InlineData("[null]", "Channels", "ch-1", "Segments")]
    [InlineData("null", "ShowPlaces")]
    [InlineData("null", "MadeWith")]
    [InlineData("null", "Day")]
    [InlineData("\"2026-05-01T00:00:00\"", "Day", "Date")]
    [InlineData("[]", "Day", "Channels")]
    [InlineData("[null]", "Day", "Channels")]
    [InlineData("{}", "Day", "Schedules")]
    [InlineData("null", "Day", "Schedules", "ch-1")]
    [InlineData("null", "Day", "Schedules", "ch-1", "Next")]
    [InlineData("[null]", "Day", "Schedules", "ch-1", "Programs")]
    [InlineData("[null]", "Day", "Schedules", "ch-1", "Segments")]
    public void ADamagedFileIsLeftOut(string content, params string[] part)
    {
        var catalog = Catalog([1320, 1500], [], "regular");
        var before = new LineupPlanner(catalog, Options(false), Store());
        for (var i = 0; i < 3; i++) before.GetDay(Day.AddDays(i));
        var newest = Directory.GetFiles(_folder).Max()!;
        Damage(newest);

        var after = Restarted(catalog, Options(false), Day.AddDays(2).AddHours(9)).GetDay(Day.AddDays(2));

        Assert.Equal(before.GetDay(Day.AddDays(2)).Schedules["ch-1"].Programs, after.Schedules["ch-1"].Programs);

        void Damage(string path)
        {
            var bytes = File.ReadAllBytes(path);
            if (content == "cut off") File.WriteAllBytes(path, bytes[..(bytes.Length / 2)]);
            else if (content is "not zipped" or "empty") File.WriteAllText(path, content == "empty" ? string.Empty : content);
            else if (part.Length == 0) Zip(path, content);
            else
            {
                using var zip = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
                var file = JsonNode.Parse(zip)!;
                var parent = part[..^1].Aggregate(file, (node, name) => node[name]!);
                Assert.NotNull(parent[part[^1]]);
                parent[part[^1]] = JsonNode.Parse(content);
                Zip(path, file.ToJsonString());
            }
        }

        static void Zip(string path, string text)
        {
            using var writer = new StreamWriter(new GZipStream(File.Create(path), CompressionLevel.Fastest));
            writer.Write(text);
        }
    }

    [Fact]
    public void ShortShowsDoNotFillUpTheEndOfADay()
    {
        // A quarter of the shows are short, and so should be about a quarter of those that are on at 6 AM
        var catalog = Catalog([.. Enumerable.Range(0, 60).Select(i => i % 4 == 0 ? 240 + i : 1290 + (i * 7))], [], "regular");
        var planner = new LineupPlanner(catalog, Options(false));

        var lastShows = Enumerable.Range(0, 100).Select(i => planner.GetDay(Day.AddDays(i)).Schedules["ch-1"].Programs[^1]).ToList();

        Assert.InRange(lastShows.Count(p => p.EndUtc - p.StartUtc < TimeSpan.FromMinutes(10)), 0, 30);
        Assert.DoesNotContain(lastShows, p => p.StartUtc.TimeOfDay == TimeSpan.FromHours(6));
        Assert.InRange(lastShows.Count(p => p.EndUtc.TimeOfDay == TimeSpan.FromHours(6)), 0, 3);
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

        CheckDays(planner, catalog, days: 40, spring.Concat(summer));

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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AChannelForOneShowRunsInOrderAcrossDays(bool ads)
    {
        var catalog = WithSeries(new ChannelCatalog
        {
            Channels = [new VirtualChannel { Id = "ch-1", Number = 601 }],
            Clips = [.. Enumerable.Range(0, 12).Select(i => new AdClip(i, $"Clip {i}", (20 + i) * TimeSpan.TicksPerSecond, IsKids: false))]
        });
        var planner = new LineupPlanner(catalog, Options(ads));

        var episodes = Enumerable.Range(0, 7).SelectMany(i => planner.GetDay(Day.AddDays(i)).Schedules["ch-1"].Programs).Select(Episode).ToList();

        Assert.True(episodes.Count > 250);
        Assert.All(episodes.Zip(episodes.Skip(1)), pair => Assert.Equal((pair.First + 1) % 60, pair.Second));
    }

    [Fact]
    public void ASeriesAmongOthersKeepsItsPlaceOvernight()
    {
        var films = Enumerable.Range(0, 30).Select(i => Item(i, 5000 + (i * 40))).ToList();
        var catalog = WithSeries(new ChannelCatalog { Channels = [new VirtualChannel { Id = "ch-1", Number = 2, Pool = films }] });
        var planner = new LineupPlanner(catalog, Options(false));

        var episodes = Enumerable.Range(0, 20)
            .SelectMany(i => planner.GetDay(Day.AddDays(i)).Schedules["ch-1"].Programs)
            .Where(p => p.Title == "Show").Select(Episode).ToList();

        Assert.True(episodes.Count > 30);
        Assert.All(episodes.Zip(episodes.Skip(1)), pair => Assert.Equal((pair.First + 1) % 60, pair.Second));
    }

    [Fact]
    public void AShowKeepsItsPlaceWhenItMovesToAnotherChannelNumber()
    {
        var (first, second) = (Series("First", 1), Series("Second", 2));
        var before = new LineupPlanner(ShowChannels(first, second), Options(false));
        var last = before.GetDay(Day);

        // The second show has become the longer one
        var after = before.ContinueWith(ShowChannels(second, first), Day.AddHours(20)).GetDay(Day.AddDays(1));

        Assert.Equal((Episode(last.Schedules["ch-601"].Programs[^1]) + 1) % 60, Episode(after.Schedules["ch-602"].Programs[0]));
        Assert.Equal((Episode(last.Schedules["ch-602"].Programs[^1]) + 1) % 60, Episode(after.Schedules["ch-601"].Programs[0]));
    }

    [Fact]
    public void AShowKeepsItsPlaceWhileItIsMissing()
    {
        var (first, second) = (Series("First", 1), Series("Second", 2));
        var before = new LineupPlanner(ShowChannels(first, second), Options(false));
        var last = before.GetDay(Day).Schedules["ch-602"].Programs[^1];

        var without = before.ContinueWith(ShowChannels(first), Day.AddHours(20));
        without.GetDay(Day.AddDays(1));
        var again = without.ContinueWith(ShowChannels(first, second), Day.AddDays(1).AddHours(20)).GetDay(Day.AddDays(2));

        Assert.Equal((Episode(last) + 1) % 60, Episode(again.Schedules["ch-602"].Programs[0]));
    }

    [Fact]
    public void AChannelThatIsGoneFinishesItsLastShow()
    {
        var (first, second) = (Series("First", 1), Series("Second", 2));
        var before = new LineupPlanner(ShowChannels(first, second), Options(false));
        var six = Day.AddDays(1).AddHours(6);
        var end = before.GetDay(Day).Schedules["ch-602"].EndUtc;
        Assert.True(end > six.AddMinutes(1));

        // The first show goes, so the second one gets its number from tomorrow on
        var after = before.ContinueWith(ShowChannels([second], [first, second]), Day.AddHours(20));
        after.GetDay(Day.AddDays(1));

        Assert.Equal("ch-602", after.FindChannel("602", six.AddMinutes(1))?.Id);
        Assert.Equal(end, after.SegmentAt("ch-602", six.AddMinutes(1))?.ProgramEndUtc);
        Assert.Null(after.SegmentAt("ch-602", end));
        Assert.Null(after.FindChannel("999", six.AddMinutes(1)));
    }

    [Fact]
    public void AChannelForOneShowSkipsNothingThatIsOnElsewhere()
    {
        // The other channel has nothing but the same show
        var show = Series("First", 1);
        var catalog = ShowChannels(show);
        catalog = new ChannelCatalog
        {
            Channels = [.. catalog.Channels, new VirtualChannel { Id = "ch-2", Number = 2, Pool = [.. show.SelectMany(s => s)] }],
            Items = catalog.Items,
            SeriesSeasons = catalog.SeriesSeasons
        };
        var planner = new LineupPlanner(catalog, Options(false));

        var episodes = Enumerable.Range(0, 60).SelectMany(i => planner.GetDay(Day.AddDays(i)).Schedules["ch-601"].Programs).Select(Episode).ToList();

        Assert.All(episodes.Zip(episodes.Skip(1)), pair => Assert.Equal((pair.First + 1) % 60, pair.Second));
    }

    [Theory]
    [InlineData("America/Los_Angeles", "America/New_York")]
    [InlineData("America/New_York", "Europe/Berlin")]
    [InlineData("UTC", "Asia/Tokyo")]
    [InlineData("America/New_York", "America/Los_Angeles")]
    public void NoChannelIsDarkAfterTheTimeZoneChanges(string from, string to)
    {
        var catalog = Catalog([1320, 5411, 7201], [], "regular");
        var (old, changed) = (Options(false, zone: from), Options(false, zone: to));
        var before = new LineupPlanner(catalog, old, Store());
        for (var i = 0; i < 3; i++) before.GetDay(Day.AddDays(i));

        for (var hour = 0; hour < 24; hour++)
        {
            var now = Day.AddDays(1).AddHours(hour);
            var after = new LineupPlanner(catalog, changed, Store());
            after.GetDay(changed.Clock.BroadcastDate(now));
            for (var at = now; at < now.AddHours(5); at = at.AddMinutes(10)) Assert.NotNull(after.SegmentAt("ch-1", at));

            // Nor when a show is removed after that, such as the one that ran past 6 AM in the old zone
            foreach (var gone in catalog.Items.Keys)
            {
                var next = after.ContinueWith(Without(catalog, gone), now);
                for (var at = now; at < now.AddHours(5); at = at.AddMinutes(10)) Assert.NotNull(next.SegmentAt("ch-1", at));
            }
        }
    }

    [Fact]
    public void ARunningShowIsReplacedOnAChannelThatHasANewShowToday()
    {
        var (first, second) = (Series("First", 1), Series("Second", 2));
        var planner = new LineupPlanner(ShowChannels(first, second), Options(false));
        var running = planner.GetDay(Day).Schedules["ch-601"].Segments[^1];
        var six = Day.AddDays(1).AddHours(6);
        Assert.True(running.ProgramEndUtc > six.AddMinutes(1));
        var swapped = ShowChannels(second, first);
        planner = planner.ContinueWith(swapped, Day.AddHours(20));
        var planned = planner.GetDay(Day.AddDays(1)).Schedules["ch-601"].Programs[0];

        planner = planner.ContinueWith(Without(swapped, running.ItemId), six.AddMinutes(1));

        Assert.NotEqual(running.ItemId, planner.SegmentAt("ch-601", six.AddMinutes(1))!.ItemId);
        var today = planner.GetDay(Day.AddDays(1)).Schedules["ch-601"];
        Assert.Equal((planned.Title, planned.EpisodeCode), (today.Programs[0].Title, today.Programs[0].EpisodeCode));
        Assert.Equal(planner.GetDay(Day).Schedules["ch-601"].EndUtc, today.StartUtc);
    }

    [Fact]
    public void ARunningShowIsReplacedAfterARestartWithANewChannel()
    {
        var (first, second) = (Series("First", 1), Series("Second", 2));
        var before = new LineupPlanner(ShowChannels(first), Options(false), Store());
        before.GetDay(Day);
        before.GetDay(Day.AddDays(1));

        // The second show was added while the server was off
        var catalog = ShowChannels(first, second);
        var after = new LineupPlanner(catalog, Options(false), Store());
        after.GetDay(Day.AddDays(1));
        var at = Day.AddDays(1).AddHours(6).AddMinutes(1);
        var running = after.SegmentAt("ch-601", at)!;
        Assert.True(running.ProgramStartUtc < Day.AddDays(1).AddHours(6));

        after = after.ContinueWith(Without(catalog, running.ItemId), at);

        Assert.NotEqual(running.ItemId, after.SegmentAt("ch-601", at)!.ItemId);
        Assert.NotNull(after.SegmentAt("ch-602", at));
    }

    [Fact]
    public void PlacesOfShowsThatAreGoneDoNotPileUp()
    {
        var planner = new LineupPlanner(ShowChannels(Series("Show", 0)), Options(false));
        for (var i = 0; i < 120; i++)
        {
            planner = planner.ContinueWith(ShowChannels(Series("Show", 0), Series("Guest", (byte)(1 + i))), Day.AddDays(i).AddHours(5));
            planner.GetDay(Day.AddDays(i));
        }

        var last = planner.GetDay(Day.AddDays(119));
        Assert.InRange(last.ShowPlaces.Count, 2, 52);
        Assert.All(last.Schedules.Values, s => Assert.Single(s.Next.Arcs));
    }

    [Fact]
    public void ClipsAreFoundAgainAfterARestart()
    {
        var before = new LineupPlanner(Clips("A 41", "B 42", "C 43", "D 44", "E 45"), Options(true), Store());
        var day = before.GetDay(Day);
        before.GetDay(Day.AddDays(1));

        // "A" is gone, and a new clip has moved the numbers of the others. The shows stay all the same.
        var changed = Clips("AA 50", "B 42", "BB 51", "C 43", "D 44", "E 45");
        var after = Restarted(changed, Options(true), Day.AddDays(1).AddHours(9));
        CheckClips(after);
        var (expected, actual) = (before.GetDay(Day.AddDays(1)).Schedules["ch-1"], after.GetDay(Day.AddDays(1)).Schedules["ch-1"]);
        Assert.Equal(expected.Programs, actual.Programs);
        Assert.Contains(expected.Segments, s => s.EpisodeTitle == "A");
        Assert.All(expected.Segments.Zip(actual.Segments), pair => Assert.Equal(
            (pair.First.StartUtc, pair.First.ItemId, pair.First.EpisodeTitle == "A" ? "bumper" : pair.First.CommercialKind),
            (pair.Second.StartUtc, pair.Second.ItemId, pair.Second.CommercialKind)));

        // The show from the day before is also right when the day is planned anew
        after = new LineupPlanner(changed, Options(true), Store());
        after.GetDay(Day.AddDays(1));
        CheckClips(after);

        void CheckClips(LineupPlanner after)
        {
            var played = after.GetChannelDay("ch-1", Day.AddDays(1).AddHours(6))!.Segments.Where(s => s.IsCommercial).ToList();
            var planned = day.Schedules["ch-1"].Segments.Where(s => s.IsCommercial && s.ProgramStartUtc == day.Schedules["ch-1"].Programs[^1].StartUtc).ToList();
            Assert.Contains(played, s => s.CommercialKind == "file");
            Assert.Equal(planned.Select(s => s.EpisodeTitle), played.Select(s => s.EpisodeTitle));
            Assert.All(played, s => Assert.Equal(
                s.EpisodeTitle switch { "B" => 1, "C" => 3, "D" => 4, "E" => 5, _ => -1 }, s.CommercialKind == "file" ? s.CommercialFileIndex : -1));
        }

        static ChannelCatalog Clips(params string[] clips)
        {
            var catalog = Catalog([5411, 5722], [], "regular");
            return new ChannelCatalog
            {
                Channels = catalog.Channels,
                Items = catalog.Items,
                Clips = [.. clips.Select((c, i) => new AdClip(i, c.Split(' ')[0], int.Parse(c.Split(' ')[1]) * TimeSpan.TicksPerSecond, IsKids: false))]
            };
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NewBreaksArePlannedWhenManyClipsAreGone(bool isRestarted)
    {
        var catalog = Catalog([1320, 1500], [30, 31, 32, 33, 34, 35], "regular");
        var now = Day.AddHours(9);
        var before = new LineupPlanner(catalog, Options(true), Store());
        var planned = before.GetDay(Day).Schedules["ch-1"];
        var changed = new ChannelCatalog { Channels = catalog.Channels, Items = catalog.Items, Clips = [.. catalog.Clips.Take(2)] };

        var after = isRestarted ? Restarted(changed, Options(true), now) : before.ContinueWith(changed, now);

        var day = after.GetDay(Day).Schedules["ch-1"];
        Assert.Equal(planned.Programs.TakeWhile(p => p.StartUtc <= now), day.Programs.TakeWhile(p => p.StartUtc <= now));
        var later = day.Segments.Where(s => s.ProgramStartUtc > now && s.IsCommercial).ToList();
        Assert.Contains(later, s => s.CommercialKind == "file");
        Assert.All(day.Segments.Where(s => s.CommercialKind is "file" or "trailer" && s.ProgramEndUtc > now), s => Assert.InRange(s.CommercialFileIndex, 0, 1));
    }

    [Fact]
    public void ALineupNobodyUsedForDaysGoesOnAfterALibraryChange()
    {
        var catalog = WithSeries(new ChannelCatalog { Channels = [new VirtualChannel { Id = "ch-1", Number = 601 }] });
        var planner = new LineupPlanner(catalog, Options(false));
        planner.GetDay(Day);
        var last = planner.GetDay(Day.AddDays(1)).Schedules["ch-1"].Programs[^1];

        var first = planner.ContinueWith(catalog, Day.AddDays(8)).GetDay(Day.AddDays(8)).Schedules["ch-1"].Programs[0];

        Assert.Equal((Episode(last) + 1) % 60, Episode(first));
    }

    private LineupStore Store() => new(_folder, NullLogger.Instance);

    private LineupPlanner Restarted(ChannelCatalog catalog, LineupOptions options, DateTime now)
        => LineupPlanner.AfterRestart(catalog, options, Store(), now);

    private static ChannelCatalog Without(ChannelCatalog catalog, Guid gone) => new()
    {
        Channels = [.. catalog.Channels.Select(c => c.WithPools([.. c.Pool.Where(p => p.Id != gone)], [.. c.NightPool.Where(p => p.Id != gone)]))],
        Items = catalog.Items.Where(i => i.Key != gone).ToDictionary(),
        SeriesSeasons = catalog.SeriesSeasons.ToDictionary(s => s.Key, s => s.Value.Select(e => e.Where(p => p.Id != gone).ToList()).ToList())
    };

    /// <summary>A catalog with a round-the-clock channel for each show.</summary>
    private static ChannelCatalog ShowChannels(params List<List<ProgramItem>>[] shows) => ShowChannels(shows, shows);

    /// <param name="known">All shows that are in the library.</param>
    private static ChannelCatalog ShowChannels(List<List<ProgramItem>>[] shows, List<List<ProgramItem>>[] known) => new()
    {
        Channels = [.. shows.Select((s, i) => new VirtualChannel { Id = $"ch-{601 + i}", Number = 601 + i, Pool = [.. s.SelectMany(e => e)] })],
        Items = known.SelectMany(s => s).SelectMany(e => e).ToDictionary(e => e.Id),
        SeriesSeasons = known.ToDictionary(s => s[0][0].SeriesId)
    };

    private static int Episode(ScheduledProgram program) => int.Parse(program.EpisodeCode[1..]);

    /// <summary>A drama with three seasons of 20 episodes.</summary>
    private static List<List<ProgramItem>> Series(string title, byte number)
        => Enumerable.Range(0, 3).Select(s => Enumerable.Range(0, 20).Select(e => new ProgramItem
        {
            Id = new Guid(1000 + (s * 20) + e, 0, 0, [0, 0, 0, 0, 0, 0, 0, number]),
            SeriesId = new Guid(9, 9, 9, [0, 0, 0, 0, 0, 0, 9, number]),
            IsEpisode = true,
            Title = title,
            EpisodeCode = $"E{(s * 20) + e}",
            Genres = ["Drama"],
            RuntimeTicks = (1320 + (number * 7) + (e % 3)) * TimeSpan.TicksPerSecond
        }).ToList()).ToList();

    /// <summary>Adds a show to the channel.</summary>
    private static ChannelCatalog WithSeries(ChannelCatalog catalog)
    {
        var seasons = Series("Show", 1);
        var channel = catalog.Channels[0];
        List<ProgramItem> pool = [.. channel.Pool, .. seasons.SelectMany(s => s)];
        return new ChannelCatalog
        {
            Channels = [channel.WithPools(pool, channel.NightPool)],
            Items = pool.Concat(channel.NightPool).ToDictionary(p => p.Id),
            SeriesSeasons = new Dictionary<Guid, List<List<ProgramItem>>> { [seasons[0][0].SeriesId] = seasons },
            Clips = catalog.Clips,
            Trailers = catalog.Trailers
        };
    }

    private static void CheckDays(
        LineupPlanner planner, ChannelCatalog catalog, int days, IEnumerable<ProgramItem>? items = null)
    {
        var runtimes = (items ?? catalog.Channels[0].Pool.Concat(catalog.Channels[0].NightPool)).ToDictionary(p => p.Id, p => p.RuntimeTicks);
        ChannelDay? before = null;
        for (var i = 0; i < days; i++)
        {
            var day = planner.GetDay(Day.AddDays(i)).Schedules["ch-1"];
            Assert.InRange(day.StartUtc, Day.AddDays(i).AddHours(6), Day.AddDays(i + 1).AddHours(6));
            Assert.All(day.Programs, p => Assert.True(p.StartUtc < Day.AddDays(i + 1).AddHours(6)));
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
        var nightPool = kind == "flip" ? runtimes.Select((r, i) => Item(100 + i, r + 7)).ToList() : [];
        return new ChannelCatalog
        {
            Items = pool.Concat(nightPool).ToDictionary(p => p.Id),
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
                    NightPool = nightPool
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

    private static LineupOptions Options(bool ads, bool cards = true, string zone = "UTC")
        => new(new ScheduleClock(TimeZoneInfo.FindSystemTimeZoneById(zone)), ads, cards, 180, SeasonalProgramming: true);

    private static int[] Numbers(string list)
        => list.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
}
