using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.YouTube.Configuration;
using Jellyfin.Plugin.YouTube.Models;
using Microsoft.Extensions.Logging;
using Jellyfin.Plugin.YouTube.Helpers;

namespace Jellyfin.Plugin.YouTube.Api;

public partial class YouTubeApiClient
{
    public async Task<List<YouTubePlaylistItem>> GetUserPlaylistsAsync(
        string? usernameOrId,
        int maxResults = 30,
        CancellationToken cancellationToken = default)
    {
        var list = new List<YouTubePlaylistItem>();
        var token = await EnsureUserAccessTokenAsync(usernameOrId, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token))
        {
            _logger.LogWarning("Cannot fetch user playlists for {User}: no OAuth access token available.", usernameOrId ?? "(default)");
            return list;
        }

        // 1. Try Innertube library/playlist browse endpoints first (works with TV OAuth token, includes private & saved playlists, zero Data API quota)
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var hl = config.PreferredLanguage.Split('-')[0];
        var gl = config.PreferredRegion;

        foreach (var browseId in new[] { "FElibrary", "FEplaylist_aggregation" })
        {
            if (list.Count >= maxResults)
            {
                break;
            }

            try
            {
                var payload = JsonSerializer.Serialize(new
                {
                    context = new
                    {
                        client = new
                        {
                            clientName = "TVHTML5",
                            clientVersion = "7.20250101.00.00",
                            hl,
                            gl
                        }
                    },
                    browseId
                });

                using var req = new HttpRequestMessage(HttpMethod.Post, "https://www.youtube.com/youtubei/v1/browse?prettyPrint=false")
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

                using var resp = await SendAsync(req, cancellationToken).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(json);
                    ExtractPlaylistsFromInnertubeJson(doc.RootElement, list, maxResults);
                }
                else
                {
                    var errBody = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    _logger.LogWarning("Innertube playlist browse ({BrowseId}) failed with HTTP {StatusCode} for {User}: {Error}", browseId, (int)resp.StatusCode, usernameOrId, errBody);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error fetching Innertube playlists ({BrowseId}) for {User}", browseId, usernameOrId);
            }
        }

