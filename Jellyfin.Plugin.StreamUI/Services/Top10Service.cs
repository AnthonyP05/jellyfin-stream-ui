using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.StreamUI.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.StreamUI.Services;

/// <summary>
/// Fetches real U.S. Top Movies &amp; TV Shows charts (Apple US Top 200 RSS + optional TMDb US Trending)
/// and resolves them in strict rank order against the user's entire Jellyfin library:
/// whenever a ranked U.S. title is not available in the library, the next ranked title in line is selected.
/// </summary>
public sealed class Top10Service
{
    private const string AppleTopMoviesUrl = "https://itunes.apple.com/us/rss/topmovies/limit=200/json";
    private const string AppleTopTvUrl = "https://itunes.apple.com/us/rss/toptvseasons/limit=200/json";

    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly Regex YearSuffixRegex = new(@"\s*\((?:19|20)\d{2}\)\s*$", RegexOptions.Compiled);
    private static readonly Regex SeasonSuffixRegex = new(
        @"(?:,\s*|\s+[-–:]\s*)(?:the\s+)?(?:complete\s+series|season\s+\d+|series\s+\d+|vol(?:ume)?\.?\s*\d+|part\s+\d+|miniseries|limited\s+series|uncut|extended(?:\s+edition)?|unrated|director'?s\s+cut|4k|uhd).*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex NonAlphaNumRegex = new(@"[^a-z0-9]+", RegexOptions.Compiled);
    private static readonly Regex LeadingArticleRegex = new(@"^(?:the|a|an)\s+", RegexOptions.Compiled);

    private sealed record ChartSnapshot(
        List<ChartEntry> MovieChart,
        List<ChartEntry> TvChart,
        string Source,
        DateTime FetchedAt,
        string TmdbKey);

    private readonly SemaphoreSlim _fetchLock = new(1, 1);
    private volatile ChartSnapshot _snapshot = new([], [], "fallback", DateTime.MinValue, string.Empty);

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(8)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Jellyfin-StreamUI/2.0");
        return client;
    }

    public sealed record ChartEntry(
        int Rank,
        string Title,
        string NormalizedTitle,
        string LooseTitle,
        int? Year,
        string? TmdbId,
        string MediaKind,
        string Source);

    public sealed record ResolvedTop10Item(
        BaseItem Item,
        int DisplayRank,
        int? UsChartRank,
        string Source,
        bool IsFallback);

    public sealed record Top10Bundle(
        string Source,
        DateTime? UpdatedUtc,
        int UsMoviesChartSize,
        int UsTvChartSize,
        List<ResolvedTop10Item> All,
        List<ResolvedTop10Item> Movies,
        List<ResolvedTop10Item> Shows);

    public async Task<Top10Bundle> ResolveForLibraryAsync(
        IReadOnlyList<BaseItem> userLibraryItems,
        CancellationToken cancellationToken = default)
    {
        var cfg = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        await EnsureChartsFreshAsync(cfg, cancellationToken).ConfigureAwait(false);

        var movies = userLibraryItems.Where(i => i is Movie).ToList();
        var shows = userLibraryItems.Where(i => i is Series).ToList();

        var movieIndex = BuildLibraryIndex(movies);
        var showIndex = BuildLibraryIndex(shows);

        var snap = _snapshot;
        var movieChart = snap.MovieChart;
        var tvChart = snap.TvChart;

        var topMovies = ResolveChartAgainstIndex(movieChart, movieIndex, movies, 10);
        var topShows = ResolveChartAgainstIndex(tvChart, showIndex, shows, 10);

        // Interleave matched U.S. Movies & U.S. TV Shows by their real U.S. chart rank
        var combinedChart = new List<ChartEntry>(movieChart.Count + tvChart.Count);
        var maxLen = Math.Max(movieChart.Count, tvChart.Count);
        for (var i = 0; i < maxLen; i++)
        {
            if (i < movieChart.Count) combinedChart.Add(movieChart[i]);
            if (i < tvChart.Count) combinedChart.Add(tvChart[i]);
        }

        var allIndex = BuildLibraryIndex(userLibraryItems);
        var topAll = ResolveChartAgainstIndex(combinedChart, allIndex, userLibraryItems, 10, requireKindMatch: true);

        return new Top10Bundle(
            snap.Source,
            snap.FetchedAt == DateTime.MinValue ? null : snap.FetchedAt,
            movieChart.Count,
            tvChart.Count,
            topAll,
            topMovies,
            topShows);
    }

