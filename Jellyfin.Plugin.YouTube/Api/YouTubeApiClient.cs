using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.YouTube.Configuration;
using Jellyfin.Plugin.YouTube.Models;
using Microsoft.Extensions.Logging;
using Jellyfin.Plugin.YouTube.Helpers;

namespace Jellyfin.Plugin.YouTube.Api;

public partial class YouTubeApiClient : IDisposable
{
    public const string DefaultTvClientId = "861556708454-d6dlm3lh05idd8npek18k6be8ba3oc68.apps.googleusercontent.com";
    public const string DefaultTvClientSecret = "";
    private const string TvUserAgent = "Mozilla/5.0 (Linux; Tizen 5.0; SAMSUNG SM-T830) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/94.0.4606.31 TV Safari/537.36";

    public static string GetEffectiveClientId(PluginConfiguration? config)
    {
        if (!string.IsNullOrWhiteSpace(config?.OAuthClientId))
        {
            return config.OAuthClientId;
        }

        var env = Environment.GetEnvironmentVariable("YOUTUBE_OAUTH_CLIENT_ID");
        return !string.IsNullOrWhiteSpace(env) ? env : DefaultTvClientId;
    }

    public static string GetEffectiveClientSecret(PluginConfiguration? config)
    {
        if (!string.IsNullOrWhiteSpace(config?.OAuthClientSecret))
        {
            return config.OAuthClientSecret;
        }

        var env = Environment.GetEnvironmentVariable("YOUTUBE_OAUTH_CLIENT_SECRET");
        return !string.IsNullOrWhiteSpace(env) ? env : DefaultTvClientSecret;
    }

    private readonly HttpClient _httpClient;
    private readonly HttpClient _directHttpClient;
    private readonly string? _proxyUrl;
    private readonly bool _ownsHttpClient;
    private readonly ILogger<YouTubeApiClient> _logger;
    private static readonly SemaphoreSlim _authLock = new(1, 1);

    private static readonly TimeSpan ProxyFailureCooldown = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan DataApiDisabledCooldown = TimeSpan.FromHours(6);

    private static readonly ConcurrentDictionary<string, (object Data, DateTime CachedAt)> _cache = new();
    private static readonly ConcurrentDictionary<string, (YouTubeStreamInfoDto Info, DateTime CachedAt)> _streamCache = new();
    private static readonly ConcurrentDictionary<string, (List<SponsorBlockSegmentDto> Segments, DateTime CachedAt)> _sbCache = new();
    private static readonly ConcurrentDictionary<string, (ReturnYouTubeDislikeDto Stats, DateTime CachedAt)> _rydCache = new();

    private static readonly ConcurrentDictionary<string, HttpClient> _sharedProxyClients = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, DateTime> _proxyCooldownUntilUtc = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, int> _proxyFailureCount = new(StringComparer.OrdinalIgnoreCase);
    private static long _dataApiDisabledUntilTicks;

    private bool _disposed;

    public YouTubeApiClient(HttpClient httpClient, ILogger<YouTubeApiClient> logger)
    {
        _logger = logger;
        _directHttpClient = httpClient;
        if (!_directHttpClient.DefaultRequestHeaders.Contains("User-Agent"))
        {
            _directHttpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", TvUserAgent);
        }

        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var proxyUrl = config.ProxyUrl;

        if (!string.IsNullOrWhiteSpace(proxyUrl))
        {
            try
            {
                var normalizedProxy = proxyUrl.Replace("socks5h://", "socks5://", StringComparison.OrdinalIgnoreCase);
                _proxyUrl = normalizedProxy;
                _httpClient = _sharedProxyClients.GetOrAdd(normalizedProxy, pUrl =>
                {
                    var handler = new SocketsHttpHandler
                    {
                        Proxy = new WebProxy(pUrl),
                        UseProxy = true,
                        AutomaticDecompression = DecompressionMethods.All,
                        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
                        MaxConnectionsPerServer = 64
                    };
                    var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(45) };
                    client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", TvUserAgent);
                    return client;
                });
                _ownsHttpClient = false;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to configure proxy {ProxyUrl}, using default HttpClient", proxyUrl);
                _proxyUrl = null;
                _httpClient = httpClient;
            }
        }
        else
        {
            _proxyUrl = null;
            _httpClient = httpClient;
        }

