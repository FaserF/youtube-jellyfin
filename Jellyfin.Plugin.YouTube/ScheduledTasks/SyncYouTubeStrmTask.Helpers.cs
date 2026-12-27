using System.Text.RegularExpressions;
using Jellyfin.Plugin.YouTube.Api;
using Jellyfin.Plugin.YouTube.Configuration;
using Jellyfin.Plugin.YouTube.Models;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.YouTube.ScheduledTasks;

public partial class SyncYouTubeStrmTask
{
    public static async Task<int> PerformMusicSyncAsync(
        YouTubeApiClient client,
        PluginConfiguration config,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var musicRoot = !string.IsNullOrWhiteSpace(config.YouTubeMusicLibraryPath) ? config.YouTubeMusicLibraryPath : "/data/youtube-music";
        Directory.CreateDirectory(musicRoot);

        var primaryUser = !string.IsNullOrWhiteSpace(config.PrimaryJellyfinUser) ? config.PrimaryJellyfinUser : null;
        var limit = config.YouTubeMusicMaxItemsPerFeed > 0 ? config.YouTubeMusicMaxItemsPerFeed : 25;
        var musicAdded = 0;

        var musicSections = new (string BrowseId, string ArtistFolder, string AlbumFolder)[]
        {
            ("FEmusic", "01 - YouTube Music Supermix & Charts", "Supermix & Top Music"),
            ("VLLM", "02 - Liked Songs & Favoriten", "Liked Songs"),
            ("FEmusic_history", "03 - Listen Again & Verlauf", "Recently Played")
        };

        foreach (var (browseId, artistFolder, albumFolder) in musicSections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var tracks = await client.GetBrowseFeedAsync(browseId, primaryUser, limit, cancellationToken).ConfigureAwait(false);
                if (tracks.Count == 0 && browseId == "FEmusic")
                {
                    tracks = await client.SearchVideosAsync("Official Music Video Audio Charts", primaryUser, limit, cancellationToken).ConfigureAwait(false);
                }

                if (tracks.Count == 0)
                {
                    continue;
                }

                var albumDir = Path.Combine(musicRoot, artistFolder, albumFolder);
                Directory.CreateDirectory(albumDir);
                musicAdded += await WriteMusicStrmTracksAsync(albumDir, tracks, config, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not sync YouTube Music section {ArtistFolder}", artistFolder);
            }
        }

        if (config.EnableYouTubeMusicPlaylistsSync)
        {
            try
            {
                var playlists = await client.GetUserPlaylistsAsync(primaryUser, 20, cancellationToken).ConfigureAwait(false);
                var activeAlbumDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var pl in playlists)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var plTracks = await client.GetPlaylistVideosAsync(pl.PlaylistId, primaryUser, limit, cancellationToken).ConfigureAwait(false);
                    if (plTracks.Count == 0)
                    {
                        continue;
                    }

                    // Filter BEFORE creating albumDir and require majority music tracks so video/gaming playlists never leak into YouTube Music.
                    var musicTracks = plTracks
                        .Where(t => !string.IsNullOrWhiteSpace(t.VideoId) && Channels.YouTubeMusicChannel.IsLikelyMusicItem(t))
                        .ToList();
                    if (musicTracks.Count == 0 || musicTracks.Count * 2 < plTracks.Count)
                    {
                        logger.LogDebug("Skipping non-music YouTube playlist '{Title}' ({Music}/{Total} music tracks).", pl.Title, musicTracks.Count, plTracks.Count);
                        continue;
                    }

                    var safePl = SanitizeFileName(pl.Title);
                    var albumDir = Path.Combine(musicRoot, "04 - Meine YouTube Music Playlists", $"{safePl} [YouTubePlaylist-{pl.PlaylistId}]");
                    Directory.CreateDirectory(albumDir);
                    activeAlbumDirs.Add(albumDir);
                    musicAdded += await WriteMusicStrmTracksAsync(albumDir, musicTracks, config, cancellationToken).ConfigureAwait(false);
                }

                // Prune stale/empty album directories under "04 - Meine YouTube Music Playlists" that are no longer valid music playlists.
                var playlistsRoot = Path.Combine(musicRoot, "04 - Meine YouTube Music Playlists");
                if (Directory.Exists(playlistsRoot))
                {
                    foreach (var dir in Directory.GetDirectories(playlistsRoot))
                    {
                        if (!activeAlbumDirs.Contains(dir))
                        {
                            try
                            {
                                Directory.Delete(dir, recursive: true);
                                logger.LogInformation("Removed non-music/stale playlist album folder: {Dir}", dir);
                            }
                            catch (IOException ex)
                            {
                                logger.LogDebug(ex, "Could not delete stale playlist album folder {Dir}", dir);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not sync YouTube Music playlists");
            }
        }

        logger.LogInformation("YouTube Music .strm sync completed: {Added} new audio .strm pointers written to {Path}", musicAdded, musicRoot);
        return musicAdded;
    }

    private static async Task<int> WriteMusicStrmTracksAsync(
        string albumDir,
        List<YouTubeVideoItem> tracks,
        PluginConfiguration config,
        CancellationToken cancellationToken)
    {
        var added = 0;
        var activePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var t in tracks)
        {
            if (string.IsNullOrWhiteSpace(t.VideoId) || !Channels.YouTubeMusicChannel.IsLikelyMusicItem(t))
            {
                continue;
            }

            var trackNum = GetStableEpisodeNumber(t.VideoId);
            var artist = !string.IsNullOrWhiteSpace(t.ChannelTitle) ? t.ChannelTitle.Replace(" - Topic", string.Empty, StringComparison.OrdinalIgnoreCase) : "YouTube Music";
            var prefix = !t.Title.Contains(artist, StringComparison.OrdinalIgnoreCase)
                ? $"{artist} - {t.Title}"
                : t.Title;
            var safeTitle = SanitizeFileName(prefix);
            var strmPath = Path.Combine(albumDir, $"{trackNum:D4} - {safeTitle} [YouTubeAudio-{t.VideoId}].strm");
            activePaths.Add(strmPath);

            var serverBaseUrl = GetStrmServerBaseUrl(config);
            var expectedUrl = $"{serverBaseUrl}/api/youtubePlugin/stream/{t.VideoId}/audio.m4a";
            if (await FaserF.Jellyfin.Common.IO.StrmFileWriter.WriteIfChangedAsync(strmPath, expectedUrl, logger: null, cancellationToken).ConfigureAwait(false))
            {
                added++;
            }
        }

        try
        {
            foreach (var existing in Directory.GetFiles(albumDir, "*.strm"))
            {
                if (!activePaths.Contains(existing))
                {
                    File.Delete(existing);
                }
            }
        }
        catch (IOException)
        {
            // Ignore cleanup errors
        }

        return added;
    }

    private static async Task<int> WriteStrmVideosAsync(
        string seasonDir,
        List<YouTubeVideoItem> videos,
        PluginConfiguration config,
        CancellationToken cancellationToken,
        bool skipPrune = false)
    {
        videos = Api.YouTubeApiClient.FilterVideos(videos, config);
        var added = 0;
        var activePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Pre-index existing .strm files by YouTube video ID once per folder (O(n) instead of O(n^2)).
        var existingByVideoId = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(seasonDir))
        {
            foreach (var f in Directory.GetFiles(seasonDir, "*[YouTubeVideo-*.strm"))
            {
                var m = Regex.Match(Path.GetFileName(f), @"\[YouTubeVideo-([^\]]+)\]\.strm$", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    var vid = m.Groups[1].Value;
                    if (!existingByVideoId.TryGetValue(vid, out var list))
                    {
                        list = new List<string>(1);
                        existingByVideoId[vid] = list;
                    }
                    list.Add(f);
                }
            }
        }

        foreach (var v in videos)
        {
            if (string.IsNullOrWhiteSpace(v.VideoId))
            {
                continue;
            }

            // Use deterministic episode number per videoId so refreshing feeds never creates duplicate S01E01 versions!
            var epNum = GetStableEpisodeNumber(v.VideoId);
            var prefix = !string.IsNullOrWhiteSpace(v.ChannelTitle) && !v.Title.Contains(v.ChannelTitle, StringComparison.OrdinalIgnoreCase)
                ? $"{v.ChannelTitle} - {v.Title}"
                : v.Title;
            var safeTitle = SanitizeFileName(prefix);
            var strmPath = Path.Combine(seasonDir, $"S01E{epNum:D4} - {safeTitle} [YouTubeVideo-{v.VideoId}].strm");
            activePaths.Add(strmPath);

            try
            {
                if (existingByVideoId.TryGetValue(v.VideoId, out var existingSameVideo))
                {
                    foreach (var old in existingSameVideo)
                    {
                        if (!string.Equals(old, strmPath, StringComparison.OrdinalIgnoreCase) && File.Exists(old))
                        {
                            File.Delete(old);
                            var oldNfo = Path.ChangeExtension(old, ".nfo");
                            if (File.Exists(oldNfo))
                            {
                                File.Delete(oldNfo);
                            }
                        }
                    }
                }
            }
            catch (IOException)
            {
                // Ignore cleanup errors
            }

            var serverBaseUrl = GetStrmServerBaseUrl(config);
            var expectedUrl = $"{serverBaseUrl}/api/youtubePlugin/stream/{v.VideoId}/play";
            if (await FaserF.Jellyfin.Common.IO.StrmFileWriter.WriteIfChangedAsync(strmPath, expectedUrl, logger: null, cancellationToken).ConfigureAwait(false))
            {
                added++;
            }

            var nfoPath = Path.ChangeExtension(strmPath, ".nfo");
            activePaths.Add(nfoPath);
            if (!File.Exists(nfoPath))
            {
                var pubDate = v.PublishedAt ?? (!string.IsNullOrWhiteSpace(v.PublishedTimeText) ? Api.YouTubeApiClient.ParseRelativeDate(v.PublishedTimeText) : null) ?? DateTime.UtcNow.Date;
                var dateStr = pubDate.ToString("yyyy-MM-dd");
                var overview = Api.YouTubeApiClient.FormatRichOverview(v, v.DislikeStats, v.SponsorSegments);
                var plot = System.Security.SecurityElement.Escape(SanitizeXmlText(overview));
                var title = System.Security.SecurityElement.Escape(SanitizeXmlText(safeTitle));
                var studio = System.Security.SecurityElement.Escape(SanitizeXmlText(!string.IsNullOrWhiteSpace(v.ChannelTitle) ? v.ChannelTitle : "YouTube"));

                var lockData = !string.IsNullOrWhiteSpace(title) &&
                               !string.IsNullOrWhiteSpace(v.VideoId) &&
                               !string.IsNullOrWhiteSpace(plot);
                var nfoContent = $@"<?xml version=""1.0"" encoding=""utf-8"" standalone=""yes""?>
<episodedetails>
  <title>{title}</title>
  <season>1</season>
  <episode>{epNum}</episode>
  <plot>{plot}</plot>
  <lockdata>{(lockData ? "true" : "false")}</lockdata>
  <aired>{dateStr}</aired>
  <premiered>{dateStr}</premiered>
  <studio>{studio}</studio>
  <uniqueid type=""youtube"">{v.VideoId}</uniqueid>
</episodedetails>";
                await File.WriteAllTextAsync(nfoPath, nfoContent, cancellationToken).ConfigureAwait(false);
            }
        }

        // Prune stale .strm and .nfo files in this feed folder so feeds stay clean and never accumulate duplicates
        // Skip pruning while a Jellyfin library scan is running so ProbeProvider never hits FileNotFoundException mid-scan.
        if (!skipPrune)
        {
            try
            {
                foreach (var existing in Directory.GetFiles(seasonDir, "*.*"))
                {
                    var ext = Path.GetExtension(existing);
                    if ((ext.Equals(".strm", StringComparison.OrdinalIgnoreCase) || ext.Equals(".nfo", StringComparison.OrdinalIgnoreCase)) &&
                        !activePaths.Contains(existing))
                    {
                        File.Delete(existing);
                    }
                }
            }
            catch
            {
                // Ignore cleanup errors
            }
        }

        return added;
    }

