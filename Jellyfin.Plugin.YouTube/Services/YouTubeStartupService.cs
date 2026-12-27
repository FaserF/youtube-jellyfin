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

/// <summary>
/// Startup &amp; background service for YouTube OAuth, script injection, and library artwork.
/// </summary>
public partial class YouTubeStartupService : IHostedService
{
    private readonly IServerApplicationPaths _appPaths;
    private readonly ISessionManager _sessionManager;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserDataManager _userDataManager;
    private readonly IUserManager _userManager;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<YouTubeStartupService> _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly IDirectoryService? _directoryService;

    private static readonly ConcurrentDictionary<string, DateTime> _recentSkips = new();
    private static readonly ConcurrentDictionary<(Guid UserId, Guid ItemId), bool> _clearingUserData = new();

    public static YouTubeStartupService? Instance { get; private set; }

    public YouTubeStartupService(
        IServerApplicationPaths appPaths,
        ISessionManager sessionManager,
        ILibraryManager libraryManager,
        IUserDataManager userDataManager,
        IUserManager userManager,
        IHttpClientFactory httpClientFactory,
        ILogger<YouTubeStartupService> logger,
        ILoggerFactory loggerFactory,
        IDirectoryService? directoryService = null)
    {
        _appPaths = appPaths;
        _sessionManager = sessionManager;
        _libraryManager = libraryManager;
        _userDataManager = userDataManager;
        _userManager = userManager;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _loggerFactory = loggerFactory;
        _directoryService = directoryService;
        Instance = this;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var ytDlpPath = YouTubeApiClient.ResolveYtDlpBinary(config);
        if (File.Exists(ytDlpPath))
        {
            _logger.LogInformation("YouTube Plugin: Found yt-dlp binary at '{Path}'", ytDlpPath);
        }
        else
        {
            _logger.LogWarning("YouTube Plugin: yt-dlp binary not found at '{Path}'. YouTube playback may fail until installed in /config/bin/yt-dlp", ytDlpPath);
        }

        TryBootstrapSeedAccount();
        TryInjectIndexHtmlScript();
        await EnsureYouTubeLibraryAsync().ConfigureAwait(false);
        await EnsureYouTubeMusicLibraryAsync().ConfigureAwait(false);

        _sessionManager.PlaybackProgress += OnPlaybackProgress;
        _sessionManager.PlaybackStopped += OnPlaybackStopped;
        _userDataManager.UserDataSaved += OnUserDataSaved;

        _ = Task.Run(async () =>
        {
            await Task.Delay(5000).ConfigureAwait(false);
            SweepResumeItemsIfEnabled();
        });
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _sessionManager.PlaybackProgress -= OnPlaybackProgress;
        _sessionManager.PlaybackStopped -= OnPlaybackStopped;
        _userDataManager.UserDataSaved -= OnUserDataSaved;
        return Task.CompletedTask;
    }

    private void TryBootstrapSeedAccount()
    {
        try
        {
            var config = Plugin.Instance?.Configuration;
            if (config == null)
            {
                return;
            }

            var seedFile = File.Exists("/config/data/plugins/YouTube/oauth_seed.json")
                ? "/config/data/plugins/YouTube/oauth_seed.json"
                : null;

            if (seedFile != null)
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(seedFile));
                var root = doc.RootElement;
                var clientId = root.TryGetProperty("clientId", out var cid) ? cid.GetString() ?? string.Empty : string.Empty;
                var clientSecret = root.TryGetProperty("clientSecret", out var cs) ? cs.GetString() ?? string.Empty : string.Empty;
                var refreshToken = root.TryGetProperty("refreshToken", out var rt) ? rt.GetString() ?? string.Empty : string.Empty;
                var accountName = root.TryGetProperty("accountName", out var an) ? an.GetString() ?? "Primary Account" : "Primary Account";
                var targetUser = root.TryGetProperty("jellyfinUser", out var ju) ? ju.GetString() : null;
                if (string.IsNullOrWhiteSpace(targetUser))
                {
                    targetUser = config.PrimaryJellyfinUser;
                }

                if (!string.IsNullOrWhiteSpace(targetUser))
                {
                    config.PrimaryJellyfinUser = targetUser;
                }

                if (!string.IsNullOrWhiteSpace(refreshToken))
                {
                    if (string.IsNullOrWhiteSpace(config.PersistedRefreshToken))
                    {
                        config.PersistedRefreshToken = refreshToken;
                    }

                    if (!string.IsNullOrWhiteSpace(clientId))
                    {
                        config.OAuthClientId = clientId;
                    }

                    if (!string.IsNullOrWhiteSpace(clientSecret))
                    {
                        config.OAuthClientSecret = clientSecret;
                    }

                    config.UserAccounts ??= new List<YouTubeUserAccountEntry>();
                    var userEntry = config.UserAccounts.FirstOrDefault(u =>
                        string.Equals(u.JellyfinUser, targetUser, StringComparison.OrdinalIgnoreCase));
                    if (userEntry == null)
                    {
                        userEntry = new YouTubeUserAccountEntry
                        {
                            JellyfinUser = targetUser,
                            JellyfinUserId = config.PrimaryJellyfinUserId ?? string.Empty,
                            AccountName = accountName,
                            ClientId = clientId,
                            ClientSecret = clientSecret,
                            RefreshToken = refreshToken
                        };
                        config.UserAccounts.Add(userEntry);
                    }
                    else if (string.IsNullOrWhiteSpace(userEntry.RefreshToken))
                    {
                        userEntry.ClientId = clientId;
                        userEntry.ClientSecret = clientSecret;
                        userEntry.RefreshToken = refreshToken;
                        userEntry.AccountName = accountName;
                    }

                    Plugin.Instance?.SaveConfiguration();
                    _logger.LogInformation("Linked YouTube OAuth account '{Account}' to Jellyfin user '{User}'", accountName, targetUser);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not bootstrap primary YouTube OAuth seed");
        }
    }

