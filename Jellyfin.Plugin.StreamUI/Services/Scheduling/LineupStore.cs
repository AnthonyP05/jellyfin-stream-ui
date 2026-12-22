using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamUI.Services.Scheduling;

/// <summary>
/// Remembers on disk how each broadcast day started, so that the line-up goes on after a server restart instead of
/// starting over. There is one small file per day, for the line-ups with and without ads.
/// </summary>
internal sealed class LineupStore(string folder, ILogger logger)
{
    private const int DaysToKeep = 3;
    private const string DateFormat = "yyyy-MM-dd";

    // A file with parts missing counts as damaged
    private static readonly JsonSerializerOptions Strict = new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    /// <summary>Writes down how a day started.</summary>
    /// <param name="before">The day before it, if there was one.</param>
    public void Save(bool breaks, DayPlan day, DayPlan? before)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var start = new SavedStart(
                day.Schedules.ToDictionary(c => c.Key, c => SavedChannel.From(c.Value.Start, before?.Schedules.GetValueOrDefault(c.Key))),
                before?.ShowPlaces ?? new Dictionary<Guid, ArcState>());
            var path = Path.Combine(folder, Prefix(breaks) + day.Date.ToString(DateFormat, CultureInfo.InvariantCulture) + ".json");
            File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(start));
            File.Move(path + ".tmp", path, overwrite: true);

            foreach (var (old, oldPath) in Files(breaks))
            {
                if (old < day.Date.AddDays(-DaysToKeep)) File.Delete(oldPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Couldn't save the Live TV line-up. It will start over after the next server restart.");
        }
    }

    /// <summary>
    /// The start of the latest day up to a date, as the end of the day before it: only the programme each channel was in the
    /// middle of, if any, and where it goes on from there. Null when there is none.
    /// </summary>
    public DayPlan? LoadDayBefore(bool breaks, DateTime date)
    {
        foreach (var (saved, path) in Files(breaks).Where(f => f.Date <= date).OrderByDescending(f => f.Date))
        {
            // Whatever is wrong with a file, the line-up can do without it
            try
            {
                var start = JsonSerializer.Deserialize<SavedStart>(File.ReadAllBytes(path), Strict)!;
                if (start.Channels.Count > 0 && !start.Channels.Values.Any(c => c.Programs.Contains(null!) || c.Segments.Contains(null!)))
                {
                    return new DayPlan(
                        saved.AddDays(-1),
                        [],
                        start.Channels.ToDictionary(c => c.Key, c => c.Value.ToDay(), StringComparer.OrdinalIgnoreCase),
                        start.ShowPlaces);
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Couldn't read the saved Live TV line-up {File}.", Path.GetFileName(path));
            }
        }

        return null;
    }

    private List<(DateTime Date, string Path)> Files(bool breaks)
    {
        var files = new List<(DateTime Date, string Path)>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder, Prefix(breaks) + "*.json"))
            {
                var text = Path.GetFileNameWithoutExtension(path)[Prefix(breaks).Length..];
                if (DateTime.TryParseExact(text, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    files.Add((date, path));
                }
            }
        }
        catch (DirectoryNotFoundException)
        {
            // Nothing saved yet
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Couldn't look for saved Live TV line-ups.");
        }

        return files;
    }

    private static string Prefix(bool breaks) => breaks ? "with-ads-" : "without-ads-";

    private sealed record SavedStart(Dictionary<string, SavedChannel> Channels, IReadOnlyDictionary<Guid, ArcState> ShowPlaces);

    private sealed record SavedChannel(ChannelState Start, List<ScheduledProgram> Programs, List<ScheduleSegment> Segments)
    {
        // At 6 AM a channel is usually in the middle of a programme, after which its day starts
        public static SavedChannel From(ChannelState start, ChannelDay? before)
        {
            var running = before?.Programs.LastOrDefault(p => p.EndUtc == start.AtUtc);
            return new(
                start,
                running is null ? [] : [running],
                running is null ? [] : [.. before!.Segments.Where(s => s.ProgramStartUtc == running.StartUtc)]);
        }

        public ChannelDay ToDay() => new(Start with { AtUtc = Programs.Count > 0 ? Programs[0].StartUtc : Start.AtUtc }, Start, Programs, Segments);
    }
}
