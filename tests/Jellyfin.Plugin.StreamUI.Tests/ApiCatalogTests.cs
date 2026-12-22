using System.Text.Json;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.StreamUI.Configuration;
using Jellyfin.Plugin.StreamUI.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.StreamUI.Tests;

public sealed class ApiCatalogTests : IDisposable
{
    private readonly ApiManualTime _time = new();
    private readonly Movie _first = new() { Id = Guid.NewGuid(), Name = "First Film" };
    private readonly Movie _second = new() { Id = Guid.NewGuid(), Name = "Second Film" };
    private readonly User _viewer = NewUser("viewer");
    private readonly User _other = NewUser("other");
    private readonly Dictionary<Guid, List<BaseItem>> _visibleTo = [];
    private readonly Dictionary<Guid, User> _users;
    private readonly List<BaseItem> _library;
    private readonly Dictionary<Guid, string> _showOfEpisode = [];
    private readonly CollectionFolder _movies = new() { Id = Guid.NewGuid(), Path = "/libraries/" + Guid.NewGuid() };
    private readonly UserRootFolder _libraries;
    private readonly ManualResetEventSlim _mayAnswer = new(true);
    private readonly ApiStub<ILibraryManager> _libraryManager;
    private readonly CatalogService _catalog;
    private EventHandler<ItemChangeEventArgs>? _itemUpdated;
    private EventHandler<UserDataSaveEventArgs>? _userDataSaved;
    private Action? _duringQuery;
    private int _queries;
    private int _builds;

    public ApiCatalogTests()
    {
        CollectionFolder.XmlSerializer = ApiStub<IXmlSerializer>.New()
            .On(nameof(IXmlSerializer.DeserializeFromFile), _ => new LibraryOptions()).Object;
        _libraries = new UserRootFolder { Children = [_movies] };
        _users = new Dictionary<Guid, User> { [_viewer.Id] = _viewer, [_other.Id] = _other };
        _library = [_first, _second];
        _visibleTo[_viewer.Id] = [_first, _second];
        _visibleTo[_other.Id] = [_second];
        _libraryManager = ApiStub<ILibraryManager>.New()
            .On("add_ItemAdded", _ => null)
            .On("remove_ItemAdded", _ => null)
            .On("add_ItemUpdated", args => _itemUpdated = (EventHandler<ItemChangeEventArgs>)args[0]!)
            .On("remove_ItemUpdated", _ => _itemUpdated = null)
            .On("add_ItemRemoved", _ => null)
            .On("remove_ItemRemoved", _ => null)
            .On(nameof(ILibraryManager.GetUserRootFolder), _ => _libraries)
            .On(nameof(ILibraryManager.GetItemList), args =>
            {
                var visible = _visibleTo[((InternalItemsQuery)args[0]!).User!.Id].ToList();
                Interlocked.Increment(ref _queries);
                _duringQuery?.Invoke();
                Assert.True(_mayAnswer.Wait(TimeSpan.FromSeconds(10)));
                return visible;
            });
        var userManager = ApiStub<IUserManager>.New()
            .On(nameof(IUserManager.GetUserById), args => _users.GetValueOrDefault((Guid)args[0]!));
        var userData = ApiStub<IUserDataManager>.New()
            .On("add_UserDataSaved", args => _userDataSaved = (EventHandler<UserDataSaveEventArgs>)args[0]!)
            .On("remove_UserDataSaved", _ => _userDataSaved = null)
            .On(nameof(IUserDataManager.GetUserData), args => new UserItemData { Key = "loaded", IsFavorite = ((User)args[0]!).Id == _other.Id });
        _catalog = new CatalogService(_libraryManager.Object, userManager.Object, userData.Object, NullLogger<CatalogService>.Instance, _time, () =>
        {
            Interlocked.Increment(ref _builds);
            return new CatalogSnapshot(_library.Select(NewCatalogItem).ToList()) { ShowOfEpisode = _showOfEpisode };
        });
    }

    public void Dispose()
    {
        _mayAnswer.Set();
        _catalog.Dispose();
    }

    [Fact]
    public async Task EveryUserGetsTheirOwnItems()
    {
        for (var round = 0; round < 3; round++)
        {
            Assert.Equal(["First Film", "Second Film"], await Titles(_viewer));
            Assert.Equal(["Second Film"], await Titles(_other));
        }

        Assert.Equal(2, _queries); // one per user, then remembered
        Assert.Equal(1, _builds);
    }

