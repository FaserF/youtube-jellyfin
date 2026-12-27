using System.Collections.Concurrent;
using System.Text.Json;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.YouTube.Api;
using Jellyfin.Plugin.YouTube.Configuration;
using Jellyfin.Plugin.YouTube.Providers;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.YouTube.Services;

public partial class YouTubeStartupService
{
    private static TypeOptions CreateYouTubeTypeOptions(string type) =>
        new()
        {
            Type = type,
            MetadataFetchers = new[] { "YouTube" },
            MetadataFetcherOrder = new[] { "YouTube" },
            ImageFetchers = new[] { "YouTube" },
            ImageFetcherOrder = new[] { "YouTube" }
        };

    private static void EnsureLibraryArtwork(string targetDir, bool isMusic)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(targetDir)) return;
            Directory.CreateDirectory(targetDir);
            var assembly = typeof(YouTubeStartupService).Assembly;
            var prefix = isMusic ? "music_" : "youtube_";
            var images = new[] { ($"{prefix}poster.png", "poster.png"), ($"{prefix}poster.png", "folder.png"), ($"{prefix}backdrop.png", "backdrop.png"), ($"{prefix}backdrop.png", "fanart.png"), ($"{prefix}banner.png", "banner.png"), ($"{prefix}logo.png", "logo.png") };
            foreach (var (res, file) in images)
            {
                var dst = Path.Combine(targetDir, file);
                var fullRes = assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(res, StringComparison.OrdinalIgnoreCase));
                if (fullRes == null) continue;
                using var stream = assembly.GetManifestResourceStream(fullRes);
                if (stream != null && (!File.Exists(dst) || new FileInfo(dst).Length != stream.Length))
                {
                    using var fs = File.Create(dst);
                    stream.CopyTo(fs);
                }
            }
        }
        catch
        {
            // Ignore artwork copy errors
        }
    }

    private async void OnPlaybackProgress(object? sender, PlaybackProgressEventArgs e)
    {
        try
        {
            var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
            if (!config.EnableSponsorBlock || e.Item == null || e.Session == null || !e.PlaybackPositionTicks.HasValue)
            {
                return;
            }

            var videoId = YouTubeIdKeys.GetVideoId(e.Item.ProviderIds) ?? YouTubeIdKeys.ExtractVideoIdFromPath(e.Item.Path);
            if (string.IsNullOrWhiteSpace(videoId) && e.Item.Path != null && e.Item.Path.Contains("/api/youtubePlugin/stream/", StringComparison.OrdinalIgnoreCase))
            {
                var parts = e.Item.Path.Split("/api/youtubePlugin/stream/", StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 1)
                {
                    videoId = parts[1].Split('/')[0];
                }
            }

            if (string.IsNullOrWhiteSpace(videoId))
            {
                return;
            }

            using var client = new YouTubeApiClient(_httpClientFactory.CreateClient("YouTube"), _loggerFactory.CreateLogger<YouTubeApiClient>());
            var segments = await client.GetSponsorBlockSegmentsAsync(videoId, CancellationToken.None).ConfigureAwait(false);
            if (segments.Count == 0)
            {
                return;
            }

            var currentSec = TimeSpan.FromTicks(e.PlaybackPositionTicks.Value).TotalSeconds;
            foreach (var seg in segments)
            {
                if (seg.EndSeconds > seg.StartSeconds + 1.0 &&
                    currentSec >= seg.StartSeconds &&
                    currentSec < seg.EndSeconds - 1.2)
                {
                    var skipKey = $"{e.Session.Id}_{videoId}_{seg.Uuid}";
                    if (_recentSkips.TryGetValue(skipKey, out var lastSkip) && (DateTime.UtcNow - lastSkip).TotalSeconds < 12)
                    {
                        return;
                    }

                    _recentSkips[skipKey] = DateTime.UtcNow;
                    var targetTicks = TimeSpan.FromSeconds(seg.EndSeconds).Ticks;

                    await _sessionManager.SendPlaystateCommand(
                        null,
                        e.Session.Id,
                        new PlaystateRequest
                        {
                            Command = PlaystateCommand.Seek,
                            SeekPositionTicks = targetTicks
                        },
                        CancellationToken.None).ConfigureAwait(false);

                    _logger.LogInformation("SponsorBlock auto-skipped segment [{Category}] ({Start:0.0}s -> {End:0.0}s) for video {VideoId} on session {Session}",
                        seg.Category, seg.StartSeconds, seg.EndSeconds, videoId, e.Session.DeviceName);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error in SponsorBlock playback progress handler");
        }
    }

    private async void OnUserDataSaved(object? sender, UserDataSaveEventArgs e)
    {
        try
        {
            var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
            if (config.HideFromContinueWatching && e.Item != null && e.UserData != null && e.UserData.PlaybackPositionTicks > 0)
            {
                if (YouTubeIdKeys.IsYouTubeItem(e.Item, e.Item.Path))
                {
                    var key = (e.UserId, e.Item.Id);
                    if (_clearingUserData.TryAdd(key, true))
                    {
                        try
                        {
                            e.UserData.PlaybackPositionTicks = 0;
                            var saveUser = _userManager.GetUserById(e.UserId);
                            if (saveUser != null)
                            {
                                _userDataManager.SaveUserData(saveUser, e.Item, e.UserData, UserDataSaveReason.PlaybackFinished, CancellationToken.None);
                            }

                            _logger.LogDebug("Auto-reset resume position to 0 for YouTube item '{ItemName}'", e.Item.Name);
                        }
                        finally
                        {
                            _clearingUserData.TryRemove(key, out _);
                        }
                    }
                }
            }

            if (!config.EnableFavoriteToLikeSync || e.Item == null || e.UserData == null)
            {
                return;
            }

            if (e.Item is Trailer || (e.Item.Path != null && e.Item.Path.Contains("-trailer", StringComparison.OrdinalIgnoreCase)))
            {
                return; // Always keep trailer playback/ratings anonymous
            }

            if (e.SaveReason != UserDataSaveReason.UpdateUserRating)
            {
                return;
            }

            var videoId = YouTubeIdKeys.GetVideoId(e.Item.ProviderIds) ?? YouTubeIdKeys.ExtractVideoIdFromPath(e.Item.Path);
            if (string.IsNullOrWhiteSpace(videoId))
            {
                return;
            }

            var userKey = e.UserId.Equals(Guid.Empty) ? (config.PrimaryJellyfinUser ?? string.Empty) : e.UserId.ToString("N");
            var rating = e.UserData.IsFavorite ? "like" : "none";

            using var client = new YouTubeApiClient(_httpClientFactory.CreateClient("YouTube"), _loggerFactory.CreateLogger<YouTubeApiClient>());
            await client.RateVideoAsync(videoId, rating, userKey, CancellationToken.None).ConfigureAwait(false);
            _logger.LogInformation("Synced Jellyfin Favorite={IsFav} -> YouTube Rating='{Rating}' for video {VideoId}", e.UserData.IsFavorite, rating, videoId);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error syncing Jellyfin favorite to YouTube like");
        }
    }

    private void OnPlaybackStopped(object? sender, PlaybackStopEventArgs e)
    {
        try
        {
            var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
            if (config.HideFromContinueWatching && e.Item != null && YouTubeIdKeys.IsYouTubeItem(e.Item, e.Item.Path))
            {
                var userId = e.Session?.UserId;
                if (userId.HasValue && !userId.Value.Equals(Guid.Empty))
                {
                    var stopUser = _userManager.GetUserById(userId.Value);
                    if (stopUser != null && ResetItemResume(stopUser, e.Item))
                    {
                        _logger.LogInformation("Cleared resume position on stop for YouTube item '{Item}'", e.Item.Name);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error clearing YouTube playback position on stop");
        }
    }

    public void SweepResumeItemsIfEnabled()
    {
        try
        {
            var config = Plugin.Instance?.Configuration;
            if (config?.HideFromContinueWatching != true)
            {
                return;
            }

            var items = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Episode, BaseItemKind.Movie, BaseItemKind.Audio, BaseItemKind.Trailer },
                Recursive = true
            });

            var users = _userManager.GetUsers().ToList();
            var cleared = 0;
            foreach (var item in items)
            {
                if (!YouTubeIdKeys.IsYouTubeItem(item, item.Path))
                {
                    continue;
                }

                foreach (var user in users)
                {
                    if (ResetItemResume(user, item))
                    {
                        cleared++;
                    }
                }
            }

            if (cleared > 0)
            {
                _logger.LogInformation("Swept and cleared {Count} YouTube resume entries from Continue Watching", cleared);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error sweeping YouTube resume items");
        }
    }

    private bool ResetItemResume(User user, BaseItem item)
    {
        var data = _userDataManager.GetUserData(user, item);
        if (data != null && data.PlaybackPositionTicks > 0)
        {
            data.PlaybackPositionTicks = 0;
            _userDataManager.SaveUserData(user, item, data, UserDataSaveReason.PlaybackFinished, CancellationToken.None);
            return true;
        }

        return false;
    }
}
