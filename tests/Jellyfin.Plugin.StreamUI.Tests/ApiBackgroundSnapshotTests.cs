using Jellyfin.Plugin.StreamUI.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.StreamUI.Tests;

public sealed class ApiBackgroundSnapshotTests : IDisposable
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(30);

    private readonly ApiManualTime _time = new();
    private readonly ManualResetEventSlim _mayFinish = new(true);
    private readonly BackgroundSnapshot<string> _snapshot;
    private volatile bool _fail;
    private int _started;

    public ApiBackgroundSnapshotTests() =>
        _snapshot = new BackgroundSnapshot<string>(Build, _ => MaxAge, NullLogger.Instance, _time);

    public void Dispose()
    {
        _mayFinish.Set();
        _snapshot.Dispose();
        _mayFinish.Dispose();
    }

    [Fact]
    public async Task ConcurrentFirstRequestsShareOneBuild()
    {
        _mayFinish.Reset();
        var requests = Enumerable.Range(0, 20).Select(_ => _snapshot.GetAsync(CancellationToken.None)).ToList();
        Assert.All(requests, r => Assert.False(r.IsCompleted));

        _mayFinish.Set();

        Assert.All(await Task.WhenAll(requests), value => Assert.Equal("build 1", value));
    }

    [Fact]
    public async Task ClosingTheFirstRequestDoesNotStopTheBuildForOthers()
    {
        _mayFinish.Reset();
        using var closed = new CancellationTokenSource();
        var first = _snapshot.GetAsync(closed.Token);
        var second = _snapshot.GetAsync(CancellationToken.None);

        await closed.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        _mayFinish.Set();

        Assert.Equal("build 1", await second);
    }

    [Fact]
    public async Task OldValueIsServedWhileTheNextIsBuilt()
    {
        await Get();
        _time.Advance(MaxAge);
        _mayFinish.Reset();

        Assert.Equal("build 1", await Get());
        Assert.Equal("build 1", await Get());
        _mayFinish.Set();

        await UntilServed("build 2");
        Assert.Equal(2, _started);
    }

    [Fact]
    public async Task RebuildWaitsUntilTheChangesStop()
    {
        await Get();
        _snapshot.Invalidate();
        _time.Advance(BackgroundSnapshot<string>.QuietPeriod / 2);
        _snapshot.Invalidate();
        _time.Advance(BackgroundSnapshot<string>.QuietPeriod / 2);
        await Task.Delay(50);
        Assert.Equal(1, _started);

        _time.Advance(BackgroundSnapshot<string>.QuietPeriod / 2);

        await UntilServed("build 2");
    }

    [Fact]
    public async Task ConstantChangesDoNotPostponeTheRebuildForever()
    {
        await Get();
        var step = BackgroundSnapshot<string>.QuietPeriod / 2;
        for (var passed = TimeSpan.Zero; passed < BackgroundSnapshot<string>.LongestDelay; passed += step)
        {
            _snapshot.Invalidate();
            _time.Advance(step);
        }

        await UntilServed("build 2");
    }

    [Fact]
    public async Task ChangeDuringABuildLeadsToAnother()
    {
        _mayFinish.Reset();
        var first = _snapshot.GetAsync(CancellationToken.None);
        await Until(() => _started == 1);
        _snapshot.Invalidate();
        _mayFinish.Set();
        await first;

        _time.Advance(BackgroundSnapshot<string>.QuietPeriod);

        await UntilServed("build 2");
    }

    [Fact]
    public async Task FailedRebuildKeepsTheOldValueAndIsRetried()
    {
        await Get();
        _fail = true;
        _snapshot.Invalidate();
        _time.Advance(BackgroundSnapshot<string>.QuietPeriod);
        await Until(() => _started == 2);
        Assert.Equal("build 1", await Get());

        _fail = false;
        await Until(() =>
        {
            _time.Advance(BackgroundSnapshot<string>.RetryDelay);
            return _started >= 3;
        });

        await UntilServed("build 3");
    }

    [Fact]
    public async Task FailedFirstBuildIsReportedAndTheNextRequestTriesAgain()
    {
        _fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(Get);

        _fail = false;
        Assert.Equal("build 2", await Get());
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = Environment.TickCount64 + 10_000;
        while (!condition())
        {
            Assert.True(Environment.TickCount64 < deadline, "Timed out");
            await Task.Delay(10);
        }
    }

    private string Build()
    {
        var number = Interlocked.Increment(ref _started);
        _mayFinish.Wait();
        return _fail ? throw new InvalidOperationException("broken") : $"build {number}";
    }

    private Task<string> Get() => _snapshot.GetAsync(CancellationToken.None);

    private Task UntilServed(string value) => Until(() => Get().Result == value);
}
