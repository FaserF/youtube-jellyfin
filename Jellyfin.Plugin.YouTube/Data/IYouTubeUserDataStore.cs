using Jellyfin.Plugin.YouTube.Models;

namespace Jellyfin.Plugin.YouTube.Data;

public sealed record YouTubeSubscriptionRecord(
    string UserId,
    string ChannelId,
    string Title,
    string ThumbnailUrl,
    DateTime SubscribedAtUtc);

public sealed record YouTubePlaylistRecord(
    string UserId,
    string PlaylistId,
    string Title,
    string Description,
    string ThumbnailUrl,
    int ItemCount,
    DateTime CreatedAtUtc);

public sealed record YouTubeHistoryRecord(
    string UserId,
    string VideoId,
    string Title,
    string ChannelId,
    string ChannelTitle,
    string ThumbnailUrl,
    long DurationSeconds,
    long PositionSeconds,
    DateTime WatchedAtUtc);

/// <summary>
/// Dual-backend (SQLite default / PostgreSQL) persistence contract for self-hosted YouTube user data.
/// </summary>
public interface IYouTubeUserDataStore
{
    string BackendName { get; }

    Task InitializeAsync(CancellationToken cancellationToken = default);

    // Subscriptions
    Task<List<YouTubeSubscriptionRecord>> GetSubscriptionsAsync(string userId, CancellationToken cancellationToken = default);
    Task<bool> IsSubscribedAsync(string userId, string channelId, CancellationToken cancellationToken = default);
    Task SubscribeAsync(string userId, YouTubeChannelItem channel, CancellationToken cancellationToken = default);
    Task UnsubscribeAsync(string userId, string channelId, CancellationToken cancellationToken = default);

    // Playlists & Watch Later ("WL" built-in)
    Task<List<YouTubePlaylistRecord>> GetPlaylistsAsync(string userId, CancellationToken cancellationToken = default);
    Task<YouTubePlaylistRecord> CreatePlaylistAsync(string userId, string title, string? description = null, string? playlistIdOverride = null, CancellationToken cancellationToken = default);
    Task DeletePlaylistAsync(string userId, string playlistId, CancellationToken cancellationToken = default);
    Task AddToPlaylistAsync(string userId, string playlistId, YouTubeVideoItem video, CancellationToken cancellationToken = default);
    Task RemoveFromPlaylistAsync(string userId, string playlistId, string videoId, CancellationToken cancellationToken = default);
    Task<List<YouTubeVideoItem>> GetPlaylistItemsAsync(string userId, string playlistId, CancellationToken cancellationToken = default);

    // Likes
    Task<List<YouTubeVideoItem>> GetLikedVideosAsync(string userId, int limit = 100, CancellationToken cancellationToken = default);
    Task<bool> IsLikedAsync(string userId, string videoId, CancellationToken cancellationToken = default);
    Task SetLikeAsync(string userId, YouTubeVideoItem video, bool liked, CancellationToken cancellationToken = default);

    // Watch History / Resume
    Task<List<YouTubeHistoryRecord>> GetHistoryAsync(string userId, int limit = 100, CancellationToken cancellationToken = default);
    Task RecordPlaybackAsync(string userId, YouTubeVideoItem video, long positionSeconds, CancellationToken cancellationToken = default);
}
