using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using Jellyfin.Plugin.YouTube.Api;
using Jellyfin.Plugin.YouTube.Configuration;
using Jellyfin.Plugin.YouTube.Helpers;
using Jellyfin.Plugin.YouTube.Models;
using Jellyfin.Plugin.YouTube.Providers;
using Jellyfin.Plugin.YouTube.Services;
using Jellyfin.Plugin.YouTube.Virtual;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.YouTube.Controllers;

public partial class YouTubePluginController
{
    [HttpGet("library/user-info")]
    public ActionResult GetUserLibraryInfo()
    {
        if (!ControllerAuthHelper.TryGetCaller(User, _userManager, out var caller) || caller == null)
        {
            return Unauthorized();
        }

        var config = Config;
        var baseDir = !string.IsNullOrWhiteSpace(config.StrmLibraryPath) ? config.StrmLibraryPath : "/data/youtube";

        string userDir;
        bool isPrimary;
        if (config.IsPrimaryUser(caller.Username) || config.IsPrimaryUser(caller.UserId.ToString("N")))
        {
            userDir = baseDir;
            isPrimary = true;
        }
        else
        {
            var acct = config.GetAccountForUser(caller.Username) ?? config.GetAccountForUser(caller.UserId.ToString("N"));
            if (acct != null)
            {
                var key = !string.IsNullOrWhiteSpace(acct.JellyfinUser) ? acct.JellyfinUser : caller.Username;
                userDir = Path.Combine(baseDir, ScheduledTasks.SyncYouTubeStrmTask.SanitizeFileName(key));
            }
            else
            {
                userDir = string.Empty;
            }

            isPrimary = false;
        }

        return Ok(new
        {
            username = caller.Username,
            userId = caller.UserId.ToString("N"),
            strmLibraryPath = userDir,
            isPrimaryUser = isPrimary,
            isLinked = !string.IsNullOrWhiteSpace(userDir),
            baseLibraryPath = baseDir
        });
    }

