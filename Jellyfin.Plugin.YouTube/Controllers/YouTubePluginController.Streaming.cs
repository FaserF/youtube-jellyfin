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
    [HttpGet("stream/{videoId}/play")]
    [HttpGet("stream/{videoId}/master.m3u8")]
    [HttpHead("stream/{videoId}/play")]
    [HttpHead("stream/{videoId}/master.m3u8")]
    [AllowAnonymous]
    public async Task<ActionResult> PlayOrProxyStream(
        [FromRoute] string videoId,
        [FromQuery] bool isTrailer = false,
        [FromQuery] long? exp = null,
        [FromQuery] string? sig = null,
        [FromQuery] string? uid = null,
        CancellationToken cancellationToken = default)
    {
        var cleanId = CleanVideoId(videoId);
        if (ValidateStreamAccess(cleanId, exp, sig, uid) is { } accessErr)
        {
            return accessErr;
        }
        using var client = CreateClient();
        YouTubeStreamInfoDto? info;
        try
        {
            info = await client.ResolveStreamAsync(cleanId, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return StatusCode(499);
        }

        if (info == null)
        {
            return NotFound(new { error = $"Unable to resolve YouTube stream for {cleanId}" });
        }

        Response.Headers["Access-Control-Allow-Origin"] = "*";
        Response.Headers["Access-Control-Allow-Methods"] = "GET, HEAD, OPTIONS";
        Response.Headers["Access-Control-Allow-Headers"] = "Range, Accept-Encoding";

        var preferPlay = Request.Path.Value?.EndsWith("/play", StringComparison.OrdinalIgnoreCase) == true;
        var hasHls = !string.IsNullOrWhiteSpace(info.HlsManifestUrl);
        var hasDirect = !string.IsNullOrWhiteSpace(info.DirectStreamUrl);

        if (isTrailer)
        {
            if (HttpMethods.IsHead(Request.Method))
            {
                Response.ContentType = "video/x-matroska";
                return Ok();
            }

            var normalizedTrailer = await TrailerAudioNormalizer
                .EnsureNormalizedTrailerAsync(cleanId, info, _logger, cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(normalizedTrailer) && System.IO.File.Exists(normalizedTrailer))
            {
                return PhysicalFile(normalizedTrailer, "video/x-matroska", enableRangeProcessing: true);
            }
        }

        if (HttpMethods.IsHead(Request.Method))
        {
            Response.ContentType = (preferPlay && hasDirect) || !hasHls
                ? "video/mp4"
                : "application/vnd.apple.mpegurl; charset=utf-8";
            return Ok();
        }

        if (preferPlay && hasDirect)
        {
            if (string.IsNullOrWhiteSpace(Config.ProxyUrl) &&
                !Request.Headers.ContainsKey("Origin") &&
                info.DirectStreamUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return Redirect(info.DirectStreamUrl);
            }

            return await ProxyRemoteUrlInternalAsync(client, info.DirectStreamUrl, cancellationToken).ConfigureAwait(false);
        }

        if (hasHls)
        {
            try
            {
                var rawM3u8 = await client.HttpClient.GetStringAsync(info.HlsManifestUrl, cancellationToken).ConfigureAwait(false);
                return Content(RewriteM3u8Urls(rawM3u8, info.HlsManifestUrl), "application/vnd.apple.mpegurl; charset=utf-8");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to fetch/rewrite HLS manifest for {VideoId}, falling back to direct stream", LogSanitizer.Sanitize(cleanId));
            }
        }

        if (hasDirect)
        {
            if (string.IsNullOrWhiteSpace(Config.ProxyUrl) &&
                !Request.Headers.ContainsKey("Origin") &&
                info.DirectStreamUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return Redirect(info.DirectStreamUrl);
            }

            return await ProxyRemoteUrlInternalAsync(client, info.DirectStreamUrl, cancellationToken).ConfigureAwait(false);
        }

        return NotFound(new { error = $"No streaming URL available for {cleanId}" });
    }

    [HttpGet("stream/{videoId}/audio.m4a")]
    [HttpGet("stream/{videoId}/audio")]
    [HttpGet("stream/{videoId}/audio-{formatId}.m4a")]
    [HttpHead("stream/{videoId}/audio.m4a")]
    [HttpHead("stream/{videoId}/audio")]
    [HttpHead("stream/{videoId}/audio-{formatId}.m4a")]
    [AllowAnonymous]
    public async Task PlayOrProxyAudioStream(
        [FromRoute] string videoId,
        [FromRoute] string? formatId = null,
        [FromQuery] string? lang = null,
        [FromQuery] long? exp = null,
        [FromQuery] string? sig = null,
        [FromQuery] string? uid = null,
        CancellationToken cancellationToken = default)
    {
        var cleanId = CleanVideoId(videoId);
        if (ValidateStreamAccess(cleanId, exp, sig, uid) is ObjectResult errObj)
        {
            Response.StatusCode = errObj.StatusCode ?? StatusCodes.Status401Unauthorized;
            return;
        }
        using var client = CreateClient();
        YouTubeStreamInfoDto? info;
        try
        {
            info = await client.ResolveStreamAsync(cleanId, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (info == null)
        {
            Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        string? audioUrl = null;
        if (!string.IsNullOrWhiteSpace(formatId) && info.AudioTracks.Count > 0)
        {
            audioUrl = info.AudioTracks.FirstOrDefault(a => string.Equals(a.FormatId, formatId, StringComparison.OrdinalIgnoreCase))?.StreamUrl;
        }

        if (string.IsNullOrWhiteSpace(audioUrl) && !string.IsNullOrWhiteSpace(lang) && info.AudioTracks.Count > 0)
        {
            audioUrl = info.AudioTracks
                .OrderByDescending(a => a.Codec == "aac")
                .ThenByDescending(a => a.Bitrate)
                .FirstOrDefault(a => a.Language.StartsWith(lang, StringComparison.OrdinalIgnoreCase))?.StreamUrl;
        }

        if (string.IsNullOrWhiteSpace(audioUrl))
        {
            var bestAacTrack = info.AudioTracks.Where(a => a.Codec == "aac").OrderByDescending(a => a.IsDefault).ThenByDescending(a => a.Bitrate).FirstOrDefault();
            audioUrl = !string.IsNullOrWhiteSpace(info.AudioStreamUrl)
                ? info.AudioStreamUrl
                : (bestAacTrack?.StreamUrl ?? info.AudioTracks.FirstOrDefault(a => a.IsDefault)?.StreamUrl ?? info.DirectStreamUrl);
        }

        if (string.IsNullOrWhiteSpace(audioUrl))
        {
            Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (!ProxySecurityHelper.TryValidateTargetUri(audioUrl, out _, out var validationError))
        {
            _logger.LogWarning("Rejected audio proxy request for disallowed target URL: {Reason}", validationError);
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        // Always proxy audio streams with CORS headers instead of redirecting to googlevideo.com (fixes browser CORS 302 errors).
        Response.Headers["Access-Control-Allow-Origin"] = "*";
        Response.Headers["Access-Control-Allow-Methods"] = "GET, HEAD, OPTIONS";
        Response.Headers["Access-Control-Allow-Headers"] = "Range, Accept-Encoding";

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, audioUrl);
            if (Request.Headers.TryGetValue("Range", out var rangeHeaders))
            {
                req.Headers.TryAddWithoutValidation("Range", rangeHeaders.ToArray());
            }
            else if (HttpMethods.IsHead(Request.Method))
            {
                req.Headers.TryAddWithoutValidation("Range", "bytes=0-0");
            }

            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/128.0.0.0 Safari/537.36");
            req.Headers.TryAddWithoutValidation("Referer", "https://music.youtube.com/");

            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);

            Response.StatusCode = (int)resp.StatusCode;
            Response.ContentType = resp.Content.Headers.ContentType?.ToString() ?? "audio/mp4";

            if (resp.Content.Headers.ContentLength.HasValue)
            {
                Response.ContentLength = resp.Content.Headers.ContentLength.Value;
            }

            if (resp.Content.Headers.ContentRange != null)
            {
                Response.Headers["Content-Range"] = resp.Content.Headers.ContentRange.ToString();
            }

            Response.Headers["Accept-Ranges"] = "bytes";

            if (!HttpMethods.IsHead(Request.Method))
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await stream.CopyToAsync(Response.Body, 262144, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Client disconnected / seeked
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error proxying audio stream for {VideoId}", LogSanitizer.Sanitize(cleanId));
            if (!Response.HasStarted)
            {
                Response.StatusCode = StatusCodes.Status502BadGateway;
            }
        }
    }

    [HttpGet("stream/{videoId}/subtitles/{lang}.vtt")]
    [AllowAnonymous]
    [Produces("text/vtt")]
    public async Task<ActionResult> GetSubtitleVtt(
        [FromRoute] string videoId,
        [FromRoute] string lang,
        [FromQuery] long? exp = null,
        [FromQuery] string? sig = null,
        [FromQuery] string? uid = null,
        CancellationToken cancellationToken = default)
    {
        var cleanId = CleanVideoId(videoId);
        if (ValidateStreamAccess(cleanId, exp, sig, uid) is { } accessErr)
        {
            return accessErr;
        }
        using var client = CreateClient();
        var info = await client.ResolveStreamAsync(cleanId, cancellationToken).ConfigureAwait(false);
        if (info == null || (info.Subtitles.Count == 0 && info.SubtitleTracks.Count == 0))
        {
            return Content("WEBVTT\n\n", "text/vtt; charset=utf-8");
        }

        var matchTrack = info.SubtitleTracks.FirstOrDefault(s => string.Equals(s.Language, lang, StringComparison.OrdinalIgnoreCase))
                         ?? info.SubtitleTracks.FirstOrDefault(s => s.Language.StartsWith(lang, StringComparison.OrdinalIgnoreCase));
        var subUrl = matchTrack?.StreamUrl;

        if (string.IsNullOrWhiteSpace(subUrl) && !info.Subtitles.TryGetValue(lang, out subUrl))
        {
            subUrl = info.Subtitles.FirstOrDefault(k => k.Key.StartsWith(lang, StringComparison.OrdinalIgnoreCase)).Value
                     ?? info.Subtitles.Values.FirstOrDefault();
        }

        if (string.IsNullOrWhiteSpace(subUrl))
        {
            return Content("WEBVTT\n\n", "text/vtt; charset=utf-8");
        }

        try
        {
            if (subUrl.Contains("/api/timedtext", StringComparison.OrdinalIgnoreCase))
            {
                subUrl = subUrl.Contains("fmt=", StringComparison.OrdinalIgnoreCase)
                    ? System.Text.RegularExpressions.Regex.Replace(subUrl, @"([?&])fmt=[^&]+", "$1fmt=vtt", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                    : subUrl + (subUrl.Contains('?') ? "&" : "?") + "fmt=vtt";
            }

            var rawSub = await client.HttpClient.GetStringAsync(subUrl, cancellationToken).ConfigureAwait(false);
            return Content(rawSub.StartsWith("WEBVTT", StringComparison.OrdinalIgnoreCase) ? rawSub : "WEBVTT\n\n" + rawSub, "text/vtt; charset=utf-8");
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Subtitle fetch failed for {VideoId} ({Lang})", LogSanitizer.Sanitize(cleanId), LogSanitizer.Sanitize(lang));
            return Content("WEBVTT\n\n", "text/vtt; charset=utf-8");
        }
    }

    [HttpGet("proxy")]
    [HttpGet("proxy/{filename}")]
    [HttpHead("proxy")]
    [HttpHead("proxy/{filename}")]
    [AllowAnonymous]
    public async Task<ActionResult> ProxyUrl(
        [FromRoute] string? filename = null,
        [FromQuery] string? u = null,
        [FromQuery] string? sig = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(u))
        {
            return BadRequest();
        }

        string targetUrl;
        try
        {
            targetUrl = Encoding.UTF8.GetString(Convert.FromBase64String(u));
        }
        catch (FormatException)
        {
            targetUrl = Uri.UnescapeDataString(u);
        }

        if (User.Identity?.IsAuthenticated != true && !ProxySecurityHelper.VerifySignature(targetUrl, sig))
        {
            return Unauthorized();
        }

        if (!ProxySecurityHelper.TryValidateTargetUri(targetUrl, out _, out var validationError))
        {
            _logger.LogWarning("Rejected proxy request for disallowed target URL {TargetUrl}: {Reason}", LogSanitizer.Sanitize(targetUrl), LogSanitizer.Sanitize(validationError));
            return BadRequest(new { error = validationError });
        }

        Response.Headers["Access-Control-Allow-Origin"] = "*";
        Response.Headers["Access-Control-Allow-Methods"] = "GET, HEAD, OPTIONS";
        Response.Headers["Access-Control-Allow-Headers"] = "Range, Accept-Encoding";

        if (IsM3u8PlaylistUrl(targetUrl))
        {
            try
            {
                using var validated = await ProxySecurityHelper.SendValidatedAsync(
                    HttpMethod.Get,
                    targetUrl,
                    null,
                    Config.ProxyUrl,
                    cancellationToken).ConfigureAwait(false);
                validated.Response.EnsureSuccessStatusCode();
                var rawM3u8 = await validated.Response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                return Content(RewriteM3u8Urls(rawM3u8, targetUrl), "application/vnd.apple.mpegurl; charset=utf-8");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to fetch/rewrite sub-playlist {TargetUrl}", LogSanitizer.Sanitize(targetUrl));
                return StatusCode(StatusCodes.Status502BadGateway);
            }
        }

        // Stream video segment (.ts / .m4s / etc.) or timedtext through the server using SSRF-validated HttpClient
        using var client = CreateClient();
        return await ProxyRemoteUrlInternalAsync(client, targetUrl, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ActionResult> ProxyRemoteUrlInternalAsync(YouTubeApiClient client, string targetUrl, CancellationToken cancellationToken)
    {
        try
        {
            using var validated = await ProxySecurityHelper.SendValidatedAsync(
                HttpMethod.Get,
                targetUrl,
                req =>
                {
                    if (Request.Headers.TryGetValue("Range", out var rangeHeader))
                    {
                        req.Headers.TryAddWithoutValidation("Range", rangeHeader.ToArray());
                    }
                    else if (HttpMethods.IsHead(Request.Method))
                    {
                        req.Headers.TryAddWithoutValidation("Range", "bytes=0-0");
                    }

                    req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/128.0.0.0 Safari/537.36");
                },
                Config.ProxyUrl,
                cancellationToken).ConfigureAwait(false);

            var resp = validated.Response;
            Response.StatusCode = (int)resp.StatusCode;

            if (resp.Content.Headers.ContentRange != null)
            {
                Response.Headers["Content-Range"] = resp.Content.Headers.ContentRange.ToString();
            }

            if (resp.Content.Headers.ContentLength.HasValue)
            {
                Response.ContentLength = resp.Content.Headers.ContentLength.Value;
            }

            Response.Headers["Accept-Ranges"] = "bytes";

            var isVtt = targetUrl.Contains("timedtext", StringComparison.OrdinalIgnoreCase) || targetUrl.Contains("fmt=vtt", StringComparison.OrdinalIgnoreCase);
            var isAudioM4a = targetUrl.Contains("mime=audio%2Fmp4", StringComparison.OrdinalIgnoreCase) || targetUrl.Contains("mime=audio/mp4", StringComparison.OrdinalIgnoreCase);
            var isAudioWebm = targetUrl.Contains("mime=audio%2Fwebm", StringComparison.OrdinalIgnoreCase) || targetUrl.Contains("mime=audio/webm", StringComparison.OrdinalIgnoreCase);
            var isVideoMp4 = targetUrl.Contains("mime=video%2Fmp4", StringComparison.OrdinalIgnoreCase) || targetUrl.Contains("mime=video/mp4", StringComparison.OrdinalIgnoreCase);
            Response.ContentType = isVtt ? "text/vtt; charset=utf-8"
                : isAudioM4a ? "audio/mp4"
                : isAudioWebm ? "audio/webm"
                : isVideoMp4 ? "video/mp4"
                : (resp.Content.Headers.ContentType?.ToString() ?? "video/mp2t");

            if (!HttpMethods.IsHead(Request.Method))
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await stream.CopyToAsync(Response.Body, 262144, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Client seeked or cancelled request
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to proxy stream data from {TargetUrl}", LogSanitizer.Sanitize(targetUrl));
            if (!Response.HasStarted)
            {
                Response.StatusCode = StatusCodes.Status502BadGateway;
            }
        }

        return new EmptyResult();
    }

}
