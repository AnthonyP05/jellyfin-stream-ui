using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamUI.Services;

/// <summary>
/// Holds a value that takes long to build. Builds run on a background thread, one at a time, and callers get the
/// previous value until the new one is ready; only the very first build makes them wait.
/// </summary>
internal sealed class BackgroundSnapshot<T> : IDisposable
    where T : class
{
    /// <summary>How long things must have been quiet after <see cref="Invalidate"/> before a rebuild starts.</summary>
    internal static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(20);

    /// <summary>The longest a rebuild is put off while changes keep coming in, as during a library scan.</summary>
    internal static readonly TimeSpan LongestDelay = TimeSpan.FromMinutes(2);

    /// <summary>How long to leave a failed rebuild alone.</summary>
    internal static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

    private readonly Func<T> _build;
    private readonly Func<T, TimeSpan> _maxAge;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly ITimer _rebuildTimer;
    private readonly Lock _lock = new();

    private T? _current;
    private DateTimeOffset _builtAt;
    private DateTimeOffset _retryAt;
    private DateTimeOffset? _firstChange;
    private int _changes;
    private Task<T>? _building;

    /// <param name="build">Builds the value; called on a background thread.</param>
    /// <param name="maxAge">The age at which a value is rebuilt, on the next request, even without a known change.</param>
    public BackgroundSnapshot(Func<T> build, Func<T, TimeSpan> maxAge, ILogger logger, TimeProvider time)
    {
        _build = build;
        _maxAge = maxAge;
        _logger = logger;
        _time = time;
        _rebuildTimer = time.CreateTimer(_ => RebuildAfterChange(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Gets the current value, or waits for the first one.
    /// </summary>
    public Task<T> GetAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_current is null)
            {
                // Cancelling a request only stops that request's wait, not the build.
                return StartBuild().WaitAsync(cancellationToken);
            }

            var now = _time.GetUtcNow();
            if (now >= _retryAt && now - _builtAt >= _maxAge(_current))
            {
                StartBuild();
            }

            return Task.FromResult(_current);
        }
    }

    /// <summary>
    /// Notes that the source data changed. The value is rebuilt once the changes stop.
    /// </summary>
    public void Invalidate()
    {
        lock (_lock)
        {
            _changes++;
            if (_current is not null)
            {
                ScheduleRebuild();
            }
        }
    }

    /// <inheritdoc />
    public void Dispose() => _rebuildTimer.Dispose();

    // Callers of the methods below, except Build, hold the lock.
    private void ScheduleRebuild()
    {
        var now = _time.GetUtcNow();
        _firstChange ??= now;
        var latest = _firstChange.Value + LongestDelay - now;
        var wait = latest < QuietPeriod ? latest : QuietPeriod;
        _rebuildTimer.Change(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    private void RebuildAfterChange()
    {
        lock (_lock)
        {
            // A build that is running notices the change itself when it is done.
            StartBuild();
        }
    }

    private Task<T> StartBuild()
    {
        if (_building is null)
        {
            var changes = _changes;
            _firstChange = null;
            _rebuildTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _building = Task.Run(() => Build(changes));

            // Nobody awaits a background rebuild; its failure is logged in Build.
            _building.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }

        return _building;
    }

    private T Build(int changesAtStart)
    {
        var startedAt = _time.GetUtcNow();
        try
        {
            var value = _build();
            lock (_lock)
            {
                _current = value;
                _builtAt = startedAt;
                _building = null;
                if (_changes != changesAtStart)
                {
                    ScheduleRebuild();
                }
            }

            return value;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Building the {Type} failed", typeof(T).Name);
            lock (_lock)
            {
                _building = null;
                if (_current is not null)
                {
                    _retryAt = _time.GetUtcNow() + RetryDelay;
                    _rebuildTimer.Change(RetryDelay, Timeout.InfiniteTimeSpan);
                }
            }

            throw;
        }
    }
}