        // 2. Supplement/fallback via YouTube Data API v3 (captures any user-created private playlists not shown in FElibrary)
        if (list.Count < maxResults && !IsDataApiDisabled())
        {
            try
            {
                var url = $"https://www.googleapis.com/youtube/v3/playlists?part=snippet,contentDetails&mine=true&maxResults={Math.Min(50, maxResults)}";
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var resp = await SendAsync(req, cancellationToken).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in items.EnumerateArray())
                        {
                            var pid = item.TryGetProperty("id", out var idProp) ? idProp.GetString() ?? string.Empty : string.Empty;
                            if (string.IsNullOrWhiteSpace(pid) || !item.TryGetProperty("snippet", out var snippet))
                            {
                                continue;
                            }

                            if (list.Any(p => string.Equals(p.PlaylistId, pid, StringComparison.OrdinalIgnoreCase)))
                            {
                                continue;
                            }

                            var count = item.TryGetProperty("contentDetails", out var cd) && cd.TryGetProperty("itemCount", out var ic) ? ic.GetInt32() : 0;
                            list.Add(new YouTubePlaylistItem
                            {
                                PlaylistId = pid,
                                Title = snippet.TryGetProperty("title", out var t) ? t.GetString() ?? pid : pid,
                                Description = snippet.TryGetProperty("description", out var d) ? d.GetString() ?? string.Empty : string.Empty,
                                ItemCount = count,
                                ThumbnailUrl = ExtractBestThumbnailFromSnippet(snippet)
                            });
                        }
                    }
                }
                else
                {
                    var errBody = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    HandleDataApiErrorResponse(resp.StatusCode, errBody, "playlists", usernameOrId);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error fetching Data API user playlists for {User}", usernameOrId);
            }
        }

        return list;
    }

    public async Task<List<YouTubeVideoItem>> GetPlaylistVideosAsync(
        string playlistId,
        string? usernameOrId,
        int maxResults = 30,
        CancellationToken cancellationToken = default)
    {
        var token = await EnsureUserAccessTokenAsync(usernameOrId, cancellationToken).ConfigureAwait(false);
        var list = new List<YouTubeVideoItem>();

        if (!string.IsNullOrWhiteSpace(token) && !IsDataApiDisabled())
        {
            try
            {
                var url = $"https://www.googleapis.com/youtube/v3/playlistItems?part=snippet,contentDetails&playlistId={Uri.EscapeDataString(playlistId)}&maxResults={Math.Min(50, maxResults)}";
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var resp = await SendAsync(req, cancellationToken).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in items.EnumerateArray())
                        {
                            if (!item.TryGetProperty("snippet", out var snippet))
                            {
                                continue;
                            }

                            var vid = snippet.TryGetProperty("resourceId", out var rid) && rid.TryGetProperty("videoId", out var vProp)
                                ? vProp.GetString() ?? string.Empty
                                : string.Empty;
                            if (string.IsNullOrWhiteSpace(vid))
                            {
                                continue;
                            }

                            list.Add(new YouTubeVideoItem
                            {
                                VideoId = vid,
                                Title = snippet.TryGetProperty("title", out var t) ? t.GetString() ?? vid : vid,
                                Description = snippet.TryGetProperty("description", out var d) ? d.GetString() ?? string.Empty : string.Empty,
                                ChannelTitle = snippet.TryGetProperty("videoOwnerChannelTitle", out var ct) ? ct.GetString() ?? string.Empty : string.Empty,
                                ChannelId = snippet.TryGetProperty("videoOwnerChannelId", out var cid) ? cid.GetString() ?? string.Empty : string.Empty,
                                ThumbnailUrl = $"https://i.ytimg.com/vi/{vid}/hqdefault.jpg"
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Data API playlistItems failed for {PlaylistId}, falling back to Innertube", LogSanitizer.Sanitize(playlistId));
            }
        }

        if (list.Count == 0)
        {
            var browseId = playlistId.StartsWith("VL", StringComparison.OrdinalIgnoreCase) ? playlistId : "VL" + playlistId;
            list = await GetBrowseFeedAsync(browseId, usernameOrId, maxResults, cancellationToken).ConfigureAwait(false);
        }

        if (maxResults > 20 && list.Count <= 20)
        {
            var fullList = await GetPlaylistViaYtDlpAsync(playlistId, maxResults, cancellationToken).ConfigureAwait(false);
            if (fullList.Count > list.Count)
            {
                return fullList;
            }
        }

        return list;
    }

    private async Task<List<YouTubeVideoItem>> GetPlaylistViaYtDlpAsync(
        string playlistId,
        int maxResults,
        CancellationToken cancellationToken)
    {
        var list = new List<YouTubeVideoItem>();
        try
        {
            var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
            var ytDlpBin = ResolveYtDlpBinary(config);
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = ytDlpBin,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("--flat-playlist");
            psi.ArgumentList.Add("--dump-single-json");
            psi.ArgumentList.Add("--no-warnings");
            psi.ArgumentList.Add("--playlist-end");
            psi.ArgumentList.Add(maxResults.ToString(System.Globalization.CultureInfo.InvariantCulture));
            psi.ArgumentList.Add($"https://www.youtube.com/playlist?list={playlistId}");

            using var proc = System.Diagnostics.Process.Start(psi);
            if (proc == null)
            {
                return list;
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            var stdout = await proc.StandardOutput.ReadToEndAsync(cts.Token).ConfigureAwait(false);
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                return list;
            }

            using var doc = JsonDocument.Parse(stdout);
            if (doc.RootElement.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in entries.EnumerateArray())
                {
                    var vid = entry.TryGetProperty("id", out var idProp) ? idProp.GetString() ?? string.Empty : string.Empty;
                    if (string.IsNullOrWhiteSpace(vid))
                    {
                        continue;
                    }

                    var title = entry.TryGetProperty("title", out var tProp) ? tProp.GetString() ?? vid : vid;
                    var dur = entry.TryGetProperty("duration", out var dProp) && dProp.ValueKind == JsonValueKind.Number
                        ? (long)dProp.GetDouble()
                        : 0;
                    var ch = entry.TryGetProperty("channel", out var cProp) ? cProp.GetString() ?? string.Empty : string.Empty;
                    var chId = entry.TryGetProperty("channel_id", out var cidProp) ? cidProp.GetString() ?? string.Empty : string.Empty;
                    list.Add(new YouTubeVideoItem
                    {
                        VideoId = vid,
                        Title = title,
                        DurationSeconds = dur,
                        ChannelTitle = ch,
                        ChannelId = chId,
                        ThumbnailUrl = $"https://i.ytimg.com/vi/{vid}/hqdefault.jpg"
                    });
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "yt-dlp flat-playlist failed for {PlaylistId}", LogSanitizer.Sanitize(playlistId));
        }

        return list;
    }
}
