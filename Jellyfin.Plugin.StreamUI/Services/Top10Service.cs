using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.StreamUI.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Plugins;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.StreamUI.Services;

/// <summary>
/// Fetches real U.S. Top Movies &amp; TV Shows charts (Apple US Top 200 RSS + optional TMDb US Trending) in the
/// background and resolves them in strict rank order against the user's entire Jellyfin library:
/// whenever a ranked U.S. title is not available in the library, the next ranked title in line is selected.
/// Requests only ever read the last charts; nothing is fetched while the Top 10 rows are turned off.
/// </summary>
public sealed class Top10Service : BackgroundService
{
    internal static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(6);
    internal static readonly TimeSpan FirstRetryDelay = TimeSpan.FromMinutes(10);

    private const string AppleTopMoviesUrl = "https://itunes.apple.com/us/rss/topmovies/limit=200/json";
    private const string AppleTopTvUrl = "https://itunes.apple.com/us/rss/toptvseasons/limit=200/json";
    private const int TmdbPages = 3;
    private const int Top10Size = 10;

    private static readonly Regex YearSuffixRegex = new(@"\s*\((?:19|20)\d{2}\)\s*$", RegexOptions.Compiled);
    private static readonly Regex SeasonSuffixRegex = new(
        @"(?:,\s*|\s+[-–:]\s*)(?:the\s+)?(?:complete\s+series|season\s+\d+|series\s+\d+|vol(?:ume)?\.?\s*\d+|part\s+\d+|miniseries|limited\s+series|uncut|extended(?:\s+edition)?|unrated|director'?s\s+cut|4k|uhd).*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex NonAlphaNumRegex = new(@"[^a-z0-9]+", RegexOptions.Compiled);
    private static readonly Regex LeadingArticleRegex = new(@"^(?:the|a|an)\s+", RegexOptions.Compiled);

    private readonly ILogger<Top10Service> _logger;
    private readonly HttpClient _http;
    private readonly Func<PluginConfiguration> _config;
    private readonly TimeProvider _time;
    private readonly Lock _settingsLock = new();

    // Cancelled and replaced whenever a setting this service uses changes: that stops a fetch or a wait in progress.
    private CancellationTokenSource _settingsChanged = new();
    private FetchSettings _settings;

    // Touched only by the fetch loop.
    private ChartSources _sources = new([], [], [], []);
    private string? _fetchedTmdbKey;
    private DateTimeOffset _nextFetch = DateTimeOffset.MinValue;
    private int _failedFetches;

    // Null until a first chart has been fetched.
    private volatile Charts? _charts;

    // The catalog hands out the same list for as long as it stays the same, so the matches found in it can be reused.
    private readonly ConditionalWeakTable<IReadOnlyList<BaseItem>, ResolvedCharts> _resolved = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="Top10Service"/> class.
    /// </summary>
    public Top10Service(ILogger<Top10Service> logger)
        : this(
            logger,
            // The client lives as long as the server, so connections are renewed now and then to notice DNS changes.
            new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(15) },
            () => Plugin.Config,
            TimeProvider.System)
    {
    }

