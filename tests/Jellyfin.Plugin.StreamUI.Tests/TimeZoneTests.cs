using Jellyfin.Plugin.StreamUI.Configuration;
using Jellyfin.Plugin.StreamUI.Services;
using Jellyfin.Plugin.StreamUI.Services.Scheduling;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamUI.Tests;

[Collection("Schedule")]
public class TimeZoneTests
{
    [Theory]
    // Behind UTC, on both sides of the 6 AM line
    [InlineData("America/New_York", "2026-01-15T10:59:59Z", "2026-01-14")]
    [InlineData("America/New_York", "2026-01-15T11:00:00Z", "2026-01-15")]
    // Ahead of UTC
    [InlineData("Asia/Tokyo", "2026-01-15T20:59:59Z", "2026-01-15")]
    [InlineData("Asia/Tokyo", "2026-01-15T21:00:00Z", "2026-01-16")]
    // Half-hour zone
    [InlineData("Asia/Kolkata", "2026-01-15T00:29:59Z", "2026-01-14")]
    [InlineData("Asia/Kolkata", "2026-01-15T00:30:00Z", "2026-01-15")]
    public void BroadcastDayStartsAtSixLocal(string zone, string utc, string expectedDate)
    {
        var clock = ScheduleClock.ForZone(zone);

        Assert.Equal(DateTime.Parse(expectedDate), clock.BroadcastDate(Utc(utc)));
    }

    [Theory]
    // Clocks go forward on the night of 7 to 8 March and back on the night of 31 October to 1 November 2026
    [InlineData("America/New_York", "2026-03-07", 23)]
    [InlineData("America/New_York", "2026-03-08", 24)]
    [InlineData("America/New_York", "2026-10-31", 25)]
    [InlineData("America/New_York", "2026-11-01", 24)]
    // The southern hemisphere changes the other way round, and Lord Howe Island by half an hour
    [InlineData("Australia/Sydney", "2026-04-04", 25)]
    [InlineData("Australia/Sydney", "2026-10-03", 23)]
    [InlineData("Australia/Lord_Howe", "2026-04-04", 24.5)]
    public void BroadcastDayIsShorterOrLongerWhenClocksChange(string zone, string date, double hours)
    {
        var clock = ScheduleClock.ForZone(zone);
        var day = DateTime.Parse(date);

        var start = clock.DayStartUtc(day);
        var end = clock.DayStartUtc(day.AddDays(1));

        Assert.Equal(hours, (end - start).TotalHours);
        Assert.Equal(6, clock.ToLocal(start).Hour);
        Assert.Equal(6, clock.ToLocal(end).Hour);
        Assert.Equal(day, clock.BroadcastDate(start));
        Assert.Equal(day, clock.BroadcastDate(end.AddTicks(-1)));
        Assert.Equal(day.AddDays(1), clock.BroadcastDate(end));
    }

    [Theory]
    [InlineData("America/New_York", "2026-06-01T12:10:00Z", 30, "2026-06-01T12:00:00Z", "2026-06-01T12:30:00Z")]
    [InlineData("Asia/Kolkata", "2026-06-01T12:10:00Z", 30, "2026-06-01T12:00:00Z", "2026-06-01T12:30:00Z")]
    // Kathmandu is 5:45 ahead: its :00 and :30 are :15 and :45 in UTC
    [InlineData("Asia/Kathmandu", "2026-06-01T12:10:00Z", 30, "2026-06-01T11:45:00Z", "2026-06-01T12:15:00Z")]
    [InlineData("Asia/Kathmandu", "2026-06-01T12:10:00Z", 15, "2026-06-01T12:00:00Z", "2026-06-01T12:15:00Z")]
    public void ClockMarksAreLocal(string zone, string utc, int minutes, string floor, string ceiling)
    {
        var clock = ScheduleClock.ForZone(zone);

        Assert.Equal(Utc(floor), clock.Floor(Utc(utc), minutes));
        Assert.Equal(Utc(ceiling), clock.Ceiling(Utc(utc), minutes));
        Assert.Equal(Utc(ceiling), clock.Ceiling(Utc(ceiling), minutes));
        Assert.Equal(DateTimeKind.Utc, clock.Floor(Utc(utc), minutes).Kind);
    }

