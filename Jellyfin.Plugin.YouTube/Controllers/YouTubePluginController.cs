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

[ApiController]
[Authorize]
[Route("api/youtubePlugin")]
public partial class YouTubePluginController : ControllerBase
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly ILogger<YouTubePluginController> _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly YouTubeVirtualStore? _virtualStore;

    public YouTubePluginController(
        IHttpClientFactory httpClientFactory,
        ILibraryManager libraryManager,
        IUserManager userManager,
        ILogger<YouTubePluginController> logger,
        ILoggerFactory loggerFactory,
        YouTubeVirtualStore? virtualStore = null)
    {
        _httpClientFactory = httpClientFactory;
        _libraryManager = libraryManager;
        _userManager = userManager;
        _logger = logger;
        _loggerFactory = loggerFactory;
        _virtualStore = virtualStore;
    }

    private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    private YouTubeApiClient CreateClient() =>
        new(_httpClientFactory.CreateClient("YouTube"), _loggerFactory.CreateLogger<YouTubeApiClient>());

    [HttpGet("diagnostics")]
    public ActionResult GetDiagnostics()
    {
        var config = Config;
        var ytDlpResolved = YouTubeApiClient.ResolveYtDlpBinary(config);
        var ytDlpFound = ytDlpResolved != "yt-dlp" && System.IO.File.Exists(ytDlpResolved);
        var denoPath = System.IO.File.Exists("/usr/local/bin/deno")
            ? "/usr/local/bin/deno"
            : (System.IO.File.Exists("/config/bin/deno") ? "/config/bin/deno" : null);

        var oauthConfigured =
            !string.IsNullOrWhiteSpace(YouTubeApiClient.GetEffectiveClientId(config)) &&
            !string.IsNullOrWhiteSpace(YouTubeApiClient.GetEffectiveClientSecret(config));

        var strmPath = !string.IsNullOrWhiteSpace(config.StrmLibraryPath) ? config.StrmLibraryPath : "/data/youtube";
        var strmWritable = false;
        try
        {
            Directory.CreateDirectory(strmPath);
            strmWritable = Directory.Exists(strmPath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Diagnostics: StrmLibraryPath {Path} is not accessible", strmPath);
        }

        var linkedCount = (config.UserAccounts?.Count(a => !string.IsNullOrWhiteSpace(a.RefreshToken)) ?? 0)
                          + (!string.IsNullOrWhiteSpace(config.PersistedRefreshToken) ? 1 : 0);

        var publicUrlConfigured = !string.IsNullOrWhiteSpace(config.PublicServerUrl) ||
                                  !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("JELLYFIN_PublishedServerUrl"));

        return Ok(new
        {
            ytDlpPath = ytDlpResolved,
            ytDlpFound,
            denoFound = denoPath != null,
            denoPath,
            oauthConfigured,
            linkedUsersCount = linkedCount,
            strmLibraryPath = strmPath,
            strmPathWritable = strmWritable,
            publicServerUrlConfigured = publicUrlConfigured,
            publicServerUrl = config.PublicServerUrl
        });
    }

    [HttpGet("Script")]
    [AllowAnonymous]
    [Produces("application/javascript")]
    public ActionResult GetClientScript()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resourceName = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("youtubePlugin.js", StringComparison.OrdinalIgnoreCase));
        using var stream = resourceName != null ? assembly.GetManifestResourceStream(resourceName) : null;
        if (stream == null)
        {
            return NotFound("// youtubePlugin.js resource not found");
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Content(reader.ReadToEnd(), "application/javascript; charset=utf-8");
    }

    public sealed class DeviceCodeRequest
    {
        public string? ClientId { get; set; }
        public string? ClientSecret { get; set; }
    }

    [HttpPost("auth/device-code")]
    [Authorize(Policy = "RequiresElevation")]
    public async Task<ActionResult<YouTubeDeviceCodeResponse>> RequestDeviceCode(
        [FromBody] DeviceCodeRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        if (request != null && Plugin.Instance != null)
        {
            var changed = false;
            if (!string.IsNullOrWhiteSpace(request.ClientId) &&
                !string.Equals(Plugin.Instance.Configuration.OAuthClientId, request.ClientId.Trim(), StringComparison.Ordinal))
            {
                Plugin.Instance.Configuration.OAuthClientId = request.ClientId.Trim();
                changed = true;
            }
            if (!string.IsNullOrWhiteSpace(request.ClientSecret) &&
                !string.Equals(Plugin.Instance.Configuration.OAuthClientSecret, request.ClientSecret.Trim(), StringComparison.Ordinal))
            {
                Plugin.Instance.Configuration.OAuthClientSecret = request.ClientSecret.Trim();
                changed = true;
            }
            if (changed)
            {
                Plugin.Instance.SaveConfiguration();
            }
        }

        using var client = CreateClient();
        var (resp, err) = await client.RequestDeviceCodeWithDiagnosticsAsync(request?.ClientId, cancellationToken).ConfigureAwait(false);
        return resp == null
            ? StatusCode(StatusCodes.Status502BadGateway, new { error = err ?? "Failed to request YouTube TV device code" })
            : Ok(resp);
    }

    [HttpPost("auth/poll")]
    public async Task<ActionResult> PollDeviceCode(
        [FromQuery] string deviceCode,
        [FromQuery] string? jellyfinUser = null,
        [FromQuery] string? jellyfinUserId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(deviceCode))
        {
            return BadRequest(new { error = "Missing deviceCode" });
        }

        if (!ControllerAuthHelper.TryGetCaller(User, _userManager, out var caller) || caller == null)
        {
            return Unauthorized();
        }

        if (!ControllerAuthHelper.IsOwnerOrAdmin(caller, jellyfinUser) ||
            !ControllerAuthHelper.IsOwnerOrAdmin(caller, jellyfinUserId))
        {
            return Forbid();
        }

        var targetUser = caller.IsAdmin
            ? (!string.IsNullOrWhiteSpace(jellyfinUser) ? jellyfinUser : (!string.IsNullOrWhiteSpace(caller.Username) ? caller.Username : (Config.PrimaryJellyfinUser ?? string.Empty)))
            : caller.Username;
        var targetUserId = caller.IsAdmin
            ? (!string.IsNullOrWhiteSpace(jellyfinUserId) ? jellyfinUserId : (caller.UserId != Guid.Empty ? caller.UserId.ToString("N") : null))
            : (caller.UserId != Guid.Empty ? caller.UserId.ToString("N") : null);

        using var client = CreateClient();
        var (success, error, account) = await client.PollDeviceTokenAsync(deviceCode, targetUser, targetUserId, cancellationToken).ConfigureAwait(false);
        if (!success)
        {
            var isPending = string.IsNullOrWhiteSpace(error) ||
                            error.StartsWith("authorization_pending", StringComparison.OrdinalIgnoreCase) ||
                            error.StartsWith("slow_down", StringComparison.OrdinalIgnoreCase);
            return Ok(new { pending = isPending, success = false, error });
        }

        return Ok(new { pending = false, success = true, jellyfinUser = account?.JellyfinUser, accountName = account?.AccountName });
    }

    [HttpGet("users")]
    public ActionResult GetUserMappings(CancellationToken cancellationToken)
    {
        if (!ControllerAuthHelper.TryGetCaller(User, _userManager, out var caller) || caller == null)
        {
            return Unauthorized();
        }

        var config = Config;
        var jfUsers = new List<object>();
        try
        {
            var users = _userManager.GetUsers();
            foreach (var user in users)
            {
                var uid = user.Id.ToString("N");
                var uname = user.Username;
                if (string.IsNullOrWhiteSpace(uname))
                {
                    continue;
                }

                if (!caller.IsAdmin && !ControllerAuthHelper.IsOwnerOrAdmin(caller, uid) && !ControllerAuthHelper.IsOwnerOrAdmin(caller, uname))
                {
                    continue;
                }

                var linkedAcc = config.GetAccountForUser(uname)?.AccountName ?? config.GetAccountForUser(uid)?.AccountName;
                jfUsers.Add(new { id = uid, username = uname, linkedAccount = linkedAcc, isLinked = !string.IsNullOrWhiteSpace(linkedAcc) });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not query users via IUserManager");
        }

        var visibleAccounts = (config.UserAccounts ?? new List<YouTubeUserAccountEntry>())
            .Where(a => caller.IsAdmin ||
                        ControllerAuthHelper.IsOwnerOrAdmin(caller, a.JellyfinUser) ||
                        ControllerAuthHelper.IsOwnerOrAdmin(caller, a.JellyfinUserId))
            .Select(a => new
            {
                a.JellyfinUser,
                a.JellyfinUserId,
                a.AccountName,
                hasRefreshToken = !string.IsNullOrWhiteSpace(a.RefreshToken)
            });

        return Ok(new
        {
            enablePublicFallback = config.EnablePublicFallbackForUnlinkedUsers,
            primaryUser = caller.IsAdmin ? config.PrimaryJellyfinUser : caller.Username,
            users = jfUsers,
            accounts = visibleAccounts
        });
    }

    [HttpDelete("users/{jellyfinUser}")]
    public ActionResult UnlinkUserAccount([FromRoute] string jellyfinUser)
    {
        if (!ControllerAuthHelper.TryGetCaller(User, _userManager, out var caller) || caller == null)
        {
            return Unauthorized();
        }

        if (!ControllerAuthHelper.IsOwnerOrAdmin(caller, jellyfinUser))
        {
            return Forbid();
        }

        var config = Config;
        config.UserAccounts?.RemoveAll(u =>
            string.Equals(PluginConfiguration.NormalizeId(u.JellyfinUser), PluginConfiguration.NormalizeId(jellyfinUser), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(PluginConfiguration.NormalizeId(u.JellyfinUserId), PluginConfiguration.NormalizeId(jellyfinUser), StringComparison.OrdinalIgnoreCase));

        if (config.IsPrimaryUser(jellyfinUser))
        {
            config.PersistedRefreshToken = string.Empty;
            config.PersistedAccessToken = string.Empty;
        }

        Plugin.Instance?.SaveConfiguration();
        return Ok(new { unlinked = true, jellyfinUser });
    }

    [HttpGet("stream/{videoId}/info")]
    public async Task<ActionResult<YouTubeStreamInfoDto>> GetStreamInfo([FromRoute] string videoId, CancellationToken cancellationToken)
    {
        var cleanId = CleanVideoId(videoId);
        using var client = CreateClient();
        try
        {
            var info = await client.ResolveStreamAsync(cleanId, cancellationToken).ConfigureAwait(false);
            return info == null ? NotFound(new { error = $"Could not resolve YouTube stream for {cleanId}" }) : Ok(info);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return StatusCode(499);
        }
    }

    private ActionResult? ValidateStreamAccess(string cleanId, long? exp, string? sig, string? uid)
    {
        if (!ProxySecurityHelper.IsValidYouTubeVideoId(cleanId))
        {
            return BadRequest(new { error = "Invalid YouTube video ID format" });
        }

        if (User?.Identity?.IsAuthenticated == true)
        {
            return null;
        }

        if (exp.HasValue && ProxySecurityHelper.VerifyStreamSignature(cleanId, exp.Value, sig, uid))
        {
            return null;
        }

        return Unauthorized(new { error = "Authentication or valid signed stream URL required" });
    }

}
