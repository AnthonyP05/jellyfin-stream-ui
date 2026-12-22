using static Jellyfin.Plugin.StreamUI.Services.Scheduling.ProgramMatch;

namespace Jellyfin.Plugin.StreamUI.Services.Scheduling;

/// <summary>
/// A rule in the channel overrides for the shows a channel picks from. Every condition it has must fit; a rule without any
/// fits nothing.
/// </summary>
internal sealed class ShowRule
{
    /// <summary>"movie" or "series".</summary>
    public string? Type { get; set; }

    public string[]? Titles { get; set; }

    /// <summary>
    /// Full names, because a short one is often part of others. For a series, Jellyfin has its networks here.
    /// </summary>
    public string[]? Studios { get; set; }

    public string[]? Genres { get; set; }

    public string[]? Ratings { get; set; }

    /// <summary>First and last year of the movie or episode.</summary>
    public int? From { get; set; }

    public int? To { get; set; }

    public bool Fits(ProgramItem item)
    {
        if (Type is null && Titles is null && Studios is null && Genres is null && Ratings is null && From is null && To is null) return false;

        return (Type is null || Type.Equals(item.IsEpisode ? "series" : "movie", StringComparison.OrdinalIgnoreCase))
            && (Titles is null || Titles.Contains(item.Title, StringComparer.OrdinalIgnoreCase))
            && (Studios is null || item.Studios.Exists(s => Studios.Contains(s, StringComparer.OrdinalIgnoreCase)))
            && (Genres is null || HasGenre(item, Genres) || (item.IsAnime && Genres.Contains("Anime", StringComparer.OrdinalIgnoreCase)))
            && (Ratings is null || Ratings.Contains(item.OfficialRating, StringComparer.OrdinalIgnoreCase))
            && (From is null || item.Year >= From)
            && (To is null || item.Year <= To);
    }
}