    [Fact]
    public void EmptyZoneIsServerTime()
    {
        Assert.Equal(TimeZoneInfo.Local.Id, ScheduleClock.ForZone("  ").ZoneId);
        Assert.Equal(TimeZoneInfo.Local.Id, ScheduleClock.ForZone(null).ZoneId);
    }

    [Fact]
    public void UnknownZoneFallsBackToServerTimeWithOneWarning()
    {
        var log = new RecordingLogger();
        var cfg = new PluginConfiguration { LiveTvTimeZone = "Atlantis/Capital" };
        var service = new BroadcastScheduleService(ScheduleTestLibrary.CreateDefault().Manager, log, () => cfg);
        var now = new DateTime(2026, 5, 20, 12, 0, 0, DateTimeKind.Utc);

        ScheduleWalk.Guide(service, now);
        ScheduleWalk.Tune(service, "ch-2", now);
        ScheduleWalk.Guide(service, now.AddHours(1));

        Assert.Single(log.Warnings, w => w.Contains("Atlantis/Capital", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("America/New_York")]
    [InlineData("Asia/Tokyo")]
    [InlineData("Asia/Kolkata")]
    public void KidsHoursFollowTheSetting(string zone)
    {
        var service = CreateService(zone);
        var clock = ScheduleClock.ForZone(zone);
        // The day after a broadcast day started, at 7:59 PM, 8 PM, 5:59 AM and 6 AM local time
        var six = clock.DayStartUtc(new DateTime(2026, 5, 20));

        Assert.Equal("TOON", CallSign(service, "ch-296", six));
        Assert.Equal("TOON", CallSign(service, "ch-296", six.AddHours(14).AddMinutes(-1)));
        Assert.Equal("LATE", CallSign(service, "ch-296", six.AddHours(14)));
        Assert.Equal("LATE", CallSign(service, "ch-296", six.AddHours(24).AddMinutes(-1)));
        Assert.Equal("TOON", CallSign(service, "ch-296", six.AddHours(24)));
    }

    [Fact]
    public void SeasonFollowsTheSetting()
    {
        // 03:00 UTC on 1 October is still 30 September in New York, but already noon on the 1st in Tokyo
        var utc = new DateTime(2026, 10, 1, 3, 0, 0, DateTimeKind.Utc);

        Assert.Equal("Fall Season", (string)ScheduleWalk.Guide(CreateService("America/New_York"), utc)["season"]!["label"]!);
        Assert.Equal("Halloween Season", (string)ScheduleWalk.Guide(CreateService("Asia/Tokyo"), utc)["season"]!["label"]!);
    }

    [Fact]
    public void GuideStartsOnALocalHalfHour()
    {
        var guide = ScheduleWalk.Guide(CreateService("Asia/Kathmandu"), new DateTime(2026, 5, 20, 12, 10, 0, DateTimeKind.Utc));

        Assert.Equal("2026-05-20T11:45:00.0000000Z", (string)guide["windowStartUtc"]!);
    }

    private static BroadcastScheduleService CreateService(string zone)
        => new(
            ScheduleTestLibrary.CreateDefault().Manager,
            new RecordingLogger(),
            () => new PluginConfiguration { LiveTvTimeZone = zone });

    private static string CallSign(BroadcastScheduleService service, string channelId, DateTime utc)
        => (string)ScheduleWalk.Tune(service, channelId, utc)!["channel"]!["callSign"]!;

    private static DateTime Utc(string text)
        => DateTime.Parse(text, null, System.Globalization.DateTimeStyles.AdjustToUniversal);

    internal sealed class RecordingLogger : ILogger<BroadcastScheduleService>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning)
            {
                lock (Warnings)
                {
                    Warnings.Add(formatter(state, exception));
                }
            }
        }
    }
}
