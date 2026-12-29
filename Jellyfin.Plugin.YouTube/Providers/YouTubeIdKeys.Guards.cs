using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.YouTube.Providers;

public static partial class YouTubeIdKeys
{
    private static readonly Regex VideoUrlOrTextRegex = new(
        @"(?:[?&]v=|youtu\.be\/|\/embed\/|\/api\/youtubePlugin\/stream\/|\[(?:YouTubeVideo|YouTubeAudio|YouTubeMusicVideo)-)([a-zA-Z0-9_-]{11})(?=$|[/?&#\]])|\[([a-zA-Z0-9_-]{11})\]",
        RegexOptions.Compiled);

    private static readonly Regex NonYouTubeBracketTagRegex = new(
        @"(?:^|[-_])(?:web-?dl|bluray|bdrip|remux|hdtv|dvdrip|hevc|h26[45]|x26[45]|hdr10|atmos|1080p|2160p|720p|480p)(?:$|[-_])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static bool IsNonYouTubeBracketTag(string? value) =>
        !string.IsNullOrWhiteSpace(value) && NonYouTubeBracketTagRegex.IsMatch(value);

    public static bool TryExtractStrmUrlVideoId(string path, out string? videoId)
    {
        videoId = null;
        if (!path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
        {
            return false;
        }

        try
        {
            var firstLine = File.ReadLines(path).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim();
            if (string.IsNullOrWhiteSpace(firstLine))
            {
                return false;
            }

            if (firstLine.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                firstLine.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsYouTubeUrl(firstLine))
                {
                    return true; // definitively non-YouTube URL
                }

                var fromUrl = ExtractVideoIdFromUrlOrText(firstLine);
                videoId = IsValidYouTubeVideoId(fromUrl) ? fromUrl : null;
                return true;
            }

            var fallback = ExtractVideoIdFromUrlOrText(firstLine);
            if (IsValidYouTubeVideoId(fallback))
            {
                videoId = fallback;
                return true;
            }
        }
        catch
        {
            // Ignore transient file read errors
        }

        return false;
    }

    public static bool IsYouTubeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        if (url.Contains("/api/youtubePlugin/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        var host = uri.Host;
        return host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase)
            || host.Equals("youtube-nocookie.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".youtube-nocookie.com", StringComparison.OrdinalIgnoreCase);
    }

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
               value.Contains("/StreamHub/", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("/data/streams/", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("/Mediathek/", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("/data/mediathek/", StringComparison.OrdinalIgnoreCase);
    }
}
