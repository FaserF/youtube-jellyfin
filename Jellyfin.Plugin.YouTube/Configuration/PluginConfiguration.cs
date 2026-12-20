using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.YouTube.Configuration;

public class PluginConfiguration : BasePluginConfiguration
{
    public PluginConfiguration()
    {
        EnableStreamingChannel = false;
        EnablePublicFallbackForUnlinkedUsers = true;
        PrimaryJellyfinUser = string.Empty;
        PrimaryJellyfinUserId = string.Empty;
        PreferredLanguage = "en-US";
        PreferredRegion = "US";
        PreferredMaxResolution = 2160;
        EnableSponsorBlock = true;
        SponsorBlockCategories = "sponsor,selfpromo,interaction,intro,outro";
        EnableReturnYouTubeDislike = true;
        EnablePlayheadSync = true;
        EnableFavoriteToLikeSync = true;
        HideFromContinueWatching = true;
        HideFromNextUp = true;
        EnableYouTubeLibrary = true;
        EnableStrmSync = true;
        EnableMovieSupport = true;
        EnableMusicVideoSupport = true;
        EnableLocalMetadataProvider = true;
        EnableEpisodeIndexer = true;
        EnableTrailerSupport = true;
        EnableAutoTrailerStrmSync = true;
        TrailerLanguage = "en-US";
        EnableYouTubeMusic = true;
        EnableYouTubeMusicChannel = true;
        EnableYouTubeMusicLibrary = true;
        EnableYouTubeMusicPlaylistsSync = true;
        YouTubeMusicMaxItemsPerFeed = 25;
        YouTubeMusicPreferredBitrate = 256;
        PublicServerUrl = string.Empty;
        YouTubeMusicLibraryPath = "/data/youtube-music";
        FetchThumbnails = true;
        StrmLibraryPath = "/data/youtube";
        ProxyUrl = string.Empty;
        YtDlpPath = "/config/bin/yt-dlp";
        AutoDetectYtDlp = true;
        EnableSpeculativePrefetch = true;
        StreamCacheTtlHours = 6;
        EnableSubscriptionsFeedTab = true;
        EnableSubscribedChannelsTab = true;
        EnableHistoryTab = true;
        EnableLikedVideosTab = true;
        EnablePlaylistsTab = true;
        EnableWatchLaterTab = true;
        EnableRecommendationsTab = false; // Anti-clutter default: off
        EnableTrendingTab = false;        // Anti-clutter default: off
        EnableGamingTab = false;          // Anti-clutter default: off
        EnableMusicCategoryTab = false;   // Anti-clutter default: off
        EnableLiveTab = false;            // Anti-clutter default: off
        EnableTrailersCategoryTab = false;// Anti-clutter default: off
        EnableSearchTab = true;
        YtSearchMode = "SearchTab";
        ShowYtInGlobalSearch = false;
        YtSearchOnNoResults = true;
        YtSearchSuppressAiWhenYtKeyword = true;
        YtSearchMaxResults = 15;
        YtSearchShowNonLocalResults = true;
        EnableVirtualMode = false;
        EnableHomeScreenSections = true;
        VirtualSearchTimeoutMs = 1500;
        StorageBackend = "Auto";
        PostgresConnectionString = string.Empty;
        SyncLocalActionsToGoogle = true;
        EnableLinkResolverInGlobalSearch = true;
        OAuthClientId = string.Empty;
        OAuthClientSecret = string.Empty;
        PersistedRefreshToken = string.Empty;
        PersistedAccessToken = string.Empty;
        PersistedTokenExpiresAtUnix = 0;
        CookiesText = string.Empty;
        MaxSubscribedChannels = 0;
        VideosPerSubscribedChannel = 15;
        MaxWatchLaterVideos = 50;
        PriorityChannels = string.Empty;
        EnableDeArrow = true;
        DeArrowPreserveOriginalTitle = true;
        HideYouTubeShorts = true;
        BlockedChannels = string.Empty;
        EnableMostReplayedChapter = true;
        UserAccounts = new List<YouTubeUserAccountEntry>();
        EnablePublicLibrary = false;
        PublicLibraryForAllUsers = false;
        PublicLibraryEnableTrending = true;
        PublicLibraryEnableMostViewed = false;
        PublicLibraryEnableGaming = false;
        PublicLibraryEnableMusic = false;
        PublicLibraryEnableNews = false;
        PublicLibraryNewsCountry = "DE";
        PublicLibraryCustomChannels = string.Empty;
        PublicLibraryMaxItemsPerFeed = 20;
        PublicLibraryStrmSubdir = "_public";
    }

