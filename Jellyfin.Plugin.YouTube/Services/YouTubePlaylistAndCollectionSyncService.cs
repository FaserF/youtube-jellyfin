using Jellyfin.Data.Enums;
using Jellyfin.Plugin.YouTube.Api;
using Jellyfin.Plugin.YouTube.Configuration;
using Jellyfin.Plugin.YouTube.Providers;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Playlists;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.YouTube.Services;

/// <summary>
/// Hosted service that synchronizes YouTube Watch Later, Liked Videos, and custom YouTube Playlists
/// directly into native Jellyfin Playlists and Jellyfin BoxSet Collections so all native Jellyfin tabs
/// (Playlists, Collections, Suggestions, Next Up, Continue Watching) are populated automatically.
/// </summary>
public class YouTubePlaylistAndCollectionSyncService : IHostedService
{
    private readonly IPlaylistManager _playlistManager;
    private readonly ICollectionManager _collectionManager;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<YouTubePlaylistAndCollectionSyncService> _logger;
    private readonly ILoggerFactory _loggerFactory;

    private readonly SemaphoreSlim _syncLock = new(1, 1);

    public YouTubePlaylistAndCollectionSyncService(
        IPlaylistManager playlistManager,
        ICollectionManager collectionManager,
        ILibraryManager libraryManager,
        IUserManager userManager,
        IHttpClientFactory httpClientFactory,
        ILogger<YouTubePlaylistAndCollectionSyncService> logger,
        ILoggerFactory loggerFactory)
    {
        _playlistManager = playlistManager;
        _collectionManager = collectionManager;
        _libraryManager = libraryManager;
        _userManager = userManager;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _loggerFactory = loggerFactory;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(25), cancellationToken).ConfigureAwait(false);
                await SyncAllAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Initial YouTube playlist and collection sync encountered a transient error");
            }
        }, cancellationToken);

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task SyncAllAsync(CancellationToken cancellationToken = default)
    {
        if (!await _syncLock.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();

            using var client = new YouTubeApiClient(
                _httpClientFactory.CreateClient("YouTube"),
                _loggerFactory.CreateLogger<YouTubeApiClient>());

            var allEpisodes = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Episode, BaseItemKind.Movie },
                Recursive = true
            });

            var videoMap = new Dictionary<string, BaseItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var ep in allEpisodes)
            {
                var vid = YouTubeIdKeys.GetVideoId(ep.ProviderIds) ?? YouTubeIdKeys.ExtractVideoIdFromPath(ep.Path);
                if (!string.IsNullOrWhiteSpace(vid) && !videoMap.ContainsKey(vid))
                {
                    videoMap[vid] = ep;
                }
            }

            if (videoMap.Count == 0)
            {
                return;
            }

            // Build list of all users to sync collections for
            var usersToSync = new List<string?>();
            var primaryUser = !string.IsNullOrWhiteSpace(config.PrimaryJellyfinUser) ? config.PrimaryJellyfinUser : null;
            if (!string.IsNullOrWhiteSpace(primaryUser))
            {
                usersToSync.Add(primaryUser);
            }

            foreach (var acct in config.UserAccounts ?? new List<YouTubeUserAccountEntry>())
            {
                if (string.IsNullOrWhiteSpace(acct.RefreshToken))
                {
                    continue;
                }

                var uKey = !string.IsNullOrWhiteSpace(acct.JellyfinUser) ? acct.JellyfinUser : acct.JellyfinUserId;
                if (string.IsNullOrWhiteSpace(uKey))
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(primaryUser) &&
                    string.Equals(PluginConfiguration.NormalizeId(uKey), PluginConfiguration.NormalizeId(primaryUser), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                usersToSync.Add(uKey);
            }

            if (usersToSync.Count == 0)
            {
                usersToSync.Add(null);
            }

            Guid.TryParse(config.PrimaryJellyfinUserId, out var userGuid);
            if (userGuid == Guid.Empty && !string.IsNullOrWhiteSpace(primaryUser))
            {
                var userObj = _userManager.GetUserByName(primaryUser);
                if (userObj != null)
                {
                    userGuid = userObj.Id;
                }
            }

            // Resolve Jellyfin user GUID for private per-user playlist isolation
            foreach (var userKey in usersToSync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var isOnlyUser = usersToSync.Count == 1;
                var collPrefix = (isOnlyUser || string.IsNullOrWhiteSpace(userKey)) ? "YouTube" : $"YouTube [{userKey}]";
                Guid? ownerUserId = null;
                if (!string.IsNullOrWhiteSpace(userKey))
                {
                    if (Guid.TryParse(userKey, out var parsedGuid))
                    {
                        ownerUserId = parsedGuid;
                    }
                    else
                    {
                        ownerUserId = _userManager.GetUserByName(userKey)?.Id;
                    }
                }
                else if (userGuid != Guid.Empty)
                {
                    ownerUserId = userGuid;
                }

                // 1. Sync feed-based private playlists
                var collectionFeeds = new (string Name, string BrowseId)[]
                {
                    ($"{collPrefix}: Watch Later", "VLWL"),
                    ($"{collPrefix}: Liked Videos", "VLLV"),
                    ($"{collPrefix}: Recommendations", "FEwhat_to_watch"),
                    ($"{collPrefix}: Subscriptions", "FEsubscriptions")
                };

                foreach (var (colName, browseId) in collectionFeeds)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var feedVideos = await client.GetBrowseFeedAsync(browseId, userKey, 30, cancellationToken).ConfigureAwait(false);
                        var itemIds = feedVideos
                            .Where(v => !string.IsNullOrWhiteSpace(v.VideoId) && videoMap.ContainsKey(v.VideoId))
                            .Select(v => videoMap[v.VideoId].Id)
                            .Distinct()
                            .ToList();

                        if (itemIds.Count > 0)
                        {
                            await UpsertPrivatePlaylistOrCollectionAsync(colName, itemIds, ownerUserId).ConfigureAwait(false);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Could not sync feed playlist '{Name}' for user {User}", colName, userKey ?? "anonymous");
                    }
                }

                // 2. Sync custom playlists privately per user
                try
                {
                    var customPlaylists = await client.GetUserPlaylistsAsync(userKey, 20, cancellationToken).ConfigureAwait(false);
                    foreach (var pl in customPlaylists)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var plVideos = await client.GetPlaylistVideosAsync(pl.PlaylistId, userKey, 30, cancellationToken).ConfigureAwait(false);
                        var itemIds = plVideos
                            .Where(v => !string.IsNullOrWhiteSpace(v.VideoId) && videoMap.ContainsKey(v.VideoId))
                            .Select(v => videoMap[v.VideoId].Id)
                            .Distinct()
                            .ToList();

                        if (itemIds.Count > 0)
                        {
                            await UpsertPrivatePlaylistOrCollectionAsync($"{collPrefix}: {pl.Title}", itemIds, ownerUserId).ConfigureAwait(false);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Could not sync custom playlists for user {User}", userKey ?? "anonymous");
                }
            }

            // 3. Sync Subscribed Channels into 'YouTube: Subscribed Channels' BoxSet Collection
            var allSeries = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Series },
                Recursive = true
            });
            var ytSeriesIds = allSeries
                .Where(s => s.Path != null && s.Path.Contains("[YouTubeChannel-", StringComparison.OrdinalIgnoreCase))
                .Select(s => s.Id)
                .Distinct()
                .ToList();

            if (ytSeriesIds.Count > 0)
            {
                await UpsertCollectionOnlyAsync("YouTube: Subscribed Channels", ytSeriesIds).ConfigureAwait(false);
            }

            // 4. Sync YouTube Music Tracks into Collections
            if (config.EnableYouTubeMusic && config.EnableYouTubeMusicPlaylistsSync)
            {
                var allAudio = _libraryManager.GetItemList(new InternalItemsQuery
                {
                    IncludeItemTypes = new[] { BaseItemKind.Audio },
                    Recursive = true
                });

                var audioMap = new Dictionary<string, BaseItem>(StringComparer.OrdinalIgnoreCase);
                foreach (var a in allAudio)
                {
                    var vid = YouTubeIdKeys.GetVideoId(a.ProviderIds) ?? YouTubeIdKeys.ExtractVideoIdFromPath(a.Path);
                    if (!string.IsNullOrWhiteSpace(vid) && !audioMap.ContainsKey(vid))
                    {
                        audioMap[vid] = a;
                    }
                }

                if (audioMap.Count > 0)
                {
                    var primaryKey = usersToSync.FirstOrDefault();
                    var musicFeeds = new (string Name, string BrowseId)[]
                    {
                        ("YouTube Music: Supermix & Charts", "FEmusic"),
                        ("YouTube Music: Liked Songs", "VLLV"),
                        ("YouTube Music: Listen Again", "FEhistory")
                    };

                    foreach (var (colName, browseId) in musicFeeds)
                    {
                        try
                        {
                            var tracks = await client.GetBrowseFeedAsync(browseId, primaryKey, 30, cancellationToken).ConfigureAwait(false);
                            var trackIds = tracks
                                .Where(v => !string.IsNullOrWhiteSpace(v.VideoId) && audioMap.ContainsKey(v.VideoId))
                                .Select(v => audioMap[v.VideoId].Id)
                                .Distinct()
                                .ToList();

                            if (trackIds.Count > 0)
                            {
                                await UpsertCollectionOnlyAsync(colName, trackIds).ConfigureAwait(false);
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogDebug(ex, "Could not sync YouTube Music collection '{Name}'", colName);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error in YouTubePlaylistAndCollectionSyncService");
        }
        finally
        {
            _syncLock.Release();
        }
    }



    private async Task UpsertPrivatePlaylistOrCollectionAsync(string name, List<Guid> itemIds, Guid? ownerUserId)
    {
        var usePrivate = Plugin.Instance?.Configuration?.UsePrivateUserPlaylists ?? true;
        if (usePrivate && ownerUserId.HasValue && ownerUserId.Value != Guid.Empty)
        {
            try
            {
                var existingPlaylists = _libraryManager.GetItemList(new InternalItemsQuery
                {
                    IncludeItemTypes = new[] { BaseItemKind.Playlist },
                    Recursive = true
                }).OfType<Playlist>().ToList();

                var playlist = existingPlaylists.FirstOrDefault(p =>
                    string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) &&
                    p.OwnerUserId == ownerUserId.Value);

                if (playlist == null)
                {
                    var created = await _playlistManager.CreatePlaylist(new PlaylistCreationRequest
                    {
                        Name = name,
                        UserId = ownerUserId.Value,
                        ItemIdList = itemIds,
                        Public = false
                    }).ConfigureAwait(false);
                    _logger.LogDebug("Created private YouTube playlist '{Name}' ({Id}) for user {UserId}", name, created.Id, ownerUserId.Value);
                    return;
                }

                var currentIds = playlist.LinkedChildren
                    .Where(c => c.ItemId.HasValue)
                    .Select(c => c.ItemId!.Value)
                    .ToHashSet();
                var toAdd = itemIds.Where(id => !currentIds.Contains(id)).ToList();
                if (toAdd.Count > 0)
                {
                    await _playlistManager.AddItemToPlaylistAsync(playlist.Id, toAdd, null, ownerUserId.Value).ConfigureAwait(false);
                }

                return;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not create/update private Jellyfin playlist '{Name}' for user {UserId}", name, ownerUserId.Value);
                return;
            }
        }

        await UpsertCollectionOnlyAsync(name, itemIds).ConfigureAwait(false);
    }

    private async Task UpsertCollectionOnlyAsync(string name, List<Guid> itemIds)
    {
        try
        {
            var existingBoxSets = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.BoxSet },
                CollapseBoxSetItems = false
            }).OfType<BoxSet>().ToList();

            var boxSet = existingBoxSets.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));
            if (boxSet == null)
            {
                boxSet = await _collectionManager.CreateCollectionAsync(new CollectionCreationOptions
                {
                    Name = name,
                    IsLocked = false
                }).ConfigureAwait(false);
            }

            var currentIds = boxSet.Children.Select(c => c.Id).ToHashSet();
            var toAdd = itemIds.Where(id => !currentIds.Contains(id)).ToList();
            if (toAdd.Count > 0)
            {
                await _collectionManager.AddToCollectionAsync(boxSet.Id, toAdd).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not create/update Jellyfin collection '{Name}'", name);
        }
    }
}