    [HttpPost("library/sync")]
    [Authorize(Policy = "RequiresElevation")]
    public async Task<ActionResult> SyncLibrary([FromServices] Services.YouTubePlaylistAndCollectionSyncService playlistSyncService, CancellationToken cancellationToken)
    {
        using var client = CreateClient();
        var count = await ScheduledTasks.SyncYouTubeStrmTask.PerformSyncAsync(client, Config, _logger, cancellationToken).ConfigureAwait(false);
        if (Config.EnablePublicLibrary)
        {
            count += await ScheduledTasks.SyncYouTubeStrmTask.PerformPublicSyncAsync(client, Config, _logger, cancellationToken).ConfigureAwait(false);
        }

        if (count > 0)
        {
            using var coordinator = new FaserF.Jellyfin.Common.Library.DebouncedRefreshCoordinator(_libraryManager, logger: _logger);
            coordinator.ReportChangedPaths([Config.StrmLibraryPath, Config.YouTubeMusicLibraryPath]);
            await coordinator.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        _ = Task.Run(() => playlistSyncService.SyncAllAsync(CancellationToken.None));
        return Ok(new { success = true, videosSynced = count });
    }

    [HttpPost("trailers/sync")]
    [Authorize(Policy = "RequiresElevation")]
    public async Task<ActionResult> SyncTrailers(CancellationToken cancellationToken)
    {
        using var client = CreateClient();
        var count = await ScheduledTasks.SyncYouTubeTrailersTask.PerformSyncAsync(client, Config, _libraryManager, _logger, cancellationToken).ConfigureAwait(false);
        return Ok(new { success = true, trailersSynced = count });
    }

    [HttpGet("trailers/{itemId}")]
    public async Task<ActionResult> GetItemTrailer([FromRoute] string itemId, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(itemId, out var id) || _libraryManager.GetItemById(id) is not { } item)
        {
            return NotFound(new { error = "Item not found" });
        }

        var videoId = YouTubeIdKeys.GetVideoId(item.ProviderIds) ?? YouTubeIdKeys.ExtractVideoIdFromPath(item.Path);
        if (string.IsNullOrWhiteSpace(videoId) && item.RemoteTrailers is { Count: > 0 })
        {
            videoId = item.RemoteTrailers.Select(rt => YouTubeIdKeys.ExtractVideoIdFromUrlOrText(rt.Url)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        }

        if (string.IsNullOrWhiteSpace(videoId))
        {
            using var client = CreateClient();
            var lang = Config.TrailerLanguage ?? "de-DE";
            var query = lang.StartsWith("de", StringComparison.OrdinalIgnoreCase)
                ? $"{item.Name} {item.ProductionYear} Offizieller Trailer Deutsch"
                : $"{item.Name} {item.ProductionYear} Official Trailer";
            var results = await client.SearchVideosAsync(query, null, 3, cancellationToken).ConfigureAwait(false);
            videoId = results.FirstOrDefault()?.VideoId;
        }

        if (string.IsNullOrWhiteSpace(videoId))
        {
            return NotFound(new { error = "No trailer found" });
        }

        var signedQuery = ProxySecurityHelper.BuildSignedStreamQuery(videoId);
        var streamUrl = $"/api/youtubePlugin/stream/{videoId}/master.m3u8?isTrailer=true&{signedQuery}";
        return Ok(new { success = true, itemId, videoId, streamUrl });
    }

    private const int MaxPlaylistCacheEntries = 200;
    private static readonly ConcurrentDictionary<string, (DateTime CachedAt, List<YouTubeVideoItem> Items)> _playlistCache = new(StringComparer.OrdinalIgnoreCase);

    [HttpGet("playlist/{playlistId}")]
    public async Task<ActionResult> GetPlaylistVideos(
        [FromRoute] string playlistId,
        [FromQuery] string? userId = null,
        [FromQuery] int maxResults = 100,
        CancellationToken cancellationToken = default)
    {
        if (!ControllerAuthHelper.TryGetCaller(User, _userManager, out var caller) || caller == null)
        {
            return Unauthorized();
        }

        if (!ControllerAuthHelper.IsOwnerOrAdmin(caller, userId))
        {
            return Forbid();
        }

        if (string.IsNullOrWhiteSpace(playlistId))
        {
            return BadRequest(new { error = "Missing playlistId" });
        }

        var targetUser = !string.IsNullOrWhiteSpace(userId)
            ? userId
            : (caller.UserId != Guid.Empty ? caller.UserId.ToString("N") : caller.Username);
        var clampedMax = Math.Clamp(maxResults, 1, 200);
        var cacheKey = $"{PluginConfiguration.NormalizeId(targetUser)}:{playlistId}:{clampedMax}";
        if (_playlistCache.TryGetValue(cacheKey, out var cached) &&
            (DateTime.UtcNow - cached.CachedAt) < TimeSpan.FromMinutes(30))
        {
            return Ok(new { playlistId, items = cached.Items, cached = true });
        }

        using var client = CreateClient();
        var items = await client.GetPlaylistVideosAsync(playlistId, targetUser, clampedMax, cancellationToken).ConfigureAwait(false);
        var maxCache = Math.Clamp(Config.MaxPlaylistCacheEntries > 0 ? Config.MaxPlaylistCacheEntries : MaxPlaylistCacheEntries, 10, 5000);
        if (items.Count > 0)
        {
            if (_playlistCache.Count >= maxCache)
            {
                var cutoff = DateTime.UtcNow - TimeSpan.FromMinutes(30);
                foreach (var kv in _playlistCache)
                {
                    if (kv.Value.CachedAt < cutoff || _playlistCache.Count >= maxCache)
                    {
                        _playlistCache.TryRemove(kv.Key, out _);
                    }
                }
            }

            _playlistCache[cacheKey] = (DateTime.UtcNow, items);
        }

        return Ok(new { playlistId, items, cached = false });
    }

    [HttpGet("sections/{sectionId}")]
    public async Task<ActionResult> GetHomeSectionItems(
        [FromRoute] string sectionId,
        [FromQuery] string? userId = null,
        CancellationToken cancellationToken = default)
    {
        if (!ControllerAuthHelper.TryGetCaller(User, _userManager, out var caller) || caller == null)
        {
            return Unauthorized();
        }

        if (!ControllerAuthHelper.IsOwnerOrAdmin(caller, userId))
        {
            return Forbid();
        }

        if (_virtualStore == null)
        {
            return Ok(new QueryResult<BaseItemDto>(Array.Empty<BaseItemDto>()));
        }

        using var client = CreateClient();
        var effectiveUser = !string.IsNullOrWhiteSpace(userId) ? userId : caller.Username;
        var isMusic = string.Equals(sectionId, "ytmusic", StringComparison.OrdinalIgnoreCase);
        var browseId = sectionId switch
        {
            "subscriptions" => "FEsubscriptions",
            "ytmusic" => "FEmusic",
            _ => "FEwhat_to_watch"
        };

        var videos = await client.GetBrowseFeedAsync(browseId, effectiveUser, 20, cancellationToken).ConfigureAwait(false);
        var kind = isMusic ? YouTubeVirtualKind.Audio : YouTubeVirtualKind.Video;
        var dtos = videos.Select(v => YouTubeVirtualStore.ToBaseItemDto(_virtualStore.Register(v, kind))).ToArray();
        return Ok(new QueryResult<BaseItemDto>(dtos));
    }

    private static FaserF.Jellyfin.Common.Updates.GitHubReleaseChecker? _updateChecker;

    [HttpGet("UpdateStatus")]
    public async Task<ActionResult> GetUpdateStatus(
        [FromQuery] string channel = "stable",
        [FromQuery] bool force = false,
        CancellationToken cancellationToken = default)
    {
        var plugin = Plugin.Instance;
        var version = plugin?.Version.ToString() ?? typeof(YouTubePluginController).Assembly.GetName().Version?.ToString() ?? "0.0.0";
        var cachePath = plugin is not null ? Path.Combine(plugin.DataFolderPath, "update-cache.json") : null;
        var checker = _updateChecker ??= new FaserF.Jellyfin.Common.Updates.GitHubReleaseChecker(
            _httpClientFactory.CreateClient(),
            cachePath);
        var result = await checker.CheckAsync("FaserF/youtube-jellyfin", version, channel, force, ct: cancellationToken).ConfigureAwait(false);
        return Ok(result);
    }

    private string CleanVideoId(string raw)
    {
        if (raw.StartsWith("ytm_", StringComparison.Ordinal))
        {
            return raw["ytm_".Length..];
        }

        if (raw.StartsWith("yt_", StringComparison.Ordinal))
        {
            return raw["yt_".Length..];
        }

        if (Guid.TryParse(raw, out var guid) && _libraryManager.GetItemById(guid) is { } item)
        {
            return YouTubeIdKeys.GetVideoId(item.ProviderIds) ?? YouTubeIdKeys.ExtractVideoIdFromPath(item.Path) ?? raw;
        }

        return raw;
    }
}
