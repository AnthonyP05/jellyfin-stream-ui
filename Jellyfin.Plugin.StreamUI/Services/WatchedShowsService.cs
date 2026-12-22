using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.StreamUI.Services;

/// <summary>
/// Which shows a user has watched to the end. Jellyfin counts the episodes of a show through a table of links to their
/// parents. When a show's links are missing there, it counts none and calls the show watched, for everyone and whatever
/// they do. This asks for the episodes by the show they name themselves.
/// </summary>
public class WatchedShowsService(ILibraryManager libraryManager)
{
    /// <summary>Whether the user has watched every episode of a show that they can see.</summary>
    /// <param name="user">The user.</param>
    /// <param name="show">The show.</param>
    public bool IsWatched(User user, Series show)
    {
        var key = show.GetPresentationUniqueKey();
        return FindEpisodes(user, played: true, key).Count > 0 && FindEpisodes(user, played: false, key).Count == 0;
    }

    /// <summary>Returns the keys of all shows of which the user has watched every episode that they can see.</summary>
    /// <param name="user">The user.</param>
    /// <param name="showOfEpisode">The key of the show for the id of each episode in the library.</param>
    public IReadOnlySet<string> GetWatched(User user, IReadOnlyDictionary<Guid, string> showOfEpisode)
    {
        var watched = new HashSet<string>(StringComparer.Ordinal);
        foreach (var episode in FindEpisodes(user, played: true))
        {
            if (showOfEpisode.TryGetValue(episode, out var show)) watched.Add(show);
        }

        if (watched.Count == 0) return watched;

        foreach (var episode in FindEpisodes(user, played: false))
        {
            if (showOfEpisode.TryGetValue(episode, out var show)) watched.Remove(show);
        }

        return watched;
    }

    // One is enough to know about a single show
    private IReadOnlyList<Guid> FindEpisodes(User user, bool played, string? ofShow = null) =>
        libraryManager.GetItemIds(new InternalItemsQuery(user)
        {
            SeriesPresentationUniqueKey = ofShow,
            IncludeItemTypes = [BaseItemKind.Episode],
            IsPlayed = played,
            IsVirtualItem = false,
            Recursive = true,
            Limit = ofShow is null ? null : 1
        });
}
