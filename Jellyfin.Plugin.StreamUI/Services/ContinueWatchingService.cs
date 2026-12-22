using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.StreamUI.Services;

/// <summary>
/// The Continue Watching row: what the user left halfway and the next episodes of their shows. Jellyfin's own list of
/// half-watched titles follows the links from a title to its library when the user hides a library from the home screen,
/// and drops every title whose links are missing. This goes by the library folder that each title knows by itself, as
/// Jellyfin's Next Up does.
/// </summary>
public class ContinueWatchingService(NextUpService nextUp, ILibraryManager libraryManager, IUserDataManager userDataManager)
{
    /// <summary>
    /// Returns what the user can go on with, one entry per show, the one watched last first.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="limit">The highest number of entries to return.</param>
    /// <param name="options">What to load with the titles.</param>
    public IReadOnlyList<ContinueWatchingEntry> GetEntries(User user, int limit, DtoOptions options)
    {
        var nextEpisodes = nextUp.GetNextUp(user, null, limit, options)
            .ToDictionary(episode => episode.SeriesId, episode => new ContinueWatchingEntry(episode, true, nextUp.GetLastPlayed(user, episode)));

        var entries = new List<ContinueWatchingEntry>();
        foreach (var title in GetHalfWatched(user, options).GroupBy(left => left.Item is Episode { SeriesId: var show } && show != Guid.Empty ? show : left.Item.Id))
        {
            nextEpisodes.Remove(title.Key, out var next);
            entries.Add(ChooseEntry(title.ToList(), next));
        }

        return entries.Concat(nextEpisodes.Values).OrderByDescending(entry => entry.LastPlayed).Take(limit).ToList();
    }

    /// <summary>
    /// The half-watched episode the user played last, or the next one if the user finished another episode since then.
    /// </summary>
    private static ContinueWatchingEntry ChooseEntry(List<HalfWatched> left, ContinueWatchingEntry? next)
    {
        var latest = left.OrderBy(half => half.IsLeftover).ThenByDescending(half => half.LastPlayed).First();
        var goesFirst = next is not null
            && (latest.IsLeftover || (next.LastPlayed > latest.LastPlayed && !left.Any(half => !half.IsLeftover && IsSameEpisode(half.Item, next.Item))));

        return goesFirst ? next! : new ContinueWatchingEntry(latest.Item, false, latest.LastPlayed);
    }

    private List<HalfWatched> GetHalfWatched(User user, DtoOptions options)
    {
        var query = new InternalItemsQuery(user)
        {
            IsResumable = true,
            MediaTypes = [MediaType.Video],
            IsVirtualItem = false,
            CollapseBoxSetItems = false,
            IncludeOwnedItems = true, // each version of a title has its own position
            Recursive = true,
            DtoOptions = options
        };

        var hidden = user.GetPreferenceValues<Guid>(PreferenceKind.LatestItemExcludes);
        var items = hidden.Length == 0
            ? libraryManager.GetItemList(query)
            : libraryManager.GetItemList(query, libraryManager.GetUserRootFolder().GetChildren(user, true).Where(library => library is Folder && !hidden.Contains(library.Id)).ToList());

        return items.Select(item =>
        {
            var data = userDataManager.GetUserData(user, item);
            return new HalfWatched(item, data?.LastPlayedDate, data?.Played == true && WasStartedOnce(user, item));
        }).ToList();
    }

    // Together with "watched": another player that was still open noted its old place after the title had been finished
    private bool WasStartedOnce(User user, BaseItem item) =>
        NextUpService.Versions(item).Sum(version => userDataManager.GetUserData(user, version)?.PlayCount ?? 0) <= 1;

    // By number, because the versions of an episode are items of their own
    private static bool IsSameEpisode(BaseItem one, BaseItem other) =>
        one.ParentIndexNumber == other.ParentIndexNumber && one.IndexNumber == other.IndexNumber;

    private sealed record HalfWatched(BaseItem Item, DateTime? LastPlayed, bool IsLeftover);
}

/// <summary>Something to go on with.</summary>
/// <param name="Item">The movie or episode.</param>
/// <param name="IsUpNext">Whether it is the next episode of a show, and not something that was left halfway.</param>
/// <param name="LastPlayed">When the user last played it, or the show it belongs to.</param>
public record ContinueWatchingEntry(BaseItem Item, bool IsUpNext, DateTime? LastPlayed);
