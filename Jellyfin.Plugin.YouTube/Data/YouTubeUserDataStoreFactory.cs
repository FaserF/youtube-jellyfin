using System.Xml.Linq;
using Jellyfin.Plugin.YouTube.Configuration;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.YouTube.Data;

/// <summary>
/// Resolves either SQLite (official Jellyfin default) or PostgreSQL (when configured or auto-detected)
/// with automatic fallback to SQLite if PostgreSQL is unavailable.
/// </summary>
public static class YouTubeUserDataStoreFactory
{
    public static IYouTubeUserDataStore Create(IServerApplicationPaths appPaths, ILogger logger)
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var backend = (config.StorageBackend ?? "Auto").Trim();

        if (!string.Equals(backend, "SQLite", StringComparison.OrdinalIgnoreCase))
        {
            var pgConn = ResolvePostgresConnectionString(config, appPaths);
            if (!string.IsNullOrWhiteSpace(pgConn))
            {
                try
                {
                    var pg = new PostgresYouTubeUserDataStore(pgConn);
                    pg.InitializeAsync().GetAwaiter().GetResult();
                    logger.LogInformation("YouTube Self-Hosted Store initialized using PostgreSQL");
                    return pg;
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "PostgreSQL store unavailable; falling back to default SQLite");
                }
            }
        }

        var dbPath = Path.Combine(appPaths.DataPath, "plugins", "YouTube", "youtube_userdata.db");
        var sqlite = new SqliteYouTubeUserDataStore(dbPath);
        sqlite.InitializeAsync().GetAwaiter().GetResult();
        logger.LogInformation("YouTube Self-Hosted Store initialized using SQLite at {Path}", dbPath);
        return sqlite;
    }

    private static string? ResolvePostgresConnectionString(PluginConfiguration config, IServerApplicationPaths appPaths)
    {
        if (!string.IsNullOrWhiteSpace(config.PostgresConnectionString))
        {
            return config.PostgresConnectionString.Trim();
        }

        if (!string.Equals(config.StorageBackend, "Auto", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(config.StorageBackend, "PostgreSQL", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var candidates = new[]
        {
            Path.Combine(appPaths.PluginConfigurationsPath, "Jellyfin.Database.Providers.Postgres.xml"),
            Path.Combine(appPaths.DataPath, "plugins", "configurations", "Jellyfin.Database.Providers.Postgres.xml"),
            "/config/data/plugins/configurations/Jellyfin.Database.Providers.Postgres.xml"
        };

        var pgXml = candidates.FirstOrDefault(File.Exists);
        if (string.IsNullOrWhiteSpace(pgXml))
        {
            return null;
        }

        try
        {
            var doc = XDocument.Load(pgXml);
            return doc.Root?.Element("ConnectionString")?.Value?.Trim();
        }
        catch
        {
            return null;
        }
    }
}
