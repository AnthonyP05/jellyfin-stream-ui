using System.Collections.Concurrent;
using System.Net.Mime;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.StreamUI.Services;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.Plugin.StreamUI.Api;

/// <summary>
/// The Stream UI HTTP API under /StreamUI: embedded assets, public UI configuration, the full catalog with the
/// U.S. Top 10, trailers, next episode, watched shows and the parts of Continue Watching that Jellyfin has no route for. Live TV is in <see cref="LiveTvController"/>.
/// </summary>
[ApiController]
[Route("StreamUI")]
public class StreamUiController : ControllerBase
{
    private static readonly Regex YouTubeIdRegex = new(
        @"(?:youtube\.com/(?:watch\?(?:.*&)?v=|embed/|shorts/|v/)|youtu\.be/)([A-Za-z0-9_-]{11})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly ConcurrentDictionary<string, EmbeddedAsset> EmbeddedAssetCache = new(StringComparer.OrdinalIgnoreCase);

    private readonly IAuthorizationContext _authorizationContext;
    private readonly CatalogService _catalog;
    private readonly IDtoService _dtoService;
    private readonly ILibraryManager _libraryManager;
    private readonly NextUpService _nextUp;
    private readonly IUserManager _userManager;
    private readonly IUserDataManager _userDataManager;
    private readonly Top10Service _top10Service;
    private readonly WatchedShowsService _watchedShows;

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamUiController"/> class.
    /// </summary>
    public StreamUiController(
        IAuthorizationContext authorizationContext,
        CatalogService catalog,
        IDtoService dtoService,
        ILibraryManager libraryManager,
        NextUpService nextUp,
        IUserManager userManager,
        IUserDataManager userDataManager,
        Top10Service top10Service,
        WatchedShowsService watchedShows)
    {
        _authorizationContext = authorizationContext;
        _catalog = catalog;
        _dtoService = dtoService;
        _libraryManager = libraryManager;
        _nextUp = nextUp;
        _userManager = userManager;
        _userDataManager = userDataManager;
        _top10Service = top10Service;
        _watchedShows = watchedShows;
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

        var view = await _catalog.GetViewAsync(user, cancellationToken).ConfigureAwait(false);
        var watchedShows = _watchedShows.GetWatched(user, view.Snapshot.ShowOfEpisode);
        var dtoList = new List<object>(view.Items.Count);
        foreach (var meta in view.Items)
        {
            var userData = _catalog.GetUserData(user, meta.BaseItem);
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
                    Played = meta.BaseItem is Series show
                        ? watchedShows.Contains(show.GetPresentationUniqueKey())
                        : userData?.Played ?? false,
                    PlaybackPositionTicks = userData?.PlaybackPositionTicks ?? 0L
                }
            });
        }

        Response.Headers.CacheControl = "no-cache";

        return Ok(new
        {
            items = dtoList,
            top10 = _top10Service.ResolveForLibrary(view.BaseItems) is { } top10 ? FormatTop10Bundle(top10) : null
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
            SeriesPresentationUniqueKey = series.GetPresentationUniqueKey(), // the links behind AncestorIds can be missing
            IncludeItemTypes = [BaseItemKind.Episode],
            Recursive = true,
            IsVirtualItem = false
        })
        .OfType<Episode>()
        .Where(e => e.SeriesId == series.Id) // the same show in another library has the same key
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

    private Task<AuthorizationInfo> GetCallerAsync() => _authorizationContext.GetAuthorizationInfo(HttpContext);

    // Stands in for a missing episode number: 1 for the first episode of its season in the sorted list, and so on.
    private static int PositionInSeason(List<Episode> sortedEpisodes, int index)
    {
        var season = sortedEpisodes[index].ParentIndexNumber ?? 1;
        return sortedEpisodes.Take(index + 1).Count(e => (e.ParentIndexNumber ?? 1) == season);
    }

    /// <summary>
    /// Returns the next episode of each show the user is watching, for the first time or again, as Jellyfin's own
    /// <c>/Shows/NextUp</c> does for the first time only. Access is the same as for the catalog.
    /// </summary>
    [HttpGet("next-up/{userId:guid}")]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult> GetNextUp([FromRoute] Guid userId, [FromQuery] Guid? seriesId = null, [FromQuery] int limit = 24)
    {
        if (!CallerAccess.MayActFor(await GetCallerAsync().ConfigureAwait(false), userId))
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        if (_userManager.GetUserById(userId) is not { } user)
        {
            return NotFound();
        }

        var options = new DtoOptions(false)
        {
            Fields = [ItemFields.Overview, ItemFields.Genres, ItemFields.Tags, ItemFields.ChildCount, ItemFields.DateCreated]
        };
        var nextUp = _nextUp.GetNextUp(user, seriesId, Math.Clamp(limit, 1, 100), options);
        return Ok(new
        {
            Items = _dtoService.GetBaseItemDtos(nextUp.Episodes, options, user),
            nextUp.NewerThanHalfWatched
        });
    }

    /// <summary>
    /// Returns whether the user has watched all of a show. Access is the same as for the catalog.
    /// </summary>
    [HttpGet("watched/{userId:guid}/{seriesId:guid}")]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult> GetWatched([FromRoute] Guid userId, [FromRoute] Guid seriesId)
    {
        if (!CallerAccess.MayActFor(await GetCallerAsync().ConfigureAwait(false), userId))
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        if (_userManager.GetUserById(userId) is not { } user
            || _libraryManager.GetItemById<BaseItem>(seriesId, user) is not Series show)
        {
            return NotFound();
        }

        return Ok(new { Played = _watchedShows.IsWatched(user, show) });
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
                SeriesPresentationUniqueKey = series.GetPresentationUniqueKey(),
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
}
