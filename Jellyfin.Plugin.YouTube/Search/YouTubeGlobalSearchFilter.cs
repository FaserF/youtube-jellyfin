using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Claims;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.YouTube.Api;
using Jellyfin.Plugin.YouTube.Configuration;
using Jellyfin.Plugin.YouTube.Data;
using Jellyfin.Plugin.YouTube.Models;
using Jellyfin.Plugin.YouTube.Virtual;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.MediaSegments;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Search;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;
using Jellyfin.Plugin.YouTube.Helpers;

namespace Jellyfin.Plugin.YouTube.Search;

/// <summary>
/// Global MVC action filter providing full native YouTube &amp; SmartTube parity:
/// 1. Suppresses AI Search row when query has yt/youtube keyword.
/// 2. Resolves YouTube links/handles pasted directly into Jellyfin's Search Bar.
/// 3. Surfaces virtual Videos, Channels, and Playlists in Search + browses Channels/Playlists natively.
/// 4. Provides Innertube "Up Next" (/Items/{id}/Similar), SponsorBlock (/MediaSegments/{id}),
///    and self-hosted SQLite/PostgreSQL History + Likes (+ optional Google OAuth sync).
/// </summary>
public sealed class YouTubeGlobalSearchFilter : IAsyncActionFilter
{
    public const string SuppressAiHeader = YouTubeSearchProvider.SuppressAiHeader;