    private static int GetStableEpisodeNumber(string videoId)
    {
        unchecked
        {
            var hash = 5381;
            foreach (var c in videoId)
            {
                hash = ((hash << 5) + hash) + c;
            }

            return (Math.Abs(hash) % 8999) + 1000;
        }
    }

    public static string SanitizeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "YouTube";
        }

        var invalid = Path.GetInvalidFileNameChars();
        var cleanText = SanitizeXmlText(name);
        var cleaned = new string(cleanText.Select(c => invalid.Contains(c) || c is ':' or '/' or '\\' or '?' or '*' or '"' or '<' or '>' or '|' ? '_' : c).ToArray());
        if (cleaned.Length <= 90)
        {
            return cleaned.Trim();
        }

        // Never split a UTF-16 surrogate pair at the truncation boundary (would leave an unpaired surrogate in filenames/NFO XML).
        var cut = char.IsHighSurrogate(cleaned[89]) ? 89 : 90;
        return cleaned[..cut].Trim();
    }

    public static string GetStrmServerBaseUrl(PluginConfiguration config)
    {
        if (!string.IsNullOrWhiteSpace(config.PublicServerUrl))
        {
            return config.PublicServerUrl.TrimEnd('/');
        }

        var published = Environment.GetEnvironmentVariable("JELLYFIN_PublishedServerUrl");
        if (!string.IsNullOrWhiteSpace(published))
        {
            return published.TrimEnd('/');
        }

        try
        {
            foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up ||
                    ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                        !System.Net.IPAddress.IsLoopback(ua.Address))
                    {
                        return $"http://{ua.Address}:8096";
                    }
                }
            }
        }
        catch
        {
            // Fallback to loopback if network interface enumeration fails
        }

        return "http://127.0.0.1:8096";
    }

    public static List<YouTubeChannelItem> PrioritizeChannels(
        List<YouTubeChannelItem> channels,
        string? priorityChannelsCsv,
        int maxLimit)
    {
        var priorityTokens = (priorityChannelsCsv ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToList();

        List<YouTubeChannelItem> ordered;
        if (priorityTokens.Count == 0)
        {
            ordered = channels;
        }
        else
        {
            var prioritySet = new HashSet<string>(priorityTokens, StringComparer.OrdinalIgnoreCase);
            var prioritized = new List<YouTubeChannelItem>();
            var rest = new List<YouTubeChannelItem>();
            foreach (var ch in channels)
            {
                if (prioritySet.Contains(ch.ChannelId) || prioritySet.Contains(ch.Title))
                {
                    prioritized.Add(ch);
                }
                else
                {
                    rest.Add(ch);
                }
            }

            ordered = [.. prioritized, .. rest];
        }

        return maxLimit > 0 && ordered.Count > maxLimit ? ordered.Take(maxLimit).ToList() : ordered;
    }

    public static string SanitizeXmlText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var sb = new System.Text.StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    sb.Append(c);
                    sb.Append(text[i + 1]);
                    i++;
                }
                continue;
            }

            if (char.IsLowSurrogate(c))
            {
                continue;
            }

            // Valid XML 1.0 character check
            if (c == 0x9 || c == 0xA || c == 0xD || (c >= 0x20 && c <= 0xD7FF) || (c >= 0xE000 && c <= 0xFFFD))
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() =>
    [
        new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.DailyTrigger,
            TimeOfDayTicks = TimeSpan.FromHours(2).Add(TimeSpan.FromMinutes(45)).Ticks
        }
    ];
}
