using System.Text.Json;
using Jellyfin.Plugin.YouTube.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.YouTube.Services;

/// <summary>
/// Registers YouTube-specific dynamic rows (Abo-Feed, Weiteransehen, YouTube Music) with HomeScreenSections.
/// </summary>
public sealed class YouTubeHomeSectionsService : IHostedService
{
    private readonly ILogger<YouTubeHomeSectionsService> _logger;

    public YouTubeHomeSectionsService(ILogger<YouTubeHomeSectionsService> logger)
    {
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        if (!config.EnableVirtualMode || !config.EnableHomeScreenSections)
        {
            return Task.CompletedTask;
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(5000, cancellationToken).ConfigureAwait(false);
            RegisterAllSections();
        }, cancellationToken);

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private void RegisterAllSections()
    {
        try
        {
            var pluginType = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType("Jellyfin.Plugin.HomeScreenSections.PluginInterface"))
                .FirstOrDefault(t => t != null);

            var registerMethod = pluginType?.GetMethod("RegisterSection");
            var paramType = registerMethod?.GetParameters().FirstOrDefault()?.ParameterType;
            var parseMethod = paramType?.GetMethod("Parse", new[] { typeof(string) });
            if (registerMethod == null || parseMethod == null)
            {
                return;
            }

            var sections = new[]
            {
                new { Id = "YouTubeSubscriptions", DisplayText = "YouTube: Abo-Feed", ResultsEndpoint = "/api/youtubePlugin/sections/subscriptions", Limit = 1 },
                new { Id = "YouTubeRecommendations", DisplayText = "YouTube: Empfehlungen & Weiteransehen", ResultsEndpoint = "/api/youtubePlugin/sections/home", Limit = 1 },
                new { Id = "YouTubeMusicSupermix", DisplayText = "YouTube Music: Supermix & Liked", ResultsEndpoint = "/api/youtubePlugin/sections/ytmusic", Limit = 1 }
            };

            foreach (var s in sections)
            {
                var jObj = parseMethod.Invoke(null, new object[] { JsonSerializer.Serialize(s) });
                if (jObj != null)
                {
                    registerMethod.Invoke(null, new[] { jObj });
                }
            }

            _logger.LogInformation("Registered {Count} dynamic YouTube HomeScreenSections", sections.Length);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not register YouTube HomeScreenSections");
        }
    }
}