    private static readonly Regex YtKeywordRegex = new(@"\byt\b|\byoutube\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly YouTubeVirtualStore _store;
    private readonly IYouTubeUserDataStore _userDataStore;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<YouTubeGlobalSearchFilter> _logger;

    public YouTubeGlobalSearchFilter(
        IHttpClientFactory httpClientFactory,
        YouTubeVirtualStore store,
        IYouTubeUserDataStore userDataStore,
        ILoggerFactory loggerFactory,
        ILogger<YouTubeGlobalSearchFilter> logger)
    {
        _httpClientFactory = httpClientFactory;
        _store = store;
        _userDataStore = userDataStore;
        _loggerFactory = loggerFactory;
        _logger = logger;
    }

    private YouTubeApiClient CreateClient() =>
        new(_httpClientFactory.CreateClient("YouTube"), _loggerFactory.CreateLogger<YouTubeApiClient>());

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var config = Plugin.Instance?.Configuration;
        var http = context.HttpContext;
        var path = http.Request.Path.Value ?? string.Empty;
        var method = http.Request.Method;
        var userId = http.User.FindFirstValue("Jellyfin-UserId") ?? "default";
        var ct = http.RequestAborted;

        // 1. Virtual item interception (Detail, Channels/Playlists Episodes, Similar/UpNext, Images, PlaybackInfo, SponsorBlock, Likes)
        if (config is { EnableVirtualMode: true } && TryExtractGuid(context, out var targetId) && _store.TryGet(targetId, out var entry))
        {
            if (path.Contains("/Images/", StringComparison.OrdinalIgnoreCase))
            {
                var thumb = !string.IsNullOrWhiteSpace(entry.Video.ThumbnailUrl)
                    ? entry.Video.ThumbnailUrl
                    : $"https://i.ytimg.com/vi/{entry.VideoId}/hqdefault.jpg";
                context.Result = new RedirectResult(thumb, permanent: false);
                return;
            }

            if (path.EndsWith("/Seasons", StringComparison.OrdinalIgnoreCase) && entry.Kind is YouTubeVirtualKind.Channel or YouTubeVirtualKind.Playlist)
            {
                context.Result = new OkObjectResult(new QueryResult<BaseItemDto>(Array.Empty<BaseItemDto>()));
                return;
            }

            if (path.EndsWith("/Episodes", StringComparison.OrdinalIgnoreCase) && entry.Kind is YouTubeVirtualKind.Channel or YouTubeVirtualKind.Playlist)
            {
                using var client = CreateClient();
                var vids = entry.Kind == YouTubeVirtualKind.Channel
                    ? await client.GetChannelRssFeedAsync(entry.VideoId, 30, ct).ConfigureAwait(false)
                    : await GetPlaylistOrLocalAsync(client, userId, entry.VideoId, ct).ConfigureAwait(false);
                var dtos = vids.Select(v => YouTubeVirtualStore.ToBaseItemDto(_store.Register(v))).ToArray();
                context.Result = new OkObjectResult(new QueryResult<BaseItemDto>(dtos));
                return;
            }

            if (path.Contains("/Similar", StringComparison.OrdinalIgnoreCase) && entry.Kind is YouTubeVirtualKind.Video or YouTubeVirtualKind.Audio)
            {
                using var client = CreateClient();
                var related = await client.GetRelatedVideosAsync(entry.VideoId, 15, ct).ConfigureAwait(false);
                var dtos = related.Select(v => YouTubeVirtualStore.ToBaseItemDto(_store.Register(v))).ToArray();
                context.Result = new OkObjectResult(new QueryResult<BaseItemDto>(dtos));
                return;
            }

            if (path.EndsWith("/PlaybackInfo", StringComparison.OrdinalIgnoreCase))
            {
                using var client = CreateClient();
                var info = await client.ResolveStreamAsync(entry.VideoId, ct).ConfigureAwait(false);
                if (info != null)
                {
                    var sources = YouTubeVirtualStore.BuildMediaSources(info, entry, config);
                    context.Result = new OkObjectResult(new PlaybackInfoResponse
                    {
                        MediaSources = sources,
                        PlaySessionId = Guid.NewGuid().ToString("N")
                    });
                    return;
                }
            }

            if (path.Contains("/MediaSegments/", StringComparison.OrdinalIgnoreCase) && config.EnableSponsorBlock)
            {
                using var client = CreateClient();
                var sb = await client.GetSponsorBlockSegmentsAsync(entry.VideoId, ct).ConfigureAwait(false);
                var segs = sb.Where(s => s.EndSeconds > s.StartSeconds).Select(s => new MediaSegmentDto
                {
                    Id = Guid.NewGuid(),
                    ItemId = entry.VirtualId,
                    Type = s.Category.Contains("intro", StringComparison.OrdinalIgnoreCase) ? MediaSegmentType.Intro
                        : (s.Category.Contains("outro", StringComparison.OrdinalIgnoreCase) ? MediaSegmentType.Outro : MediaSegmentType.Commercial),
                    StartTicks = TimeSpan.FromSeconds(s.StartSeconds).Ticks,
                    EndTicks = TimeSpan.FromSeconds(s.EndSeconds).Ticks
                }).ToArray();
                context.Result = new OkObjectResult(new QueryResult<MediaSegmentDto>(segs));
                return;
            }

            if (path.Contains("/FavoriteItems/", StringComparison.OrdinalIgnoreCase))
            {
                var liked = HttpMethods.IsPost(method);
                await _userDataStore.SetLikeAsync(userId, entry.Video, liked, ct).ConfigureAwait(false);
                if (config.SyncLocalActionsToGoogle && config.EnableFavoriteToLikeSync)
                {
                    using var client = CreateClient();
                    await client.RateVideoAsync(entry.VideoId, liked ? "like" : "none", userId, ct).ConfigureAwait(false);
                }

                context.Result = new OkObjectResult(new UserItemDataDto { IsFavorite = liked, Key = $"yt:{entry.VideoId}" });
                return;
            }

            if (HttpMethods.IsGet(method) && path.Contains("/Items/", StringComparison.OrdinalIgnoreCase))
            {
                context.Result = new OkObjectResult(YouTubeVirtualStore.ToBaseItemDto(entry));
                return;
            }
        }

        // Handle /Items?parentId=<virtualChannelOrPlaylistGuid>
        if (config is { EnableVirtualMode: true } &&
            HttpMethods.IsGet(method) &&
            path.EndsWith("/Items", StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParse(http.Request.Query["parentId"].FirstOrDefault(), out var parentGuid) &&
            _store.TryGet(parentGuid, out var parentEntry) &&
            parentEntry.Kind is YouTubeVirtualKind.Channel or YouTubeVirtualKind.Playlist)
        {
            using var client = CreateClient();
            var vids = parentEntry.Kind == YouTubeVirtualKind.Channel
                ? await client.GetChannelRssFeedAsync(parentEntry.VideoId, 30, ct).ConfigureAwait(false)
                : await GetPlaylistOrLocalAsync(client, userId, parentEntry.VideoId, ct).ConfigureAwait(false);
            var dtos = vids.Select(v => YouTubeVirtualStore.ToBaseItemDto(_store.Register(v))).ToArray();
            context.Result = new OkObjectResult(new QueryResult<BaseItemDto>(dtos));
            return;
        }

        // Record playback into self-hosted SQLite/Postgres history
        if (config is { EnableVirtualMode: true } &&
            HttpMethods.IsPost(method) &&
            (path.EndsWith("/Sessions/Playing/Progress", StringComparison.OrdinalIgnoreCase) ||
             path.EndsWith("/Sessions/Playing/Stopped", StringComparison.OrdinalIgnoreCase)) &&
            context.ActionArguments.Values.FirstOrDefault() is MediaBrowser.Model.Session.PlaybackProgressInfo prog &&
            prog.ItemId != Guid.Empty &&
            _store.TryGet(prog.ItemId, out var playedEntry) &&
            playedEntry.Kind is YouTubeVirtualKind.Video or YouTubeVirtualKind.Audio)
        {
            var posSec = prog.PositionTicks.HasValue ? prog.PositionTicks.Value / TimeSpan.TicksPerSecond : 0;
            _ = _userDataStore.RecordPlaybackAsync(userId, playedEntry.Video, posSec, CancellationToken.None);
        }

        // 2. Tiered Search + Direct Link Resolution
        var searchTerm = http.Request.Query["searchTerm"].FirstOrDefault();
        var isSearchRequest = config is { EnableVirtualMode: true } &&
                              HttpMethods.IsGet(method) &&
                              !string.IsNullOrWhiteSpace(searchTerm) &&
                              searchTerm.Length >= 2 &&
                              (path.EndsWith("/Search/Hints", StringComparison.OrdinalIgnoreCase) ||
                               path.EndsWith("/Items", StringComparison.OrdinalIgnoreCase));

        var resolvedLink = isSearchRequest && config!.EnableLinkResolverInGlobalSearch
            ? YouTubeLinkResolver.Parse(searchTerm)
            : new ResolvedYouTubeLink(YouTubeLinkKind.None, string.Empty);

        var hasYtKeyword = isSearchRequest && (resolvedLink.Kind != YouTubeLinkKind.None || YouTubeSearchProvider.IsYouTubeQuery(searchTerm));

        Task<YouTubeSearchAllResult>? explicitYtTask = hasYtKeyword
            ? ResolveOrSearchAsync(searchTerm!, resolvedLink, config!, ct)
            : null;

        await next().ConfigureAwait(false);

        try
        {
            if (config is null) return;

            if (!http.Response.HasStarted && http.Items.ContainsKey(SuppressAiHeader))
            {
                http.Response.Headers[SuppressAiHeader] = "1";
                http.Response.Headers["Access-Control-Expose-Headers"] = SuppressAiHeader;
            }

            if (!isSearchRequest || context.Result is not ObjectResult objResult)
            {
                return;
            }

            YouTubeSearchAllResult? ytRes = null;
            if (explicitYtTask != null)
            {
                ytRes = await explicitYtTask.ConfigureAwait(false);
            }
            else if (config.YtSearchOnNoResults && IsEmptyResult(objResult.Value))
            {
                ytRes = await ResolveOrSearchAsync(searchTerm!, resolvedLink, config, ct).ConfigureAwait(false);
            }

            if (ytRes == null || (ytRes.Videos.Count == 0 && ytRes.Channels.Count == 0 && ytRes.Playlists.Count == 0))
            {
                return;
            }

            if (objResult.Value is SearchHintResult hintResult)
            {
                var hints = new List<SearchHint>();
                foreach (var ch in ytRes.Channels)
                {
                    var reg = _store.RegisterChannel(ch);
                    hints.Add(new SearchHint { Id = reg.VirtualId, Name = $"📺 {ch.Title}", Type = BaseItemKind.Series, IsFolder = true, PrimaryImageTag = "yt-v1", ChannelName = "YouTube Channel" });
                }
                foreach (var pl in ytRes.Playlists)
                {
                    var reg = _store.RegisterPlaylist(pl);
                    hints.Add(new SearchHint { Id = reg.VirtualId, Name = $"📁 {pl.Title}", Type = BaseItemKind.Series, IsFolder = true, PrimaryImageTag = "yt-v1", ChannelName = "YouTube Playlist" });
                }
                foreach (var v in ytRes.Videos)
                {
                    var reg = _store.Register(v);
                    hints.Add(new SearchHint
                    {
                        Id = reg.VirtualId,
                        Name = !string.IsNullOrWhiteSpace(v.ChannelTitle) ? $"{v.Title} — {v.ChannelTitle}" : v.Title,
                        Type = BaseItemKind.Episode,
                        MediaType = MediaType.Video,
                        IsFolder = false,
                        RunTimeTicks = v.DurationSeconds > 0 ? TimeSpan.FromSeconds(v.DurationSeconds).Ticks : null,
                        PrimaryImageTag = "yt-v1",
                        ChannelName = "YouTube"
                    });
                }

                objResult.Value = new SearchHintResult(
                    hintResult.SearchHints.Concat(hints).ToList(),
                    hintResult.TotalRecordCount + hints.Count);
            }
            else if (objResult.Value is QueryResult<BaseItemDto> queryResult)
            {
                var dtos = new List<BaseItemDto>();
                dtos.AddRange(ytRes.Channels.Select(c => YouTubeVirtualStore.ToBaseItemDto(_store.RegisterChannel(c))));
                dtos.AddRange(ytRes.Playlists.Select(p => YouTubeVirtualStore.ToBaseItemDto(_store.RegisterPlaylist(p))));
                dtos.AddRange(ytRes.Videos.Select(v => YouTubeVirtualStore.ToBaseItemDto(_store.Register(v))));
                queryResult.Items = queryResult.Items.Concat(dtos).ToArray();
                queryResult.TotalRecordCount += dtos.Count;
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "YouTubeGlobalSearchFilter post-processing skipped");
        }
    }

    private async Task<List<YouTubeVideoItem>> GetPlaylistOrLocalAsync(YouTubeApiClient client, string userId, string playlistId, CancellationToken ct)
    {
        if (playlistId.StartsWith("LOCAL_", StringComparison.OrdinalIgnoreCase) || string.Equals(playlistId, "WL", StringComparison.OrdinalIgnoreCase))
        {
            return await _userDataStore.GetPlaylistItemsAsync(userId, playlistId, ct).ConfigureAwait(false);
        }

        return await client.GetPlaylistVideosAsync(playlistId, userId, 40, ct).ConfigureAwait(false);
    }

    private async Task<YouTubeSearchAllResult> ResolveOrSearchAsync(string rawTerm, ResolvedYouTubeLink link, PluginConfiguration config, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Math.Clamp(config.VirtualSearchTimeoutMs, 600, 5000));
        using var client = CreateClient();

        try
        {
            if (link.Kind == YouTubeLinkKind.Video)
            {
                var info = await client.ResolveStreamAsync(link.Value, cts.Token).ConfigureAwait(false);
                var item = new YouTubeVideoItem
                {
                    VideoId = link.Value,
                    Title = info?.Title ?? link.Value,
                    ChannelId = info?.ChannelId ?? string.Empty,
                    ChannelTitle = info?.ChannelTitle ?? string.Empty,
                    Description = info?.Description ?? string.Empty,
                    DurationSeconds = info?.DurationSeconds ?? 0,
                    ThumbnailUrl = $"https://i.ytimg.com/vi/{link.Value}/hqdefault.jpg"
                };
                return new YouTubeSearchAllResult(new List<YouTubeVideoItem> { item }, new List<YouTubeChannelItem>(), new List<YouTubePlaylistItem>());
            }

            if (link.Kind == YouTubeLinkKind.Channel || link.Kind == YouTubeLinkKind.Handle)
            {
                var cid = link.Kind == YouTubeLinkKind.Handle
                    ? await client.ResolveHandleToChannelIdAsync(link.Value, cts.Token).ConfigureAwait(false)
                    : link.Value;
                if (!string.IsNullOrWhiteSpace(cid))
                {
                    var rss = await client.GetChannelRssFeedAsync(cid, 1, cts.Token).ConfigureAwait(false);
                    var title = rss.FirstOrDefault()?.ChannelTitle ?? link.Value;
                    return new YouTubeSearchAllResult(
                        new List<YouTubeVideoItem>(),
                        new List<YouTubeChannelItem> { new() { ChannelId = cid, Title = title } },
                        new List<YouTubePlaylistItem>());
                }
            }

            if (link.Kind == YouTubeLinkKind.Playlist)
            {
                return new YouTubeSearchAllResult(
                    new List<YouTubeVideoItem>(),
                    new List<YouTubeChannelItem>(),
                    new List<YouTubePlaylistItem> { new() { PlaylistId = link.Value, Title = $"YouTube Playlist ({link.Value})" } });
            }

            var clean = YtKeywordRegex.Replace(rawTerm, string.Empty).Trim().Trim(':').Trim();
            if (string.IsNullOrWhiteSpace(clean))
            {
                return new YouTubeSearchAllResult(new List<YouTubeVideoItem>(), new List<YouTubeChannelItem>(), new List<YouTubePlaylistItem>());
            }

            var limit = config.YtSearchMaxResults > 0 ? config.YtSearchMaxResults : 15;
            return await client.SearchAllAsync(clean, limit, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new YouTubeSearchAllResult(new List<YouTubeVideoItem>(), new List<YouTubeChannelItem>(), new List<YouTubePlaylistItem>());
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "YouTube virtual search failed for {Term}", LogSanitizer.Sanitize(rawTerm));
            return new YouTubeSearchAllResult(new List<YouTubeVideoItem>(), new List<YouTubeChannelItem>(), new List<YouTubePlaylistItem>());
        }
    }

    private static bool IsEmptyResult(object? value) => value switch
    {
        SearchHintResult h => h.SearchHints.Count == 0,
        QueryResult<BaseItemDto> q => q.Items.Count == 0,
        _ => false
    };

    private static bool TryExtractGuid(ActionExecutingContext context, out Guid guid)
    {
        foreach (var key in new[] { "itemId", "seriesId", "id" })
        {
            if (context.ActionArguments.TryGetValue(key, out var val) && val is Guid g && g != Guid.Empty)
            {
                guid = g;
                return true;
            }

            if (context.RouteData.Values.TryGetValue(key, out var rv) && rv is string s && Guid.TryParse(s, out var parsed))
            {
                guid = parsed;
                return true;
            }
        }

        guid = Guid.Empty;
        return false;
    }
}
