using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Mime;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.StreamUI.Configuration;
using Jellyfin.Plugin.StreamUI.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.StreamUI.Api;

/// <summary>
/// Serves Stream UI static assets, configuration, smart trailer resolution,
/// Continue Watching management, and seamless Next Episode discovery endpoints.
/// </summary>
[ApiController]
[Route("StreamUI")]
public class StreamUiController : ControllerBase
{
    private static readonly Regex YouTubeIdRegex = new(
        @"(?:youtube\.com/(?:watch\?(?:.*&)?v=|embed/|shorts/|v/)|youtu\.be/)([A-Za-z0-9_-]{11})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly byte[] CommercialSigningKey = RandomNumberGenerator.GetBytes(32);
    private static readonly ConcurrentDictionary<string, byte[]> EmbeddedAssetCache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly object CatalogCacheLock = new();
    private static DateTime _catalogMetaCachedAt = DateTime.MinValue;
    private static List<CachedItemMeta> _catalogMetaCache = [];
    private static List<BaseItem> _catalogBaseItemsCache = [];

    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IUserDataManager _userDataManager;
    private readonly BroadcastScheduleService _broadcastSchedule;
    private readonly LiveChannelStreamService _liveStreams;
    private readonly Top10Service _top10Service;

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamUiController"/> class.
    /// </summary>
    public StreamUiController(
        ILibraryManager libraryManager,
        IUserManager userManager,
        IUserDataManager userDataManager,
        BroadcastScheduleService broadcastSchedule,
        LiveChannelStreamService liveStreams,
        Top10Service top10Service)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _userDataManager = userDataManager;
        _broadcastSchedule = broadcastSchedule;
        _liveStreams = liveStreams;
        _top10Service = top10Service;
    }

    /// <summary>
    /// Health check endpoint to verify plugin installation.
    /// </summary>
    [HttpGet("health")]
    [AllowAnonymous]
    public ActionResult GetHealth()
    {
        var cfg = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        return Ok(new
        {
            status = "ok",
            plugin = Plugin.Instance?.Name ?? "Stream UI",
            version = typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "1.0.0",
            enabled = cfg.Enabled
        });
    }

    /// <summary>
    /// Returns public UI configuration consumed by the frontend script.
    /// </summary>
    [HttpGet("config")]
    [AllowAnonymous]
    public ActionResult GetConfig()
    {
        var cfg = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        Response.Headers.CacheControl = "no-cache";
        return Ok(new
        {
            enabled = cfg.Enabled,
            brandName = string.IsNullOrWhiteSpace(cfg.BrandName) ? "STREAMUI" : cfg.BrandName.Trim(),
            logoUrl = cfg.LogoUrl ?? string.Empty,
            accentColor = string.IsNullOrWhiteSpace(cfg.AccentColor) ? "#E50914" : cfg.AccentColor.Trim(),
            trailerSourceMode = string.IsNullOrWhiteSpace(cfg.TrailerSourceMode) ? "Auto" : cfg.TrailerSourceMode,
            enableHeroTrailers = cfg.EnableHeroTrailers,
            enableHoverTrailers = cfg.EnableHoverTrailers,
            heroTrailerDelayMs = Math.Clamp(cfg.HeroTrailerDelayMs, 400, 15000),
            autoMuteTrailers = cfg.AutoMuteTrailers,
            showTop10Row = cfg.ShowTop10Row,
            showMatchScore = cfg.ShowMatchScore,
            showRatings = cfg.ShowRatings,
            allowClassicToggle = cfg.AllowClassicToggle,
            enableLiveTvMode = cfg.EnableLiveTvMode,
            enableCommercialBreaks = cfg.EnableCommercialBreaks,
            enableSeasonalProgramming = cfg.EnableSeasonalProgramming,
            pluginVersion = typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "1.5.0"
        });
    }