    private void TryInjectIndexHtmlScript()
    {
        try
        {
            var webPath = _appPaths.WebPath;
            if (string.IsNullOrWhiteSpace(webPath))
            {
                return;
            }

            var indexFile = Path.Combine(webPath, "index.html");
            if (!File.Exists(indexFile))
            {
                return;
            }

            const string scriptTag = "<script src=\"/api/youtubePlugin/Script\" defer></script>";
            FaserF.Jellyfin.Common.Web.WebIndexInjector.EnsureInjected(indexFile, "/api/youtubePlugin/Script", scriptTag, _logger);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not inject script into index.html");
        }
    }

    private async Task EnsureYouTubeLibraryAsync()
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        if (!config.EnableYouTubeLibrary || string.IsNullOrWhiteSpace(config.StrmLibraryPath))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(config.StrmLibraryPath);
            EnsureLibraryArtwork(config.StrmLibraryPath, isMusic: false);

            var vfs = _libraryManager.GetVirtualFolders();
            var existingVf = vfs.FirstOrDefault(v => string.Equals(v.Name, "YouTube", StringComparison.OrdinalIgnoreCase));
            var needsRecreate = existingVf == null ||
                                existingVf.LibraryOptions == null ||
                                existingVf.LibraryOptions.EnableAutomaticSeriesGrouping ||
                                (existingVf.Locations != null && existingVf.Locations.Length > 1);

            if (existingVf != null && needsRecreate)
            {
                await _libraryManager.RemoveVirtualFolder("YouTube", false).ConfigureAwait(false);
                existingVf = null;
            }

            if (existingVf == null)
            {
#pragma warning disable CS0618
                var libraryOptions = new LibraryOptions
                {
                    EnableInternetProviders = true,
                    EnableRealtimeMonitor = false,
                    SaveLocalMetadata = false,
                    PathInfos = new[] { new MediaPathInfo { Path = config.StrmLibraryPath } },
                    TypeOptions = new[] { CreateYouTubeTypeOptions("Series"), CreateYouTubeTypeOptions("Season"), CreateYouTubeTypeOptions("Episode") }
                };
#pragma warning restore CS0618

                await _libraryManager.AddVirtualFolder("YouTube", CollectionTypeOptions.tvshows, libraryOptions, true).ConfigureAwait(false);
                _logger.LogInformation("Created native YouTube media library pointing to {Path}", config.StrmLibraryPath);
                await ScheduledTasks.SyncYouTubeStrmTask.QueueTargetedRefreshAsync(_libraryManager, _directoryService, _logger, new[] { config.StrmLibraryPath }, CancellationToken.None).ConfigureAwait(false);
            }

            EnsureLibraryArtwork("/config/data/root/default/YouTube", isMusic: false);

            if (config.EnableStrmSync)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(60)).ConfigureAwait(false);
                        using var client = new YouTubeApiClient(_httpClientFactory.CreateClient("YouTube"), _loggerFactory.CreateLogger<YouTubeApiClient>());
                        var added = await ScheduledTasks.SyncYouTubeStrmTask.PerformSyncAsync(client, config, _logger, CancellationToken.None, skipPrune: _libraryManager.IsScanRunning).ConfigureAwait(false);
                        if (added > 0 && !_libraryManager.IsScanRunning)
                        {
                            await ScheduledTasks.SyncYouTubeStrmTask.QueueTargetedRefreshAsync(_libraryManager, _directoryService, _logger, new[] { config.StrmLibraryPath }, CancellationToken.None).ConfigureAwait(false);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Initial YouTube .strm sync encountered an error");
                    }
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to automatically create YouTube media library");
        }
    }

    private async Task EnsureYouTubeMusicLibraryAsync()
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        if (!config.EnableYouTubeMusic || !config.EnableYouTubeMusicLibrary || string.IsNullOrWhiteSpace(config.YouTubeMusicLibraryPath))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(config.YouTubeMusicLibraryPath);
            EnsureLibraryArtwork(config.YouTubeMusicLibraryPath, isMusic: true);

            var vfs = _libraryManager.GetVirtualFolders();
            var existingVf = vfs.FirstOrDefault(v => string.Equals(v.Name, "YouTube Music", StringComparison.OrdinalIgnoreCase));

            if (existingVf == null)
            {
#pragma warning disable CS0618
                var libraryOptions = new LibraryOptions
                {
                    EnableInternetProviders = true,
                    EnableRealtimeMonitor = false,
                    SaveLocalMetadata = false,
                    PathInfos = new[] { new MediaPathInfo { Path = config.YouTubeMusicLibraryPath } },
                    TypeOptions = new[] { CreateYouTubeTypeOptions("MusicArtist"), CreateYouTubeTypeOptions("MusicAlbum"), CreateYouTubeTypeOptions("Audio") }
                };
#pragma warning restore CS0618

                await _libraryManager.AddVirtualFolder("YouTube Music", CollectionTypeOptions.music, libraryOptions, true).ConfigureAwait(false);
                _logger.LogInformation("Created native YouTube Music media library pointing to {Path}", config.YouTubeMusicLibraryPath);
                await ScheduledTasks.SyncYouTubeStrmTask.QueueTargetedRefreshAsync(_libraryManager, _directoryService, _logger, new[] { config.YouTubeMusicLibraryPath }, CancellationToken.None).ConfigureAwait(false);
            }

            EnsureLibraryArtwork("/config/data/root/default/YouTube Music", isMusic: true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to automatically create YouTube Music media library");
        }
    }

}
