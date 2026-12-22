using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.StreamUI.Configuration;
using Jellyfin.Plugin.StreamUI.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.StreamUI.Tests;

[Collection("Schedule")]
public sealed class WarmUpServiceTests : IDisposable
{
    private readonly ApiManualTime _time = new();
    private readonly PluginConfiguration _config = new() { LiveTvTimeZone = "UTC" };
    private readonly ScheduleTestLibrary _library = ScheduleTestLibrary.CreateDefault();
    private readonly List<User> _users = [];
    private readonly List<Guid> _preparedUsers = [];
    private readonly CatalogService _catalog;
    private readonly BroadcastScheduleService _schedule;
    private readonly WarmUpService _service;
    private readonly CancellationTokenSource _stop = new();
    private volatile bool _catalogFails;
    private int _catalogBuilds;
    private int _rounds;

    public WarmUpServiceTests()
    {
        var libraryManager = ApiStub<ILibraryManager>.New()
            .On("add_ItemAdded", _ => null).On("add_ItemUpdated", _ => null).On("add_ItemRemoved", _ => null)
            .On("remove_ItemAdded", _ => null).On("remove_ItemUpdated", _ => null).On("remove_ItemRemoved", _ => null)
            .On(nameof(ILibraryManager.GetUserRootFolder), _ => new UserRootFolder { Children = [] })
            .On(nameof(ILibraryManager.GetItemList), args =>
            {
                _preparedUsers.Add(((InternalItemsQuery)args[0]!).User!.Id);
                return new List<BaseItem>();
            });
        var userManager = ApiStub<IUserManager>.New()
            .On(nameof(IUserManager.GetUserById), args => _users.Single(u => u.Id == (Guid)args[0]!))
            .On(nameof(IUserManager.GetUsers), _ =>
            {
                Interlocked.Increment(ref _rounds);
                return _users;
            });
        _catalog = new CatalogService(libraryManager.Object, userManager.Object, UserData.Object, NullLogger<CatalogService>.Instance, _time, () =>
        {
            Interlocked.Increment(ref _catalogBuilds);
            return _catalogFails ? throw new InvalidOperationException("broken") : new CatalogSnapshot([]);
        });
        _schedule = new BroadcastScheduleService(_library.Manager, NullLogger<BroadcastScheduleService>.Instance, () => _config, _time);
        _service = new WarmUpService(_catalog, _schedule, userManager.Object, NullLogger<WarmUpService>.Instance, () => _config, _time);
    }

    private static ApiStub<IUserDataManager> UserData => ApiStub<IUserDataManager>.New()
        .On("add_UserDataSaved", _ => null).On("remove_UserDataSaved", _ => null);

