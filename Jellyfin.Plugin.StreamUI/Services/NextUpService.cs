using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.TV;
using MediaBrowser.Model.Querying;

namespace Jellyfin.Plugin.StreamUI.Services;

/// <summary>
/// The "Up Next" part of Continue Watching. Jellyfin's own Next Up goes on after the furthest episode a user has
/// watched, so a show that was watched to the end never comes back when it is watched again. Jellyfin can add the next
/// episode after the latest one played, but does that for every show with watched episodes further on, also when they
/// were only marked as watched. This keeps the ones that somebody is really watching again.
/// </summary>
public class NextUpService(ITVSeriesManager tvSeriesManager, ILibraryManager libraryManager, IUserDataManager userDataManager)
{
    /// <summary>A show that nobody went on with for this long is no longer being watched again.</summary>
    private static readonly TimeSpan RewatchAge = TimeSpan.FromDays(90);

    /// <summary>
    /// Returns the next episode of each show the user is watching, one per show, the show watched last first.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="seriesId">Looks at this show only.</param>
    /// <param name="limit">The highest number of episodes to return.</param>
    /// <param name="options">What to load with the episodes.</param>
    public IReadOnlyList<BaseItem> GetNextUp(User user, Guid? seriesId, int limit, DtoOptions options)
    {
        var candidates = tvSeriesManager.GetNextUp(
            new NextUpQuery
            {
                User = user,
                SeriesId = seriesId,
                EnableResumable = true,
                EnableRewatching = true,
                EnableTotalRecordCount = false,
                NextUpDateCutoff = DateTime.MinValue
            },
            options).Items;

        // Up to two per show: the first unwatched episode, and a watched one that follows the latest played
        var chosen = candidates.OfType<Episode>()
            .GroupBy(episode => episode.SeriesId)
            .Select(show =>
            {
                var unwatched = show.FirstOrDefault(episode => !IsPlayed(user, episode));
                var watched = show.FirstOrDefault(episode => IsPlayed(user, episode));
                return watched is not null && IsWatchedAgain(user, watched, unwatched is not null) ? watched : unwatched;
            })
            .OfType<Episode>()
            .ToHashSet();

        return candidates.Where(item => item is Episode episode && chosen.Contains(episode)).Take(limit).ToList();
    }

    /// <summary>
    /// Whether the latest episode the user played was a repeat. In a show with unwatched episodes left it takes two in
    /// a row, so that going back to a single old episode doesn't lose the user's place.
    /// </summary>
    private bool IsWatchedAgain(User user, Episode next, bool hasUnwatched)
    {
        var needed = hasUnwatched ? 2 : 1;
        var latest = libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            SeriesPresentationUniqueKey = next.SeriesPresentationUniqueKey,
            IncludeItemTypes = [BaseItemKind.Episode],
            ParentIndexNumberNotEquals = 0,
            IsPlayed = true,
            Recursive = true,
            OrderBy = [(ItemSortBy.DatePlayed, SortOrder.Descending)],
            Limit = needed
        });

        // Marking as watched counts as one play, and every start adds one
        return latest.Count == needed && latest.All(episode =>
        {
            var plays = Versions(episode).Select(version => userDataManager.GetUserData(user, version)).OfType<UserItemData>().ToList();
            return plays.Any(data => data.PlayCount > 1)
                && plays.Max(data => data.LastPlayedDate) >= DateTime.UtcNow - RewatchAge;
        });
    }

    private bool IsPlayed(User user, BaseItem item) => userDataManager.GetUserData(user, item)?.Played == true;

    // Plays are counted on the file that was played, which can be another version of the episode
    private static IEnumerable<BaseItem> Versions(BaseItem item) =>
        item is Video video && (video.PrimaryVersionId.HasValue || video.LinkedAlternateVersions.Length > 0 || video.LocalAlternateVersions.Length > 0)
            ? video.GetAllVersions()
            : [item];
}
