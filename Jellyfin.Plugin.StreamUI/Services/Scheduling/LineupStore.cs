using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamUI.Services.Scheduling;

/// <summary>
/// Keeps each broadcast day on disk, so that the same shows are on after a server restart, also when the library has changed.
/// There is one file per day, for the line-ups with and without ads.
/// </summary>
internal sealed class LineupStore(string folder, ILogger logger)
{
    private const int DaysToKeep = 3;
    private const string DateFormat = "yyyy-MM-dd";
    private const string Extension = ".json.gz";

    // A file with parts missing counts as damaged
    private static readonly JsonSerializerOptions Strict = new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    /// <param name="before">The day before it, if there was one.</param>
    /// <param name="madeWith">The settings the day was planned with.</param>
    /// <param name="librarySize">How many movies and episodes there were.</param>
    public void Save(bool breaks, DayPlan day, DayPlan? before, string madeWith, int librarySize)
    {
        // While the library can't be read there are no channels, and the ones saved earlier are still good
        if (day.Channels.Count == 0) return;

        try
        {
            Directory.CreateDirectory(folder);
            var file = new SavedFile(
                day.Schedules.ToDictionary(c => c.Key, c => SavedChannel.From(c.Value.Start, before?.Schedules.GetValueOrDefault(c.Key))),
                before?.ShowPlaces ?? new Dictionary<Guid, ArcState>(),
                day with { Channels = [.. day.Channels.Select(c => c.WithPools([], []))] },
                madeWith,
                librarySize);
            var path = Path.Combine(folder, Prefix(breaks) + day.Date.ToString(DateFormat, CultureInfo.InvariantCulture) + Extension);
            using (var zip = new GZipStream(File.Create(path + ".tmp"), CompressionLevel.Fastest))
            {
                JsonSerializer.Serialize(zip, file);
            }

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

    /// <summary>The latest day up to a date, or null when there is none.</summary>
    public SavedDay? Load(bool breaks, DateTime date)
    {
        foreach (var (saved, path) in Files(breaks).Where(f => f.Date <= date).OrderByDescending(f => f.Date))
        {
            // Whatever is wrong with a file, the line-up can do without it
            try
            {
                using var zip = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
                var file = JsonSerializer.Deserialize<SavedFile>(zip, Strict)!;
                if (IsComplete(file, saved))
                {
                    var before = new DayPlan(
                        saved.AddDays(-1),
                        file.Day.Channels,
                        file.Channels.ToDictionary(c => c.Key, c => c.Value.ToDay(), StringComparer.OrdinalIgnoreCase),
                        file.ShowPlaces);
                    var schedules = file.Day.Schedules.ToDictionary(StringComparer.OrdinalIgnoreCase);
                    return new SavedDay(before, file.Day with { Schedules = schedules }, file.MadeWith, file.LibrarySize);
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Couldn't read the saved Live TV line-up {File}.", Path.GetFileName(path));
            }
        }

        return null;
    }

    private static bool IsComplete(SavedFile file, DateTime date)
        => file.Day.Date == date
            && file.Day.Channels.Count > 0
            && file.Day.Channels.All(c => c is not null && file.Channels.ContainsKey(c.Id) && file.Day.Schedules.ContainsKey(c.Id))
            && file.Channels.Values.All(c => !c.Programs.Contains(null!) && !c.Segments.Contains(null!))
            && file.Day.Schedules.Values.All(d => !d.Programs.Contains(null!) && !d.Segments.Contains(null!));

    private List<(DateTime Date, string Path)> Files(bool breaks)
    {
        var files = new List<(DateTime Date, string Path)>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder, Prefix(breaks) + "*" + Extension))
            {
                var text = Path.GetFileName(path)[Prefix(breaks).Length..^Extension.Length];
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

    /// <param name="Channels">How the day before ended on each channel.</param>
    /// <param name="ShowPlaces">See <see cref="DayPlan"/>, also from the day before.</param>
    private sealed record SavedFile(
        Dictionary<string, SavedChannel> Channels,
        IReadOnlyDictionary<Guid, ArcState> ShowPlaces,
        DayPlan Day,
        string MadeWith,
        int LibrarySize);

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

/// <summary>A broadcast day as it was saved. Its channels have no shows to pick from.</summary>
/// <param name="Before">Of the day before only the programme each channel was in the middle of at 6 AM, if any, and where it goes on from there.</param>
/// <param name="MadeWith">The settings the day was planned with.</param>
/// <param name="LibrarySize">How many movies and episodes there were.</param>
internal sealed record SavedDay(DayPlan Before, DayPlan Day, string MadeWith, int LibrarySize);