    private int GuideBuilds => _library.ItemQueries / 3;

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
        _service.Dispose();
        _catalog.Dispose();
    }

    [Fact]
    public async Task NobodyWaitsAfterTheServerHasStarted()
    {
        var viewer = AddUser(daysAgo: 1);

        _ = _service.RunAsync(_stop.Token);
        Assert.Equal((0, 0), (_catalogBuilds, GuideBuilds)); // not while the server is still starting
        _time.Advance(WarmUpService.Delay);
        await Until(() => GuideBuilds == 1);

        await _catalog.GetViewAsync(viewer, CancellationToken.None);
        _schedule.GetGuideResponse(_time.GetUtcNow().UtcDateTime, 4, null);
        Assert.Equal((1, 1), (_catalogBuilds, GuideBuilds));
        Assert.Equal([viewer.Id], _preparedUsers);
    }

    [Fact]
    public async Task NothingRunsWhileNothingHappens()
    {
        AddUser(daysAgo: 1);
        await RunFirstRound();

        for (var i = 0; i < 10; i++)
        {
            _time.Advance(TimeSpan.FromHours(3));
            await Task.Delay(5);
        }

        Assert.Equal((1, 1), (_rounds, _catalogBuilds));
        Assert.Single(_preparedUsers);
    }

    [Fact]
    public async Task SavedSettingsAreAppliedToTheGuideBeforeSomebodyAsks()
    {
        await RunFirstRound();

        _config.ChannelOverridesJson = """{"200":{"Name":"Changed"}}""";
        _service.RequestRound();

        await UntilAfterDelay(() => GuideBuilds == 2);
    }

    [Fact]
    public async Task SeveralSavesInARowLeadToOneRound()
    {
        await RunFirstRound();

        for (var i = 0; i < 5; i++)
        {
            _service.RequestRound();
        }

        await UntilAfterDelay(() => _rounds == 2);
        await Task.Delay(50);
        _time.Advance(WarmUpService.Delay);
        await Task.Delay(50);
        Assert.Equal(2, _rounds);
    }

    [Fact]
    public async Task NothingIsPreparedWhileThePluginIsTurnedOff()
    {
        _config.Enabled = false;
        _ = _service.RunAsync(_stop.Token);
        _time.Advance(WarmUpService.Delay);
        await Task.Delay(50);
        Assert.Equal((0, 0, 0), (_rounds, _catalogBuilds, GuideBuilds));

        _config.Enabled = true;
        _service.RequestRound();
        await UntilAfterDelay(() => GuideBuilds == 1);
    }

    [Fact]
    public async Task TheGuideIsNotPreparedWhileLiveTvIsTurnedOff()
    {
        _config.EnableLiveTvMode = false;
        _ = _service.RunAsync(_stop.Token);
        _time.Advance(WarmUpService.Delay);

        await Until(() => _catalogBuilds == 1);
        await Task.Delay(50);
        Assert.Equal(0, GuideBuilds);
    }

    [Fact]
    public async Task OnlyRecentUsersArePreparedAndTheLatestFirst()
    {
        AddUser(daysAgo: 31);
        AddUser(daysAgo: null);
        var recent = Enumerable.Range(1, WarmUpService.MaxUsers + 3).Reverse().Select(days => AddUser(days).Id).Reverse().ToList();

        await RunFirstRound();

        Assert.Equal(recent.Take(WarmUpService.MaxUsers), _preparedUsers);
    }

    [Fact]
    public async Task FailureLeavesTheGuideAndLaterRoundsAlone()
    {
        AddUser(daysAgo: 1);
        _catalogFails = true;
        var running = _service.RunAsync(_stop.Token);
        _time.Advance(WarmUpService.Delay);
        await Until(() => GuideBuilds == 1);
        Assert.Empty(_preparedUsers);
        Assert.False(running.IsCompleted);

        _catalogFails = false;
        _service.RequestRound();
        await UntilAfterDelay(() => _preparedUsers.Count == 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StoppingTheServerEndsItQuietly(bool afterARound)
    {
        var running = _service.RunAsync(_stop.Token);
        if (afterARound)
        {
            _time.Advance(WarmUpService.Delay);
            await Until(() => GuideBuilds == 1);
        }

        await _stop.CancelAsync();

        await running.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task StaysIdleWithoutAPluginInstance()
    {
        await _service.StartAsync(CancellationToken.None);

        Assert.Null(_service.ExecuteTask);
        await _service.StopAsync(CancellationToken.None);
    }

    private User AddUser(int? daysAgo)
    {
        var user = new User("user", "auth", "reset") { Id = Guid.NewGuid() };
        user.LastActivityDate = daysAgo is { } days ? _time.GetUtcNow().UtcDateTime.AddDays(-days) : null;
        _users.Add(user);
        return user;
    }

    private async Task RunFirstRound()
    {
        _ = _service.RunAsync(_stop.Token);
        _time.Advance(WarmUpService.Delay);
        await Until(() => GuideBuilds == 1);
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

    // The loop starts its delay on another thread, so the clock may have to move more than once.
    private Task UntilAfterDelay(Func<bool> condition) => Until(() =>
    {
        _time.Advance(WarmUpService.Delay);
        return condition();
    });
}