    public bool EnableStreamingChannel { get; set; }
    public bool EnablePublicFallbackForUnlinkedUsers { get; set; }
    public string PrimaryJellyfinUser { get; set; }
    public string PrimaryJellyfinUserId { get; set; }
    public string PreferredLanguage { get; set; }
    public string PreferredRegion { get; set; }
    public int PreferredMaxResolution { get; set; }
    public bool EnableSponsorBlock { get; set; }
    public string SponsorBlockCategories { get; set; }
    public bool EnableReturnYouTubeDislike { get; set; }
    public bool EnablePlayheadSync { get; set; }
    public bool EnableFavoriteToLikeSync { get; set; }
    public bool HideFromContinueWatching { get; set; }
    public bool HideFromNextUp { get; set; }
    public bool EnableYouTubeLibrary { get; set; }
    public bool EnableStrmSync { get; set; }
    public bool EnableMovieSupport { get; set; }
    public bool EnableMusicVideoSupport { get; set; }
    public bool EnableLocalMetadataProvider { get; set; }
    public bool EnableEpisodeIndexer { get; set; }
    public bool EnableTrailerSupport { get; set; }
    public bool EnableAutoTrailerStrmSync { get; set; }
    public string TrailerLanguage { get; set; }
    public bool EnableYouTubeMusic { get; set; }
    public bool EnableYouTubeMusicChannel { get; set; }
    public bool EnableYouTubeMusicLibrary { get; set; }
    public bool EnableYouTubeMusicPlaylistsSync { get; set; }
    public int YouTubeMusicMaxItemsPerFeed { get; set; }
    public int YouTubeMusicPreferredBitrate { get; set; }
    public string YouTubeMusicLibraryPath { get; set; }
    public string PublicServerUrl { get; set; }
    public bool FetchThumbnails { get; set; }
    public string StrmLibraryPath { get; set; }
    public string ProxyUrl { get; set; }
    public string YtDlpPath { get; set; }
    public bool AutoDetectYtDlp { get; set; }
    public bool EnableSpeculativePrefetch { get; set; }
    public int StreamCacheTtlHours { get; set; }
    public bool EnableSubscriptionsFeedTab { get; set; }
    public bool EnableSubscribedChannelsTab { get; set; }
    public bool EnableHistoryTab { get; set; }
    public bool EnableLikedVideosTab { get; set; }
    public bool EnablePlaylistsTab { get; set; }
    public bool EnableWatchLaterTab { get; set; }
    public bool EnableRecommendationsTab { get; set; }
    public bool EnableTrendingTab { get; set; }
    public bool EnableGamingTab { get; set; }
    public bool EnableMusicCategoryTab { get; set; }
    public bool EnableLiveTab { get; set; }
    public bool EnableTrailersCategoryTab { get; set; }
    public bool EnableSearchTab { get; set; }
    public string YtSearchMode { get; set; }
    public bool ShowYtInGlobalSearch { get; set; }
    public bool YtSearchOnNoResults { get; set; }
    public bool YtSearchSuppressAiWhenYtKeyword { get; set; }
    public int YtSearchMaxResults { get; set; }
    public bool YtSearchShowNonLocalResults { get; set; }
    public bool EnableVirtualMode { get; set; }
    public bool EnableHomeScreenSections { get; set; }
    public int VirtualSearchTimeoutMs { get; set; }
    public string StorageBackend { get; set; }
    public string PostgresConnectionString { get; set; }
    public bool SyncLocalActionsToGoogle { get; set; }
    public bool EnableLinkResolverInGlobalSearch { get; set; }
    public string OAuthClientId { get; set; }
    public string OAuthClientSecret { get; set; }
    public string PersistedRefreshToken { get; set; }
    public string PersistedAccessToken { get; set; }
    public long PersistedTokenExpiresAtUnix { get; set; }
    public string CookiesText { get; set; }
    public int MaxSubscribedChannels { get; set; }
    public int VideosPerSubscribedChannel { get; set; }
    public int MaxWatchLaterVideos { get; set; }
    public string PriorityChannels { get; set; }
    public bool EnableDeArrow { get; set; }
    public bool DeArrowPreserveOriginalTitle { get; set; }
    public bool HideYouTubeShorts { get; set; }
    public string BlockedChannels { get; set; }
    public bool EnableMostReplayedChapter { get; set; }
    public List<YouTubeUserAccountEntry> UserAccounts { get; set; }

    // --- Public / Shared Library ---
    public bool EnablePublicLibrary { get; set; }
    public bool PublicLibraryForAllUsers { get; set; }
    public bool PublicLibraryEnableTrending { get; set; }
    public bool PublicLibraryEnableMostViewed { get; set; }
    public bool PublicLibraryEnableGaming { get; set; }
    public bool PublicLibraryEnableMusic { get; set; }
    public bool PublicLibraryEnableNews { get; set; }
    public string PublicLibraryNewsCountry { get; set; }
    public string PublicLibraryCustomChannels { get; set; }
    public int PublicLibraryMaxItemsPerFeed { get; set; }
    public string PublicLibraryStrmSubdir { get; set; }

