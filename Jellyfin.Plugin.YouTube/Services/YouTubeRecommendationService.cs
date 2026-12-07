using Jellyfin.Plugin.YouTube.Api;
using Jellyfin.Plugin.YouTube.Data;
using Jellyfin.Plugin.YouTube.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.YouTube.Services;

/// <summary>
/// Self-hosted recommendation &amp; feed builder backed by SQLite/PostgreSQL user data + anonymous Innertube/RSS,
/// with optional one-click import from linked Google YouTube accounts.
/// </summary>
public sealed class YouTubeRecommendationService
{
    private readonly IYouTubeUserDataStore _store;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<YouTubeRecommendationService> _logger;

    public YouTubeRecommendationService(
        IYouTubeUserDataStore store,
        IHttpClientFactory httpClientFactory,
        ILoggerFactory loggerFactory,
        ILogger<YouTubeRecommendationService> logger)
    {
        _store = store;
        _httpClientFactory = httpClientFactory;
        _loggerFactory = loggerFactory;
        _logger = logger;
    }

    private YouTubeApiClient CreateClient() =>
        new(_httpClientFactory.CreateClient("YouTube"), _loggerFactory.CreateLogger<YouTubeApiClient>());

    public async Task<List<YouTubeVideoItem>> GetSubscriptionsFeedAsync(string userId, int limit = 30, CancellationToken ct = default)
    {
        var subs = await _store.GetSubscriptionsAsync(userId, ct).ConfigureAwait(false);
        if (subs.Count == 0)
        {
            return new List<YouTubeVideoItem>();
        }

        using var client = CreateClient();
        using var gate = new SemaphoreSlim(6, 6);
        var tasks = subs.Take(25).Select(async sub =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await client.GetChannelRssFeedAsync(sub.ChannelId, 5, ct).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        });

        var batches = await Task.WhenAll(tasks).ConfigureAwait(false);
        return batches
            .SelectMany(b => b)
            .OrderByDescending(v => v.PublishedAt ?? DateTime.MinValue)
            .Take(limit)
            .ToList();
    }

    public async Task<List<YouTubeVideoItem>> GetTasteHomeFeedAsync(string userId, int limit = 30, CancellationToken ct = default)
    {
        var results = new List<YouTubeVideoItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Latest from local subscriptions
        var subFeed = await GetSubscriptionsFeedAsync(userId, limit / 2, ct).ConfigureAwait(false);
        foreach (var v in subFeed)
        {
            if (seen.Add(v.VideoId)) results.Add(v);
        }

        // 2. Seed Innertube /next related videos from recent history & likes
        var history = await _store.GetHistoryAsync(userId, 5, ct).ConfigureAwait(false);
        var likes = await _store.GetLikedVideosAsync(userId, 5, ct).ConfigureAwait(false);
        var seeds = history.Select(h => h.VideoId).Concat(likes.Select(l => l.VideoId)).Distinct().Take(3).ToList();

        if (seeds.Count > 0)
        {
            using var client = CreateClient();
            var relTasks = seeds.Select(vid => client.GetRelatedVideosAsync(vid, 8, ct));
            var relBatches = await Task.WhenAll(relTasks).ConfigureAwait(false);
            foreach (var v in relBatches.SelectMany(b => b))
            {
                if (seen.Add(v.VideoId)) results.Add(v);
            }
        }

        // 3. Fallback to public trending/discover if local store is brand new
        if (results.Count < 8)
        {
            using var client = CreateClient();
            var pub = await client.GetBrowseFeedAsync("FEtrending", null, limit, ct).ConfigureAwait(false);
            foreach (var v in pub)
            {
                if (seen.Add(v.VideoId)) results.Add(v);
            }
        }

        return results.Take(limit).ToList();
    }

    public async Task<(int Subs, int Playlists, int Likes)> ImportFromGoogleAsync(string userId, CancellationToken ct = default)
    {
        using var client = CreateClient();
        var subsImported = 0;
        var plImported = 0;
        var likesImported = 0;

        try
        {
            var subs = await client.GetSubscribedChannelsAsync(userId, 100, ct).ConfigureAwait(false);
            foreach (var ch in subs)
            {
                await _store.SubscribeAsync(userId, ch, ct).ConfigureAwait(false);
                subsImported++;
            }

            var playlists = await client.GetUserPlaylistsAsync(userId, 30, ct).ConfigureAwait(false);
            foreach (var pl in playlists)
            {
                await _store.CreatePlaylistAsync(userId, pl.Title, pl.Description, pl.PlaylistId, ct).ConfigureAwait(false);
                var items = await client.GetPlaylistVideosAsync(pl.PlaylistId, userId, 40, ct).ConfigureAwait(false);
                foreach (var v in items)
                {
                    await _store.AddToPlaylistAsync(userId, pl.PlaylistId, v, ct).ConfigureAwait(false);
                }
                plImported++;
            }

            var liked = await client.GetBrowseFeedAsync("VLLV", userId, 50, ct).ConfigureAwait(false);
            foreach (var v in liked)
            {
                await _store.SetLikeAsync(userId, v, true, ct).ConfigureAwait(false);
                likesImported++;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Partial error during Google -> Self-Hosted import for {User}", userId);
        }

        return (subsImported, plImported, likesImported);
    }
}
