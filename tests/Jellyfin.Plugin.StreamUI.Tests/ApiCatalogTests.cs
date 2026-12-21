using System.Text.Json;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.StreamUI.Api;
using Jellyfin.Plugin.StreamUI.Configuration;
using Jellyfin.Plugin.StreamUI.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Http;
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
    private readonly List<BaseItem> _library;
    private readonly ApiStub<ILibraryManager> _libraryManager;
    private readonly CatalogService _catalog;
    private EventHandler<ItemChangeEventArgs>? _itemUpdated;
    private Action? _duringQuery;
    private int _queries;
    private int _builds;

    public ApiCatalogTests()
    {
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
            .On(nameof(ILibraryManager.GetItemList), args =>
            {
                Interlocked.Increment(ref _queries);
                var visible = _visibleTo[((InternalItemsQuery)args[0]!).User!.Id].ToList();
                _duringQuery?.Invoke();
                return visible;
            });
        _catalog = new CatalogService(_libraryManager.Object, NullLogger<CatalogService>.Instance, _time, () =>
        {
            Interlocked.Increment(ref _builds);
            return new CatalogSnapshot(_library.Select(NewCatalogItem).ToList());
        });
    }

    public void Dispose() => _catalog.Dispose();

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

        // Jellyfin hands out a new user object for every request, with the same id.
        var changed = NewUser("viewer");
        changed.Id = _viewer.Id;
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
        var sameSettings = NewUser("viewer");
        sameSettings.Id = _viewer.Id;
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

    [Fact]
    public async Task ChangeNobodyReportsIsNoticedWithinTwoMinutes()
    {
        await Titles(_viewer);
        _visibleTo[_viewer.Id] = [_first];

        _time.Advance(TimeSpan.FromMinutes(2));

        Assert.Equal(["First Film"], await Titles(_viewer));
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
        var userData = ApiStub<IUserDataManager>.New()
            .On(nameof(IUserDataManager.GetUserData), args => new UserItemData { Key = "k", IsFavorite = ((User)args[0]!).Id == _other.Id });
        var authorization = ApiStub<IAuthorizationContext>.New()
            .On(nameof(IAuthorizationContext.GetAuthorizationInfo), _ => Task.FromResult(new AuthorizationInfo { IsAuthenticated = true, User = _other }));
        var controller = new StreamUiController(
            _libraryManager.Object, users.Object, userData.Object, top10, authorization.Object, _catalog)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var ok = Assert.IsType<OkObjectResult>(await controller.GetFullCatalog(_other.Id, CancellationToken.None));
        var json = JsonSerializer.SerializeToElement(ok.Value);

        var item = Assert.Single(json.GetProperty("items").EnumerateArray());
        Assert.Equal("Second Film", item.GetProperty("Name").GetString());
        Assert.True(item.GetProperty("UserData").GetProperty("IsFavorite").GetBoolean());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("top10").ValueKind);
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