    [Theory]
    [InlineData("rating")]
    [InlineData("subRating")]
    [InlineData("permission")]
    [InlineData("preference")]
    public async Task ChangedAccessSettingsApplyToTheNextRequest(string setting)
    {
        await Titles(_viewer);
        _visibleTo[_viewer.Id] = [_second];

        var changed = SameUserFromANewRequest();
        switch (setting)
        {
            case "rating": changed.MaxParentalRatingScore = 10; break;
            case "subRating": changed.MaxParentalRatingSubScore = 1; break;
            case "permission": changed.SetPermission(PermissionKind.EnableAllFolders, !_viewer.HasPermission(PermissionKind.EnableAllFolders)); break;
            default: changed.SetPreference(PreferenceKind.BlockedTags, ["scary"]); break;
        }

        Assert.Equal(["Second Film"], await Titles(changed));
    }

    [Fact]
    public async Task UnchangedUserFromANewRequestReusesTheAnswer()
    {
        await Titles(_viewer);
        var sameSettings = SameUserFromANewRequest();
        sameSettings.LastActivityDate = DateTime.UtcNow;

        await Titles(sameSettings);

        Assert.Equal(1, _queries);
    }

    [Theory]
    [MemberData(nameof(ItemsThatAffectAccess))]
    public async Task HiddenItemDisappearsAsSoonAsJellyfinReportsTheChange(BaseItem changedItem)
    {
        await Titles(_viewer);
        _visibleTo[_viewer.Id] = [_first];

        RaiseItemUpdated(changedItem);

        Assert.Equal(["First Film"], await Titles(_viewer));
    }

    public static TheoryData<BaseItem> ItemsThatAffectAccess() => [new Movie(), new Series(), new CollectionFolder(), new Folder()];

    [Fact]
    public async Task ChangeDuringTheQueryIsNotMissed()
    {
        _duringQuery = () => RaiseItemUpdated(_second);
        await Titles(_viewer);
        _duringQuery = null;
        _visibleTo[_viewer.Id] = [_first];

        Assert.Equal(["First Film"], await Titles(_viewer));
    }

    [Theory]
    [InlineData("turned off")]
    [InlineData("removed")]
    [InlineData("added")]
    [InlineData("folder added")]
    [InlineData("other content type")]
    public async Task ChangedLibraryAppliesToTheNextRequestThoughNobodyReportsIt(string change)
    {
        await Titles(_viewer);
        _visibleTo[_viewer.Id] = [_first];

        switch (change)
        {
            case "turned off": _movies.GetLibraryOptions().Enabled = false; break;
            case "removed": _libraries.Children = []; break;
            case "added": _libraries.Children = [_movies, new CollectionFolder { Id = Guid.NewGuid(), Path = "/libraries/" + Guid.NewGuid() }]; break;
            case "folder added": _movies.PhysicalFolderIds = [Guid.NewGuid()]; break;
            default: _movies.CollectionType = CollectionType.movies; break;
        }

        Assert.Equal(["First Film"], await Titles(_viewer));
    }

    [Fact]
    public async Task OldAnswerIsGivenAtOnceAndRenewedForLater()
    {
        await Titles(_viewer);
        _visibleTo[_viewer.Id] = [_first];
        _time.Advance(VisibleItemCache.FreshFor);
        _mayAnswer.Reset();

        Assert.Equal(["First Film", "Second Film"], await Titles(_viewer));
        Assert.Equal(["First Film", "Second Film"], await Titles(_viewer));
        await Until(() => _queries == 2);
        _mayAnswer.Set();

        await Until(async () => (await Titles(_viewer)).Length == 1);
        Assert.Equal(2, _queries); // one renewal for all of these requests
    }

    [Fact]
    public async Task VeryOldAnswerIsNotGiven()
    {
        await Titles(_viewer);
        _visibleTo[_viewer.Id] = [_first];

        _time.Advance(VisibleItemCache.MaxAge);

        Assert.Equal(["First Film"], await Titles(_viewer));
    }