    private async Task EnsureChartsFreshAsync(PluginConfiguration cfg, CancellationToken ct)
    {
        var tmdbKey = (cfg.TmdbApiKey ?? string.Empty).Trim();
        var cur = _snapshot;
        var ttl = cur.MovieChart.Count > 0 || cur.TvChart.Count > 0
            ? TimeSpan.FromHours(6)
            : TimeSpan.FromMinutes(10);

        if ((DateTime.UtcNow - cur.FetchedAt) < ttl && cur.TmdbKey == tmdbKey)
        {
            return;
        }

        await _fetchLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            cur = _snapshot;
            ttl = cur.MovieChart.Count > 0 || cur.TvChart.Count > 0
                ? TimeSpan.FromHours(6)
                : TimeSpan.FromMinutes(10);
            if ((DateTime.UtcNow - cur.FetchedAt) < ttl && cur.TmdbKey == tmdbKey)
            {
                return;
            }

            var movieChart = new List<ChartEntry>();
            var tvChart = new List<ChartEntry>();
            var sources = new List<string>();

            // 1. Optional TMDb US Trending + Popular (if user supplied an API key)
            if (!string.IsNullOrWhiteSpace(tmdbKey))
            {
                var (tmdbMovies, tmdbTv) = await TryFetchTmdbUsChartsAsync(tmdbKey, ct).ConfigureAwait(false);
                if (tmdbMovies.Count > 0)
                {
                    movieChart.AddRange(tmdbMovies);
                    if (!sources.Contains("TMDb US")) sources.Add("TMDb US");
                }
                if (tmdbTv.Count > 0)
                {
                    tvChart.AddRange(tmdbTv);
                    if (!sources.Contains("TMDb US")) sources.Add("TMDb US");
                }
            }

            // 2. Zero-config Apple US Top 200 Movies & Top 200 TV Shows RSS feeds
            var appleMoviesTask = TryFetchAppleRssAsync(AppleTopMoviesUrl, "Movie", ct);
            var appleTvTask = TryFetchAppleRssAsync(AppleTopTvUrl, "Series", ct);
            await Task.WhenAll(appleMoviesTask, appleTvTask).ConfigureAwait(false);

            var appleMovies = appleMoviesTask.Result;
            var appleTv = appleTvTask.Result;

            if (appleMovies.Count > 0)
            {
                AppendDeduplicated(movieChart, appleMovies);
                if (!sources.Contains("US Charts")) sources.Add("US Charts");
            }
            if (appleTv.Count > 0)
            {
                AppendDeduplicated(tvChart, appleTv);
                if (!sources.Contains("US Charts")) sources.Add("US Charts");
            }

            var nextMovies = (movieChart.Count > 0 || tvChart.Count > 0) ? movieChart : cur.MovieChart;
            var nextTv = (movieChart.Count > 0 || tvChart.Count > 0) ? tvChart : cur.TvChart;
            var nextSource = (movieChart.Count > 0 || tvChart.Count > 0)
                ? string.Join(" + ", sources)
                : (cur.MovieChart.Count == 0 && cur.TvChart.Count == 0 ? "Library" : cur.Source);

            _snapshot = new ChartSnapshot(nextMovies, nextTv, nextSource, DateTime.UtcNow, tmdbKey);
        }
        finally
        {
            _fetchLock.Release();
        }
    }

    private static void AppendDeduplicated(List<ChartEntry> target, List<ChartEntry> additions)
    {
        var seen = new HashSet<string>(target.Select(x => x.NormalizedTitle), StringComparer.Ordinal);
        var nextRank = target.Count + 1;
        foreach (var entry in additions)
        {
            if (string.IsNullOrEmpty(entry.NormalizedTitle) || !seen.Add(entry.NormalizedTitle))
            {
                continue;
            }
            target.Add(entry with { Rank = nextRank++ });
        }
    }

    private static async Task<List<ChartEntry>> TryFetchAppleRssAsync(string url, string mediaKind, CancellationToken ct)
    {
        var list = new List<ChartEntry>();
        try
        {
            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return list;

            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            if (!doc.RootElement.TryGetProperty("feed", out var feed)
                || !feed.TryGetProperty("entry", out var entries)
                || entries.ValueKind != JsonValueKind.Array)
            {
                return list;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var rank = 1;
            foreach (var entry in entries.EnumerateArray())
            {
                string? rawTitle = null;
                if (mediaKind == "Series")
                {
                    // For Apple TV seasons RSS, im:artist is the clean show title (e.g. "Silicon Valley")
                    rawTitle = ReadLabel(entry, "im:artist");
                    if (string.IsNullOrWhiteSpace(rawTitle))
                    {
                        rawTitle = ReadLabel(entry, "im:name");
                    }
                }
                else
                {
                    rawTitle = ReadLabel(entry, "im:name");
                }

                if (string.IsNullOrWhiteSpace(rawTitle)) continue;

                var clean = CleanChartTitle(rawTitle);
                var norm = NormalizeTitle(clean);
                if (string.IsNullOrEmpty(norm) || !seen.Add(norm)) continue;

                int? year = null;
                var rel = ReadLabel(entry, "im:releaseDate");
                if (!string.IsNullOrEmpty(rel) && rel.Length >= 4 && int.TryParse(rel[..4], out var parsedYear))
                {
                    year = parsedYear;
                }

                list.Add(new ChartEntry(
                    rank++,
                    clean,
                    norm,
                    StripLeadingArticle(norm),
                    year,
                    null,
                    mediaKind,
                    "Apple US"));
            }
        }
        catch
        {
            // Offline or transient network error -> caller falls back gracefully
        }

        return list;
    }

    private static async Task<(List<ChartEntry> Movies, List<ChartEntry> Tv)> TryFetchTmdbUsChartsAsync(string apiKey, CancellationToken ct)
    {
        async Task<List<ChartEntry>> FetchEndpoint(string path, string kind)
        {
            var dest = new List<ChartEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var page = 1; page <= 3; page++)
            {
                try
                {
                    var sep = path.Contains('?') ? "&" : "?";
                    var url = $"https://api.themoviedb.org/3/{path}{sep}api_key={Uri.EscapeDataString(apiKey)}&language=en-US&page={page}";
                    using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode) break;

                    await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
                    if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                    {
                        break;
                    }

                    foreach (var row in results.EnumerateArray())
                    {
                        var tmdbId = row.TryGetProperty("id", out var idEl) ? idEl.ToString() : null;
                        var title = kind == "Series"
                            ? (row.TryGetProperty("name", out var nEl) ? nEl.GetString() : null)
                            : (row.TryGetProperty("title", out var tEl) ? tEl.GetString() : null);

                        if (string.IsNullOrWhiteSpace(title)) continue;

                        var clean = CleanChartTitle(title);
                        var norm = NormalizeTitle(clean);
                        var dedupKey = !string.IsNullOrEmpty(tmdbId) ? tmdbId : norm;
                        if (string.IsNullOrEmpty(norm) || !seen.Add(dedupKey)) continue;

                        int? year = null;
                        var dateProp = kind == "Series" ? "first_air_date" : "release_date";
                        if (row.TryGetProperty(dateProp, out var dEl))
                        {
                            var ds = dEl.GetString();
                            if (!string.IsNullOrEmpty(ds) && ds.Length >= 4 && int.TryParse(ds[..4], out var py))
                            {
                                year = py;
                            }
                        }

                        dest.Add(new ChartEntry(
                            dest.Count + 1,
                            clean,
                            norm,
                            StripLeadingArticle(norm),
                            year,
                            tmdbId,
                            kind,
                            "TMDb US"));
                    }
                }
                catch
                {
                    break;
                }
            }

            return dest;
        }

        static List<ChartEntry> MergeCharts(List<ChartEntry> primary, List<ChartEntry> secondary)
        {
            var merged = new List<ChartEntry>(primary.Count + secondary.Count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in primary.Concat(secondary))
            {
                var key = !string.IsNullOrEmpty(entry.TmdbId) ? entry.TmdbId : entry.NormalizedTitle;
                if (string.IsNullOrEmpty(key) || !seen.Add(key)) continue;
                merged.Add(entry with { Rank = merged.Count + 1 });
            }

            return merged;
        }

        var trendMoviesTask = FetchEndpoint("trending/movie/week", "Movie");
        var popMoviesTask = FetchEndpoint("movie/popular?region=US", "Movie");
        var trendTvTask = FetchEndpoint("trending/tv/week", "Series");
        var popTvTask = FetchEndpoint("tv/popular", "Series");
        await Task.WhenAll(trendMoviesTask, popMoviesTask, trendTvTask, popTvTask).ConfigureAwait(false);

        return (
            MergeCharts(trendMoviesTask.Result, popMoviesTask.Result),
            MergeCharts(trendTvTask.Result, popTvTask.Result));
    }

    private sealed class LibraryLookup
    {
        public Dictionary<string, List<BaseItem>> ByTmdbMovie { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<BaseItem>> ByTmdbSeries { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<BaseItem>> ByExactTitle { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<BaseItem>> ByLooseTitle { get; } = new(StringComparer.Ordinal);
    }

    private static LibraryLookup BuildLibraryIndex(IReadOnlyList<BaseItem> items)
    {
        var idx = new LibraryLookup();

        static void AddTo(Dictionary<string, List<BaseItem>> map, string key, BaseItem item)
        {
            if (string.IsNullOrEmpty(key)) return;
            if (!map.TryGetValue(key, out var list))
            {
                list = [];
                map[key] = list;
            }
            if (!list.Contains(item)) list.Add(item);
        }

        foreach (var item in items)
        {
            if (item.ProviderIds is not null && item.ProviderIds.TryGetValue("Tmdb", out var tmdbId) && !string.IsNullOrWhiteSpace(tmdbId))
            {
                AddTo(item is Series ? idx.ByTmdbSeries : idx.ByTmdbMovie, tmdbId.Trim(), item);
            }

            foreach (var candidateName in new[] { item.Name, item.OriginalTitle })
            {
                if (string.IsNullOrWhiteSpace(candidateName)) continue;
                var norm = NormalizeTitle(CleanChartTitle(candidateName));
                if (string.IsNullOrEmpty(norm)) continue;
                AddTo(idx.ByExactTitle, norm, item);
                AddTo(idx.ByLooseTitle, StripLeadingArticle(norm), item);
            }
        }

        return idx;
    }

    private static List<ResolvedTop10Item> ResolveChartAgainstIndex(
        List<ChartEntry> chart,
        LibraryLookup index,
        IReadOnlyList<BaseItem> fallbackPool,
        int limit,
        bool requireKindMatch = false)
    {
        var resolved = new List<ResolvedTop10Item>(limit);
        var seenIds = new HashSet<Guid>();

        foreach (var entry in chart)
        {
            if (resolved.Count >= limit) break;

            var match = FindBestMatch(entry, index, requireKindMatch);
            if (match is null || !seenIds.Add(match.Id)) continue;

            resolved.Add(new ResolvedTop10Item(
                match,
                resolved.Count + 1,
                entry.Rank,
                entry.Source,
                IsFallback: false));
        }

        // Backfill remaining slots ONLY if fewer than 10 U.S. chart items exist in the library
        if (resolved.Count < limit && fallbackPool.Count > 0)
        {
            var fallbackSorted = fallbackPool
                .Where(i => !seenIds.Contains(i.Id))
                .OrderByDescending(i => (i.CommunityRating ?? 0f) * 1.4f + ((i.ProductionYear ?? 2000) >= DateTime.UtcNow.Year - 2 ? 1.2f : 0f))
                .ThenByDescending(i => i.DateCreated);

            foreach (var item in fallbackSorted)
            {
                if (resolved.Count >= limit) break;
                seenIds.Add(item.Id);
                resolved.Add(new ResolvedTop10Item(
                    item,
                    resolved.Count + 1,
                    UsChartRank: null,
                    Source: "Library",
                    IsFallback: true));
            }
        }

        return resolved;
    }

    private static BaseItem? FindBestMatch(ChartEntry entry, LibraryLookup index, bool requireKindMatch)
    {
        bool KindMatches(BaseItem item) =>
            !requireKindMatch
            || (entry.MediaKind == "Series" ? item is Series : item is Movie);

        // 1. Exact TMDb ID match
        if (!string.IsNullOrEmpty(entry.TmdbId))
        {
            var tmdbMap = entry.MediaKind == "Series" ? index.ByTmdbSeries : index.ByTmdbMovie;
            if (tmdbMap.TryGetValue(entry.TmdbId, out var tmdbHits))
            {
                var hit = tmdbHits.FirstOrDefault(KindMatches);
                if (hit is not null) return hit;
            }
        }

        // 2. Exact normalized title match
        if (index.ByExactTitle.TryGetValue(entry.NormalizedTitle, out var exactHits))
        {
            var filtered = exactHits.Where(KindMatches).ToList();
            if (filtered.Count > 0) return PickClosestYear(filtered, entry.Year);
        }

        // 3. Loose title match (ignoring leading The/A/An)
        if (!string.IsNullOrEmpty(entry.LooseTitle) && index.ByLooseTitle.TryGetValue(entry.LooseTitle, out var looseHits))
        {
            var filtered = looseHits.Where(KindMatches).ToList();
            if (filtered.Count > 0)
            {
                var best = PickClosestYear(filtered, entry.Year);
                if (best is not null && (!entry.Year.HasValue || !best.ProductionYear.HasValue || Math.Abs(best.ProductionYear.Value - entry.Year.Value) <= 3))
                {
                    return best;
                }
            }
        }

        return null;
    }

    private static BaseItem? PickClosestYear(List<BaseItem> candidates, int? targetYear)
    {
        if (candidates.Count == 1 || !targetYear.HasValue) return candidates.FirstOrDefault();
        return candidates
            .OrderBy(c => c.ProductionYear.HasValue ? Math.Abs(c.ProductionYear.Value - targetYear.Value) : 50)
            .ThenByDescending(c => c.CommunityRating ?? 0f)
            .FirstOrDefault();
    }

    private static string? ReadLabel(JsonElement parent, string propName)
    {
        if (parent.TryGetProperty(propName, out var el)
            && el.ValueKind == JsonValueKind.Object
            && el.TryGetProperty("label", out var labelEl))
        {
            return labelEl.GetString();
        }
        return null;
    }

    private static string CleanChartTitle(string raw)
    {
        var s = raw.Trim();
        s = SeasonSuffixRegex.Replace(s, string.Empty);
        s = YearSuffixRegex.Replace(s, string.Empty);
        return s.Trim();
    }

    private static string NormalizeTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return string.Empty;
        var s = title.ToLowerInvariant().Replace("&", " and ").Replace("'", string.Empty).Replace("’", string.Empty);
        s = NonAlphaNumRegex.Replace(s, " ").Trim();
        return s;
    }

    private static string StripLeadingArticle(string normalized)
        => LeadingArticleRegex.Replace(normalized, string.Empty).Trim();
}
