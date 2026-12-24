/* YouTube Plugin — Config Helpers (v10.0.0) */
(function (ns) {
    "use strict";
    ns.pluginId = "a9f4e2c1-8b7d-4e6a-9c5b-3d2e1f0a8b9c";
    function ui() {
        return window.FaserFJellyfinUI || null;
    }

    function notify(msg, variant) {
        var helper = ui();
        if (helper && typeof helper.showToast === "function") {
            helper.showToast(msg, variant);
        }
    }

    function confirmAction(title, message, confirmLabel, danger) {
        var helper = ui();
        if (helper && typeof helper.confirmModal === "function") {
            return helper.confirmModal({
                title: title,
                message: message,
                confirmLabel: confirmLabel || "Confirm",
                cancelLabel: "Cancel",
                danger: !!danger
            });
        }
        return Promise.resolve(true);
    }

    function setElValue(id, value) {
        var el = document.getElementById(id);
        if (el) el.value = value;
    }

    function setElChecked(id, checked) {
        var el = document.getElementById(id);
        if (el) el.checked = !!checked;
    }

    function getElValue(id, fallback) {
        var el = document.getElementById(id);
        return el ? el.value : (fallback !== undefined ? fallback : "");
    }

    function getElChecked(id) {
        var el = document.getElementById(id);
        return el ? !!el.checked : false;
    }

    function getApiClient() {
        return (typeof ApiClient !== "undefined" ? ApiClient : null)
            || window.ApiClient
            || (window.ConnectionManager && window.ConnectionManager.currentApiClient && window.ConnectionManager.currentApiClient())
            || null;
    }

    function getAuthToken(client) {
        if (client && typeof client.accessToken === "function") {
            var t = client.accessToken();
            if (t) return t;
        }
        if (client && client._serverInfo && client._serverInfo.AccessToken) {
            return client._serverInfo.AccessToken;
        }
        try {
            var credsRaw = localStorage.getItem("jellyfin_credentials");
            if (credsRaw) {
                var creds = JSON.parse(credsRaw);
                var servers = creds && creds.Servers;
                if (Array.isArray(servers) && servers.length > 0 && servers[0].AccessToken) {
                    return servers[0].AccessToken;
                }
            }
        } catch (e) { /* ignore storage parse error */ }
        return "";
    }

    function authFetch(url, options) {
        options = options || {};
        var client = getApiClient();
        var resolvedUrl = (client && typeof client.getUrl === "function")
            ? client.getUrl(url.replace(/^\/+/, ""))
            : url;
        if (client && typeof client.fetch === "function") {
            var reqHeaders = {};
            if (options.headers) {
                if (typeof options.headers.forEach === "function") {
                    options.headers.forEach(function (v, k) { reqHeaders[k] = v; });
                } else {
                    reqHeaders = Object.assign({}, options.headers);
                }
            }
            var fetchReq = {
                url: resolvedUrl,
                type: (options.method || "GET").toUpperCase(),
                headers: reqHeaders
            };
            if (options.body !== undefined) {
                fetchReq.data = options.body;
            }
            if (reqHeaders["Content-Type"] || reqHeaders["content-type"]) {
                fetchReq.contentType = reqHeaders["Content-Type"] || reqHeaders["content-type"];
            }
            return client.fetch(fetchReq, true).catch(function (err) {
                if (err && typeof err.status === "number") return err;
                throw err;
            });
        }
        var headers = new Headers(options.headers || {});
        var token = getAuthToken(client);
        if (token) {
            headers.set("X-Emby-Token", token);
            headers.set("X-MediaBrowser-Token", token);
            headers.set("Authorization", 'MediaBrowser Client="Jellyfin Web", Device="Browser", DeviceId="youtube-plugin", Version="12.0.0", Token="' + token + '"');
        }
        options.headers = headers;
        return fetch(resolvedUrl, options);
    }

    function createBadge(ok, label) {
        var span = document.createElement("span");
        span.className = "yt-status-badge " + (ok ? "yt-status-badge-ok" : "yt-status-badge-warn");
        span.textContent = (ok ? "OK: " : "WARN: ") + label;
        return span;
    }

    function setStatusText(el, text, variant) {
        if (!el) return;
        el.className = (el.id === "tvCodeStatusText" ? "yt-code-status" : "yt-sync-status") +
            (variant === "ok" ? " yt-status-ok" : (variant === "err" ? " yt-status-err" : ""));
        el.textContent = text;
    }

    async function loadDiagnostics() {
        var container = document.getElementById("ytDiagBadges");
        if (!container) return;
        try {
            var res = await authFetch("/api/youtubePlugin/diagnostics");
            if (!res.ok) {
                container.textContent = "Diagnostics unavailable (HTTP " + res.status + ")";
                return;
            }
            var d = await res.json();
            var linkedCount = Number(d.linkedUsersCount) || 0;
            var ytDlpLabel = d.ytDlpPath ? " (" + d.ytDlpPath + ")" : "";
            container.replaceChildren(
                createBadge(!!d.oauthConfigured, d.oauthConfigured ? "OAuth Configured" : "OAuth Missing"),
                createBadge(!!d.ytDlpFound, d.ytDlpFound ? "yt-dlp Ready" : "yt-dlp Missing" + ytDlpLabel),
                createBadge(linkedCount > 0, linkedCount + " Linked Account(s)"),
                createBadge(!!d.strmPathWritable, d.strmPathWritable ? "Library Path OK" : "Library Path Error"),
                createBadge(!!d.publicServerUrlConfigured, d.publicServerUrlConfigured ? "Public URL Set" : "Public URL Not Set (Optional)")
            );
        } catch (e) {
            container.textContent = "Diagnostics error: " + (e && e.message ? e.message : "Unknown");
        }

        try {
            var libRes = await authFetch("/api/youtubePlugin/library/user-info");
            if (libRes.ok) {
                var libData = await libRes.json();
                var infoEl = document.getElementById("ytUserLibraryInfo");
                var pathEl = document.getElementById("ytUserLibraryPath");
                var noteEl = document.getElementById("ytUserLibraryNote");
                if (infoEl && libData.isLinked && libData.strmLibraryPath) {
                    pathEl.textContent = libData.strmLibraryPath;
                    noteEl.textContent = libData.isPrimaryUser
                        ? "You are the primary user. Your YouTube library is at the root path above."
                        : "Your videos are isolated in your personal subfolder (never mixed with other users).";
                    infoEl.hidden = false;
                }
            }
        } catch (e) { /* non-critical */ }
    }

    async function loadUsersList() {
        try {
            var res = await authFetch("/api/youtubePlugin/users");
            var data = res.ok ? await res.json() : { users: [] };
            var users = data.users || [];
            if (users.length === 0 && window.ApiClient && ApiClient.getUsers) {
                var jfUsers = await ApiClient.getUsers();
                users = (jfUsers || []).map(function (u) {
                    return { id: u.Id, username: u.Name, isLinked: false, linkedAccount: null };
                });
            }
            var sel = document.getElementById("selectJellyfinUser");
            var table = document.getElementById("linkedUsersTable");
            if (!sel || !table) return;
            sel.replaceChildren();
            var rowEls = [];
            users.forEach(function (u) {
                var opt = document.createElement("option");
                opt.value = u.username;
                opt.setAttribute("data-uid", u.id);
                opt.textContent = u.username + (u.isLinked ? " (Linked: " + u.linkedAccount + ")" : " (Unlinked)");
                sel.appendChild(opt);

                var row = document.createElement("div");
                row.className = "yt-user-row";
                var left = document.createElement("div");
                var strong = document.createElement("strong");
                strong.textContent = u.username;
                var status = document.createElement("span");
                if (u.isLinked) {
                    status.className = "yt-status-ok";
                    status.textContent = "Connected (" + (u.linkedAccount || "") + ")";
                } else {
                    status.className = "yt-muted-note";
                    status.textContent = "Public Mode (Unlinked)";
                }
                left.append(strong, document.createTextNode(" — "), status);
                row.appendChild(left);

                if (u.isLinked) {
                    var unlinkBtn = document.createElement("button");
                    unlinkBtn.type = "button";
                    unlinkBtn.className = "yt-btn-sm yt-btn-secondary";
                    unlinkBtn.textContent = "Unlink";
                    unlinkBtn.addEventListener("click", function () {
                        confirmAction("Unlink YouTube Account", "Unlink YouTube account for Jellyfin user \"" + u.username + "\"?", "Unlink", true)
                            .then(async function (confirmed) {
                                if (!confirmed) return;
                                unlinkBtn.disabled = true;
                                await authFetch("/api/youtubePlugin/users/" + encodeURIComponent(u.username), { method: "DELETE" });
                                notify("Unlinked " + u.username + ".", "ok");
                                await loadUsersList();
                                await loadDiagnostics();
                            });
                    });
                    row.appendChild(unlinkBtn);
                }
                rowEls.push(row);
            });
            if (rowEls.length > 0) table.replaceChildren.apply(table, rowEls);
            else table.textContent = "No users found.";
        } catch (e) {
            console.error(e);
        }
    }

    ns.notify = notify;
    ns.confirmAction = confirmAction;
    ns.setElValue = setElValue;
    ns.setElChecked = setElChecked;
    ns.getElValue = getElValue;
    ns.getElChecked = getElChecked;
    ns.authFetch = authFetch;
    ns.setStatusText = setStatusText;
    ns.loadDiagnostics = loadDiagnostics;
    ns.loadUsersList = loadUsersList;
})(window.YouTubeConfigUI = window.YouTubeConfigUI || {});
