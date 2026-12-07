using Jellyfin.Plugin.YouTube.Models;
using Microsoft.Data.Sqlite;

namespace Jellyfin.Plugin.YouTube.Data;

/// <summary>
/// Default SQLite self-hosted YouTube user data store (/config/data/plugins/YouTube/youtube_userdata.db).
/// Mirrors official Jellyfin's zero-config SQLite default.
/// </summary>
public sealed class SqliteYouTubeUserDataStore : IYouTubeUserDataStore
{
    private readonly string _connectionString;

    public SqliteYouTubeUserDataStore(string dbPath)
    {
        var dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();
    }

    public string BackendName => "SQLite";

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        return conn;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS yt_subscriptions (
                user_id TEXT NOT NULL,
                channel_id TEXT NOT NULL,
                title TEXT NOT NULL,
                thumbnail_url TEXT NOT NULL DEFAULT '',
                subscribed_at TEXT NOT NULL,
                PRIMARY KEY (user_id, channel_id)
            );
            CREATE TABLE IF NOT EXISTS yt_playlists (
                user_id TEXT NOT NULL,
                playlist_id TEXT NOT NULL,
                title TEXT NOT NULL,
                description TEXT NOT NULL DEFAULT '',
                thumbnail_url TEXT NOT NULL DEFAULT '',
                created_at TEXT NOT NULL,
                PRIMARY KEY (user_id, playlist_id)
            );
            CREATE TABLE IF NOT EXISTS yt_playlist_items (
                user_id TEXT NOT NULL,
                playlist_id TEXT NOT NULL,
                video_id TEXT NOT NULL,
                title TEXT NOT NULL,
                channel_id TEXT NOT NULL DEFAULT '',
                channel_title TEXT NOT NULL DEFAULT '',
                thumbnail_url TEXT NOT NULL DEFAULT '',
                duration_seconds INTEGER NOT NULL DEFAULT 0,
                added_at TEXT NOT NULL,
                PRIMARY KEY (user_id, playlist_id, video_id)
            );
            CREATE TABLE IF NOT EXISTS yt_likes (
                user_id TEXT NOT NULL,
                video_id TEXT NOT NULL,
                title TEXT NOT NULL,
                channel_id TEXT NOT NULL DEFAULT '',
                channel_title TEXT NOT NULL DEFAULT '',
                thumbnail_url TEXT NOT NULL DEFAULT '',
                duration_seconds INTEGER NOT NULL DEFAULT 0,
                liked_at TEXT NOT NULL,
                PRIMARY KEY (user_id, video_id)
            );
            CREATE TABLE IF NOT EXISTS yt_history (
                user_id TEXT NOT NULL,
                video_id TEXT NOT NULL,
                title TEXT NOT NULL,
                channel_id TEXT NOT NULL DEFAULT '',
                channel_title TEXT NOT NULL DEFAULT '',
                thumbnail_url TEXT NOT NULL DEFAULT '',
                duration_seconds INTEGER NOT NULL DEFAULT 0,
                position_seconds INTEGER NOT NULL DEFAULT 0,
                watched_at TEXT NOT NULL,
                PRIMARY KEY (user_id, video_id)
            );
            CREATE INDEX IF NOT EXISTS ix_yt_history_user_time ON yt_history(user_id, watched_at DESC);
            CREATE INDEX IF NOT EXISTS ix_yt_likes_user_time ON yt_likes(user_id, liked_at DESC);
            """;
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<List<YouTubeSubscriptionRecord>> GetSubscriptionsAsync(string userId, CancellationToken cancellationToken = default)
    {
        var list = new List<YouTubeSubscriptionRecord>();
        await using var conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT user_id, channel_id, title, thumbnail_url, subscribed_at FROM yt_subscriptions WHERE user_id = $u ORDER BY title COLLATE NOCASE ASC";
        cmd.Parameters.AddWithValue("$u", Norm(userId));
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new YouTubeSubscriptionRecord(
                r.GetString(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                DateTime.TryParse(r.GetString(4), out var dt) ? dt.ToUniversalTime() : DateTime.UtcNow));
        }

        return list;
    }

    public async Task<bool> IsSubscribedAsync(string userId, string channelId, CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM yt_subscriptions WHERE user_id = $u AND channel_id = $c LIMIT 1";
        cmd.Parameters.AddWithValue("$u", Norm(userId));
        cmd.Parameters.AddWithValue("$c", channelId);
        return await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) != null;
    }

    public async Task SubscribeAsync(string userId, YouTubeChannelItem channel, CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO yt_subscriptions (user_id, channel_id, title, thumbnail_url, subscribed_at)
            VALUES ($u, $c, $t, $img, $ts)
            ON CONFLICT(user_id, channel_id) DO UPDATE SET title = excluded.title, thumbnail_url = excluded.thumbnail_url
            """;
        cmd.Parameters.AddWithValue("$u", Norm(userId));
        cmd.Parameters.AddWithValue("$c", channel.ChannelId);
        cmd.Parameters.AddWithValue("$t", string.IsNullOrWhiteSpace(channel.Title) ? channel.ChannelId : channel.Title);
        cmd.Parameters.AddWithValue("$img", channel.ThumbnailUrl ?? string.Empty);
        cmd.Parameters.AddWithValue("$ts", DateTime.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UnsubscribeAsync(string userId, string channelId, CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM yt_subscriptions WHERE user_id = $u AND channel_id = $c";
        cmd.Parameters.AddWithValue("$u", Norm(userId));
        cmd.Parameters.AddWithValue("$c", channelId);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<List<YouTubePlaylistRecord>> GetPlaylistsAsync(string userId, CancellationToken cancellationToken = default)
    {
        var list = new List<YouTubePlaylistRecord>();
        await using var conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT p.user_id, p.playlist_id, p.title, p.description, p.thumbnail_url, p.created_at,
                   (SELECT COUNT(1) FROM yt_playlist_items i WHERE i.user_id = p.user_id AND i.playlist_id = p.playlist_id) AS cnt
            FROM yt_playlists p
            WHERE p.user_id = $u
            ORDER BY p.title COLLATE NOCASE ASC
            """;
        cmd.Parameters.AddWithValue("$u", Norm(userId));
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new YouTubePlaylistRecord(
                r.GetString(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.GetString(4),
                r.GetInt32(6),
                DateTime.TryParse(r.GetString(5), out var dt) ? dt.ToUniversalTime() : DateTime.UtcNow));
        }

        return list;
    }

    public async Task<YouTubePlaylistRecord> CreatePlaylistAsync(string userId, string title, string? description = null, string? playlistIdOverride = null, CancellationToken cancellationToken = default)
    {
        var u = Norm(userId);
        var pid = string.IsNullOrWhiteSpace(playlistIdOverride) ? $"LOCAL_{Guid.NewGuid():N}"[..18] : playlistIdOverride.Trim();
        var now = DateTime.UtcNow;
        await using var conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO yt_playlists (user_id, playlist_id, title, description, thumbnail_url, created_at)
            VALUES ($u, $p, $t, $d, '', $ts)
            ON CONFLICT(user_id, playlist_id) DO UPDATE SET title = excluded.title, description = excluded.description
            """;
        cmd.Parameters.AddWithValue("$u", u);
        cmd.Parameters.AddWithValue("$p", pid);
        cmd.Parameters.AddWithValue("$t", title);
        cmd.Parameters.AddWithValue("$d", description ?? string.Empty);
        cmd.Parameters.AddWithValue("$ts", now.ToString("O"));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return new YouTubePlaylistRecord(u, pid, title, description ?? string.Empty, string.Empty, 0, now);
    }

    public async Task DeletePlaylistAsync(string userId, string playlistId, CancellationToken cancellationToken = default)
    {
        var u = Norm(userId);
        await using var conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM yt_playlist_items WHERE user_id = $u AND playlist_id = $p; DELETE FROM yt_playlists WHERE user_id = $u AND playlist_id = $p;";
        cmd.Parameters.AddWithValue("$u", u);
        cmd.Parameters.AddWithValue("$p", playlistId);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task AddToPlaylistAsync(string userId, string playlistId, YouTubeVideoItem video, CancellationToken cancellationToken = default)
    {
        var u = Norm(userId);
        if (string.Equals(playlistId, "WL", StringComparison.OrdinalIgnoreCase))
        {
            await CreatePlaylistAsync(u, "Watch Later", "Self-hosted Watch Later", "WL", cancellationToken).ConfigureAwait(false);
        }

        await using var conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO yt_playlist_items (user_id, playlist_id, video_id, title, channel_id, channel_title, thumbnail_url, duration_seconds, added_at)
            VALUES ($u, $p, $v, $t, $cid, $ct, $img, $dur, $ts)
            ON CONFLICT(user_id, playlist_id, video_id) DO UPDATE SET title = excluded.title, added_at = excluded.added_at
            """;
        cmd.Parameters.AddWithValue("$u", u);
        cmd.Parameters.AddWithValue("$p", playlistId);
        cmd.Parameters.AddWithValue("$v", video.VideoId);
        cmd.Parameters.AddWithValue("$t", video.Title ?? video.VideoId);
        cmd.Parameters.AddWithValue("$cid", video.ChannelId ?? string.Empty);
        cmd.Parameters.AddWithValue("$ct", video.ChannelTitle ?? string.Empty);
        cmd.Parameters.AddWithValue("$img", string.IsNullOrWhiteSpace(video.ThumbnailUrl) ? $"https://i.ytimg.com/vi/{video.VideoId}/hqdefault.jpg" : video.ThumbnailUrl);
        cmd.Parameters.AddWithValue("$dur", video.DurationSeconds);
        cmd.Parameters.AddWithValue("$ts", DateTime.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveFromPlaylistAsync(string userId, string playlistId, string videoId, CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM yt_playlist_items WHERE user_id = $u AND playlist_id = $p AND video_id = $v";
        cmd.Parameters.AddWithValue("$u", Norm(userId));
        cmd.Parameters.AddWithValue("$p", playlistId);
        cmd.Parameters.AddWithValue("$v", videoId);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<List<YouTubeVideoItem>> GetPlaylistItemsAsync(string userId, string playlistId, CancellationToken cancellationToken = default)
    {
        var list = new List<YouTubeVideoItem>();
        await using var conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT video_id, title, channel_id, channel_title, thumbnail_url, duration_seconds
            FROM yt_playlist_items
            WHERE user_id = $u AND playlist_id = $p
            ORDER BY added_at DESC
            """;
        cmd.Parameters.AddWithValue("$u", Norm(userId));
        cmd.Parameters.AddWithValue("$p", playlistId);
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new YouTubeVideoItem
            {
                VideoId = r.GetString(0),
                Title = r.GetString(1),
                ChannelId = r.GetString(2),
                ChannelTitle = r.GetString(3),
                ThumbnailUrl = r.GetString(4),
                DurationSeconds = r.GetInt64(5)
            });
        }

        return list;
    }

    public async Task<List<YouTubeVideoItem>> GetLikedVideosAsync(string userId, int limit = 100, CancellationToken cancellationToken = default)
    {
        var list = new List<YouTubeVideoItem>();
        await using var conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT video_id, title, channel_id, channel_title, thumbnail_url, duration_seconds
            FROM yt_likes
            WHERE user_id = $u
            ORDER BY liked_at DESC
            LIMIT $lim
            """;
        cmd.Parameters.AddWithValue("$u", Norm(userId));
        cmd.Parameters.AddWithValue("$lim", limit);
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new YouTubeVideoItem
            {
                VideoId = r.GetString(0),
                Title = r.GetString(1),
                ChannelId = r.GetString(2),
                ChannelTitle = r.GetString(3),
                ThumbnailUrl = r.GetString(4),
                DurationSeconds = r.GetInt64(5)
            });
        }

        return list;
    }

    public async Task<bool> IsLikedAsync(string userId, string videoId, CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM yt_likes WHERE user_id = $u AND video_id = $v LIMIT 1";
        cmd.Parameters.AddWithValue("$u", Norm(userId));
        cmd.Parameters.AddWithValue("$v", videoId);
        return await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) != null;
    }

    public async Task SetLikeAsync(string userId, YouTubeVideoItem video, bool liked, CancellationToken cancellationToken = default)
    {
        var u = Norm(userId);
        await using var conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        if (!liked)
        {
            cmd.CommandText = "DELETE FROM yt_likes WHERE user_id = $u AND video_id = $v";
            cmd.Parameters.AddWithValue("$u", u);
            cmd.Parameters.AddWithValue("$v", video.VideoId);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        cmd.CommandText = """
            INSERT INTO yt_likes (user_id, video_id, title, channel_id, channel_title, thumbnail_url, duration_seconds, liked_at)
            VALUES ($u, $v, $t, $cid, $ct, $img, $dur, $ts)
            ON CONFLICT(user_id, video_id) DO UPDATE SET liked_at = excluded.liked_at, title = excluded.title
            """;
        cmd.Parameters.AddWithValue("$u", u);
        cmd.Parameters.AddWithValue("$v", video.VideoId);
        cmd.Parameters.AddWithValue("$t", video.Title ?? video.VideoId);
        cmd.Parameters.AddWithValue("$cid", video.ChannelId ?? string.Empty);
        cmd.Parameters.AddWithValue("$ct", video.ChannelTitle ?? string.Empty);
        cmd.Parameters.AddWithValue("$img", string.IsNullOrWhiteSpace(video.ThumbnailUrl) ? $"https://i.ytimg.com/vi/{video.VideoId}/hqdefault.jpg" : video.ThumbnailUrl);
        cmd.Parameters.AddWithValue("$dur", video.DurationSeconds);
        cmd.Parameters.AddWithValue("$ts", DateTime.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<List<YouTubeHistoryRecord>> GetHistoryAsync(string userId, int limit = 100, CancellationToken cancellationToken = default)
    {
        var list = new List<YouTubeHistoryRecord>();
        await using var conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT user_id, video_id, title, channel_id, channel_title, thumbnail_url, duration_seconds, position_seconds, watched_at
            FROM yt_history
            WHERE user_id = $u
            ORDER BY watched_at DESC
            LIMIT $lim
            """;
        cmd.Parameters.AddWithValue("$u", Norm(userId));
        cmd.Parameters.AddWithValue("$lim", limit);
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new YouTubeHistoryRecord(
                r.GetString(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.GetString(4),
                r.GetString(5),
                r.GetInt64(6),
                r.GetInt64(7),
                DateTime.TryParse(r.GetString(8), out var dt) ? dt.ToUniversalTime() : DateTime.UtcNow));
        }

        return list;
    }

