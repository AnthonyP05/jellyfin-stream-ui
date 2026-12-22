using System.Text.Json.Nodes;
using Jellyfin.Plugin.StreamUI.Configuration;
using Jellyfin.Plugin.StreamUI.Services;
using Jellyfin.Plugin.StreamUI.Services.Scheduling;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.StreamUI.Tests;

/// <summary>
/// Follows channels across several broadcast days through the guide and tune responses: nothing overlaps, nothing is
/// cut, and both always tell the same story.
/// </summary>
[Collection("Schedule")]
public class ScheduleRolloverTests
{
    [Theory]
    [InlineData("UTC", "2026-03-10", true)]
    [InlineData("UTC", "2026-03-10", false)]
    // 23 and 25 hour days
    [InlineData("America/New_York", "2026-03-07", true)]
    [InlineData("America/New_York", "2026-03-07", false)]
    [InlineData("America/New_York", "2026-10-31", true)]
    [InlineData("America/New_York", "2026-10-31", false)]
    [InlineData("Asia/Kolkata", "2026-06-01", true)]
    [InlineData("Australia/Lord_Howe", "2026-04-04", false)]
    public void ProgrammesFollowEachOtherAcrossDays(string zone, string date, bool ads)
    {
        var library = ScheduleTestLibrary.CreateDefault();
        foreach (var movie in library.Movies.Take(25))
        {
            library.AddTrailer(movie, TimeSpan.FromSeconds(20 + (library.Movies.IndexOf(movie) * 11 % 130)));
        }

        var service = CreateService(library, zone);
        var clock = ScheduleClock.ForZone(zone);
        var from = clock.DayStartUtc(DateTime.Parse(date));
        var to = clock.DayStartUtc(DateTime.Parse(date).AddDays(2)).AddHours(3);

        var guides = new List<(DateTime At, JsonNode Guide)>();
        for (var at = from.AddMinutes(17); at < to.AddHours(-3); at = at.AddHours(3))
        {
            guides.Add((at, ScheduleWalk.Guide(service, at, 4, ads)));
        }

        var ids = ScheduleWalk.ChannelIds(service, from);
        Assert.True(ids.Count > 20);
        foreach (var id in ids)
        {
            var aired = ScheduleWalk.Channel(service, id, from, to, ads);
            CheckProgrammes(library, id, aired, ads);
            CheckGuideAgrees(id, aired, guides);
        }
    }

    [Fact]
    public void TuneAgreesWithItselfAtEveryInstantAroundSix()
    {
        var service = CreateService(ScheduleTestLibrary.CreateDefault(), "UTC");
        var six = new DateTime(2026, 3, 11, 6, 0, 0, DateTimeKind.Utc);
        foreach (var id in ScheduleWalk.ChannelIds(service, six))
        {
            foreach (var ads in new[] { true, false })
            {
                foreach (var offset in new[] { -TimeSpan.TicksPerMinute, -1, 0, 1, TimeSpan.TicksPerSecond, TimeSpan.TicksPerMinute * 20 })
                {
                    var at = six.AddTicks(offset);
                    var tuned = ScheduleWalk.Tune(service, id, at, ads);

                    Assert.NotNull(tuned);
                    var segment = ScheduleWalk.ToSegment(tuned, at);
                    Assert.True(segment.ProgramStartUtc <= at && at < segment.EndUtc && segment.EndUtc <= segment.ProgramEndUtc);
                }
            }
        }
    }

    private static void CheckProgrammes(ScheduleTestLibrary library, string channelId, List<AiredSegment> aired, bool ads)
    {
        // The walk may begin inside a programme of the day before
        var programmes = aired.GroupBy(s => s.ProgramStartUtc).Skip(1).SkipLast(1).ToList();
        Assert.True(programmes.Count >= 8, $"{channelId} has only {programmes.Count} programmes");
        DateTime? previousEnd = null;
        foreach (var programme in programmes)
        {
            var segments = programme.ToList();
            var where = $"{channelId} {programme.Key:O} {segments[0].Title}";
            Assert.True(programme.Key.Ticks % TimeSpan.TicksPerSecond == 0, where);
            Assert.True(previousEnd is null || previousEnd == programme.Key, $"{where} doesn't start when the last one ended, {previousEnd:O}");
            Assert.True(segments[0].StartUtc == programme.Key, where);
            Assert.True(segments[^1].EndUtc == segments[0].ProgramEndUtc, where);
            Assert.False(segments[0].IsCommercial, where);
            previousEnd = segments[0].ProgramEndUtc;

            // Acts cover the whole item: each goes on where the last one stopped, minus a short recap
            var acts = segments.Where(s => !s.IsCommercial).ToList();
            var position = 0.0;
            foreach (var act in acts)
            {
                Assert.True(Math.Abs(act.OffsetSec - Math.Max(0, position - 2)) < 0.002, $"{where} jumps from {position} to {act.OffsetSec}");
                position = act.OffsetSec + act.Seconds;
            }

            var runtime = Runtime(library, acts[0]);
            Assert.True(position >= runtime - 0.002 && position < runtime + 1.002, $"{where} airs until {position} of {runtime}");
            if (!ads)
            {
                Assert.True(segments.Count == 1, $"{where} has breaks");
            }
        }
    }

    private static void CheckGuideAgrees(string channelId, List<AiredSegment> aired, List<(DateTime At, JsonNode Guide)> guides)
    {
        foreach (var (at, guide) in guides)
        {
            var programmes = ScheduleWalk.Programs(guide, channelId);
            var windowStart = programmes[0].ClampedStartUtc;
            var windowEnd = programmes[^1].ClampedEndUtc;
            Assert.True((windowEnd - at).TotalHours > 3);
            Assert.All(programmes.Zip(programmes.Skip(1)), pair => Assert.Equal(pair.First.ClampedEndUtc, pair.Second.ClampedStartUtc));

            foreach (var segment in aired.Where(s => s.StartUtc >= windowStart && s.StartUtc < windowEnd))
            {
                var cell = programmes.Single(p => p.ClampedStartUtc <= segment.StartUtc && segment.StartUtc < p.ClampedEndUtc);
                Assert.Equal(segment.ProgramStartUtc, cell.StartUtc);
                if (!segment.IsCommercial)
                {
                    Assert.Equal((segment.Title, segment.EpisodeCode), (cell.Title, cell.EpisodeCode));
                }
            }
        }
    }

    private static double Runtime(ScheduleTestLibrary library, AiredSegment act)
    {
        var movie = library.Movies.SingleOrDefault(m => m.Name == act.Title);
        var item = movie ?? (MediaBrowser.Controller.Entities.BaseItem)library.Episodes
            .Single(e => e.SeriesName == act.Title && act.EpisodeCode == $"S{e.ParentIndexNumber}:E{e.IndexNumber}");
        return item.RunTimeTicks!.Value / (double)TimeSpan.TicksPerSecond;
    }

    private static BroadcastScheduleService CreateService(ScheduleTestLibrary library, string zone)
    {
        var config = new PluginConfiguration { LiveTvTimeZone = zone };
        return new BroadcastScheduleService(library.Manager, NullLogger<BroadcastScheduleService>.Instance, () => config);
    }
}
