(function () {
    "use strict";
    console.log("[YouTube Self-Hosted YouTubeHub] Client script active");

    function injectStyles() {
        if (document.getElementById("ytYouTubeHubStyles")) return;
        var style = document.createElement("style");
        style.id = "ytYouTubeHubStyles";
        style.textContent = [
            ":root {",
            "  color-scheme: light dark;",
            "  --yt-accent: var(--faserf-err, crimson);",
            "  --yt-ok: var(--faserf-ok, green);",
            "  --yt-bg: var(--faserf-bg, Canvas);",
            "  --yt-surface: var(--faserf-surface, Canvas);",
            "  --yt-surface-2: var(--faserf-surface-2, ButtonFace);",
            "  --yt-text: var(--faserf-text, CanvasText);",
            "  --yt-muted: var(--faserf-text-muted, GrayText);",
            "  --yt-border: var(--faserf-border, color-mix(in srgb, CanvasText 22%, transparent));",
            "  --yt-on-accent: var(--faserf-on-accent, white);",
            "  --yt-overlay: var(--faserf-overlay, color-mix(in srgb, black 82%, transparent));",
            "}",
            ".yt-hub-btn {",
            "  color: var(--yt-accent); font-weight: 700; font-size: 0.8125rem;",
            "  padding: 6px 12px; min-height: 36px; border: 1px solid var(--yt-accent);",
            "  border-radius: var(--faserf-radius-sm, 6px); margin-right: 8px; cursor: pointer;",
            "  background: color-mix(in srgb, var(--yt-accent) 12%, transparent);",
            "}",
            ".yt-hub-modal {",
            "  position: fixed; inset: 0; background: var(--yt-overlay); z-index: 99999;",
            "  display: flex; flex-direction: column; padding: 20px; overflow-y: auto;",
            "  color: var(--yt-text); font-family: var(--faserf-font-sans, system-ui, sans-serif);",
            "  backdrop-filter: blur(8px);",
            "}",
            ".yt-hub-shell {",
            "  max-width: 1160px; width: 100%; margin: 0 auto; background: var(--yt-bg);",
            "  border: 1px solid var(--yt-border); border-radius: var(--faserf-radius-lg, 14px); padding: 20px;",
            "}",
            ".yt-hub-header { display: flex; justify-content: space-between; align-items: center; margin-bottom: 14px; flex-wrap: wrap; gap: 10px; }",
            ".yt-hub-title-row { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; }",
            ".yt-hub-title { margin: 0; color: var(--yt-accent); font-size: 1.25rem; }",
            ".yt-hub-badge { font-size: 0.75rem; color: var(--yt-muted); background: var(--yt-surface-2); border: 1px solid var(--yt-border); padding: 4px 8px; border-radius: 4px; font-variant-numeric: tabular-nums; }",
            ".yt-hub-actions { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }",
            ".yt-hub-action { background: var(--yt-surface-2); color: var(--yt-text); border: 1px solid var(--yt-border); padding: 7px 12px; border-radius: 6px; cursor: pointer; font-size: 0.8125rem; font-weight: 600; text-decoration: none; }",
            ".yt-hub-action-primary { background: var(--yt-accent); color: var(--yt-on-accent); border-color: var(--yt-accent); }",
            ".yt-hub-action-audio { background: var(--faserf-accent, rebeccapurple); color: var(--yt-on-accent); border-color: transparent; }",
            ".yt-hub-panel { background: var(--yt-surface); border: 1px solid var(--yt-accent); border-radius: 8px; padding: 14px; margin-bottom: 14px; }",
            ".yt-hub-panel[hidden] { display: none; }",
            ".yt-hub-info { font-size: 0.8125rem; margin-bottom: 10px; }",
            ".yt-hub-code-box { margin-top: 10px; padding: 10px; background: var(--yt-surface-2); border: 1px solid var(--yt-border); border-radius: 6px; }",
            ".yt-hub-code-box[hidden] { display: none; }",
            ".yt-hub-code-hint { font-size: 0.75rem; color: var(--yt-muted); }",
            ".yt-hub-code-link { color: var(--yt-accent); font-weight: 700; }",
            ".yt-hub-code-val { font-size: 1.25rem; font-weight: 700; letter-spacing: 3px; margin: 6px 0; font-family: var(--faserf-font-mono, monospace); font-variant-numeric: tabular-nums; }",
            ".yt-hub-search-row { display: flex; gap: 8px; margin-bottom: 12px; flex-wrap: wrap; align-items: flex-end; }",
            ".yt-hub-field { display: flex; flex-direction: column; gap: 4px; flex: 1; min-width: 220px; }",
            ".yt-hub-label { font-size: 0.75rem; font-weight: 600; color: var(--yt-muted); }",
            ".yt-hub-input { padding: 10px 14px; border-radius: 8px; border: 1px solid var(--yt-border); background: var(--yt-surface-2); color: var(--yt-text); font-size: 0.875rem; width: 100%; box-sizing: border-box; }",
            ".yt-hub-tabs { display: flex; gap: 8px; margin-bottom: 16px; flex-wrap: wrap; }",
            ".yt-tab { background: var(--yt-surface-2); color: var(--yt-text); border: 1px solid var(--yt-border); padding: 7px 13px; border-radius: 20px; cursor: pointer; font-size: 0.8125rem; font-weight: 600; }",
            ".yt-tab[aria-selected='true'] { background: var(--yt-accent); color: var(--yt-on-accent); border-color: var(--yt-accent); }",
            ".yt-hub-audio-bar { display: flex; background: var(--yt-surface); border: 1px solid var(--yt-border); border-radius: 8px; padding: 10px; margin-bottom: 14px; align-items: center; gap: 12px; flex-wrap: wrap; }",
            ".yt-hub-audio-bar[hidden] { display: none; }",
            ".yt-hub-audio-title { font-weight: 700; font-size: 0.8125rem; flex: 1; }",
            ".yt-hub-audio-el { height: 34px; width: min(300px, 100%); }",
            ".yt-hub-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(240px, 1fr)); gap: 14px; }",
            ".yt-hub-card { background: var(--yt-surface); border-radius: 8px; overflow: hidden; border: 1px solid var(--yt-border); display: flex; flex-direction: column; }",
            ".yt-hub-card-pad { padding: 14px; }",
            ".yt-hub-thumb { width: 100%; aspect-ratio: 16 / 9; object-fit: cover; background: var(--yt-surface-2); }",
            ".yt-hub-card-body { padding: 10px; flex: 1; display: flex; flex-direction: column; justify-content: space-between; gap: 8px; }",
            ".yt-hub-card-title { font-weight: 700; font-size: 0.8125rem; margin-bottom: 4px; color: var(--yt-text); }",
            ".yt-hub-card-meta { font-size: 0.75rem; color: var(--yt-muted); }",
            ".yt-hub-card-actions { display: flex; gap: 6px; flex-wrap: wrap; }",
            ".yt-hub-card-btn { padding: 5px 9px; border-radius: 4px; font-size: 0.75rem; font-weight: 600; }",
            ".yt-hub-status-ok { color: var(--yt-ok); }",
            ".yt-hub-status-muted { color: var(--yt-muted); font-size: 0.8125rem; }",
            ".yt-hub-btn:focus-visible, .yt-hub-action:focus-visible, .yt-hub-input:focus-visible, .yt-tab:focus-visible {",
            "  outline: 2px solid var(--faserf-focus-ring, var(--yt-accent)); outline-offset: 2px;",
            "}",
            "@media (max-width: 640px) {",
            "  .yt-hub-modal { padding: 10px; }",
            "  .yt-hub-shell { padding: 14px; }",
            "  .yt-hub-action, .yt-hub-input, .yt-tab, .yt-hub-card-btn { min-height: 44px; }",
            "  .yt-hub-grid { grid-template-columns: repeat(auto-fill, minmax(160px, 1fr)); gap: 10px; }",
            "}"
        ].join("\n");
        document.head.appendChild(style);
    }

    function getUserId() {
        return (window.ApiClient && window.ApiClient.getCurrentUserId && window.ApiClient.getCurrentUserId()) || "";
    }

    function getAccessToken() {
        return (window.ApiClient && window.ApiClient.accessToken && window.ApiClient.accessToken()) || "";
    }

    function authHeaders(extra) {
        var headers = Object.assign({}, extra || {});
        var token = getAccessToken();
        if (token) headers["Authorization"] = 'MediaBrowser Token="' + token + '"';
        return headers;
    }

    function authFetch(url, opts) {
        var options = Object.assign({}, opts || {});
        options.headers = authHeaders(options.headers);
        return fetch(url, options);
    }

    function esc(s) {
        return String(s == null ? "" : s).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");
    }

    function injectTopSearchButton() {
        var headerRight = document.querySelector(".headerRight");
        if (!headerRight || document.getElementById("ytYouTubeHubBtn")) return;
        injectStyles();

        var btn = document.createElement("button");
        btn.id = "ytYouTubeHubBtn";
        btn.type = "button";
        btn.className = "paper-icon-button-light yt-hub-btn";
        btn.title = "YouTube & YouTube Music — Self-Hosted Hub";
        btn.setAttribute("aria-label", "Open YouTube Hub");
        btn.textContent = "YouTube";
        btn.addEventListener("click", function () { openYouTubeHub("home"); });
        headerRight.insertBefore(btn, headerRight.firstChild);
    }

    function openYouTubeHub(initialTab) {
        injectStyles();
        var existing = document.getElementById("ytYouTubeHubModal");
        if (existing) existing.remove();
        var previousFocus = document.activeElement;
        var pollTimer = null;
        var uid = getUserId();

        var modal = document.createElement("div");
        modal.id = "ytYouTubeHubModal";
        modal.className = "yt-hub-modal";
        modal.setAttribute("role", "dialog");
        modal.setAttribute("aria-modal", "true");
        modal.setAttribute("aria-labelledby", "ytHubModalTitle");
        modal.innerHTML =
            '<div class="yt-hub-shell">' +
            '<div class="yt-hub-header">' +
            '<div class="yt-hub-title-row"><h2 id="ytHubModalTitle" class="yt-hub-title">YouTube</h2><span id="ytStoreBadge" class="yt-hub-badge" role="status" aria-live="polite">Self-Hosted</span></div>' +
            '<div class="yt-hub-actions">' +
            '<button type="button" id="ytBtnLinkAccount" class="yt-hub-action" aria-expanded="false" aria-controls="ytAccountPanel">Account / Import</button>' +
            '<button type="button" id="ytModalClose" class="yt-hub-action" aria-label="Close YouTube Hub">Close</button>' +
            '</div></div>' +

            '<div id="ytAccountPanel" class="yt-hub-panel" hidden>' +
            '<div id="ytAccountInfo" class="yt-hub-info" role="status" aria-live="polite">Loading status...</div>' +
            '<div class="yt-hub-actions">' +
            '<button type="button" id="ytStartDeviceAuth" class="yt-hub-action yt-hub-action-primary">Link Google Account</button>' +
            '<button type="button" id="ytImportGoogleBtn" class="yt-hub-action">Import Google Subscriptions / Playlists</button>' +
            '</div>' +
            '<div id="ytDeviceCodeArea" class="yt-hub-code-box" hidden aria-live="polite">' +
            '<div class="yt-hub-code-hint">Open <a href="https://www.google.com/device" target="_blank" rel="noopener noreferrer" class="yt-hub-code-link">google.com/device</a> and enter the code:</div>' +
            '<div id="ytUserCodeDisplay" class="yt-hub-code-val">---</div>' +
            '<div id="ytDevicePollStatus" class="yt-hub-code-hint" role="status">Waiting for confirmation...</div>' +
            '</div></div>' +

            '<div class="yt-hub-search-row">' +
            '<div class="yt-hub-field"><label class="yt-hub-label" for="ytSearchInput">Search or paste YouTube URL</label>' +
            '<input id="ytSearchInput" class="yt-hub-input" type="text" placeholder="Search videos, channels, playlists, or paste a YouTube link..." /></div>' +
            '<button type="button" id="ytSearchGo" class="yt-hub-action yt-hub-action-primary">Search / Open</button>' +
            '</div>' +

            '<div id="ytNavTabs" class="yt-hub-tabs" role="tablist" aria-label="YouTube feeds">' +
            '<button type="button" role="tab" aria-selected="true" data-tab="home" class="yt-tab">Home</button>' +
            '<button type="button" role="tab" aria-selected="false" data-tab="subscriptions" class="yt-tab">Subscriptions</button>' +
            '<button type="button" role="tab" aria-selected="false" data-tab="watch-later" class="yt-tab">Watch Later</button>' +
            '<button type="button" role="tab" aria-selected="false" data-tab="liked" class="yt-tab">Liked</button>' +
            '<button type="button" role="tab" aria-selected="false" data-tab="playlists" class="yt-tab">Playlists</button>' +
            '<button type="button" role="tab" aria-selected="false" data-tab="history" class="yt-tab">History</button>' +
            '<button type="button" role="tab" aria-selected="false" data-tab="trending" class="yt-tab">Trending</button>' +
            '</div>' +

            '<div id="ytAudioPlayerBar" class="yt-hub-audio-bar" hidden>' +
            '<div id="ytAudioNowPlaying" class="yt-hub-audio-title">Audio</div>' +
            '<audio id="ytAudioElement" class="yt-hub-audio-el" controls autoplay></audio>' +
            '</div>' +
            '<div id="ytSearchResults" class="yt-hub-grid" aria-live="polite"></div>' +
            '</div>';

        document.body.appendChild(modal);

        function closeModal() {
            if (pollTimer) clearInterval(pollTimer);
            document.removeEventListener("keydown", onKeyDown);
            modal.remove();
            if (previousFocus && typeof previousFocus.focus === "function") previousFocus.focus();
        }

        function onKeyDown(e) {
            if (e.key === "Escape") {
                e.preventDefault();
                closeModal();
            }
        }

        document.addEventListener("keydown", onKeyDown);
        modal.addEventListener("click", function (e) { if (e.target === modal) closeModal(); });
        document.getElementById("ytModalClose").addEventListener("click", closeModal);

        authFetch("/api/youtubePlugin/selfhosted/status?userId=" + encodeURIComponent(uid))
            .then(function (r) { return r.json(); })
            .then(function (s) {
                var b = document.getElementById("ytStoreBadge");
                if (b) b.textContent = "Self-Hosted (" + s.backend + " • " + s.subscriptions + " Subs • " + s.likes + " Likes)";
            }).catch(function () { /* ignore badge error */ });

        var accountBtn = document.getElementById("ytBtnLinkAccount");
        var accountPanel = document.getElementById("ytAccountPanel");
        accountBtn.addEventListener("click", async function () {
            var nextHidden = !accountPanel.hidden;
            accountPanel.hidden = nextHidden;
            accountBtn.setAttribute("aria-expanded", String(!nextHidden));
            try {
                var r = await authFetch("/api/youtubePlugin/users");
                var d = await r.json();
                var me = (d.users || []).find(function (u) {
                    return (u.id && u.id.replace(/-/g, "") === uid.replace(/-/g, "")) || u.username.toLowerCase() === uid.toLowerCase();
                });
                var infoEl = document.getElementById("ytAccountInfo");
                infoEl.innerHTML = me && me.isLinked
                    ? '<strong>' + esc(me.username) + '</strong> — <span class="yt-hub-status-ok">Google linked (' + esc(me.linkedAccount) + ')</span>'
                    : '<strong>' + esc(me ? me.username : uid) + '</strong> — <span class="yt-hub-status-muted">Self-Hosted mode active (no Google login required)</span>';
            } catch (e) { /* ignore transient error */ }
        });

        document.getElementById("ytImportGoogleBtn").addEventListener("click", async function () {
            var btn = document.getElementById("ytImportGoogleBtn");
            btn.textContent = "Importing...";
            try {
                var r = await authFetch("/api/youtubePlugin/google/import?userId=" + encodeURIComponent(uid), { method: "POST" });
                var d = await r.json();
                btn.textContent = d.subscriptions + " Subs, " + d.playlists + " Playlists, " + d.likes + " Likes";
            } catch (e) {
                btn.textContent = "Import failed";
            }
        });

        document.getElementById("ytStartDeviceAuth").addEventListener("click", async function () {
            if (pollTimer) clearInterval(pollTimer);
            var r = await authFetch("/api/youtubePlugin/auth/device-code", { method: "POST" });
            var data = await r.json();
            document.getElementById("ytDeviceCodeArea").hidden = false;
            document.getElementById("ytUserCodeDisplay").textContent = data.user_code || "ERROR";
            if (data.device_code) {
                pollTimer = setInterval(async function () {
                    try {
                        var pr = await authFetch("/api/youtubePlugin/auth/poll?deviceCode=" + encodeURIComponent(data.device_code) + "&jellyfinUserId=" + encodeURIComponent(uid), { method: "POST" });
                        var pd = await pr.json();
                        if (pd.success) {
                            clearInterval(pollTimer);
                            var st = document.getElementById("ytDevicePollStatus");
                            st.className = "yt-hub-code-hint yt-hub-status-ok";
                            st.textContent = "Linked to " + pd.accountName;
                        }
                    } catch (e) { /* ignore poll retry */ }
                }, (data.interval || 5) * 1000);
            }
        });

        function renderVideos(items) {
            var c = document.getElementById("ytSearchResults");
            if (!items || items.length === 0) {
                c.innerHTML = '<div class="yt-hub-status-muted">No entries found.</div>';
                return;
            }
            c.innerHTML = items.map(function (v) {
                var thumb = v.ThumbnailUrl || ("https://i.ytimg.com/vi/" + encodeURIComponent(v.VideoId) + "/hqdefault.jpg");
                return '<div class="yt-hub-card">' +
                    '<img src="' + esc(thumb) + '" alt="' + esc(v.Title || "Video thumbnail") + '" class="yt-hub-thumb" />' +
                    '<div class="yt-hub-card-body">' +
                    '<div><div class="yt-hub-card-title">' + esc(v.Title) + '</div>' +
                    '<div class="yt-hub-card-meta">' + esc(v.ChannelTitle || "") + '</div></div>' +
                    '<div class="yt-hub-card-actions">' +
                    '<a href="/api/youtubePlugin/open?url=' + encodeURIComponent("https://youtube.com/watch?v=" + v.VideoId) + '&redirect=true" class="yt-hub-action yt-hub-action-primary yt-hub-card-btn">Play</a>' +
                    '<button type="button" class="yt-hub-action yt-hub-action-audio yt-hub-card-btn" data-audio="' + esc(v.VideoId) + '" data-title="' + esc(v.Title) + '" aria-label="Play audio only">Audio</button>' +
                    '<button type="button" class="yt-hub-action yt-hub-card-btn" data-like="' + esc(v.VideoId) + '" data-title="' + esc(v.Title) + '" data-chan="' + esc(v.ChannelTitle || "") + '" aria-label="Like video">Like</button>' +
                    '<button type="button" class="yt-hub-action yt-hub-card-btn" data-wl="' + esc(v.VideoId) + '" data-title="' + esc(v.Title) + '" data-chan="' + esc(v.ChannelTitle || "") + '" aria-label="Add to Watch Later">Later</button>' +
                    (v.ChannelId ? '<button type="button" class="yt-hub-action yt-hub-card-btn" data-sub="' + esc(v.ChannelId) + '" data-chantitle="' + esc(v.ChannelTitle || "") + '" aria-label="Subscribe to channel">Sub</button>' : '') +
                    '</div></div></div>';
            }).join("");
            wireCardActions(c);
        }

        function wireCardActions(c) {
            c.querySelectorAll("button[data-audio]").forEach(function (b) {
                b.addEventListener("click", function () {
                    document.getElementById("ytAudioPlayerBar").hidden = false;
                    document.getElementById("ytAudioNowPlaying").textContent = "Playing: " + b.getAttribute("data-title");
                    var el = document.getElementById("ytAudioElement");
                    var token = getAccessToken();
                    el.src = "/api/youtubePlugin/stream/" + encodeURIComponent(b.getAttribute("data-audio")) + "/audio.m4a" + (token ? "?api_key=" + encodeURIComponent(token) : "");
                    el.play();
                });
            });
            c.querySelectorAll("button[data-like]").forEach(function (b) {
                b.addEventListener("click", async function () {
                    await authFetch("/api/youtubePlugin/likes/" + encodeURIComponent(b.getAttribute("data-like")) + "?liked=true&title=" + encodeURIComponent(b.getAttribute("data-title")) + "&channelTitle=" + encodeURIComponent(b.getAttribute("data-chan")) + "&userId=" + encodeURIComponent(uid), { method: "POST" });
                    b.textContent = "Liked";
                });
            });
            c.querySelectorAll("button[data-wl]").forEach(function (b) {
                b.addEventListener("click", async function () {
                    await authFetch("/api/youtubePlugin/playlists/WL/items/" + encodeURIComponent(b.getAttribute("data-wl")) + "?title=" + encodeURIComponent(b.getAttribute("data-title")) + "&channelTitle=" + encodeURIComponent(b.getAttribute("data-chan")) + "&userId=" + encodeURIComponent(uid), { method: "POST" });
                    b.textContent = "Saved";
                });
            });
            c.querySelectorAll("button[data-sub]").forEach(function (b) {
                b.addEventListener("click", async function () {
                    await authFetch("/api/youtubePlugin/subscriptions/" + encodeURIComponent(b.getAttribute("data-sub")) + "?title=" + encodeURIComponent(b.getAttribute("data-chantitle")) + "&userId=" + encodeURIComponent(uid), { method: "POST" });
                    b.textContent = "Subbed";
                });
            });
        }

        async function loadTab(tab) {
            modal.querySelectorAll(".yt-tab").forEach(function (t) {
                t.setAttribute("aria-selected", String(t.getAttribute("data-tab") === tab));
            });
            var c = document.getElementById("ytSearchResults");
            c.innerHTML = '<div class="yt-hub-status-muted">Loading ' + esc(tab) + '...</div>';

            if (tab === "playlists") {
                var pr = await authFetch("/api/youtubePlugin/playlists?userId=" + encodeURIComponent(uid));
                var pd = await pr.json();
                var pls = pd.playlists || [];
                c.innerHTML = pls.length === 0 ? '<div class="yt-hub-status-muted">No playlists found.</div>' : pls.map(function (p) {
                    return '<div class="yt-hub-card yt-hub-card-pad"><strong>' + esc(p.title) + '</strong><div class="yt-hub-card-meta">' + esc(String(p.itemCount)) + ' videos</div></div>';
                }).join("");
                return;
            }

            var r = await authFetch("/api/youtubePlugin/feed/" + encodeURIComponent(tab) + "?userId=" + encodeURIComponent(uid));
            var d = await r.json();
            renderVideos(d.items || []);
        }

        async function runSearchOrOpen() {
            var q = document.getElementById("ytSearchInput").value.trim();
            if (!q) return;
            var c = document.getElementById("ytSearchResults");
            if (q.indexOf("http") === 0 || q.indexOf("youtu.be") !== -1 || q.indexOf("youtube.com") !== -1 || q.indexOf("@") === 0) {
                c.innerHTML = '<div class="yt-hub-status-muted">Opening YouTube link...</div>';
                var or = await authFetch("/api/youtubePlugin/open?url=" + encodeURIComponent(q));
                var od = await or.json();
                if (od.kind === "video" && od.item) { renderVideos([od.item]); return; }
                if (od.videos) { renderVideos(od.videos); return; }
            }
            c.innerHTML = '<div class="yt-hub-status-muted">Searching YouTube...</div>';
            var r = await authFetch("/api/youtubePlugin/search/all?q=" + encodeURIComponent(q));
            var d = await r.json();
            renderVideos(d.videos || []);
        }

        modal.querySelectorAll(".yt-tab").forEach(function (t) {
            t.addEventListener("click", function () { loadTab(t.getAttribute("data-tab")); });
        });
        document.getElementById("ytSearchGo").addEventListener("click", runSearchOrOpen);
        document.getElementById("ytSearchInput").addEventListener("keydown", function (e) { if (e.key === "Enter") runSearchOrOpen(); });

        loadTab(initialTab || "home");
    }

    setInterval(injectTopSearchButton, 2500);
})();