    public async Task RecordPlaybackAsync(string userId, YouTubeVideoItem video, long positionSeconds, CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO yt_history (user_id, video_id, title, channel_id, channel_title, thumbnail_url, duration_seconds, position_seconds, watched_at)
            VALUES ($u, $v, $t, $cid, $ct, $img, $dur, $pos, $ts)
            ON CONFLICT(user_id, video_id) DO UPDATE SET
                title = excluded.title,
                position_seconds = excluded.position_seconds,
                watched_at = excluded.watched_at
            """;
        cmd.Parameters.AddWithValue("$u", Norm(userId));
        cmd.Parameters.AddWithValue("$v", video.VideoId);
        cmd.Parameters.AddWithValue("$t", video.Title ?? video.VideoId);
        cmd.Parameters.AddWithValue("$cid", video.ChannelId ?? string.Empty);
        cmd.Parameters.AddWithValue("$ct", video.ChannelTitle ?? string.Empty);
        cmd.Parameters.AddWithValue("$img", string.IsNullOrWhiteSpace(video.ThumbnailUrl) ? $"https://i.ytimg.com/vi/{video.VideoId}/hqdefault.jpg" : video.ThumbnailUrl);
        cmd.Parameters.AddWithValue("$dur", video.DurationSeconds);
        cmd.Parameters.AddWithValue("$pos", positionSeconds);
        cmd.Parameters.AddWithValue("$ts", DateTime.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string Norm(string? userId) =>
        string.IsNullOrWhiteSpace(userId) ? "default" : userId.Replace("-", string.Empty, StringComparison.Ordinal).Trim().ToLowerInvariant();
}
