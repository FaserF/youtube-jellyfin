using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.YouTube.Providers;

public static partial class YouTubeIdKeys
{
    private static readonly Regex VideoUrlOrTextRegex = new(
        @"(?:[?&]v=|youtu\.be\/|\/embed\/|\/api\/youtubePlugin\/stream\/|\[(?:YouTubeVideo|YouTubeAudio|YouTubeMusicVideo)-)([a-zA-Z0-9_-]{11})(?=$|[/?&#\]])|\[([a-zA-Z0-9_-]{11})\]",
        RegexOptions.Compiled);

    public static bool IsNonYouTubePluginPathOrUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        return value.Contains("/api/embyPlugin/", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("/data/emby/", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("[EmbyEpisode-", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("[EmbyMovie-", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("[EmbySeries-", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("/AnimeKai/", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("/data/animekai/", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("/Mediathek/", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("/data/mediathek/", StringComparison.OrdinalIgnoreCase);
    }
}