    public YouTubeUserAccountEntry? GetAccountForUser(string? usernameOrId)
    {
        var normalized = NormalizeId(usernameOrId);
        if (!string.IsNullOrWhiteSpace(normalized) && UserAccounts != null)
        {
            var match = UserAccounts.FirstOrDefault(u =>
                string.Equals(NormalizeId(u.JellyfinUser), normalized, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(NormalizeId(u.JellyfinUserId), normalized, StringComparison.OrdinalIgnoreCase));
            if (match != null && !string.IsNullOrWhiteSpace(match.RefreshToken))
            {
                return match;
            }
        }

        if (IsPrimaryUser(usernameOrId) && !string.IsNullOrWhiteSpace(PersistedRefreshToken))
        {
            return new YouTubeUserAccountEntry
            {
                JellyfinUser = PrimaryJellyfinUser,
                JellyfinUserId = PrimaryJellyfinUserId,
                AccountName = !string.IsNullOrWhiteSpace(PrimaryJellyfinUser) ? $"{PrimaryJellyfinUser} (Primary)" : "Primary Account",
                ClientId = OAuthClientId,
                ClientSecret = OAuthClientSecret,
                RefreshToken = PersistedRefreshToken,
                AccessToken = PersistedAccessToken,
                TokenExpiresAtUnix = PersistedTokenExpiresAtUnix
            };
        }

        return null;
    }

    public bool IsPrimaryUser(string? usernameOrId)
    {
        if (string.IsNullOrWhiteSpace(usernameOrId) || (string.IsNullOrWhiteSpace(PrimaryJellyfinUser) && string.IsNullOrWhiteSpace(PrimaryJellyfinUserId)))
        {
            return false;
        }

        var norm = NormalizeId(usernameOrId);
        return (!string.IsNullOrWhiteSpace(PrimaryJellyfinUser) && string.Equals(norm, NormalizeId(PrimaryJellyfinUser), StringComparison.OrdinalIgnoreCase)) ||
               (!string.IsNullOrWhiteSpace(PrimaryJellyfinUserId) && string.Equals(norm, NormalizeId(PrimaryJellyfinUserId), StringComparison.OrdinalIgnoreCase));
    }

    public static string NormalizeId(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? string.Empty : raw.Replace("-", string.Empty, StringComparison.Ordinal).Trim();

    public string GetPublicServerUrl(string? requestScheme = null, string? requestHost = null)
    {
        if (!string.IsNullOrWhiteSpace(requestScheme) && !string.IsNullOrWhiteSpace(requestHost) && !IsInternalOrLoopbackHost(requestHost))
        {
            return $"{requestScheme}://{requestHost}".TrimEnd('/');
        }

        if (!string.IsNullOrWhiteSpace(PublicServerUrl))
        {
            return PublicServerUrl.TrimEnd('/');
        }

        var published = Environment.GetEnvironmentVariable("JELLYFIN_PublishedServerUrl");
        if (!string.IsNullOrWhiteSpace(published))
        {
            return published.TrimEnd('/');
        }

        if (!string.IsNullOrWhiteSpace(requestScheme) && !string.IsNullOrWhiteSpace(requestHost))
        {
            return $"{requestScheme}://{requestHost}".TrimEnd('/');
        }

        return "https://jellyfin.fabiseitz.de";
    }

    public static bool IsInternalOrLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return true;
        }

        var hostname = host.Split(':')[0].Trim();
        return hostname.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
               hostname.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
               hostname.Equals("::1", StringComparison.OrdinalIgnoreCase) ||
               hostname.Equals("jellyfin", StringComparison.OrdinalIgnoreCase) ||
               hostname.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) ||
               hostname.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
               hostname.EndsWith(".docker", StringComparison.OrdinalIgnoreCase) ||
               hostname.StartsWith("172.", StringComparison.Ordinal) ||
               hostname.StartsWith("10.", StringComparison.Ordinal) ||
               hostname.StartsWith("192.168.", StringComparison.Ordinal);
    }
    public int StreamUrlSignatureTtlHours { get; set; } = 6;

    public int MaxConcurrentYtDlpProcesses { get; set; } = 4;

    public int MaxPlaylistCacheEntries { get; set; } = 200;

    public bool UsePrivateUserPlaylists { get; set; } = true;
}

public class YouTubeUserAccountEntry
{
    public string JellyfinUser { get; set; } = string.Empty;
    public string JellyfinUserId { get; set; } = string.Empty;
    public string AccountName { get; set; } = string.Empty;
    public string ChannelHandle { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public string RefreshToken { get; set; } = string.Empty;
    public string AccessToken { get; set; } = string.Empty;
    public long TokenExpiresAtUnix { get; set; }
}