    internal Top10Service(
        ILogger<Top10Service> logger,
        HttpMessageHandler httpHandler,
        Func<PluginConfiguration> config,
        TimeProvider time)
    {
        _logger = logger;
        _config = config;
        _time = time;
        _settings = FetchSettings.From(config());
        _http = new HttpClient(httpHandler) { Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Jellyfin-StreamUI/" + Plugin.VersionString);
    }

    private readonly record struct FetchSettings(bool Active, string TmdbKey)
    {
        public static FetchSettings From(PluginConfiguration cfg) =>
            new(cfg.Enabled && cfg.ShowTop10Row, (cfg.TmdbApiKey ?? string.Empty).Trim());
    }

    // The last good answer of each source, so one failing source never discards what the others returned.
    private sealed record ChartSources(
        List<ChartEntry> TmdbMovies,
        List<ChartEntry> TmdbTv,
        List<ChartEntry> AppleMovies,
        List<ChartEntry> AppleTv);

    private sealed record Charts(List<ChartEntry> Movies, List<ChartEntry> Tv);

    private sealed record ResolvedCharts(Charts Charts, Top10Bundle Bundle);

    private sealed record ChartEntry(
        int Rank,
        string NormalizedTitle,
        string LooseTitle,
        int? Year,
        string? TmdbId,
        string MediaKind);

    public sealed record ResolvedTop10Item(
        BaseItem Item,
        int? UsChartRank,
        bool IsFallback);

    public sealed record Top10Bundle(
        List<ResolvedTop10Item> All,
        List<ResolvedTop10Item> Movies,
        List<ResolvedTop10Item> Shows);

    /// <summary>
    /// Matches the current charts against the given library items. Never waits for a download.
    /// </summary>
    /// <param name="userLibraryItems">The items the user can see. The list must not change afterwards.</param>
    /// <returns>The charts, or null while the Top 10 rows are off or nothing has been fetched yet.</returns>
    public Top10Bundle? ResolveForLibrary(IReadOnlyList<BaseItem> userLibraryItems)
    {
        if (!FetchSettings.From(_config()).Active || _charts is not { } charts)
        {
            return null;
        }

        if (_resolved.TryGetValue(userLibraryItems, out var known) && ReferenceEquals(known.Charts, charts))
        {
            return known.Bundle;
        }

        var movies = userLibraryItems.Where(i => i is Movie).ToList();
        var shows = userLibraryItems.Where(i => i is Series).ToList();

        var movieIndex = BuildLibraryIndex(movies);
        var showIndex = BuildLibraryIndex(shows);

        var movieChart = charts.Movies;
        var tvChart = charts.Tv;

        var topMovies = ResolveChartAgainstIndex(movieChart, movieIndex, movies);
        var topShows = ResolveChartAgainstIndex(tvChart, showIndex, shows);

        // Interleave matched U.S. Movies & U.S. TV Shows by their real U.S. chart rank
        var combinedChart = new List<ChartEntry>(movieChart.Count + tvChart.Count);
        var maxLen = Math.Max(movieChart.Count, tvChart.Count);
        for (var i = 0; i < maxLen; i++)
        {
            if (i < movieChart.Count) combinedChart.Add(movieChart[i]);
            if (i < tvChart.Count) combinedChart.Add(tvChart[i]);
        }

        var allIndex = BuildLibraryIndex(userLibraryItems);
        var topAll = ResolveChartAgainstIndex(combinedChart, allIndex, userLibraryItems, requireKindMatch: true);

        var bundle = new Top10Bundle(topAll, topMovies, topShows);
        _resolved.AddOrUpdate(userLibraryItems, new ResolvedCharts(charts, bundle));
        return bundle;
    }

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        // Jellyfin creates the plugin instance before it starts hosted services. Without one the saved settings are
        // unknown, and with them whether fetching is allowed.
        if (Plugin.Instance is not { } plugin)
        {
            _logger.LogWarning("The Stream UI plugin is not loaded; the Top 10 charts will not be fetched");
            return Task.CompletedTask;
        }

        plugin.ConfigurationChanged += OnConfigurationChanged;
        ApplySettings();
        return base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override Task StopAsync(CancellationToken cancellationToken)
    {
        if (Plugin.Instance is { } plugin)
        {
            plugin.ConfigurationChanged -= OnConfigurationChanged;
        }

        return base.StopAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        _http.Dispose();
        base.Dispose();
    }

    private void OnConfigurationChanged(object? sender, BasePluginConfiguration e) => ApplySettings();

    /// <summary>
    /// Wakes the fetch loop when the saved settings turned the rows on or off or changed the TMDb key.
    /// </summary>
    internal void ApplySettings()
    {
        CancellationTokenSource outdated;
        lock (_settingsLock)
        {
            var settings = FetchSettings.From(_config());
            if (settings == _settings)
            {
                return;
            }

            _settings = settings;
            outdated = _settingsChanged;
            _settingsChanged = new CancellationTokenSource();
        }

        // Asynchronous, so the fetch loop doesn't continue on the thread that is saving the settings.
        _ = outdated.CancelAsync();
    }

    /// <inheritdoc />
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => RunAsync(stoppingToken);

    internal async Task RunAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            FetchSettings settings;
            CancellationToken settingsChanged;
            lock (_settingsLock)
            {
                settings = _settings;
                settingsChanged = _settingsChanged.Token;
            }

            // An exception that escaped from this loop would stop the whole Jellyfin server.
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, settingsChanged);
            try
            {
                TimeSpan wait;
                try
                {
                    wait = await FetchIfDueAsync(settings.Active, settings.TmdbKey, linked.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!linked.IsCancellationRequested)
                {
                    _logger.LogError(ex, "Updating the Top 10 charts failed unexpectedly");
                    wait = FirstRetryDelay;
                }

                await Task.Delay(wait, _time, linked.Token).ConfigureAwait(false);
            }
            catch (Exception) when (linked.IsCancellationRequested)
            {
                // Stopping, or the settings changed: the loop condition and the next round sort out which.
            }
        }
    }

    /// <summary>
    /// Downloads the charts when they are due.
    /// </summary>
    /// <returns>How long to wait before the next call, unless the settings change first.</returns>
    internal async Task<TimeSpan> FetchIfDueAsync(bool active, string tmdbKey, CancellationToken ct)
    {
        if (!active)
        {
            if (_failedFetches > 0)
            {
                // Don't make someone who turns the rows on again sit out an old retry delay.
                _failedFetches = 0;
                _nextFetch = DateTimeOffset.MinValue;
            }

            return Timeout.InfiniteTimeSpan;
        }

        var now = _time.GetUtcNow();
        if (tmdbKey == _fetchedTmdbKey && now < _nextFetch)
        {
            return _nextFetch - now;
        }

        var appleMoviesTask = FetchAppleRssAsync(AppleTopMoviesUrl, "Movie", ct);
        var appleTvTask = FetchAppleRssAsync(AppleTopTvUrl, "Series", ct);
        var tmdbTask = FetchTmdbUsChartsAsync(tmdbKey, ct);
        await Task.WhenAll(appleMoviesTask, appleTvTask, tmdbTask).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        var appleMovies = await appleMoviesTask.ConfigureAwait(false);
        var appleTv = await appleTvTask.ConfigureAwait(false);
        var tmdb = await tmdbTask.ConfigureAwait(false);

        _sources = new ChartSources(
            tmdb?.Movies ?? _sources.TmdbMovies,
            tmdb?.Tv ?? _sources.TmdbTv,
            appleMovies ?? _sources.AppleMovies,
            appleTv ?? _sources.AppleTv);
        _fetchedTmdbKey = tmdbKey;

        var movieChart = new List<ChartEntry>(_sources.TmdbMovies);
        AppendDeduplicated(movieChart, _sources.AppleMovies);
        var tvChart = new List<ChartEntry>(_sources.TmdbTv);
        AppendDeduplicated(tvChart, _sources.AppleTv);
        if (movieChart.Count > 0 || tvChart.Count > 0)
        {
            _charts = new Charts(movieChart, tvChart);
        }

        if (appleMovies is not null && appleTv is not null && tmdb is not null)
        {
            _failedFetches = 0;
            _nextFetch = now + RefreshInterval;
            return RefreshInterval;
        }

        // Retry after 10 minutes, then after twice as long each time, up to the normal interval.
        var retry = FirstRetryDelay * Math.Pow(2, Math.Min(_failedFetches, 10));
        retry = retry < RefreshInterval ? retry : RefreshInterval;
        _failedFetches++;
        _nextFetch = now + retry;
        _logger.LogInformation("Some Top 10 charts could not be updated; trying again in {Minutes:0} minutes", retry.TotalMinutes);
        return retry;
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

    // Null when the feed could not be read; the caller then keeps the previous answer.
    private async Task<List<ChartEntry>?> FetchAppleRssAsync(string url, string mediaKind, CancellationToken ct)
    {
        var list = new List<ChartEntry>();
        try
        {
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var rank = 1;
            foreach (var entry in doc.RootElement.GetProperty("feed").GetProperty("entry").EnumerateArray())
            {
                string? rawTitle;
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

                list.Add(new ChartEntry(
                    rank++,
                    norm,
                    StripLeadingArticle(norm),
                    ParseYearPrefix(ReadLabel(entry, "im:releaseDate")),
                    null,
                    mediaKind));
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            LogFetchFailure($"Apple {mediaKind}", ex);
            return null;
        }

        return list.Count > 0 ? list : null;
    }

    // Null when TMDb could not be read; empty lists without a key or when TMDb refuses the key.
    private async Task<(List<ChartEntry> Movies, List<ChartEntry> Tv)?> FetchTmdbUsChartsAsync(string apiKey, CancellationToken ct)
    {
        if (apiKey.Length == 0)
        {
            return ([], []);
        }

        async Task<List<ChartEntry>> FetchEndpoint(string path, string kind)
        {
            var dest = new List<ChartEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var page = 1; page <= TmdbPages; page++)
            {
                var sep = path.Contains('?') ? "&" : "?";
                var url = $"https://api.themoviedb.org/3/{path}{sep}api_key={Uri.EscapeDataString(apiKey)}&language=en-US&page={page}";
                using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();

                await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
                foreach (var row in doc.RootElement.GetProperty("results").EnumerateArray())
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
                        year = ParseYearPrefix(dEl.GetString());
                    }

                    dest.Add(new ChartEntry(
                        dest.Count + 1,
                        norm,
                        StripLeadingArticle(norm),
                        year,
                        tmdbId,
                        kind));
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

        try
        {
            var trendMoviesTask = FetchEndpoint("trending/movie/week", "Movie");
            var popMoviesTask = FetchEndpoint("movie/popular?region=US", "Movie");
            var trendTvTask = FetchEndpoint("trending/tv/week", "Series");
            var popTvTask = FetchEndpoint("tv/popular", "Series");
            await Task.WhenAll(trendMoviesTask, popMoviesTask, trendTvTask, popTvTask).ConfigureAwait(false);

            return (
                MergeCharts(await trendMoviesTask.ConfigureAwait(false), await popMoviesTask.ConfigureAwait(false)),
                MergeCharts(await trendTvTask.ConfigureAwait(false), await popTvTask.ConfigureAwait(false)));
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            // Asking again won't help until the key changes.
            _logger.LogWarning("TMDb refused the API key in the Stream UI settings; the Top 10 rows use Apple's charts only");
            return ([], []);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            LogFetchFailure("TMDb", ex);
            return null;
        }
    }

    // Only the message: it names the host or status, never the request URL, which can hold the TMDb key.
    private void LogFetchFailure(string source, Exception ex) =>
        _logger.LogWarning("Could not fetch the {Source} chart: {Reason}", source, ex.Message);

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
        bool requireKindMatch = false)
    {
        var resolved = new List<ResolvedTop10Item>(Top10Size);
        var seenIds = new HashSet<Guid>();

        foreach (var entry in chart)
        {
            if (resolved.Count >= Top10Size) break;

            var match = FindBestMatch(entry, index, requireKindMatch);
            if (match is null || !seenIds.Add(match.Id)) continue;

            resolved.Add(new ResolvedTop10Item(match, entry.Rank, IsFallback: false));
        }

        // Backfill remaining slots ONLY if fewer than 10 U.S. chart items exist in the library
        if (resolved.Count < Top10Size && fallbackPool.Count > 0)
        {
            var fallbackSorted = fallbackPool
                .Where(i => !seenIds.Contains(i.Id))
                .OrderByDescending(i => (i.CommunityRating ?? 0f) * 1.4f + ((i.ProductionYear ?? 2000) >= DateTime.UtcNow.Year - 2 ? 1.2f : 0f))
                .ThenByDescending(i => i.DateCreated);

            foreach (var item in fallbackSorted)
            {
                if (resolved.Count >= Top10Size) break;
                seenIds.Add(item.Id);
                resolved.Add(new ResolvedTop10Item(item, UsChartRank: null, IsFallback: true));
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
            var filtered = requireKindMatch ? exactHits.Where(KindMatches).ToList() : exactHits;
            if (filtered.Count > 0) return PickClosestYear(filtered, entry.Year);
        }

        // 3. Loose title match (ignoring leading The/A/An)
        if (!string.IsNullOrEmpty(entry.LooseTitle) && index.ByLooseTitle.TryGetValue(entry.LooseTitle, out var looseHits))
        {
            var filtered = requireKindMatch ? looseHits.Where(KindMatches).ToList() : looseHits;
            if (filtered.Count > 0)
            {
                var best = PickClosestYear(filtered, entry.Year);
                if (!entry.Year.HasValue || !best.ProductionYear.HasValue || Math.Abs(best.ProductionYear.Value - entry.Year.Value) <= 3)
                {
                    return best;
                }
            }
        }

        return null;
    }

    // Callers only pass non-empty lists.
    private static BaseItem PickClosestYear(List<BaseItem> candidates, int? targetYear)
    {
        if (candidates.Count == 1 || !targetYear.HasValue) return candidates[0];
        return candidates
            .OrderBy(c => c.ProductionYear.HasValue ? Math.Abs(c.ProductionYear.Value - targetYear.Value) : 50)
            .ThenByDescending(c => c.CommunityRating ?? 0f)
            .First();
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

    // Year from the first four characters of a date such as "2024-05-01".
    private static int? ParseYearPrefix(string? date) =>
        date is { Length: >= 4 } && int.TryParse(date[..4], out var year) ? year : null;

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
