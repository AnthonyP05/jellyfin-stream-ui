using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Hosting;

namespace Jellyfin.Plugin.StreamUI.Services;

/// <summary>
/// Makes "unwatched" last for a whole show. Jellyfin marks episodes that it loads for the purpose, while those it keeps
/// in memory still say "watched". As soon as such an episode is started, Jellyfin saves that old state again, and the
/// show goes on from there. This passes the new state on to the episodes in memory.
/// </summary>
public sealed class EpisodeMarksService(IUserDataManager userDataManager, ILibraryManager libraryManager) : IHostedService
{
    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        userDataManager.UserDataSaved += OnUserDataSaved;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        userDataManager.UserDataSaved -= OnUserDataSaved;
        return Task.CompletedTask;
    }

    private void OnUserDataSaved(object? sender, UserDataSaveEventArgs e)
    {
        // Not while something plays: that is saved every few seconds, and on the episode in memory already
        if (e.SaveReason is UserDataSaveReason.TogglePlayed or UserDataSaveReason.UpdateUserData
            && e.Item is Episode saved
            && libraryManager.GetItemById(saved.Id) is { } inMemory
            && !ReferenceEquals(inMemory, saved))
        {
            inMemory.UserData = saved.UserData;
        }
    }
}
