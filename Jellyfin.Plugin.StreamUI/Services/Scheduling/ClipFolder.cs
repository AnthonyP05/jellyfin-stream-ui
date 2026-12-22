using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamUI.Services.Scheduling;

/// <summary>
/// Finds the ad clips in the commercials folder. A clip keeps its number for as long as the server runs, whatever else is
/// added or removed, because signed links and planned breaks refer to it.
/// </summary>
internal sealed class ClipFolder(ILogger logger)
{
    private const int MaxClips = 2000;

    // Deep enough for any sensible folder, and an end to links that point back up
    private const int MaxDepth = 8;

    private static readonly string[] Extensions = [".mp4", ".m4v", ".webm", ".mov"];

    private static readonly Regex KidsHint = new(
        @"cartoon|animation|toy|toys|cereal|kids|junior|preschool|family|plush|playset|board\s*game",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly object _lock = new();
    private readonly List<BroadcastScheduleService.CommercialClip> _clips = [];
    private readonly Dictionary<(string Path, long Size, DateTime Modified), int> _numbers = [];
    private readonly HashSet<string> _reported = [];

    public BroadcastScheduleService.CommercialClip? Get(int number)
    {
        lock (_lock)
        {
            return _clips.ElementAtOrDefault(number);
        }
    }

    /// <summary>Lists the clips that are in the folder now, in a fixed order.</summary>
    public List<AdClip> Scan(string folder)
    {
        var found = new List<AdClip>();
        if (folder.Length == 0) return found;

        if (!Directory.Exists(folder))
        {
            Report(folder, "the commercials folder doesn't exist or can't be read, so there are none");
            return found;
        }

        var files = new List<FileInfo>();
        Walk(new DirectoryInfo(folder), 0, files);
        foreach (var file in files.OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase).Take(MaxClips))
        {
            var clip = GetOrAdd(file);
            if (clip.DurationSec <= 0)
            {
                Report(file.FullName, "this file doesn't say how long it is, so it isn't used; converting it to a regular MP4 file helps");
                continue;
            }

            var isKids = Path.GetRelativePath(folder, file.FullName).Split(Path.DirectorySeparatorChar)[..^1]
                    .Contains("kids", StringComparer.OrdinalIgnoreCase)
                || KidsHint.IsMatch(Path.GetFileNameWithoutExtension(file.Name));
            found.Add(new AdClip(clip.Index, clip.Title, (long)(clip.DurationSec * TimeSpan.TicksPerSecond), isKids));
        }

        return found;
    }

    // One folder that can't be read must not hide the others
    private void Walk(DirectoryInfo folder, int depth, List<FileInfo> files)
    {
        try
        {
            files.AddRange(folder.EnumerateFiles().Where(f =>
                Extensions.Contains(f.Extension, StringComparer.OrdinalIgnoreCase)
                && !f.FullName.Contains("_quarantine", StringComparison.OrdinalIgnoreCase)));
            if (depth >= MaxDepth) return;

            foreach (var child in folder.EnumerateDirectories())
            {
                Walk(child, depth + 1, files);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report(folder.FullName, "this folder can't be read, so its clips are missing");
        }
    }

    private BroadcastScheduleService.CommercialClip GetOrAdd(FileInfo file)
    {
        var key = (file.FullName, file.Length, file.LastWriteTimeUtc);
        lock (_lock)
        {
            if (_numbers.TryGetValue(key, out var number)) return _clips[number];
        }

        var seconds = MediaLength.TryRead(file.FullName) ?? 0;
        lock (_lock)
        {
            if (_numbers.TryGetValue(key, out var number)) return _clips[number];

            var clip = new BroadcastScheduleService.CommercialClip
            {
                Index = _clips.Count,
                FilePath = file.FullName,
                Title = Path.GetFileNameWithoutExtension(file.Name).Replace('_', ' ').Trim(),
                DurationSec = seconds
            };
            _numbers[key] = clip.Index;
            _clips.Add(clip);
            return clip;
        }
    }

    // The folder is scanned every few minutes, but one line per problem is enough
    private void Report(string path, string problem)
    {
        lock (_lock)
        {
            if (!_reported.Add(path)) return;
        }

        logger.LogWarning("Ad clips: {Problem} ({Path})", problem, path);
    }
}
