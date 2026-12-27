using System.Text.RegularExpressions;
using Jellyfin.Plugin.YouTube.Api;
using Jellyfin.Plugin.YouTube.Configuration;
using Jellyfin.Plugin.YouTube.Models;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.YouTube.ScheduledTasks;

public partial class SyncYouTubeStrmTask : IScheduledTask
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILibraryManager _libraryManager;
    private readonly IDirectoryService? _directoryService;
    private readonly ILogger<SyncYouTubeStrmTask> _logger;
    private readonly ILoggerFactory _loggerFactory;

    public SyncYouTubeStrmTask(
        IHttpClientFactory httpClientFactory,
        ILibraryManager libraryManager,
        ILogger<SyncYouTubeStrmTask> logger,
        ILoggerFactory loggerFactory,
        IDirectoryService? directoryService = null)
    {
        _httpClientFactory = httpClientFactory;
        _libraryManager = libraryManager;
        _logger = logger;
        _loggerFactory = loggerFactory;
        _directoryService = directoryService;
    }

    public string Name => "Sync YouTube Subscriptions & Feeds to .strm Library";
    public string Key => "SyncYouTubeStrmTask";
    public string Description => "Syncs Home, Subscriptions, Continue Watching, Watch Later, Liked Videos, Trending, and Subscribed Channels into lightweight .strm pointers for the native YouTube Jellyfin library.";
    public string Category => "YouTube";

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        progress.Report(5);
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        using var client = new YouTubeApiClient(_httpClientFactory.CreateClient("YouTube"), _loggerFactory.CreateLogger<YouTubeApiClient>());
        var added = await PerformSyncAsync(client, config, _logger, cancellationToken, skipPrune: _libraryManager.IsScanRunning).ConfigureAwait(false);
        if (added > 0 && !_libraryManager.IsScanRunning)
        {
            await QueueTargetedRefreshAsync(_libraryManager, _directoryService, _logger, new[] { config.StrmLibraryPath, config.YouTubeMusicLibraryPath }, cancellationToken).ConfigureAwait(false);
        }
        progress.Report(100);
    }

    internal static async Task QueueTargetedRefreshAsync(
        ILibraryManager? libraryManager,
        IDirectoryService? directoryService,
        ILogger logger,
        IEnumerable<string?> targetPaths,
        CancellationToken cancellationToken = default)
    {
        if (libraryManager == null || libraryManager.IsScanRunning)
        {
            return;
        }

        using var coordinator = new FaserF.Jellyfin.Common.Library.DebouncedRefreshCoordinator(libraryManager, libraryMonitor: null, directoryService, logger);
        coordinator.ReportChangedPaths(targetPaths);
        await coordinator.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<int> PerformSyncAsync(
        YouTubeApiClient client,
        PluginConfiguration config,
        ILogger logger,
        CancellationToken cancellationToken,
        bool skipPrune = false)
    {
        var baseDir = !string.IsNullOrWhiteSpace(config.StrmLibraryPath) ? config.StrmLibraryPath : "/data/youtube";
        Directory.CreateDirectory(baseDir);

        var totalAdded = 0;

        // Build list of all users to sync: primary + all linked accounts
        var usersToSync = new List<(string? UserKey, string TargetDir)>();

        // Legacy primary user → writes into root dir for backward compat
        var primaryUser = !string.IsNullOrWhiteSpace(config.PrimaryJellyfinUser) ? config.PrimaryJellyfinUser : null;
        if (!string.IsNullOrWhiteSpace(primaryUser))
        {
            usersToSync.Add((primaryUser, baseDir));
        }

        // All explicitly linked multi-user accounts → per-user subdirs
        foreach (var acct in config.UserAccounts ?? new List<Configuration.YouTubeUserAccountEntry>())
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

            // Skip if this is the same as the primary user (already in root)
            if (!string.IsNullOrWhiteSpace(primaryUser) &&
                string.Equals(PluginConfiguration.NormalizeId(uKey), PluginConfiguration.NormalizeId(primaryUser), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var userDir = Path.Combine(baseDir, SanitizeFileName(uKey));
            Directory.CreateDirectory(userDir);
            usersToSync.Add((uKey, userDir));
        }

        // If no users configured, still run a public/anonymous sync in root
        if (usersToSync.Count == 0)
        {
            usersToSync.Add((null, baseDir));
        }

        foreach (var (userKey, targetDir) in usersToSync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            totalAdded += await PerformSyncForUserAsync(client, config, logger, cancellationToken, skipPrune, userKey, targetDir).ConfigureAwait(false);
        }

        if (config.EnableYouTubeMusic && config.EnableYouTubeMusicLibrary)
        {
            totalAdded += await PerformMusicSyncAsync(client, config, logger, cancellationToken).ConfigureAwait(false);
        }

        if (config.EnablePublicLibrary)
        {
            totalAdded += await PerformPublicSyncAsync(client, config, logger, cancellationToken, skipPrune).ConfigureAwait(false);
        }

        return totalAdded;
    }

    private static async Task<int> PerformSyncForUserAsync(
        YouTubeApiClient client,
        PluginConfiguration config,
        ILogger logger,
        CancellationToken cancellationToken,
        bool skipPrune,
        string? userKey,
        string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        var totalAdded = 0;

        var watchLaterLimit = config.MaxWatchLaterVideos > 0 ? config.MaxWatchLaterVideos : 200;

        // 1. Sync SmartTube Virtual Feed Categories as top-level Shows so they appear at the top of the YouTube Library
        var feedSections = new (string BrowseId, string FolderName, int Limit)[]
        {
            ("FEwhat_to_watch", "01 - Home & Empfehlungen", 25),
            ("FEsubscriptions", "02 - Abo-Feed (Neueste Videos)", 30),
            ("FEhistory", "03 - Weiteransehen & Verlauf", 25),
            ("VLWL", "04 - Später ansehen (Watch Later)", watchLaterLimit),
            ("VLLV", "05 - Videos, die ich mag (Liked)", 25),
            ("FEtrending", "06 - Trends (Deutschland)", 20)
        };

        foreach (var (browseId, folderName, limit) in feedSections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var feedVideos = await client.GetBrowseFeedAsync(browseId, userKey, limit, cancellationToken).ConfigureAwait(false);
                if (feedVideos.Count == 0)
                {
                    continue;
                }

                var seasonDir = Path.Combine(targetDir, folderName, "Season 01");
                Directory.CreateDirectory(seasonDir);
                totalAdded += await WriteStrmVideosAsync(seasonDir, feedVideos, config, cancellationToken, skipPrune).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not sync YouTube feed section {FolderName} for user {User}", folderName, userKey ?? "anonymous");
            }
        }

        // 1b. Sync Upcoming Livestreams & Scheduled Uploads
        try
        {
            var upcomingVideos = await client.GetBrowseFeedAsync("FElive", userKey, 15, cancellationToken).ConfigureAwait(false);
            if (upcomingVideos.Count == 0)
            {
                upcomingVideos = await client.GetBrowseFeedAsync("FEtrending", userKey, 10, cancellationToken).ConfigureAwait(false);
            }

            if (upcomingVideos.Count > 0)
            {
                var upcomingDir = Path.Combine(targetDir, "07 - Geplante Streams & Live (Upcoming)", "Season 01");
                Directory.CreateDirectory(upcomingDir);
                totalAdded += await WriteStrmVideosAsync(upcomingDir, upcomingVideos, config, cancellationToken, skipPrune).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not sync YouTube upcoming section for user {User}", userKey ?? "anonymous");
        }

        // 2. Sync Subscribed Channels (A-Z) as individual Series folders
        var maxChannels = config.MaxSubscribedChannels > 0 ? config.MaxSubscribedChannels : 0;
        var videosPerChannel = config.VideosPerSubscribedChannel > 0 ? config.VideosPerSubscribedChannel : 50;
        var channels = await client.GetSubscribedChannelsAsync(userKey, maxChannels, cancellationToken).ConfigureAwait(false);
        channels = PrioritizeChannels(channels, config.PriorityChannels, maxChannels);
        var syncedChannelIds = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        await FaserF.Jellyfin.Common.Concurrency.BoundedParallel.ForEachAsync(channels, maxConcurrency: 4, async (ch, ct) =>
        {
            syncedChannelIds.TryAdd(ch.ChannelId, 0);
            var safeChan = SanitizeFileName(ch.Title);
            var chanDir = Path.Combine(targetDir, $"{safeChan} [YouTubeChannel-{ch.ChannelId}]");
            var seasonDir = Path.Combine(chanDir, "Season 01");
            Directory.CreateDirectory(seasonDir);

            var videos = await client.GetChannelRssFeedAsync(ch.ChannelId, videosPerChannel, ct).ConfigureAwait(false);
            var added = await WriteStrmVideosAsync(seasonDir, videos, config, ct, skipPrune).ConfigureAwait(false);
            Interlocked.Add(ref totalAdded, added);
        }, cancellationToken).ConfigureAwait(false);

        // 2b. Also ensure any existing channel directories already on disk have their latest videos populated
        try
        {
            if (Directory.Exists(targetDir))
            {
                var diskChannels = Directory.GetDirectories(targetDir, "*[YouTubeChannel-*]")
                    .Select(cDir => (Dir: cDir, Match: Regex.Match(Path.GetFileName(cDir), @"\[YouTubeChannel-([^\]]+)\]")))
                    .Where(x => x.Match.Success && !syncedChannelIds.ContainsKey(x.Match.Groups[1].Value))
                    .ToList();

                await FaserF.Jellyfin.Common.Concurrency.BoundedParallel.ForEachAsync(diskChannels, maxConcurrency: 4, async (entry, ct) =>
                {
                    var cid = entry.Match.Groups[1].Value;
                    var seasonDir = Path.Combine(entry.Dir, "Season 01");
                    Directory.CreateDirectory(seasonDir);
                    var videos = await client.GetChannelRssFeedAsync(cid, videosPerChannel, ct).ConfigureAwait(false);
                    if (videos.Count > 0)
                    {
                        var added = await WriteStrmVideosAsync(seasonDir, videos, config, ct, skipPrune).ConfigureAwait(false);
                        Interlocked.Add(ref totalAdded, added);
                        syncedChannelIds.TryAdd(cid, 0);
                    }
                }, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Error scanning existing on-disk channel directories for user {User}", userKey ?? "anonymous");
        }

        // 3. Sync User's Custom YouTube Playlists as Shows
        try
        {
            var playlists = await client.GetUserPlaylistsAsync(userKey, 20, cancellationToken).ConfigureAwait(false);
            await FaserF.Jellyfin.Common.Concurrency.BoundedParallel.ForEachAsync(playlists, maxConcurrency: 4, async (pl, ct) =>
            {
                var plVideos = await client.GetPlaylistVideosAsync(pl.PlaylistId, userKey, 25, ct).ConfigureAwait(false);
                if (plVideos.Count == 0)
                {
                    return;
                }

                var safePl = SanitizeFileName(pl.Title);
                var plDir = Path.Combine(targetDir, $"Playlist - {safePl} [YouTubePlaylist-{pl.PlaylistId}]", "Season 01");
                Directory.CreateDirectory(plDir);
                var added = await WriteStrmVideosAsync(plDir, plVideos, config, ct, skipPrune).ConfigureAwait(false);
                Interlocked.Add(ref totalAdded, added);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not sync custom YouTube playlists for user {User}", userKey ?? "anonymous");
        }

        logger.LogInformation(
            "YouTube .strm sync for user '{User}': {Added} new .strm pointers across feeds and {Channels} subscribed channels",
            userKey ?? "anonymous", totalAdded, channels.Count);

        return totalAdded;
    }

    public static async Task<int> PerformPublicSyncAsync(
        YouTubeApiClient client,
        PluginConfiguration config,
        ILogger logger,
        CancellationToken cancellationToken,
        bool skipPrune = false)
    {
        var baseDir = !string.IsNullOrWhiteSpace(config.StrmLibraryPath) ? config.StrmLibraryPath : "/data/youtube";
        var subdir = !string.IsNullOrWhiteSpace(config.PublicLibraryStrmSubdir) ? config.PublicLibraryStrmSubdir : "_public";
        var publicDir = Path.Combine(baseDir, subdir);
        Directory.CreateDirectory(publicDir);

        var limit = config.PublicLibraryMaxItemsPerFeed > 0 ? config.PublicLibraryMaxItemsPerFeed : 20;
        var totalAdded = 0;

        var feedSources = new List<(string BrowseId, string FolderName, bool Enabled)>
        {
            ("FEtrending",         "🔥 Trending",   config.PublicLibraryEnableTrending),
            ("FEmost_viewed",      "📈 Most Viewed", config.PublicLibraryEnableMostViewed),
            ("FEgaming",           "🎮 Gaming",      config.PublicLibraryEnableGaming),
            ("FEmusic",            "🎵 Music",       config.PublicLibraryEnableMusic),
        };

        foreach (var (browseId, folderName, enabled) in feedSources)
        {
            if (!enabled)
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var videos = await client.GetBrowseFeedAsync(browseId, null, limit, cancellationToken).ConfigureAwait(false);
                if (videos.Count > 0)
                {
                    var seasonDir = Path.Combine(publicDir, folderName, "Season 01");
                    Directory.CreateDirectory(seasonDir);
                    totalAdded += await WriteStrmVideosAsync(seasonDir, videos, config, cancellationToken, skipPrune).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not sync public YouTube feed {Feed}", browseId);
            }
        }

        // News (country-specific)
        if (config.PublicLibraryEnableNews)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var country = !string.IsNullOrWhiteSpace(config.PublicLibraryNewsCountry)
                    ? config.PublicLibraryNewsCountry.ToUpperInvariant()
                    : "DE";
                var newsVideos = await client.GetBrowseFeedAsync("FEnews_top_stories", null, limit, cancellationToken).ConfigureAwait(false);
                if (newsVideos.Count > 0)
                {
                    var newsDir = Path.Combine(publicDir, $"📰 News ({country})", "Season 01");
                    Directory.CreateDirectory(newsDir);
                    totalAdded += await WriteStrmVideosAsync(newsDir, newsVideos, config, cancellationToken, skipPrune).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not sync public YouTube news feed");
            }
        }

        // Custom channels (comma-separated channel IDs or @handles)
        if (!string.IsNullOrWhiteSpace(config.PublicLibraryCustomChannels))
        {
            var channelTokens = config.PublicLibraryCustomChannels
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .ToList();

            foreach (var channelToken in channelTokens)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    // Strip leading @ if present — GetChannelRssFeedAsync handles both IDs and handles
                    var channelId = channelToken.TrimStart('@');
                    var videos = await client.GetChannelRssFeedAsync(channelId, limit, cancellationToken).ConfigureAwait(false);
                    if (videos.Count > 0)
                    {
                        var safeTitle = SanitizeFileName(channelToken);
                        var chanDir = Path.Combine(publicDir, $"{safeTitle} [YouTubeChannel-{channelId}]", "Season 01");
                        Directory.CreateDirectory(chanDir);
                        totalAdded += await WriteStrmVideosAsync(chanDir, videos, config, cancellationToken, skipPrune).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Could not sync public YouTube channel {Channel}", channelToken);
                }
            }
        }

        logger.LogInformation("YouTube public library sync: {Added} new .strm files written to {Dir}", totalAdded, publicDir);
        return totalAdded;
    }

}
