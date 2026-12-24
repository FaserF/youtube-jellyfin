/* YouTube Plugin — Configuration Page Controller (v10.0.0) */
(function () {
    "use strict";
    var ns = window.YouTubeConfigUI;
    var pluginId = ns.pluginId, pollTimer = null;
    var notify = ns.notify, setElValue = ns.setElValue, setElChecked = ns.setElChecked;
    var getElValue = ns.getElValue, getElChecked = ns.getElChecked;
    var authFetch = ns.authFetch, setStatusText = ns.setStatusText;
    var loadDiagnostics = ns.loadDiagnostics, loadUsersList = ns.loadUsersList;
    function bindEvents() {
        document.getElementById("btnRefreshDiag").addEventListener("click", function () {
            loadDiagnostics();
            loadUsersList();
        });

        document.getElementById("btnUseCurrentOrigin").addEventListener("click", function () {
            setElValue("txtPublicServerUrl", window.location.origin);
        });

        document.getElementById("btnSyncLibraryNow").addEventListener("click", async function () {
            var btn = document.getElementById("btnSyncLibraryNow");
            var st = document.getElementById("ytSyncNowStatus");
            btn.disabled = true;
            setStatusText(st, "Syncing YouTube library...", "");
            try {
                var res = await authFetch("/api/youtubePlugin/library/sync", { method: "POST" });
                if (res.ok) {
                    var data = await res.json();
                    var msg = "Synced (" + (data.videosSynced ?? 0) + " new/updated items) & queued library scan.";
                    setStatusText(st, msg, "ok");
                    notify(msg, "ok");
                } else {
                    var errMsg = "Sync failed (HTTP " + res.status + ")";
                    setStatusText(st, errMsg, "err");
                    notify(errMsg, "error");
                }
            } catch (e) {
                var msg2 = "Sync error: " + (e && e.message ? e.message : "Unknown");
                setStatusText(st, msg2, "err");
                notify(msg2, "error");
            } finally {
                btn.disabled = false;
            }
        });

        document.getElementById("YouTubeConfigPage").addEventListener("pageshow", function () {
            Dashboard.showLoadingMsg();
            loadDiagnostics();
            loadUsersList();
            ApiClient.getPluginConfiguration(pluginId).then(function (config) {
                setElValue("txtOAuthClientId", config.OAuthClientId || "");
                setElValue("txtOAuthClientSecret", config.OAuthClientSecret || "");
                setElValue("txtPublicServerUrl", config.PublicServerUrl || "");
                setElValue("txtYtDlpPath", config.YtDlpPath || "/config/bin/yt-dlp");
                setElChecked("chkAutoDetectYtDlp", config.AutoDetectYtDlp !== false);
                setElChecked("chkEnablePrefetch", config.EnableSpeculativePrefetch !== false);
                setElValue("txtCacheTtl", String(config.StreamCacheTtlHours || 6));
                setElValue("selectYtSearchMode", config.YtSearchMode || "SearchTab");
                setElChecked("chkShowYtInGlobalSearch", !!config.ShowYtInGlobalSearch);
                setElChecked("chkYtSearchOnNoResults", config.YtSearchOnNoResults !== false);
                setElChecked("chkYtSuppressAi", config.YtSearchSuppressAiWhenYtKeyword !== false);
                setElChecked("chkYtShowNonLocal", config.YtSearchShowNonLocalResults !== false);
                setElValue("txtYtSearchMaxResults", String(config.YtSearchMaxResults || 15));
                setElChecked("chkEnableSubsFeed", config.EnableSubscriptionsFeedTab !== false);
                setElChecked("chkEnableSubChannels", config.EnableSubscribedChannelsTab !== false);
                setElChecked("chkEnableHistory", config.EnableHistoryTab !== false);
                setElChecked("chkEnableLiked", config.EnableLikedVideosTab !== false);
                setElChecked("chkEnableWatchLater", config.EnableWatchLaterTab !== false);
                setElChecked("chkEnablePlaylists", config.EnablePlaylistsTab !== false);
                setElChecked("chkEnableRecommendations", !!config.EnableRecommendationsTab);
                setElChecked("chkEnableTrending", !!config.EnableTrendingTab);
                setElChecked("chkEnableGaming", !!config.EnableGamingTab);
                setElChecked("chkEnableMusicCat", !!config.EnableMusicCategoryTab);
                setElChecked("chkEnableLive", !!config.EnableLiveTab);
                setElChecked("chkEnableTrailersCat", !!config.EnableTrailersCategoryTab);
                setElChecked("chkEnableStreamingChannel", config.EnableStreamingChannel === true);
                setElChecked("chkEnablePublicFallback", config.EnablePublicFallbackForUnlinkedUsers !== false);
                setElChecked("chkEnableSponsorBlock", config.EnableSponsorBlock !== false);
                setElChecked("chkEnableDeArrow", config.EnableDeArrow !== false);
                setElChecked("chkDeArrowPreserveOriginal", config.DeArrowPreserveOriginalTitle !== false);
                setElChecked("chkEnableMostReplayed", config.EnableMostReplayedChapter !== false);
                setElValue("txtSponsorBlockCategories", config.SponsorBlockCategories || "sponsor,selfpromo,interaction,intro,outro");
                setElChecked("chkEnableRyd", config.EnableReturnYouTubeDislike !== false);
                setElChecked("chkEnableFavLike", config.EnableFavoriteToLikeSync !== false);
                setElChecked("chkHideFromContinueWatching", config.HideFromContinueWatching !== false);
                setElChecked("chkHideFromNextUp", config.HideFromNextUp !== false);
                setElValue("selectMaxRes", String(config.PreferredMaxResolution || 2160));
                setElValue("txtProxyUrl", config.ProxyUrl || "");
                setElValue("txtStrmPath", config.StrmLibraryPath || "/data/youtube");
                setElChecked("chkEnableYouTubeLibrary", config.EnableYouTubeLibrary !== false);
                setElValue("txtMaxSubscribedChannels", String(config.MaxSubscribedChannels ?? 0));
                setElValue("txtVideosPerChannel", String(config.VideosPerSubscribedChannel || 15));
                setElValue("txtMaxWatchLaterVideos", String(config.MaxWatchLaterVideos ?? 50));
                setElValue("txtPriorityChannels", config.PriorityChannels || "");
                setElChecked("chkHideShorts", config.HideYouTubeShorts !== false);
                setElValue("txtBlockedChannels", config.BlockedChannels || "");
                setElChecked("chkEnableYtm", config.EnableYouTubeMusic !== false);
                setElChecked("chkEnableYtmChannel", config.EnableYouTubeMusicChannel !== false);
                setElChecked("chkEnableYtmLibrary", config.EnableYouTubeMusicLibrary !== false);
                setElChecked("chkEnableYtmPlaylistsSync", config.EnableYouTubeMusicPlaylistsSync !== false);
                setElValue("txtYtmLibraryPath", config.YouTubeMusicLibraryPath || "/data/youtube-music");
                setElValue("selectYtmBitrate", String(config.YouTubeMusicPreferredBitrate || 256));
                setElValue("txtYtmMaxItems", String(config.YouTubeMusicMaxItemsPerFeed || 25));
                setElValue("txtPrimaryUser", config.PrimaryJellyfinUser || "");
                setElChecked("chkEnableTrailers", config.EnableTrailerSupport !== false);
                setElChecked("chkEnableAutoTrailerSync", config.EnableAutoTrailerStrmSync !== false);
                setElChecked("chkEnableLocalMetadata", config.EnableLocalMetadataProvider !== false);
                setElChecked("chkEnableMusicVideo", config.EnableMusicVideoSupport !== false);
                setElChecked("chkEnableEpisodeIndexer", config.EnableEpisodeIndexer !== false);
                setElValue("txtTrailerLang", config.TrailerLanguage || "en-US");
                setElValue("txtPreferredLang", config.PreferredLanguage || "en-US");
                setElValue("txtPreferredRegion", config.PreferredRegion || "US");
                setElChecked("chkEnablePublicLibrary", config.EnablePublicLibrary === true);
                setElChecked("chkPublicLibraryForAllUsers", config.PublicLibraryForAllUsers === true);
                setElValue("txtPublicLibrarySubdir", config.PublicLibraryStrmSubdir || "_public");
                setElValue("txtPublicLibraryMaxItems", String(config.PublicLibraryMaxItemsPerFeed || 20));
                setElChecked("chkPublicEnableTrending", config.PublicLibraryEnableTrending !== false);
                setElChecked("chkPublicEnableMostViewed", config.PublicLibraryEnableMostViewed === true);
                setElChecked("chkPublicEnableGaming", config.PublicLibraryEnableGaming === true);
                setElChecked("chkPublicEnableMusic", config.PublicLibraryEnableMusic === true);
                setElChecked("chkPublicEnableNews", config.PublicLibraryEnableNews === true);
                setElValue("txtPublicNewsCountry", config.PublicLibraryNewsCountry || "DE");
                setElValue("txtPublicCustomChannels", config.PublicLibraryCustomChannels || "");
                Dashboard.hideLoadingMsg();
            });
        });

        document.getElementById("btnGenerateTvCode").addEventListener("click", async function () {
            var codeArea = document.getElementById("tvCodeDisplayArea");
            var codeText = document.getElementById("tvUserCodeText");
            var statusEl = document.getElementById("tvCodeStatusText");
            try {
                if (pollTimer) { clearInterval(pollTimer); pollTimer = null; }
                var sel = document.getElementById("selectJellyfinUser");
                var jfUser = sel && sel.value ? sel.value : "";
                var jfUid = sel && sel.selectedIndex >= 0 && sel.options[sel.selectedIndex] ? sel.options[sel.selectedIndex].getAttribute("data-uid") : "";
                var clientId = getElValue("txtOAuthClientId").trim();
                var clientSecret = getElValue("txtOAuthClientSecret").trim();
                codeArea.hidden = false;
                codeText.textContent = "...";
                setStatusText(statusEl, "Requesting TV activation code from Google...", "");

                var res = await authFetch("/api/youtubePlugin/auth/device-code", {
                    method: "POST",
                    headers: { "Content-Type": "application/json" },
                    body: JSON.stringify({ clientId: clientId, clientSecret: clientSecret })
                });
                var data = {};
                try { data = await res.json(); } catch (e) { /* invalid json */ }
                codeText.textContent = data.user_code || "ERROR";
                if (!res.ok || !data.device_code) {
                    setStatusText(statusEl, data.error || ("Device code request failed (HTTP " + res.status + ")"), "err");
                    return;
                }
                setStatusText(statusEl, "Waiting for you to enter the code for Jellyfin user '" + jfUser + "'...", "");
                pollTimer = setInterval(async function () {
                    try {
                        var pr = await authFetch("/api/youtubePlugin/auth/poll?deviceCode=" + encodeURIComponent(data.device_code) + "&jellyfinUser=" + encodeURIComponent(jfUser) + "&jellyfinUserId=" + encodeURIComponent(jfUid || ""), { method: "POST" });
                        var pd = await pr.json();
                        if (pd.success) {
                            clearInterval(pollTimer);
                            pollTimer = null;
                            setStatusText(statusEl, "Linked YouTube account '" + pd.accountName + "' to Jellyfin user '" + pd.jellyfinUser + "'.", "ok");
                            notify("YouTube account linked.", "ok");
                            loadUsersList();
                            loadDiagnostics();
                        } else if (pd.pending === false) {
                            clearInterval(pollTimer);
                            pollTimer = null;
                            setStatusText(statusEl, "Authorization failed: " + (pd.error || "Unknown error"), "err");
                        }
                    } catch (e) { /* transient poll failure */ }
                }, (data.interval || 5) * 1000);
            } catch (err) {
                codeArea.hidden = false;
                codeText.textContent = "ERROR";
                setStatusText(statusEl, err && err.message ? err.message : "Request failed", "err");
            }
        });

        document.getElementById("YouTubeConfigForm").addEventListener("submit", function (e) {
            e.preventDefault();
            Dashboard.showLoadingMsg();
            ApiClient.getPluginConfiguration(pluginId).then(function (config) {
                config.OAuthClientId = getElValue("txtOAuthClientId").trim();
                config.OAuthClientSecret = getElValue("txtOAuthClientSecret").trim();
                config.PublicServerUrl = getElValue("txtPublicServerUrl").trim();
                config.YtDlpPath = getElValue("txtYtDlpPath").trim() || "/config/bin/yt-dlp";
                config.AutoDetectYtDlp = getElChecked("chkAutoDetectYtDlp");
                config.EnableSpeculativePrefetch = getElChecked("chkEnablePrefetch");
                config.StreamCacheTtlHours = parseInt(getElValue("txtCacheTtl"), 10) || 6;
                config.YtSearchMode = getElValue("selectYtSearchMode");
                config.ShowYtInGlobalSearch = getElChecked("chkShowYtInGlobalSearch");
                config.YtSearchOnNoResults = getElChecked("chkYtSearchOnNoResults");
                config.YtSearchSuppressAiWhenYtKeyword = getElChecked("chkYtSuppressAi");
                config.YtSearchShowNonLocalResults = getElChecked("chkYtShowNonLocal");
                config.YtSearchMaxResults = parseInt(getElValue("txtYtSearchMaxResults"), 10) || 15;
                config.EnableSubscriptionsFeedTab = getElChecked("chkEnableSubsFeed");
                config.EnableSubscribedChannelsTab = getElChecked("chkEnableSubChannels");
                config.EnableHistoryTab = getElChecked("chkEnableHistory");
                config.EnableLikedVideosTab = getElChecked("chkEnableLiked");
                config.EnableWatchLaterTab = getElChecked("chkEnableWatchLater");
                config.EnablePlaylistsTab = getElChecked("chkEnablePlaylists");
                config.EnableRecommendationsTab = getElChecked("chkEnableRecommendations");
                config.EnableTrendingTab = getElChecked("chkEnableTrending");
                config.EnableGamingTab = getElChecked("chkEnableGaming");
                config.EnableMusicCategoryTab = getElChecked("chkEnableMusicCat");
                config.EnableLiveTab = getElChecked("chkEnableLive");
                config.EnableTrailersCategoryTab = getElChecked("chkEnableTrailersCat");
                config.EnableStreamingChannel = getElChecked("chkEnableStreamingChannel");
                config.EnablePublicFallbackForUnlinkedUsers = getElChecked("chkEnablePublicFallback");
                config.EnableSponsorBlock = getElChecked("chkEnableSponsorBlock");
                config.EnableDeArrow = getElChecked("chkEnableDeArrow");
                config.DeArrowPreserveOriginalTitle = getElChecked("chkDeArrowPreserveOriginal");
                config.EnableMostReplayedChapter = getElChecked("chkEnableMostReplayed");
                config.SponsorBlockCategories = getElValue("txtSponsorBlockCategories").trim();
                config.EnableReturnYouTubeDislike = getElChecked("chkEnableRyd");
                config.EnableFavoriteToLikeSync = getElChecked("chkEnableFavLike");
                config.HideFromContinueWatching = getElChecked("chkHideFromContinueWatching");
                config.HideFromNextUp = getElChecked("chkHideFromNextUp");
                config.PreferredMaxResolution = parseInt(getElValue("selectMaxRes"), 10) || 2160;
                config.ProxyUrl = getElValue("txtProxyUrl").trim();
                config.StrmLibraryPath = getElValue("txtStrmPath").trim();
                config.EnableYouTubeLibrary = getElChecked("chkEnableYouTubeLibrary");
                var maxSubVal = parseInt(getElValue("txtMaxSubscribedChannels"), 10);
                config.MaxSubscribedChannels = isNaN(maxSubVal) || maxSubVal < 0 ? 0 : maxSubVal;
                config.VideosPerSubscribedChannel = parseInt(getElValue("txtVideosPerChannel"), 10) || 15;
                var maxWlVal = parseInt(getElValue("txtMaxWatchLaterVideos"), 10);
                config.MaxWatchLaterVideos = isNaN(maxWlVal) || maxWlVal < 0 ? 0 : maxWlVal;
                if (document.getElementById("txtPriorityChannels")) {
                    config.PriorityChannels = getElValue("txtPriorityChannels").trim();
                }
                config.HideYouTubeShorts = getElChecked("chkHideShorts");
                config.BlockedChannels = getElValue("txtBlockedChannels").trim();
                config.EnableStrmSync = getElChecked("chkEnableYouTubeLibrary");
                config.EnableYouTubeMusic = getElChecked("chkEnableYtm");
                config.EnableYouTubeMusicChannel = getElChecked("chkEnableYtmChannel");
                config.EnableYouTubeMusicLibrary = getElChecked("chkEnableYtmLibrary");
                config.EnableYouTubeMusicPlaylistsSync = getElChecked("chkEnableYtmPlaylistsSync");
                config.YouTubeMusicLibraryPath = getElValue("txtYtmLibraryPath").trim() || "/data/youtube-music";
                config.YouTubeMusicPreferredBitrate = parseInt(getElValue("selectYtmBitrate"), 10) || 256;
                config.YouTubeMusicMaxItemsPerFeed = parseInt(getElValue("txtYtmMaxItems"), 10) || 25;
                config.PrimaryJellyfinUser = getElValue("txtPrimaryUser").trim();
                config.EnableTrailerSupport = getElChecked("chkEnableTrailers");
                config.EnableAutoTrailerStrmSync = getElChecked("chkEnableAutoTrailerSync");
                config.EnableLocalMetadataProvider = getElChecked("chkEnableLocalMetadata");
                config.EnableMusicVideoSupport = getElChecked("chkEnableMusicVideo");
                config.EnableEpisodeIndexer = getElChecked("chkEnableEpisodeIndexer");
                config.TrailerLanguage = getElValue("txtTrailerLang").trim() || "en-US";
                config.PreferredLanguage = getElValue("txtPreferredLang").trim() || "en-US";
                config.PreferredRegion = getElValue("txtPreferredRegion").trim() || "US";
                config.EnablePublicLibrary = getElChecked("chkEnablePublicLibrary");
                config.PublicLibraryForAllUsers = getElChecked("chkPublicLibraryForAllUsers");
                config.PublicLibraryStrmSubdir = getElValue("txtPublicLibrarySubdir").trim() || "_public";
                config.PublicLibraryMaxItemsPerFeed = parseInt(getElValue("txtPublicLibraryMaxItems"), 10) || 20;
                config.PublicLibraryEnableTrending = getElChecked("chkPublicEnableTrending");
                config.PublicLibraryEnableMostViewed = getElChecked("chkPublicEnableMostViewed");
                config.PublicLibraryEnableGaming = getElChecked("chkPublicEnableGaming");
                config.PublicLibraryEnableMusic = getElChecked("chkPublicEnableMusic");
                config.PublicLibraryEnableNews = getElChecked("chkPublicEnableNews");
                config.PublicLibraryNewsCountry = (getElValue("txtPublicNewsCountry").trim() || "DE").toUpperCase();
                config.PublicLibraryCustomChannels = getElValue("txtPublicCustomChannels").trim();
                ApiClient.updatePluginConfiguration(pluginId, config).then(function (result) {
                    Dashboard.processPluginConfigurationUpdateResult(result);
                    notify("YouTube settings saved.", "ok");
                    loadDiagnostics();
                });
            });
            return false;
        });
    }

    if (document.getElementById("YouTubeConfigPage")) bindEvents();
})();
