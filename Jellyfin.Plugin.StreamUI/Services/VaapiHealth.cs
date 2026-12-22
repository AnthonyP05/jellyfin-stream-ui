namespace Jellyfin.Plugin.StreamUI.Services;

/// <summary>
/// Remembers where VAAPI failed, so that a file or a server it doesn't work on doesn't cost every new stream a failed
/// start first. A file that failed uses libx264 from then on; after failures on several files in a row VAAPI is not
/// tried at all for a while.
/// </summary>
internal sealed class VaapiHealth
{
    internal const int FailuresBeforePause = 3;

    private const int MaxRememberedFiles = 500;

    private readonly object _sync = new();
    private readonly HashSet<string> _failedFiles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _slowFiles = new(StringComparer.Ordinal);
    private int _failuresInARow;
    private DateTime _pausedUntilUtc = DateTime.MinValue;

    internal static TimeSpan PauseLength { get; } = TimeSpan.FromMinutes(30);

    public bool CanUse(string filePath, DateTime utcNow)
    {
        lock (_sync)
        {
            return utcNow >= _pausedUntilUtc && !_failedFiles.Contains(filePath);
        }
    }

    public void ReportSuccess()
    {
        lock (_sync)
        {
            _failuresInARow = 0;
        }
    }

    /// <summary>
    /// Records that a session is taking too long to start and returns true when an earlier one was too slow on the
    /// same file as well.
    /// </summary>
    public bool IsSlowAgain(string filePath, string sessionId)
    {
        lock (_sync)
        {
            if (_slowFiles.TryGetValue(filePath, out var firstSessionId))
            {
                return firstSessionId != sessionId;
            }

            if (_slowFiles.Count >= MaxRememberedFiles)
            {
                _slowFiles.Clear();
            }

            _slowFiles[filePath] = sessionId;
            return false;
        }
    }

    /// <summary>Records a failure and returns true when it is the one that pauses VAAPI for all files.</summary>
    public bool ReportFailure(string filePath, DateTime utcNow)
    {
        lock (_sync)
        {
            if (_failedFiles.Count >= MaxRememberedFiles)
            {
                _failedFiles.Clear();
            }

            if (!_failedFiles.Add(filePath) || ++_failuresInARow < FailuresBeforePause)
            {
                return false;
            }

            _failuresInARow = 0;
            _pausedUntilUtc = utcNow + PauseLength;
            return true;
        }
    }
}
