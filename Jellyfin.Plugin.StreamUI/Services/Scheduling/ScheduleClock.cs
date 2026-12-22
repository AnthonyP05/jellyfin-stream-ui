namespace Jellyfin.Plugin.StreamUI.Services.Scheduling;

/// <summary>
/// The Live TV schedule's local time. Every "local" decision goes through here: the broadcast day, dayparts,
/// kids hours, seasons, and the :00/:30 marks programmes end on.
/// </summary>
internal sealed class ScheduleClock
{
    /// <summary>A broadcast day runs from this local hour to the same hour on the next day.</summary>
    public const int DayStartHour = 6;

    private readonly TimeZoneInfo _zone;

    public ScheduleClock(TimeZoneInfo zone)
    {
        _zone = zone;
    }

    public string ZoneId => _zone.Id;

    /// <summary>
    /// Creates the clock for an IANA id such as "America/New_York". Empty means the server's time zone, and so does
    /// an id this server doesn't know, after calling <paramref name="onInvalid"/>.
    /// </summary>
    public static ScheduleClock ForZone(string? zoneId, Action<Exception>? onInvalid = null)
    {
        if (string.IsNullOrWhiteSpace(zoneId))
        {
            return new ScheduleClock(TimeZoneInfo.Local);
        }

        try
        {
            return new ScheduleClock(TimeZoneInfo.FindSystemTimeZoneById(zoneId.Trim()));
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException or System.Security.SecurityException)
        {
            onInvalid?.Invoke(ex);
            return new ScheduleClock(TimeZoneInfo.Local);
        }
    }

    public DateTime ToLocal(DateTime utc)
        => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), _zone);

    /// <summary>The date of the broadcast day a moment belongs to: before 6 AM that is still yesterday's.</summary>
    public DateTime BroadcastDate(DateTime utc)
    {
        var local = ToLocal(utc);
        var date = local.Hour < DayStartHour ? local.Date.AddDays(-1) : local.Date;

        // Only matters if a clock change ever skips or repeats 6 AM: stay consistent with DayStartUtc
        if (utc < DayStartUtc(date)) return date.AddDays(-1);
        return utc >= DayStartUtc(date.AddDays(1)) ? date.AddDays(1) : date;
    }

    /// <summary>The moment the broadcast day of a local date starts.</summary>
    public DateTime DayStartUtc(DateTime broadcastDate) => ToUtc(broadcastDate.Date.AddHours(DayStartHour));

    /// <summary>The moment local clocks show a time, or the first valid time after it if a clock change skips it.</summary>
    public DateTime ToUtc(DateTime local)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        while (_zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(30);
        }

        return TimeZoneInfo.ConvertTimeToUtc(local, _zone);
    }

    /// <summary>The last local clock mark (every <paramref name="minutes"/> minutes) at or before a moment.</summary>
    public DateTime Floor(DateTime utc, int minutes)
        => DateTime.SpecifyKind(utc.AddTicks(-TicksPastMark(utc, minutes)), DateTimeKind.Utc);

    /// <summary>The first local clock mark (every <paramref name="minutes"/> minutes) at or after a moment.</summary>
    public DateTime Ceiling(DateTime utc, int minutes)
    {
        var past = TicksPastMark(utc, minutes);
        return DateTime.SpecifyKind(past == 0 ? utc : utc.AddTicks((minutes * TimeSpan.TicksPerMinute) - past), DateTimeKind.Utc);
    }

    // Marks are counted on the local clock, so zones that are :30 or :45 off UTC still get :00 and :30
    private long TicksPastMark(DateTime utc, int minutes)
        => ToLocal(utc).TimeOfDay.Ticks % (minutes * TimeSpan.TicksPerMinute);
}
