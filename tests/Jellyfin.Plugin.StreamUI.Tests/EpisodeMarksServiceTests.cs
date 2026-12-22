using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.StreamUI.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.StreamUI.Tests;

public class EpisodeMarksServiceTests
{
    private readonly List<UserData> _old = [];
    private readonly List<UserData> _new = [];
    private EventHandler<UserDataSaveEventArgs>? _saved;

    [Theory]
    [InlineData(UserDataSaveReason.TogglePlayed, true)]
    [InlineData(UserDataSaveReason.UpdateUserData, true)]
    [InlineData(UserDataSaveReason.PlaybackProgress, false)]
    public async Task EpisodeInMemoryGetsTheNewMarks(UserDataSaveReason reason, bool expected)
    {
        var inMemory = new Episode { Id = Guid.NewGuid(), UserData = _old };
        using var stop = new CancellationTokenSource();
        var service = new EpisodeMarksService(
            ApiStub<IUserDataManager>.New()
                .On("add_UserDataSaved", args => _saved = (EventHandler<UserDataSaveEventArgs>)args[0]!)
                .On("remove_UserDataSaved", _ => _saved = null).Object,
            ApiStub<ILibraryManager>.New().On(nameof(ILibraryManager.GetItemById), args => (Guid)args[0]! == inMemory.Id ? inMemory : null).Object);
        await service.StartAsync(stop.Token);

        _saved!(this, Saved(new Episode { Id = Guid.NewGuid(), UserData = _new }, reason)); // no longer in the library
        _saved!(this, Saved(new Episode { Id = inMemory.Id, UserData = _new }, reason));

        Assert.Same(expected ? _new : _old, inMemory.UserData);
        await service.StopAsync(stop.Token);
        Assert.Null(_saved);
    }

    private static UserDataSaveEventArgs Saved(BaseItem item, UserDataSaveReason reason) =>
        new() { Item = item, SaveReason = reason, UserData = new UserItemData { Key = "k" } };
}
