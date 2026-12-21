using System.Collections.Concurrent;
using System.Net.Mime;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.StreamUI.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.Plugin.StreamUI.Api;

/// <summary>
/// The Stream UI HTTP API under /StreamUI: embedded assets, public UI configuration, the full catalog with the
/// U.S. Top 10, trailers, next episode and Continue Watching removal. Live TV is in <see cref="LiveTvController"/>.
/// </summary>
[ApiController]
[Route("StreamUI")]
public class StreamUiController : ControllerBase
{
    private static readonly Regex YouTubeIdRegex = new(
        @"(?:youtube\.com/(?:watch\?(?:.*&)?v=|embed/|shorts/|v/)|youtu\.be/)([A-Za-z0-9_-]{11})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly ConcurrentDictionary<string, EmbeddedAsset> EmbeddedAssetCache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly object CatalogCacheLock = new();
    private static DateTime _catalogMetaCachedAt = DateTime.MinValue;
    private static List<CachedItemMeta> _catalogMetaCache = [];
    private static List<BaseItem> _catalogBaseItemsCache = [];

    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IUserDataManager _userDataManager;
    private readonly Top10Service _top10Service;
    private readonly IAuthorizationContext _authorizationContext;

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamUiController"/> class.
    /// </summary>
    public StreamUiController(
        ILibraryManager libraryManager,
        IUserManager userManager,
        IUserDataManager userDataManager,
        Top10Service top10Service,
        IAuthorizationContext authorizationContext)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _userDataManager = userDataManager;
        _top10Service = top10Service;
        _authorizationContext = authorizationContext;
    }

    /// <summary>
    /// Returns public UI configuration consumed by the frontend script.
    /// </summary>
    [HttpGet("config")]
    [AllowAnonymous]
    public ActionResult GetConfig()
    {
        var cfg = Plugin.Config;
        Response.Headers.CacheControl = "no-cache";
        return Ok(new
        {
            enabled = cfg.Enabled,
            brandName = string.IsNullOrWhiteSpace(cfg.BrandName) ? "STREAMUI" : cfg.BrandName.Trim(),
            logoUrl = cfg.LogoUrl ?? string.Empty,
            accentColor = string.IsNullOrWhiteSpace(cfg.AccentColor) ? "#E50914" : cfg.AccentColor.Trim(),
            enableHeroTrailers = cfg.EnableHeroTrailers,
            enableHoverTrailers = cfg.EnableHoverTrailers,
            heroTrailerDelayMs = Math.Clamp(cfg.HeroTrailerDelayMs, 400, 15000),
            autoMuteTrailers = cfg.AutoMuteTrailers,
            showTop10Row = cfg.ShowTop10Row,
            showMatchScore = cfg.ShowMatchScore,
            showRatings = cfg.ShowRatings,
            allowClassicToggle = cfg.AllowClassicToggle,
            enableLiveTvMode = cfg.EnableLiveTvMode,
            defaultMaxStreamingBitrate = Math.Max(0, cfg.DefaultMaxStreamingBitrate)
        });
    }

