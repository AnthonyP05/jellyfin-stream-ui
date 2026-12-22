using System.Text.Json;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.StreamUI.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace Jellyfin.Plugin.StreamUI.Tests;

public class ApiAccessTests
{
    private static readonly User Viewer = NewUser("viewer");
    private static readonly User OtherViewer = NewUser("other");
    private static readonly User Admin = NewUser("admin", isAdmin: true);

    private readonly Dictionary<Guid, BaseItem> _items = [];
    private readonly List<Guid> _clearedProgress = [];
    private readonly List<User?> _lookupScopes = [];

    [Fact]
    public async Task CatalogOfAnotherUserIsRefused()
    {
        var result = await Controller(SignedInAs(Viewer)).GetFullCatalog(OtherViewer.Id, CancellationToken.None);

        Assert.Equal(StatusCodes.Status403Forbidden, StatusOf(result));
    }

    [Fact]
    public async Task UnknownUserIdLooksLikeAnyOtherForeignUserId()
    {
        var result = await Controller(SignedInAs(Viewer)).GetFullCatalog(Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(StatusCodes.Status403Forbidden, StatusOf(result));
    }

    [Fact]
    public async Task WhatAnotherUserIsWatchingIsRefused()
    {
        var controller = Controller(SignedInAs(Viewer));

        Assert.Equal(StatusCodes.Status403Forbidden, StatusOf(await controller.GetNextUp(OtherViewer.Id)));
        Assert.Equal(StatusCodes.Status403Forbidden, StatusOf(await controller.GetContinueWatching(OtherViewer.Id)));
    }

    [Fact]
    public async Task WatchedStateOfAnotherUserIsRefused()
    {
        var show = Add(new Series { Name = "First Show" });

        var result = await Controller(SignedInAs(Viewer)).GetWatched(OtherViewer.Id, show.Id);

        Assert.Equal(StatusCodes.Status403Forbidden, StatusOf(result));
    }

    [Fact]
    public async Task WatchedStateNeedsAShowTheUserCanSee()
    {
        var movie = Add(new TestMovie { Name = "First Film" });

        Assert.Equal(StatusCodes.Status404NotFound, StatusOf(await Controller(SignedInAs(Viewer)).GetWatched(Viewer.Id, movie.Id)));
        Assert.Equal(StatusCodes.Status404NotFound, StatusOf(await Controller(SignedInAs(Viewer)).GetWatched(Viewer.Id, Guid.NewGuid())));
    }

    [Fact]
    public async Task ContinueWatchingOfAnotherUserIsRefusedAndUntouched()
    {
        var movie = Add(new TestMovie { Name = "First Film" });

        var result = await Controller(SignedInAs(Viewer)).RemoveFromContinueWatching(OtherViewer.Id, movie.Id);

        Assert.Equal(StatusCodes.Status403Forbidden, StatusOf(result));
        Assert.Empty(_clearedProgress);
    }

    [Theory]
    [InlineData("own")]
    [InlineData("admin")]
    [InlineData("apiKey")]
    public async Task ContinueWatchingIsClearedForOwnerAdministratorAndApiKey(string caller)
    {
        var movie = Add(new TestMovie { Name = "First Film" });
        var auth = caller switch
        {
            "own" => SignedInAs(Viewer),
            "admin" => SignedInAs(Admin),
            _ => ApiKey()
        };

        var result = await Controller(auth).RemoveFromContinueWatching(Viewer.Id, movie.Id);

        Assert.Equal(StatusCodes.Status204NoContent, StatusOf(result));
        Assert.Equal([movie.Id], _clearedProgress);
    }

    [Fact]
    public async Task ContinueWatchingIgnoresItemsTheUserCannotSee()
    {
        var movie = Add(new TestMovie { Name = "Hidden Film", HiddenFrom = Viewer });

        // The access of the user being changed counts, not that of the administrator asking.
        var result = await Controller(SignedInAs(Admin)).RemoveFromContinueWatching(Viewer.Id, movie.Id);

        Assert.Equal(StatusCodes.Status404NotFound, StatusOf(result));
        Assert.Empty(_clearedProgress);
    }

    [Fact]
    public async Task ItemRoutesHideItemsTheCallerCannotSee()
    {
        var movie = Add(new TestMovie { Name = "Hidden Film", HiddenFrom = Viewer });
        var controller = Controller(SignedInAs(Viewer));

        Assert.Equal(StatusCodes.Status404NotFound, StatusOf(await controller.GetTrailers(movie.Id)));
        Assert.Equal(StatusCodes.Status404NotFound, StatusOf(await controller.GetNextEpisode(movie.Id)));
    }

    [Fact]
    public async Task CallerWithoutUserOrApiKeySeesNoItems()
    {
        var movie = Add(new TestMovie { Name = "First Film" });
        var controller = Controller(new AuthorizationInfo { IsAuthenticated = true });

        Assert.Equal(StatusCodes.Status404NotFound, StatusOf(await controller.GetTrailers(movie.Id)));
        Assert.Equal(StatusCodes.Status404NotFound, StatusOf(await controller.GetNextEpisode(movie.Id)));
        Assert.Empty(_lookupScopes); // a lookup without a user would be unrestricted
    }

    [Fact]
    public async Task MoviesHaveNoNextEpisode()
    {
        var movie = Add(new TestMovie { Name = "First Film" });

        var next = await NextEpisode(SignedInAs(Viewer), movie.Id);

        Assert.False(next.GetProperty("hasNext").GetBoolean());
    }

    [Fact]
    public async Task NextEpisodeSkipsEpisodesTheCallerCannotSee()
    {
        var series = Add(new Series { Name = "A Show", PresentationUniqueKey = "a-show" });
        var first = AddEpisode(series, 1, 1);
        var hidden = AddEpisode(series, 1, 2);
        hidden.HiddenFrom = Viewer;
        var third = AddEpisode(series, 2, 1);

        var forViewer = await NextEpisode(SignedInAs(Viewer), first.Id);
        var forOther = await NextEpisode(SignedInAs(OtherViewer), first.Id);
        var forApiKey = await NextEpisode(ApiKey(), first.Id);

        Assert.Equal(third.Id.ToString("N"), forViewer.GetProperty("id").GetString());
        Assert.Equal(hidden.Id.ToString("N"), forOther.GetProperty("id").GetString());
        Assert.Equal(hidden.Id.ToString("N"), forApiKey.GetProperty("id").GetString());
    }

    [Fact]
    public async Task NextEpisodeIsNotTheSameOneFromAnotherLibrary()
    {
        var series = Add(new Series { Name = "A Show", PresentationUniqueKey = "a-show" });
        var copy = Add(new Series { Name = "A Show", PresentationUniqueKey = "a-show" });
        var first = AddEpisode(series, 1, 1);
        AddEpisode(copy, 1, 1);
        var second = AddEpisode(series, 1, 2);

        var next = await NextEpisode(SignedInAs(Viewer), first.Id);

        Assert.Equal(second.Id.ToString("N"), next.GetProperty("id").GetString());
    }

    [Fact]
    public async Task ContinueWatchingIsClearedForEveryEpisodeOfAShow()
    {
        var series = Add(new Series { Name = "A Show", PresentationUniqueKey = "a-show" });
        var first = AddEpisode(series, 1, 1);
        var second = AddEpisode(series, 1, 2);
        AddEpisode(new Series { Id = Guid.NewGuid(), PresentationUniqueKey = "other-show" }, 1, 1);

        await Controller(SignedInAs(Viewer)).RemoveFromContinueWatching(Viewer.Id, series.Id);

        Assert.Equal([series.Id, first.Id, second.Id], _clearedProgress);
    }

    [Fact]
    public async Task LastVisibleEpisodeHasNoNext()
    {
        var series = Add(new Series { Name = "A Show", PresentationUniqueKey = "a-show" });
        var first = AddEpisode(series, 1, 1);
        AddEpisode(series, 1, 2).HiddenFrom = Viewer;

        var next = await NextEpisode(SignedInAs(Viewer), first.Id);

        Assert.False(next.GetProperty("hasNext").GetBoolean());
    }

    [Fact]
    public async Task MissingEpisodeNumberFallsBackToThePositionInItsSeason()
    {
        var series = Add(new Series { Name = "A Show", PresentationUniqueKey = "a-show" });
        AddEpisode(series, 1, 1);
        var finale = AddEpisode(series, 1, 2);
        AddEpisode(series, 2, null);

        var next = await NextEpisode(SignedInAs(Viewer), finale.Id);

        Assert.Equal(2, next.GetProperty("seasonNumber").GetInt32());
        Assert.Equal(1, next.GetProperty("episodeNumber").GetInt32());
    }

    private static User NewUser(string name, bool isAdmin = false)
    {
        var user = new User(name, "auth", "reset");
        user.AddDefaultPermissions();
        user.AddDefaultPreferences();
        user.SetPermission(PermissionKind.IsAdministrator, isAdmin);
        return user;
    }

    private static AuthorizationInfo SignedInAs(User user) => new() { IsAuthenticated = true, User = user };

    private static AuthorizationInfo ApiKey() => new() { IsAuthenticated = true, IsApiKey = true };

    private static int? StatusOf(ActionResult result) => (result as IStatusCodeActionResult)?.StatusCode;

    private async Task<JsonElement> NextEpisode(AuthorizationInfo caller, Guid id)
    {
        var ok = Assert.IsType<OkObjectResult>(await Controller(caller).GetNextEpisode(id));
        return JsonSerializer.SerializeToElement(ok.Value);
    }

    private T Add<T>(T item)
        where T : BaseItem
    {
        item.Id = Guid.NewGuid();
        _items[item.Id] = item;
        return item;
    }

    private TestEpisode AddEpisode(Series series, int season, int? number) =>
        Add(new TestEpisode { Name = $"S{season}E{number}", SeriesId = series.Id, SeriesPresentationUniqueKey = series.PresentationUniqueKey, ParentIndexNumber = season, IndexNumber = number });

    private StreamUiController Controller(AuthorizationInfo caller)
    {
        var library = ApiStub<ILibraryManager>.New()
            .On(nameof(ILibraryManager.GetItemById), args =>
            {
                var item = _items.GetValueOrDefault((Guid)args[0]!);
                if (args.Length == 1) return item;
                var user = (User?)args[1];
                _lookupScopes.Add(user);
                return item is IVisibility { HiddenFrom: { } hiddenFrom } && hiddenFrom == user ? null : item;
            })
            .On(nameof(ILibraryManager.GetItemList), args =>
            {
                var query = (InternalItemsQuery)args[0]!;
                return _items.Values.OfType<Episode>().Where(e => e.SeriesPresentationUniqueKey == query.SeriesPresentationUniqueKey).ToList<BaseItem>();
            });
        var users = ApiStub<IUserManager>.New()
            .On(nameof(IUserManager.GetUserById), args => new[] { Viewer, OtherViewer, Admin }.FirstOrDefault(u => u.Id == (Guid)args[0]!));
        var userData = ApiStub<IUserDataManager>.New()
            .On(nameof(IUserDataManager.GetUserData), _ => new UserItemData { Key = "k", PlaybackPositionTicks = 42 })
            .On(nameof(IUserDataManager.SaveUserData), args =>
            {
                _clearedProgress.Add(((BaseItem)args[1]!).Id);
                return null;
            });
        var authorization = ApiStub<IAuthorizationContext>.New()
            .On(nameof(IAuthorizationContext.GetAuthorizationInfo), _ => Task.FromResult(caller));

        return ApiControllerFactory.Create(library.Object, users.Object, userData.Object, authorization.Object);
    }

    private interface IVisibility
    {
        User? HiddenFrom { get; }
    }

    private sealed class TestMovie : Movie, IVisibility
    {
        public User? HiddenFrom { get; init; }

        public override bool IsVisibleStandalone(User user) => user != HiddenFrom;
    }

    private sealed class TestEpisode : Episode, IVisibility
    {
        public User? HiddenFrom { get; set; }

        public override bool IsVisibleStandalone(User user) => user != HiddenFrom;
    }
}