    [Fact]
    public async Task FailedRenewalIsTriedAgainAndDoesNotExtendTheAnswer()
    {
        await Titles(_viewer);
        _visibleTo[_viewer.Id] = [_first];
        _duringQuery = () => throw new InvalidOperationException("broken");
        _time.Advance(VisibleItemCache.MaxAge - TimeSpan.FromSeconds(1));

        Assert.Equal(2, (await Titles(_viewer)).Length);
        await Until(async () => (await Titles(_viewer)).Length == 2 && _queries >= 3);

        _time.Advance(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Titles(_viewer));
        _duringQuery = null;
        Assert.Equal(["First Film"], await Titles(_viewer));
    }

    [Fact]
    public async Task ReducedRightsAreNotUndoneByARenewalThatBeganEarlier()
    {
        await Titles(_viewer);
        _time.Advance(VisibleItemCache.FreshFor);
        _mayAnswer.Reset();
        await Titles(_viewer);
        await Until(() => _queries == 2);

        var restricted = SameUserFromANewRequest();
        restricted.SetPreference(PreferenceKind.BlockedTags, ["scary"]);
        _visibleTo[_viewer.Id] = [_second];
        _time.Advance(TimeSpan.FromSeconds(1));
        var next = Task.Run(() => Titles(restricted));
        await Until(() => _queries == 3);
        _mayAnswer.Set();

        Assert.Equal(["Second Film"], await next);
        for (var i = 0; i < 20; i++)
        {
            Assert.Equal(["Second Film"], await Titles(restricted));
            await Task.Delay(5);
        }

        Assert.Equal(3, _queries);
    }

    [Fact]
    public async Task RenewalDuringWhichSomethingChangedIsNotKept()
    {
        var (libraries, checks) = ("on", 0);
        List<BaseItem> visible = [_first, _second];
        Action? duringQuery = null;
        var cache = new VisibleItemCache(Query, DescribeLibraries, NullLogger.Instance, _time);
        var catalog = new CatalogSnapshot(_library.Select(NewCatalogItem).ToList());
        CachedTitles();
        _time.Advance(VisibleItemCache.FreshFor);

        visible = [_second];
        duringQuery = () => (libraries, visible, duringQuery) = ("off", [_first], null);
        CachedTitles();

        // Once the renewal has looked at the libraries again, they are as they were when it began
        await Until(() => Volatile.Read(ref checks) == 4);
        libraries = "on";

        await Until(() =>
        {
            var titles = CachedTitles();
            Assert.NotEqual(["Second Film"], titles);
            return titles.Length == 1;
        });

        string[] CachedTitles() => cache.GetFor(_viewer).In(catalog).Items.Select(i => i.Name).ToArray();

        IEnumerable<Guid> Query(User user)
        {
            var answer = visible;
            duringQuery?.Invoke();
            return answer.Select(i => i.Id);
        }

        string DescribeLibraries()
        {
            var now = libraries;
            Interlocked.Increment(ref checks);
            return now;
        }
    }

    [Fact]
    public async Task RecentViewersDoNotWaitAfterALibraryChange()
    {
        await Titles(_viewer);
        _time.Advance(VisibleItemCache.MaxAge);
        // By now the catalog itself is old, too, and this request has it renewed. Only after that comes the change.
        var before = (await _catalog.GetViewAsync(_other, CancellationToken.None)).Items[0];
        await Until(async () => !ReferenceEquals((await _catalog.GetViewAsync(_other, CancellationToken.None)).Items[0], before));
        var queries = _queries;
        var restricted = SameUserFromANewRequest(_other);
        restricted.SetPreference(PreferenceKind.BlockedTags, ["scary"]);
        _users[_other.Id] = restricted;
        _visibleTo[_other.Id] = [_first];

        RaiseItemUpdated(_second);
        _time.Advance(BackgroundSnapshot<CatalogSnapshot>.QuietPeriod);
        await Until(() => _queries == queries + 1); // not for the viewer who stayed away

        Assert.Equal(["First Film"], await Titles(restricted));
        Assert.Equal(queries + 1, _queries);
    }

    [Fact]
    public async Task NewItemsShowUpWithoutARequestTriggeringTheRebuild()
    {
        await Titles(_viewer);
        var third = new Movie { Id = Guid.NewGuid(), Name = "Third Film" };
        _library.Add(third);
        _visibleTo[_viewer.Id] = [_first, _second, third];
        RaiseItemUpdated(third);

        _time.Advance(BackgroundSnapshot<CatalogSnapshot>.QuietPeriod);
        await Until(() => _builds == 2);

        await Until(async () => (await Titles(_viewer)).Contains("Third Film"));
    }