    /// <summary>
    /// Returns the user's entire Movie &amp; Series catalog (no 350-item cap) with exact non-Special
    /// season/episode counts, true resolution/HDR/audio badges, native user Favorite/Likes/Played state,
    /// and the resolved live U.S. Top 10 matched in rank order against the user's library.
    /// </summary>
    [HttpGet("catalog/{userId:guid}")]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult> GetFullCatalog([FromRoute] Guid userId, CancellationToken cancellationToken)
    {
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
                meta.ChildCount,
                meta.Resolution,
                meta.IsHdr,
                meta.AudioBadge,
                meta.DateCreated,
                meta.ImageTags,
                meta.BackdropImageTags,
                meta.LocalTrailerCount,
                meta.RemoteTrailers,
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
            totalCount = dtoList.Count,
            items = dtoList,
            top10 = FormatTop10Bundle(top10)
        });
    }

    /// <summary>
    /// Returns live U.S. Top 10 rankings (All, Movies, TV Shows) resolved in strict rank order
    /// against the user's entire Jellyfin library (skipping unavailable titles and pulling the next in line).
    /// </summary>
    [HttpGet("top10/{userId:guid}")]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult> GetUsTop10([FromRoute] Guid userId, CancellationToken cancellationToken)
    {
        var user = _userManager.GetUserById(userId);
        if (user is null)
        {
            return NotFound();
        }

        var items = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series],
            Recursive = true,
            IsVirtualItem = false
        });

        var bundle = await _top10Service.ResolveForLibraryAsync(items, cancellationToken).ConfigureAwait(false);
        Response.Headers.CacheControl = "no-cache";
        return Ok(FormatTop10Bundle(bundle));
    }

    private static object FormatTop10Bundle(Top10Service.Top10Bundle bundle)
    {
        static List<object> MapEntries(List<Top10Service.ResolvedTop10Item> list) =>
            list.Select(x => (object)new
            {
                itemId = x.Item.Id.ToString("N"),
                name = x.Item.Name ?? string.Empty,
                type = x.Item is Series ? "Series" : "Movie",
                year = x.Item.ProductionYear,
                displayRank = x.DisplayRank,
                usChartRank = x.UsChartRank,
                source = x.Source,
                isFallback = x.IsFallback
            }).ToList();

        return new
        {
            source = bundle.Source,
            updatedUtc = bundle.UpdatedUtc?.ToString("O"),
            usMoviesChartSize = bundle.UsMoviesChartSize,
            usTvChartSize = bundle.UsTvChartSize,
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

            var epMap = new Dictionary<Guid, (HashSet<int> Seasons, int EpCount, Episode? SampleEp)>();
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
                var (res, hdr, aud) = acc.SampleEp is not null
                    ? InspectMediaStreams(acc.SampleEp.GetMediaStreams())
                    : (string.Empty, false, string.Empty);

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
        var isSeries = item is Series;

        int? seasonCount = null;
        int? episodeCount = null;
        string resolution = string.Empty;
        bool isHdr = false;
        string audioBadge = string.Empty;
        int? endYear = item.EndDate?.Year;
        string status = string.Empty;

        if (item is Series series)
        {
            status = series.Status?.ToString() ?? string.Empty;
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
        if (item.HasImage(ImageType.Backdrop))
        {
            var bInfo = item.GetImageInfo(ImageType.Backdrop, 0);
            backdropTags.Add(bInfo is not null ? bInfo.DateModified.Ticks.ToString("x") : "1");
        }

        var overview = item.Overview ?? string.Empty;
        if (overview.Length > 340)
        {
            overview = overview[..337].TrimEnd() + "...";
        }

        var localTrailers = item.GetExtras([ExtraType.Trailer]);
        var hasRemoteTrailer = item.RemoteTrailers is { Count: > 0 };

        return new CachedItemMeta(
            item,
            item.Id.ToString("N"),
            item.Name ?? string.Empty,
            isSeries ? "Series" : "Movie",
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
            seasonCount,
            resolution,
            isHdr,
            audioBadge,
            item.DateCreated,
            imageTags,
            backdropTags,
            localTrailers.Count(),
            hasRemoteTrailer ? new object[] { new { Url = item.RemoteTrailers[0].Url } } : Array.Empty<object>());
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
        string Status,
        long? RunTimeTicks,
        int? SeasonCount,
        int? EpisodeCount,
        int? ChildCount,
        string Resolution,
        bool IsHdr,
        string AudioBadge,
        DateTime DateCreated,
        Dictionary<string, string> ImageTags,
        List<string> BackdropImageTags,
        int LocalTrailerCount,
        object[] RemoteTrailers);

    private static void AddImageTag(Dictionary<string, string> dict, BaseItem item, ImageType type, string key)
    {
        if (!item.HasImage(type)) return;
        var info = item.GetImageInfo(type, 0);
        dict[key] = info is not null ? info.DateModified.Ticks.ToString("x") : "1";
    }

    private static (string Resolution, bool IsHdr, string AudioBadge) InspectMediaStreams(IReadOnlyList<MediaStream>? streams)
    {
        if (streams is null || streams.Count == 0)
        {
            return (string.Empty, false, string.Empty);
        }

        string resolution = string.Empty;
        bool isHdr = false;
        string audioBadge = string.Empty;

        var video = streams.FirstOrDefault(s => s.Type == MediaStreamType.Video);
        if (video is not null)
        {
            var w = video.Width ?? 0;
            var h = video.Height ?? 0;
            if (w >= 3800 || h >= 2100) resolution = "4K";
            else if (w >= 1200 || h >= 700) resolution = "HD";
            else if (w > 0 || h > 0) resolution = "SD";

            var range = video.VideoRange.ToString();
            if (!string.IsNullOrEmpty(range) && !range.Equals("SDR", StringComparison.OrdinalIgnoreCase) && !range.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
            {
                isHdr = true;
            }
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

    private sealed record SeriesMediaStats(int SeasonCount, int EpisodeCount, string Resolution, bool IsHdr, string AudioBadge);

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

        var bytes = EmbeddedAssetCache.GetOrAdd(resourceName, static key =>
        {
            using var stream = typeof(Plugin).Assembly.GetManifestResourceStream(key);
            if (stream is null) return [];
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return ms.ToArray();
        });

        if (bytes.Length == 0)
        {
            return NotFound();
        }

        // Assets are version-busted via ?v={version} in index.html so browser caching is safe and fast
        Response.Headers.CacheControl = "public, max-age=3600";
        return File(bytes, contentType);
    }

    /// <summary>
    /// Resolves local and remote trailers for a library item according to the configured TrailerSourceMode.
    /// </summary>
    [HttpGet("trailers/{itemId:guid}")]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult GetTrailers([FromRoute] Guid itemId)
    {
        var item = _libraryManager.GetItemById(itemId);
        if (item is null)
        {
            return NotFound();
        }

        var cfg = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var mode = cfg.TrailerSourceMode ?? "Auto";
        var allowLocal = !string.Equals(mode, "RemoteOnly", StringComparison.OrdinalIgnoreCase);
        var allowRemote = !string.Equals(mode, "LocalOnly", StringComparison.OrdinalIgnoreCase);

        var trailers = new List<object>();

        if (allowLocal)
        {
            var localTrailers = item.GetExtras([ExtraType.Trailer]);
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
                    name = string.IsNullOrWhiteSpace(trailerItem.Name) ? $"{item.Name} - Trailer" : trailerItem.Name,
                    runTimeTicks = trailerItem.RunTimeTicks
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
                    name = string.IsNullOrWhiteSpace(remote.Name) ? $"{item.Name} - Official Trailer" : remote.Name,
                    url = remote.Url
                });
            }
        }

        return Ok(new
        {
            itemId = item.Id.ToString("N"),
            mode,
            primary = trailers.FirstOrDefault(),
            trailers
        });
    }

    /// <summary>
    /// Resolves the next episode across season boundaries for seamless auto-advance.
    /// </summary>
    [HttpGet("next-episode/{episodeId:guid}")]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult GetNextEpisode([FromRoute] Guid episodeId)
    {
        var current = _libraryManager.GetItemById(episodeId) as Episode;
        if (current is null || current.SeriesId == Guid.Empty)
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

        var idx = allEpisodes.FindIndex(e => e.Id == current.Id);
        if (idx < 0 || idx + 1 >= allEpisodes.Count)
        {
            return Ok(new { hasNext = false });
        }

        var next = allEpisodes[idx + 1];
        return Ok(new
        {
            hasNext = true,
            id = next.Id.ToString("N"),
            name = next.Name,
            seriesId = series.Id.ToString("N"),
            seriesName = series.Name,
            seasonNumber = next.ParentIndexNumber ?? 1,
            episodeNumber = next.IndexNumber ?? (idx + 2),
            overview = next.Overview ?? string.Empty,
            runTimeTicks = next.RunTimeTicks,
            hasPrimaryImage = next.HasImage(ImageType.Primary),
            hasSeriesBackdrop = series.HasImage(ImageType.Backdrop)
        });
    }

    /// <summary>
    /// Cleanly removes an item (or in-progress episode of a series) from the user's Continue Watching row.
    /// </summary>
    [HttpDelete("continue-watching/{userId:guid}/{itemId:guid}")]
    [Authorize]
    public ActionResult RemoveFromContinueWatching([FromRoute] Guid userId, [FromRoute] Guid itemId)
    {
        var user = _userManager.GetUserById(userId);
        var item = _libraryManager.GetItemById(itemId);
        if (user is null || item is null)
        {
            return NotFound();
        }

        var cleared = 0;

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
                cleared++;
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

        return Ok(new { removed = true, cleared });
    }

    /// <summary>
    /// Returns the 2012-2016 Satellite EPG guide grid for all virtual broadcast channels.
    /// </summary>
    [HttpGet("tv/guide")]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult GetTvGuide([FromQuery] int hours = 4, [FromQuery] bool? commercials = null)
    {
        Response.Headers.CacheControl = "no-cache";
        return Ok(_broadcastSchedule.GetGuideResponse(DateTime.UtcNow, hours, commercials));
    }

    /// <summary>
    /// Tunes into a virtual broadcast channel at its exact real-time playback offset or commercial break.
    /// </summary>
    [HttpGet("tv/tune/{channelId}")]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult TuneTvChannel([FromRoute] string channelId, [FromQuery] bool? commercials = null)
    {
        Response.Headers.CacheControl = "no-cache";
        var result = _broadcastSchedule.TuneChannel(
            channelId,
            DateTime.UtcNow,
            CreateCommercialSignature,
            commercials,
            (resolvedChannelId, commEnabled, segKey) =>
            {
                var (exp, sig) = CreateStreamSignature(resolvedChannelId, commEnabled);
                var cFlag = commEnabled ? "1" : "0";
                var url = $"/StreamUI/tv/stream/{Uri.EscapeDataString(resolvedChannelId)}/live.m3u8?c={cFlag}&seg={Uri.EscapeDataString(segKey)}&exp={exp}&sig={Uri.EscapeDataString(sig)}";
                var activeBase = _liveStreams.GetActiveSessionBaseOffset(resolvedChannelId, commEnabled, segKey);
                return (url, activeBase);
            });
        if (result is null)
        {
            return NotFound();
        }

        return Ok(result);
    }

    /// <summary>
    /// Serves a wall-clock-synchronized shared HLS playlist (.m3u8) for a Live TV channel
    /// with server-side broadcast audio equalization baked in.
    /// </summary>
    [HttpGet("tv/stream/{channelId}/live.m3u8")]
    [AllowAnonymous]
    public async Task<ActionResult> GetSharedLivePlaylist(
        [FromRoute] string channelId,
        [FromQuery] int c = 1,
        [FromQuery] string? seg = null,
        [FromQuery] long exp = 0,
        [FromQuery] string sig = "",
        CancellationToken cancellationToken = default)
    {
        var commercialsEnabled = c != 0;
        if (!VerifyStreamSignature(channelId, commercialsEnabled, exp, sig))
        {
            return Unauthorized();
        }

        var querySuffix = $"?c={(commercialsEnabled ? "1" : "0")}&exp={exp}&sig={Uri.EscapeDataString(sig)}";
        string? playlist;
        double baseOffsetSec;
        try
        {
            (playlist, baseOffsetSec) = await _liveStreams
                .GetLivePlaylistAsync(channelId, commercialsEnabled, seg, querySuffix, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new EmptyResult();
        }

        if (string.IsNullOrEmpty(playlist))
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
        Response.Headers["X-NF-Base-Offset"] = baseOffsetSec.ToString("F3", System.Globalization.CultureInfo.InvariantCulture);
        return Content(playlist, "application/vnd.apple.mpegurl", Encoding.UTF8);
    }

    /// <summary>
    /// Serves CMAF fMP4 init/media segments for an active shared Live TV channel stream.
    /// </summary>
    [HttpGet("tv/stream/{channelId}/{sessionId}/{fileName}")]
    [AllowAnonymous]
    public ActionResult GetSharedLiveSegment(
        [FromRoute] string channelId,
        [FromRoute] string sessionId,
        [FromRoute] string fileName,
        [FromQuery] int c = 1,
        [FromQuery] long exp = 0,
        [FromQuery] string sig = "")
    {
        var commercialsEnabled = c != 0;
        if (!VerifyStreamSignature(channelId, commercialsEnabled, exp, sig))
        {
            return Unauthorized();
        }

        var path = _liveStreams.TryGetSegmentPath(sessionId, fileName);
        if (path is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "public, max-age=30";
        return PhysicalFile(path, "video/mp4", enableRangeProcessing: true);
    }

    private static (long Exp, string Sig) CreateStreamSignature(string channelId, bool commercialsEnabled)
    {
        var exp = DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeSeconds();
        var payload = Encoding.UTF8.GetBytes($"stream:{channelId}:{(commercialsEnabled ? 1 : 0)}:{exp}");
        var hash = HMACSHA256.HashData(CommercialSigningKey, payload);
        return (exp, Convert.ToHexString(hash).ToLowerInvariant());
    }

    private static bool VerifyStreamSignature(string channelId, bool commercialsEnabled, long exp, string sig)
    {
        if (string.IsNullOrWhiteSpace(sig) || exp < DateTimeOffset.UtcNow.ToUnixTimeSeconds())
        {
            return false;
        }

        var payload = Encoding.UTF8.GetBytes($"stream:{channelId}:{(commercialsEnabled ? 1 : 0)}:{exp}");
        var expected = Convert.ToHexString(HMACSHA256.HashData(CommercialSigningKey, payload)).ToLowerInvariant();
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected),
            Encoding.UTF8.GetBytes(sig.Trim().ToLowerInvariant()));
    }

    /// <summary>
    /// Streams a local retro commercial clip by index with byte-range seeking support,
    /// authorized via a short-lived HMAC signature issued by the authenticated tune endpoint.
    /// </summary>
    [HttpGet("tv/commercial/{index:int}")]
    [AllowAnonymous]
    public ActionResult StreamCommercial([FromRoute] int index, [FromQuery] long exp = 0, [FromQuery] string sig = "")
    {
        if (!VerifyCommercialSignature(index, exp, sig))
        {
            return Unauthorized();
        }

        var clip = _broadcastSchedule.GetCommercialByIndex(index);
        if (clip is null || !System.IO.File.Exists(clip.FilePath))
        {
            return NotFound();
        }

        var ext = Path.GetExtension(clip.FilePath).ToLowerInvariant();
        var mime = ext switch
        {
            ".webm" => "video/webm",
            ".mov" => "video/quicktime",
            _ => "video/mp4"
        };

        return PhysicalFile(clip.FilePath, mime, enableRangeProcessing: true);
    }

    private static (long Exp, string Sig) CreateCommercialSignature(int index)
    {
        var exp = DateTimeOffset.UtcNow.AddMinutes(15).ToUnixTimeSeconds();
        var payload = Encoding.UTF8.GetBytes($"{index}:{exp}");
        var hash = HMACSHA256.HashData(CommercialSigningKey, payload);
        return (exp, Convert.ToHexString(hash).ToLowerInvariant());
    }

    private static bool VerifyCommercialSignature(int index, long exp, string sig)
    {
        if (string.IsNullOrWhiteSpace(sig) || exp < DateTimeOffset.UtcNow.ToUnixTimeSeconds())
        {
            return false;
        }

        var payload = Encoding.UTF8.GetBytes($"{index}:{exp}");
        var expected = Convert.ToHexString(HMACSHA256.HashData(CommercialSigningKey, payload)).ToLowerInvariant();
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected),
            Encoding.UTF8.GetBytes(sig.Trim().ToLowerInvariant()));
    }
}