        if (!_httpClient.DefaultRequestHeaders.Contains("User-Agent"))
        {
            _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", TvUserAgent);
        }
    }

    internal YouTubeApiClient(HttpClient directHttpClient, HttpClient proxyHttpClient, string proxyUrl, ILogger<YouTubeApiClient> logger)
    {
        _logger = logger;
        _directHttpClient = directHttpClient;
        _httpClient = proxyHttpClient;
        _proxyUrl = proxyUrl;
        _ownsHttpClient = false;
    }

    public HttpClient HttpClient => _httpClient;

    public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken = default)
        => SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);

    public async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        HttpCompletionOption completionOption,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_proxyUrl))
        {
            return await _httpClient.SendAsync(request, completionOption, cancellationToken).ConfigureAwait(false);
        }

        if (_proxyCooldownUntilUtc.TryGetValue(_proxyUrl, out var cooldownUntil) && DateTime.UtcNow < cooldownUntil)
        {
            return await _directHttpClient.SendAsync(request, completionOption, cancellationToken).ConfigureAwait(false);
        }

        using var fallbackRequest = await CloneHttpRequestMessageAsync(request, cancellationToken).ConfigureAwait(false);
        try
        {
            var resp = await _httpClient.SendAsync(request, completionOption, cancellationToken).ConfigureAwait(false);
            _proxyFailureCount.TryRemove(_proxyUrl, out _);
            return resp;
        }
        catch (HttpRequestException ex) when (!cancellationToken.IsCancellationRequested)
        {
            var failures = _proxyFailureCount.AddOrUpdate(_proxyUrl, 1, (_, c) => Math.Min(c + 1, 4));
            var cooldownMinutes = failures switch
            {
                1 => 5,
                2 => 15,
                _ => 60
            };
            var nextCooldown = DateTime.UtcNow.AddMinutes(cooldownMinutes);
            var alreadyLogged = _proxyCooldownUntilUtc.TryGetValue(_proxyUrl, out var existing) && DateTime.UtcNow < existing;
            _proxyCooldownUntilUtc[_proxyUrl] = nextCooldown;
            if (!alreadyLogged)
            {
                if (failures == 1)
                {
                    _logger.LogWarning("Proxy {ProxyUrl} unreachable ({Message}); falling back to direct connection for {Minutes}m", _proxyUrl, ex.Message, cooldownMinutes);
                }
                else
                {
                    _logger.LogDebug("Proxy {ProxyUrl} still unreachable ({Message}); backing off for {Minutes}m", _proxyUrl, ex.Message, cooldownMinutes);
                }
            }

            return await _directHttpClient.SendAsync(fallbackRequest, completionOption, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<HttpRequestMessage> CloneHttpRequestMessageAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var clone = new HttpRequestMessage(request.Method, request.RequestUri)
        {
            Version = request.Version,
            VersionPolicy = request.VersionPolicy
        };

        foreach (var header in request.Headers)
        {
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        if (request.Content != null)
        {
            var bytes = await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var content = new ByteArrayContent(bytes);
            foreach (var header in request.Content.Headers)
            {
                content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            clone.Content = content;
        }

        return clone;
    }

    internal static bool IsDataApiDisabled()
    {
        var untilTicks = Interlocked.Read(ref _dataApiDisabledUntilTicks);
        return untilTicks > DateTime.UtcNow.Ticks;
    }

    internal static void ResetRuntimeCircuitBreakersForTests()
    {
        _proxyCooldownUntilUtc.Clear();
        _proxyFailureCount.Clear();
        Interlocked.Exchange(ref _dataApiDisabledUntilTicks, 0);
    }

    private void HandleDataApiErrorResponse(HttpStatusCode statusCode, string errBody, string context, string? usernameOrId)
    {
        if (statusCode == HttpStatusCode.Forbidden &&
            (errBody.Contains("accessNotConfigured", StringComparison.OrdinalIgnoreCase) ||
             errBody.Contains("has not been used in project", StringComparison.OrdinalIgnoreCase) ||
             errBody.Contains("API has not been used", StringComparison.OrdinalIgnoreCase)))
        {
            var nowTicks = DateTime.UtcNow.Ticks;
            var nextTicks = DateTime.UtcNow.Add(DataApiDisabledCooldown).Ticks;
            var prevTicks = Interlocked.Exchange(ref _dataApiDisabledUntilTicks, nextTicks);
            if (prevTicks <= nowTicks)
            {
                _logger.LogInformation("YouTube Data API v3 is disabled or not configured for this OAuth project; disabling Data API v3 calls for {Hours}h ({Context}).", (int)DataApiDisabledCooldown.TotalHours, context);
            }

            return;
        }

        _logger.LogWarning("YouTube Data API v3 {Context} failed with HTTP {StatusCode} for {User}: {Error}", LogSanitizer.Sanitize(context), (int)statusCode, LogSanitizer.Sanitize(usernameOrId), LogSanitizer.Sanitize(errBody));
    }

    public async Task<YouTubeDeviceCodeResponse?> RequestDeviceCodeAsync(CancellationToken cancellationToken = default)
    {
        var (resp, _) = await RequestDeviceCodeWithDiagnosticsAsync(null, cancellationToken).ConfigureAwait(false);
        return resp;
    }

    public async Task<(YouTubeDeviceCodeResponse? Response, string? Error)> RequestDeviceCodeWithDiagnosticsAsync(
        string? overrideClientId = null,
        CancellationToken cancellationToken = default)
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var clientId = !string.IsNullOrWhiteSpace(overrideClientId) ? overrideClientId.Trim() : GetEffectiveClientId(config);
        if (string.IsNullOrWhiteSpace(clientId))
        {
            const string msg = "OAuthClientId is not configured.";
            _logger.LogWarning("Cannot request YouTube device code: {Message}", msg);
            return (null, msg);
        }

        var isCustomClient = !string.Equals(clientId, DefaultTvClientId, StringComparison.OrdinalIgnoreCase);
        var primaryScope = isCustomClient
            ? "https://www.googleapis.com/auth/youtube https://www.googleapis.com/auth/youtube.readonly"
            : "http://gdata.youtube.com https://www.googleapis.com/auth/youtube-paid-content";

        var (resp, err) = await TryRequestDeviceCodeWithScopeAsync(clientId, primaryScope, cancellationToken).ConfigureAwait(false);
        if (resp == null && isCustomClient)
        {
            (resp, err) = await TryRequestDeviceCodeWithScopeAsync(
                clientId,
                "https://www.googleapis.com/auth/youtube.readonly",
                cancellationToken).ConfigureAwait(false);
        }

        return (resp, resp != null ? null : err);
    }

    private async Task<(YouTubeDeviceCodeResponse? Response, string? Error)> TryRequestDeviceCodeWithScopeAsync(
        string clientId,
        string scope,
        CancellationToken cancellationToken)
    {
        var form = new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["scope"] = scope
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/device/code")
        {
            Content = new FormUrlEncodedContent(form)
        };

        using var resp = await SendAsync(req, cancellationToken).ConfigureAwait(false);
        var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            _logger.LogWarning("Google OAuth device code request failed ({Scope}) with status {StatusCode}: {Response}", scope, resp.StatusCode, json);
            return (null, $"Google OAuth HTTP {(int)resp.StatusCode} ({scope}): {json}");
        }

        return (JsonSerializer.Deserialize<YouTubeDeviceCodeResponse>(json), null);
    }

}