    /// <summary>
    /// Returns the user's entire Movie &amp; Series catalog with exact non-Special
    /// season/episode counts, true resolution/HDR/audio badges, native user Favorite/Likes/Played state,
    /// and the resolved live U.S. Top 10 matched in rank order against the user's library.
    /// Users get their own catalog; administrators and API keys may ask for anyone's.
    /// </summary>
    [HttpGet("catalog/{userId:guid}")]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult> GetFullCatalog([FromRoute] Guid userId, CancellationToken cancellationToken)
    {
        if (!CallerAccess.MayActFor(await GetCallerAsync().ConfigureAwait(false), userId))
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        var user = _userManager.GetUserById(userId);
        if (user is null)
        {
            return NotFound();
        }

        var (cachedMeta, baseItems) = GetOrBuildCatalogMetaCache();
        var allowedIds = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series],
            Recursive = true,
            IsVirtualItem = false
        }).Select(i => i.Id).ToHashSet();

        var allowedBaseItems = baseItems.Where(b => allowedIds.Contains(b.Id)).ToList();
        var top10Task = _top10Service.ResolveForLibraryAsync(allowedBaseItems, cancellationToken);

        var dtoList = new List<object>(allowedBaseItems.Count);
        foreach (var meta in cachedMeta)
        {
            if (!allowedIds.Contains(meta.BaseItem.Id)) continue;
            var userData = _userDataManager.GetUserData(user, meta.BaseItem);
            dtoList.Add(new
            {
                meta.Id,
                meta.Name,
                meta.Type,
                meta.Overview,
                meta.Genres,
                meta.Tags,
                meta.Studios,
                meta.OfficialRating,
                meta.CommunityRating,
                meta.CriticRating,
                meta.ProductionYear,
                meta.EndYear,
                meta.Status,
                meta.RunTimeTicks,
                meta.SeasonCount,
                meta.EpisodeCount,
                meta.Resolution,
                meta.IsHdr,
                meta.AudioBadge,
                meta.DateCreated,
                meta.ImageTags,
                meta.BackdropImageTags,
                meta.LocalTrailerCount,
                meta.RemoteTrailerCount,
                UserData = new
                {
                    IsFavorite = userData?.IsFavorite ?? false,
                    Likes = userData?.Likes,
                    Played = userData?.Played ?? false,
                    PlaybackPositionTicks = userData?.PlaybackPositionTicks ?? 0L
                }
            });
        }

        var top10 = await top10Task.ConfigureAwait(false);
        Response.Headers.CacheControl = "no-cache";

        return Ok(new
        {
            items = dtoList,
            top10 = FormatTop10Bundle(top10)
        });
    }

    private static object FormatTop10Bundle(Top10Service.Top10Bundle bundle)
    {
        static IEnumerable<object> MapEntries(List<Top10Service.ResolvedTop10Item> list) =>
            list.Select(x => (object)new
            {
                itemId = x.Item.Id.ToString("N"),
                usChartRank = x.UsChartRank,
                isFallback = x.IsFallback
            });

        return new
        {
            all = MapEntries(bundle.All),
            movies = MapEntries(bundle.Movies),
            shows = MapEntries(bundle.Shows)
        };
    }

    private (List<CachedItemMeta> Meta, List<BaseItem> BaseItems) GetOrBuildCatalogMetaCache()
    {
        lock (CatalogCacheLock)
        {
            if ((DateTime.UtcNow - _catalogMetaCachedAt) < TimeSpan.FromMinutes(5) && _catalogMetaCache.Count > 0)
            {
                return (_catalogMetaCache, _catalogBaseItemsCache);
            }

            var allItems = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series],
                Recursive = true,
                IsVirtualItem = false
            }).OrderByDescending(i => i.DateCreated).ToList();

            var episodes = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = [BaseItemKind.Episode],
                Recursive = true,
                IsVirtualItem = false
            }).OfType<Episode>().Where(e => e.SeriesId != Guid.Empty && (e.ParentIndexNumber ?? 1) > 0);

            var epMap = new Dictionary<Guid, (HashSet<int> Seasons, int EpCount, Episode SampleEp)>();
            foreach (var ep in episodes)
            {
                var seasonNum = ep.ParentIndexNumber ?? 1;
                if (!epMap.TryGetValue(ep.SeriesId, out var acc))
                {
                    acc = ([seasonNum], 1, ep);
                }
                else
                {
                    acc.Seasons.Add(seasonNum);
                    acc.EpCount++;
                }
                epMap[ep.SeriesId] = acc;
            }

            var seriesStats = new Dictionary<Guid, SeriesMediaStats>(epMap.Count);
            foreach (var (seriesId, acc) in epMap)
            {
                var (res, hdr, aud) = InspectMediaStreams(acc.SampleEp.GetMediaStreams());
                seriesStats[seriesId] = new SeriesMediaStats(acc.Seasons.Count, acc.EpCount, res, hdr, aud);
            }

            var metaList = new List<CachedItemMeta>(allItems.Count);
            foreach (var item in allItems)
            {
                metaList.Add(BuildCachedItemMeta(item, seriesStats));
            }

            _catalogMetaCache = metaList;
            _catalogBaseItemsCache = allItems;
            _catalogMetaCachedAt = DateTime.UtcNow;
            return (_catalogMetaCache, _catalogBaseItemsCache);
        }
    }

    private static CachedItemMeta BuildCachedItemMeta(BaseItem item, Dictionary<Guid, SeriesMediaStats> seriesStats)
    {
        // Empty values stay null so the serializer omits them from the catalog JSON.
        var type = "Movie";
        int? seasonCount = null;
        int? episodeCount = null;
        string? resolution = null;
        bool isHdr = false;
        string? audioBadge = null;
        int? endYear = item.EndDate?.Year;
        string? status = null;

        if (item is Series series)
        {
            type = "Series";
            status = series.Status?.ToString();
            if (seriesStats.TryGetValue(series.Id, out var st))
            {
                seasonCount = st.SeasonCount;
                episodeCount = st.EpisodeCount;
                resolution = st.Resolution;
                isHdr = st.IsHdr;
                audioBadge = st.AudioBadge;
            }
        }
        else
        {
            (resolution, isHdr, audioBadge) = InspectMediaStreams(item.GetMediaStreams());
        }

        var imageTags = new Dictionary<string, string>(StringComparer.Ordinal);
        AddImageTag(imageTags, item, ImageType.Primary, "Primary");
        AddImageTag(imageTags, item, ImageType.Thumb, "Thumb");
        AddImageTag(imageTags, item, ImageType.Logo, "Logo");

        var backdropTags = new List<string>(1);
        if (ImageTagOf(item, ImageType.Backdrop) is { } backdropTag)
        {
            backdropTags.Add(backdropTag);
        }

        var overview = item.Overview ?? string.Empty;
        if (overview.Length > 340)
        {
            overview = overview[..337].TrimEnd() + "...";
        }

        var localTrailerCount = item.GetExtras([ExtraType.Trailer]).Count();
        int? remoteTrailerCount = item.RemoteTrailers is { Count: > 0 } remoteTrailers ? remoteTrailers.Count : null;

        return new CachedItemMeta(
            item,
            item.Id.ToString("N"),
            item.Name ?? string.Empty,
            type,
            overview,
            item.Genres ?? [],
            item.Tags ?? [],
            (item.Studios ?? []).Select(s => (object)new { Name = s }).ToArray(),
            item.OfficialRating ?? string.Empty,
            item.CommunityRating,
            item.CriticRating,
            item.ProductionYear,
            endYear,
            status,
            item.RunTimeTicks,
            seasonCount,
            episodeCount,
            resolution,
            isHdr ? true : null,
            audioBadge,
            item.DateCreated,
            imageTags,
            backdropTags,
            localTrailerCount > 0 ? localTrailerCount : null,
            remoteTrailerCount);
    }

    private sealed record CachedItemMeta(
        BaseItem BaseItem,
        string Id,
        string Name,
        string Type,
        string Overview,
        string[] Genres,
        string[] Tags,
        object[] Studios,
        string OfficialRating,
        float? CommunityRating,
        float? CriticRating,
        int? ProductionYear,
        int? EndYear,
        string? Status,
        long? RunTimeTicks,
        int? SeasonCount,
        int? EpisodeCount,
        string? Resolution,
        bool? IsHdr,
        string? AudioBadge,
        DateTime DateCreated,
        Dictionary<string, string> ImageTags,
        List<string> BackdropImageTags,
        int? LocalTrailerCount,
        int? RemoteTrailerCount);

    private static void AddImageTag(Dictionary<string, string> dict, BaseItem item, ImageType type, string key)
    {
        if (ImageTagOf(item, type) is { } tag)
        {
            dict[key] = tag;
        }
    }

    // Pseudo image tag: hex ticks of the first image's DateModified, "1" when its info is missing, null when there is no image.
    private static string? ImageTagOf(BaseItem item, ImageType type)
    {
        if (!item.HasImage(type)) return null;
        var info = item.GetImageInfo(type, 0);
        return info is not null ? info.DateModified.Ticks.ToString("x") : "1";
    }

    private static (string? Resolution, bool IsHdr, string? AudioBadge) InspectMediaStreams(IReadOnlyList<MediaStream>? streams)
    {
        if (streams is null || streams.Count == 0)
        {
            return (null, false, null);
        }

        string? resolution = null;
        bool isHdr = false;
        string? audioBadge = null;

        var video = streams.FirstOrDefault(s => s.Type == MediaStreamType.Video);
        if (video is not null)
        {
            var w = video.Width ?? 0;
            var h = video.Height ?? 0;
            if (w >= 3800 || h >= 2100) resolution = "4K";
            else if (w >= 1200 || h >= 700) resolution = "HD";
            else if (w > 0 || h > 0) resolution = "SD";

            isHdr = video.VideoRange is not (VideoRange.SDR or VideoRange.Unknown);
        }

        var audio = streams.Where(s => s.Type == MediaStreamType.Audio)
            .OrderByDescending(s => s.Channels ?? 0)
            .FirstOrDefault();
        if (audio is not null)
        {
            var ch = audio.Channels ?? 0;
            var title = (audio.DisplayTitle ?? audio.Title ?? string.Empty).ToLowerInvariant();
            if (title.Contains("atmos")) audioBadge = "Atmos";
            else if (ch >= 8) audioBadge = "7.1";
            else if (ch >= 6) audioBadge = "5.1";
        }

        return (resolution, isHdr, audioBadge);
    }

    private sealed record SeriesMediaStats(int SeasonCount, int EpisodeCount, string? Resolution, bool IsHdr, string? AudioBadge);

    /// <summary>
    /// Serves embedded CSS and JS assets from the plugin assembly.
    /// </summary>
    [HttpGet("assets/{fileName}")]
    [AllowAnonymous]
    public ActionResult GetAsset([FromRoute] string fileName)
    {
        var (resourceName, contentType) = fileName.ToLowerInvariant() switch
        {
            "stream-ui.css" => ("Jellyfin.Plugin.StreamUI.Web.stream-ui.css", "text/css; charset=utf-8"),
            "stream-ui.js" => ("Jellyfin.Plugin.StreamUI.Web.stream-ui.js", "application/javascript; charset=utf-8"),
            "sat-tv.js" => ("Jellyfin.Plugin.StreamUI.Web.sat-tv.js", "application/javascript; charset=utf-8"),
            "hls.light.min.js" => ("Jellyfin.Plugin.StreamUI.Web.hls.light.min.js", "application/javascript; charset=utf-8"),
            _ => (string.Empty, string.Empty)
        };

        if (string.IsNullOrEmpty(resourceName))
        {
            return NotFound();
        }

        var asset = EmbeddedAssetCache.GetOrAdd(resourceName, static key =>
        {
            using var stream = typeof(Plugin).Assembly.GetManifestResourceStream(key);
            if (stream is null) return new EmbeddedAsset([], EntityTagHeaderValue.Any);
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            var bytes = ms.ToArray();

            // Strong validator from the content hash, so a revalidation after max-age can be answered with 304
            return new EmbeddedAsset(bytes, new EntityTagHeaderValue($"\"{Convert.ToHexStringLower(SHA256.HashData(bytes))}\""));
        });

        if (asset.Bytes.Length == 0)
        {
            return NotFound();
        }

        // The injected tags request the CSS and the two plugin scripts with ?v={version}; hls.light.min.js is
        // requested without it. After max-age the ETag lets the browser revalidate instead of downloading again.
        Response.Headers.CacheControl = "public, max-age=3600";
        return File(asset.Bytes, contentType, lastModified: null, entityTag: asset.ETag);
    }

    private sealed record EmbeddedAsset(byte[] Bytes, EntityTagHeaderValue ETag);

    /// <summary>
    /// Resolves local and remote trailers for a library item according to the configured TrailerSourceMode.
    /// </summary>
    [HttpGet("trailers/{itemId:guid}")]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult> GetTrailers([FromRoute] Guid itemId)
    {
        if (!CallerAccess.TryGetItemScope(await GetCallerAsync().ConfigureAwait(false), out var user)
            || _libraryManager.GetItemById<BaseItem>(itemId, user) is not { } item)
        {
            return NotFound();
        }

        var mode = Plugin.Config.TrailerSourceMode ?? "Auto";
        var allowLocal = !string.Equals(mode, "RemoteOnly", StringComparison.OrdinalIgnoreCase);
        var allowRemote = !string.Equals(mode, "LocalOnly", StringComparison.OrdinalIgnoreCase);

        var trailers = new List<object>();

        if (allowLocal)
        {
            var localTrailers = item.GetExtras([ExtraType.Trailer], user);
            foreach (var trailerItem in localTrailers)
            {
                if (trailerItem is null)
                {
                    continue;
                }

                trailers.Add(new
                {
                    source = "local",
                    itemId = trailerItem.Id.ToString("N"),
                    name = string.IsNullOrWhiteSpace(trailerItem.Name) ? $"{item.Name} - Trailer" : trailerItem.Name
                });
            }
        }

        if (allowRemote && item.RemoteTrailers is { Count: > 0 })
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var remote in item.RemoteTrailers)
            {
                if (string.IsNullOrWhiteSpace(remote.Url))
                {
                    continue;
                }

                var match = YouTubeIdRegex.Match(remote.Url);
                if (!match.Success)
                {
                    continue;
                }

                var videoId = match.Groups[1].Value;
                if (!seen.Add(videoId))
                {
                    continue;
                }

                trailers.Add(new
                {
                    source = "youtube",
                    videoId,
                    name = string.IsNullOrWhiteSpace(remote.Name) ? $"{item.Name} - Official Trailer" : remote.Name
                });
            }
        }

        return Ok(new { trailers });
    }

    /// <summary>
    /// Resolves the next episode the caller can see, across season boundaries, for seamless auto-advance.
    /// </summary>
    [HttpGet("next-episode/{episodeId:guid}")]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult> GetNextEpisode([FromRoute] Guid episodeId)
    {
        if (!CallerAccess.TryGetItemScope(await GetCallerAsync().ConfigureAwait(false), out var user)
            || _libraryManager.GetItemById<BaseItem>(episodeId, user) is not { } item)
        {
            return NotFound();
        }

        // Movies and other videos are asked about too; they never have a next episode.
        if (item is not Episode current || current.SeriesId == Guid.Empty)
        {
            return Ok(new { hasNext = false });
        }

        var series = _libraryManager.GetItemById(current.SeriesId) as Series;
        if (series is null)
        {
            return Ok(new { hasNext = false });
        }

        var allEpisodes = _libraryManager.GetItemList(new InternalItemsQuery
        {
            AncestorIds = [series.Id],
            IncludeItemTypes = [BaseItemKind.Episode],
            Recursive = true,
            IsVirtualItem = false
        })
        .OfType<Episode>()
        .Where(e => (e.ParentIndexNumber ?? 1) > 0) // exclude Specials (Season 0) from normal binge flow
        .OrderBy(e => e.ParentIndexNumber ?? 1)
        .ThenBy(e => e.IndexNumber ?? 0)
        .ToList();

        // Specials are not in the list, so nothing follows them.
        var idx = allEpisodes.FindIndex(e => e.Id == current.Id);
        var nextIdx = idx < 0 ? -1 : allEpisodes.FindIndex(idx + 1, e => user is null || e.IsVisibleStandalone(user));
        if (nextIdx < 0)
        {
            return Ok(new { hasNext = false });
        }

        var next = allEpisodes[nextIdx];
        return Ok(new
        {
            hasNext = true,
            id = next.Id.ToString("N"),
            name = next.Name,
            seriesId = series.Id.ToString("N"),
            seriesName = series.Name,
            seasonNumber = next.ParentIndexNumber ?? 1,
            episodeNumber = next.IndexNumber ?? PositionInSeason(allEpisodes, nextIdx),
            overview = next.Overview ?? string.Empty,
            hasPrimaryImage = next.HasImage(ImageType.Primary)
        });
    }

    // Stands in for a missing episode number: 1 for the first episode of its season in the sorted list, and so on.
    private static int PositionInSeason(List<Episode> sortedEpisodes, int index)
    {
        var season = sortedEpisodes[index].ParentIndexNumber ?? 1;
        return sortedEpisodes.Take(index + 1).Count(e => (e.ParentIndexNumber ?? 1) == season);
    }

    /// <summary>
    /// Cleanly removes an item (or in-progress episode of a series) from the user's Continue Watching row.
    /// </summary>
    [HttpDelete("continue-watching/{userId:guid}/{itemId:guid}")]
    [Authorize]
    public async Task<ActionResult> RemoveFromContinueWatching([FromRoute] Guid userId, [FromRoute] Guid itemId)
    {
        if (!CallerAccess.MayActFor(await GetCallerAsync().ConfigureAwait(false), userId))
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        if (_userManager.GetUserById(userId) is not { } user
            || _libraryManager.GetItemById<BaseItem>(itemId, user) is not { } item)
        {
            return NotFound();
        }

        void ClearItemProgress(BaseItem target)
        {
            var data = _userDataManager.GetUserData(user, target);
            if (data is null)
            {
                return;
            }

            if (data.PlaybackPositionTicks > 0)
            {
                data.PlaybackPositionTicks = 0;
                _userDataManager.SaveUserData(user, target, data, UserDataSaveReason.UpdateUserData, CancellationToken.None);
            }
        }

        ClearItemProgress(item);

        if (item is Series series)
        {
            var episodes = _libraryManager.GetItemList(new InternalItemsQuery
            {
                AncestorIds = [series.Id],
                IncludeItemTypes = [BaseItemKind.Episode],
                Recursive = true
            });

            foreach (var ep in episodes)
            {
                ClearItemProgress(ep);
            }
        }

        return NoContent();
    }

    private Task<AuthorizationInfo> GetCallerAsync() => _authorizationContext.GetAuthorizationInfo(HttpContext);
}