    [Fact]
    public async Task CatalogRouteAnswersWithTheUsersItemsAndNoTop10WithoutCharts()
    {
        var config = new PluginConfiguration();
        using var top10 = new Top10Service(NullLogger<Top10Service>.Instance, new HttpClientHandler(), () => config, _time);
        var users = ApiStub<IUserManager>.New().On(nameof(IUserManager.GetUserById), _ => _other);
        var authorization = ApiStub<IAuthorizationContext>.New()
            .On(nameof(IAuthorizationContext.GetAuthorizationInfo), _ => Task.FromResult(new AuthorizationInfo { IsAuthenticated = true, User = _other }));
        var show = new Series { Id = Guid.NewGuid(), Name = "Watched Show", PresentationUniqueKey = "watched" };
        var episode = Guid.NewGuid();
        _library.Add(show);
        _showOfEpisode[episode] = "watched";
        _visibleTo[_other.Id] = [_second, show];
        _libraryManager.On(nameof(ILibraryManager.GetItemIds), args => ((InternalItemsQuery)args[0]!).IsPlayed == true ? new[] { episode } : []);
        var controller = ApiControllerFactory.Create(
            _libraryManager.Object, users.Object, authorization.Object, top10, _catalog, new WatchedShowsService(_libraryManager.Object));

        var ok = Assert.IsType<OkObjectResult>(await controller.GetFullCatalog(_other.Id, CancellationToken.None));
        var json = JsonSerializer.SerializeToElement(ok.Value);

        var items = json.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["Second Film", "Watched Show"], items.Select(i => i.GetProperty("Name").GetString()));
        Assert.Equal([false, true], items.Select(i => i.GetProperty("UserData").GetProperty("Played").GetBoolean()));
        Assert.All(items, i => Assert.True(i.GetProperty("UserData").GetProperty("IsFavorite").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, json.GetProperty("top10").ValueKind);
    }

    [Fact]
    public async Task ChangesByTheUserCountWithoutARebuild()
    {
        await Titles(_viewer);
        // Jellyfin saves on an item object of its own, not on the one in the catalog
        var saved = new UserItemData { Key = "saved", IsFavorite = true, Played = true };
        _userDataSaved!(this, new UserDataSaveEventArgs { UserId = _viewer.Id, Item = new Movie { Id = _first.Id }, UserData = saved });

        Assert.Same(saved, _catalog.GetUserData(SameUserFromANewRequest(), _first));
        Assert.Equal("loaded", _catalog.GetUserData(_viewer, _second)!.Key);
        Assert.Equal("loaded", _catalog.GetUserData(_other, _first)!.Key);
        Assert.Equal(1, _builds);
    }

    // Jellyfin hands out a new user object for every request, with the same id.
    private User SameUserFromANewRequest(User? user = null)
    {
        var same = NewUser((user ?? _viewer).Username);
        same.Id = (user ?? _viewer).Id;
        return same;
    }

    private static User NewUser(string name)
    {
        var user = new User(name, "auth", "reset");
        user.AddDefaultPermissions();
        user.AddDefaultPreferences();
        return user;
    }

    private static CatalogItem NewCatalogItem(BaseItem item) => new(
        item, item.Id.ToString("N"), item.Name, "Movie", string.Empty, [], [], [], string.Empty, null, null, null, null, null, null,
        null, null, null, null, null, DateTime.UnixEpoch, [], [], null, null);

    private static Task Until(Func<bool> condition) => Until(() => Task.FromResult(condition()));

    private static async Task Until(Func<Task<bool>> condition)
    {
        var deadline = Environment.TickCount64 + 10_000;
        while (!await condition())
        {
            Assert.True(Environment.TickCount64 < deadline, "Timed out");
            await Task.Delay(10);
        }
    }

    private void RaiseItemUpdated(BaseItem item) => _itemUpdated!.Invoke(null, new ItemChangeEventArgs { Item = item });

    private async Task<string[]> Titles(User user) =>
        (await _catalog.GetViewAsync(user, CancellationToken.None)).Items.Select(i => i.Name).ToArray();
}
