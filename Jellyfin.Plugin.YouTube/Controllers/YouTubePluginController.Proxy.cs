using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using Jellyfin.Plugin.YouTube.Api;
using Jellyfin.Plugin.YouTube.Configuration;
using Jellyfin.Plugin.YouTube.Helpers;
using Jellyfin.Plugin.YouTube.Models;
using Jellyfin.Plugin.YouTube.Providers;
using Jellyfin.Plugin.YouTube.Services;
using Jellyfin.Plugin.YouTube.Virtual;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.YouTube.Controllers;

public partial class YouTubePluginController
{
    private static bool IsM3u8PlaylistUrl(string url) =>
        !url.Contains("seg.ts", StringComparison.OrdinalIgnoreCase) &&
        !url.Contains("/videoplayback/", StringComparison.OrdinalIgnoreCase) &&
        !url.Contains("/api/timedtext", StringComparison.OrdinalIgnoreCase) &&
        !url.Contains("fmt=vtt", StringComparison.OrdinalIgnoreCase) &&
        (url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase) ||
         url.Contains("hls_playlist", StringComparison.OrdinalIgnoreCase) ||
         url.Contains("hls_variant", StringComparison.OrdinalIgnoreCase) ||
         url.Contains("timedtext_playlist", StringComparison.OrdinalIgnoreCase));

    private static string GetProxyExtensionForUrl(string url)
    {
        if (IsM3u8PlaylistUrl(url))
        {
            return "index.m3u8";
        }

        if (url.Contains("/api/timedtext", StringComparison.OrdinalIgnoreCase) ||
            url.Contains("fmt=vtt", StringComparison.OrdinalIgnoreCase) ||
            url.EndsWith(".vtt", StringComparison.OrdinalIgnoreCase))
        {
            return "sub.vtt";
        }

        return "seg.ts";
    }

    private string RewriteM3u8Urls(string m3u8Content, string baseUrl)
    {
        var baseUri = new Uri(baseUrl);
        var sb = new StringBuilder();
        var lines = m3u8Content.Split('\n');
        var prefLang = Config.PreferredLanguage ?? "de";

        var reqProto = Request.Headers["X-Forwarded-Proto"].FirstOrDefault();
        var reqHost = Request.Headers["X-Forwarded-Host"].FirstOrDefault() ?? Request.Host.Value;
        var scheme = !string.IsNullOrWhiteSpace(reqProto) ? reqProto : Request.Scheme;
        var serverUrl = Config.GetPublicServerUrl(scheme, reqHost);

        // Keep track of audio groups and whether a default audio track was chosen per group
        var defaultAudioSetForGroup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Pre-scan to identify audio languages present: if preferred language exists, keep it + original (en).
        // Otherwise keep original + first fallback audio tracks.
        var hasPrefAudio = m3u8Content.Contains($"LANGUAGE=\"{prefLang}", StringComparison.OrdinalIgnoreCase);

        for (var i = 0; i < lines.Length; i++)
        {
            var rawLine = lines[i];
            var line = rawLine.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line))
            {
                sb.AppendLine();
                continue;
            }

            if (line.StartsWith('#'))
            {
                if (line.StartsWith("#EXT-X-MEDIA:", StringComparison.OrdinalIgnoreCase) && line.Contains("TYPE=SUBTITLES", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (line.StartsWith("#EXT-X-STREAM-INF:", StringComparison.OrdinalIgnoreCase))
                {
                    line = System.Text.RegularExpressions.Regex.Replace(line, @",SUBTITLES=""[^""]*""", string.Empty);
                }

                if (line.StartsWith("#EXT-X-MEDIA:", StringComparison.OrdinalIgnoreCase) && line.Contains("TYPE=AUDIO", StringComparison.OrdinalIgnoreCase))
                {
                    var isPrefLang = line.Contains($"LANGUAGE=\"{prefLang}", StringComparison.OrdinalIgnoreCase);
                    var isOriginal = line.Contains("original", StringComparison.OrdinalIgnoreCase) || line.Contains("LANGUAGE=\"en", StringComparison.OrdinalIgnoreCase);
                    var shouldKeep = isPrefLang || isOriginal || (!hasPrefAudio && line.Contains("DEFAULT=YES", StringComparison.OrdinalIgnoreCase));
                    if (!shouldKeep)
                    {
                        continue;
                    }

                    var groupMatch = System.Text.RegularExpressions.Regex.Match(line, @"GROUP-ID=""([^""]+)""");
                    var groupId = groupMatch.Success ? groupMatch.Groups[1].Value : "default";

                    if (!defaultAudioSetForGroup.Contains(groupId))
                    {
                        if (isPrefLang || (!hasPrefAudio && isOriginal))
                        {
                            line = line.Contains("DEFAULT=NO", StringComparison.OrdinalIgnoreCase)
                                ? line.Replace("DEFAULT=NO", "DEFAULT=YES", StringComparison.OrdinalIgnoreCase)
                                : (!line.Contains("DEFAULT=", StringComparison.OrdinalIgnoreCase) ? line + ",DEFAULT=YES" : line);
                            defaultAudioSetForGroup.Add(groupId);
                        }
                    }
                    else if (line.Contains("DEFAULT=YES", StringComparison.OrdinalIgnoreCase))
                    {
                        line = line.Replace("DEFAULT=YES", "DEFAULT=NO", StringComparison.OrdinalIgnoreCase);
                    }
                }

                // Rewrite URI="..." inside #EXT-X-MEDIA or #EXT-X-MAP tags
                var uriUpdated = System.Text.RegularExpressions.Regex.Replace(line, @"URI=""([^""]+)""", m =>
                {
                    var abs = new Uri(baseUri, m.Groups[1].Value).ToString();
                    var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(abs));
                    var sig = ProxySecurityHelper.ComputeSignature(abs);
                    var ext = GetProxyExtensionForUrl(abs);
                    return $"URI=\"{serverUrl}/api/youtubePlugin/proxy/{ext}?u={Uri.EscapeDataString(b64)}&sig={Uri.EscapeDataString(sig)}\"";
                });
                sb.AppendLine(uriUpdated);
            }
            else
            {
                var abs = new Uri(baseUri, line).ToString();
                var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(abs));
                var sig = ProxySecurityHelper.ComputeSignature(abs);
                var ext = GetProxyExtensionForUrl(abs);
                sb.AppendLine($"{serverUrl}/api/youtubePlugin/proxy/{ext}?u={Uri.EscapeDataString(b64)}&sig={Uri.EscapeDataString(sig)}");
            }
        }

        return sb.ToString();
    }

    [HttpGet("sponsorblock/{videoId}")]
    public async Task<ActionResult<List<SponsorBlockSegmentDto>>> GetSponsorBlock([FromRoute] string videoId, CancellationToken cancellationToken)
    {
        using var client = CreateClient();
        return Ok(await client.GetSponsorBlockSegmentsAsync(CleanVideoId(videoId), cancellationToken).ConfigureAwait(false));
    }

    [HttpGet("ryd/{videoId}")]
    public async Task<ActionResult<ReturnYouTubeDislikeDto>> GetDislikes([FromRoute] string videoId, CancellationToken cancellationToken)
    {
        using var client = CreateClient();
        var clean = CleanVideoId(videoId);
        return Ok(await client.GetReturnYouTubeDislikeAsync(clean, cancellationToken).ConfigureAwait(false) ?? new ReturnYouTubeDislikeDto { Id = clean });
    }

    [HttpGet("comments/{videoId}")]
    public async Task<ActionResult<List<YouTubeCommentDto>>> GetComments([FromRoute] string videoId, [FromQuery] string? userId = null, CancellationToken cancellationToken = default)
    {
        if (!ControllerAuthHelper.TryGetCaller(User, _userManager, out var caller) || caller == null)
        {
            return Unauthorized();
        }

        if (!ControllerAuthHelper.IsOwnerOrAdmin(caller, userId))
        {
            return Forbid();
        }

        var targetUser = !string.IsNullOrWhiteSpace(userId) ? userId : caller.Username;
        using var client = CreateClient();
        return Ok(await client.GetVideoCommentsAsync(CleanVideoId(videoId), targetUser, 30, cancellationToken).ConfigureAwait(false));
    }

    [HttpGet("search")]
    public async Task<ActionResult> Search([FromQuery] string q, [FromQuery] string? userId = null, [FromQuery] int? limit = null, [FromQuery] bool? includeNonLocal = null, CancellationToken cancellationToken = default)
    {
        if (!ControllerAuthHelper.TryGetCaller(User, _userManager, out var caller) || caller == null)
        {
            return Unauthorized();
        }

        if (!ControllerAuthHelper.IsOwnerOrAdmin(caller, userId))
        {
            return Forbid();
        }

        if (string.IsNullOrWhiteSpace(q))
        {
            return Ok(new { items = new List<YouTubeVideoItem>(), suppressAi = false });
        }

        var isYt = Jellyfin.Plugin.YouTube.Search.YouTubeSearchProvider.IsYouTubeQuery(q);
        var cleanTerm = isYt
            ? System.Text.RegularExpressions.Regex.Replace(q, @"\byt\b|\byoutube\b", string.Empty, System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim().Trim(':').Trim()
            : q;

        if (string.IsNullOrWhiteSpace(cleanTerm))
        {
            return Ok(new { items = new List<YouTubeVideoItem>(), suppressAi = isYt && Config.YtSearchSuppressAiWhenYtKeyword });
        }

        var targetUser = !string.IsNullOrWhiteSpace(userId) ? userId : caller.Username;
        var maxResults = limit ?? Config.YtSearchMaxResults;
        using var client = CreateClient();
        var videos = await client.SearchVideosAsync(cleanTerm, targetUser, maxResults, cancellationToken).ConfigureAwait(false);

        var allowNonLocal = includeNonLocal ?? Config.YtSearchShowNonLocalResults;
        if (!allowNonLocal)
        {
            // Filter to only local items
            videos = videos.Where(v =>
            {
                var matches = _libraryManager.GetItemList(new MediaBrowser.Controller.Entities.InternalItemsQuery
                {
                    HasAnyProviderId = new Dictionary<string, string> { ["YouTubeId"] = v.VideoId },
                    Limit = 1,
                    DtoOptions = new MediaBrowser.Controller.Dto.DtoOptions(false)
                });
                return matches.Count > 0;
            }).ToList();
        }

        return Ok(new
        {
            items = videos,
            suppressAi = isYt && Config.YtSearchSuppressAiWhenYtKeyword,
            isYtKeyword = isYt
        });
    }

    [HttpPost("rate/{videoId}")]
    public async Task<ActionResult> RateVideo([FromRoute] string videoId, [FromQuery] string rating = "like", [FromQuery] string? userId = null, CancellationToken cancellationToken = default)
    {
        if (!ControllerAuthHelper.TryGetCaller(User, _userManager, out var caller) || caller == null)
        {
            return Unauthorized();
        }

        if (!ControllerAuthHelper.IsOwnerOrAdmin(caller, userId))
        {
            return Forbid();
        }

        using var client = CreateClient();
        var clean = CleanVideoId(videoId);
        var targetUser = !string.IsNullOrWhiteSpace(userId)
            ? userId
            : (!string.IsNullOrWhiteSpace(caller.Username) ? caller.Username : Config.PrimaryJellyfinUser);
        var ok = await client.RateVideoAsync(clean, rating, targetUser, cancellationToken).ConfigureAwait(false);
        return Ok(new { success = ok, videoId = clean, rating });
    }

    [HttpPost("subscribe/{channelId}")]
    public async Task<ActionResult> Subscribe([FromRoute] string channelId, [FromQuery] string? userId = null, CancellationToken cancellationToken = default)
    {
        if (!ControllerAuthHelper.TryGetCaller(User, _userManager, out var caller) || caller == null)
        {
            return Unauthorized();
        }

        if (!ControllerAuthHelper.IsOwnerOrAdmin(caller, userId))
        {
            return Forbid();
        }

        using var client = CreateClient();
        var targetUser = !string.IsNullOrWhiteSpace(userId)
            ? userId
            : (!string.IsNullOrWhiteSpace(caller.Username) ? caller.Username : Config.PrimaryJellyfinUser);
        var ok = await client.SubscribeChannelAsync(channelId, targetUser, cancellationToken).ConfigureAwait(false);
        return Ok(new { success = ok, channelId });
    }

}
