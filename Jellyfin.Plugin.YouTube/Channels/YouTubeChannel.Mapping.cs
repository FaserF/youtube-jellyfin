using Jellyfin.Plugin.YouTube.Api;
using Jellyfin.Plugin.YouTube.Configuration;
using Jellyfin.Plugin.YouTube.Data;
using Jellyfin.Plugin.YouTube.Models;
using Jellyfin.Plugin.YouTube.Providers;
using Jellyfin.Plugin.YouTube.Services;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Channels;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.YouTube.Channels;

public partial class YouTubeChannel
{
    private async Task<List<ChannelItemInfo>> EnrichAndMapVideosAsync(
        YouTubeApiClient client,
        List<YouTubeVideoItem> videos,
        CancellationToken cancellationToken)
    {
        var list = new List<ChannelItemInfo>();
        var config = Config;
        videos = YouTubeApiClient.FilterVideos(videos, config);

        var enrichTargets = videos.Take(12).ToList();
        if (config.EnableReturnYouTubeDislike || config.EnableSponsorBlock || config.EnableDeArrow)
        {
            var tasks = enrichTargets.Select(async v =>
            {
                if (config.EnableDeArrow)
                {
                    var deArrow = await client.GetDeArrowBrandingAsync(v.VideoId, cancellationToken).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(deArrow?.Title))
                    {
                        v.Title = deArrow.Title;
                    }

                    if (!string.IsNullOrWhiteSpace(deArrow?.ThumbnailUrl))
                    {
                        v.ThumbnailUrl = deArrow.ThumbnailUrl;
                    }
                }

                if (config.EnableReturnYouTubeDislike && v.DislikeStats == null)
                {
                    v.DislikeStats = await client.GetReturnYouTubeDislikeAsync(v.VideoId, cancellationToken).ConfigureAwait(false);
                }

                if (config.EnableSponsorBlock && v.SponsorSegments.Count == 0)
                {
                    v.SponsorSegments = await client.GetSponsorBlockSegmentsAsync(v.VideoId, cancellationToken).ConfigureAwait(false);
                }
            });
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        var idx = 1;
        foreach (var v in videos)
        {
            if (v.PublishedAt == null && !string.IsNullOrWhiteSpace(v.PublishedTimeText))
            {
                v.PublishedAt = YouTubeApiClient.ParseRelativeDate(v.PublishedTimeText);
            }

            float? rating = null;
            if (v.DislikeStats != null && (v.DislikeStats.Likes + v.DislikeStats.Dislikes) > 0)
            {
                rating = (float)Math.Round((double)v.DislikeStats.Likes / (v.DislikeStats.Likes + v.DislikeStats.Dislikes) * 10.0, 1);
            }

            var displayTitle = !string.IsNullOrWhiteSpace(v.ChannelTitle) && !v.Title.Contains(v.ChannelTitle, StringComparison.OrdinalIgnoreCase)
                ? $"{v.Title} — {v.ChannelTitle}"
                : v.Title;

            if (v.ResumePercent > 0 && v.ResumePercent < 95)
            {
                displayTitle = $"[▶ {v.ResumePercent}%] {displayTitle}";
            }

            var item = new ChannelItemInfo
            {
                Id = $"yt_{v.VideoId}",
                Name = displayTitle,
                SeriesName = v.ChannelTitle,
                Overview = YouTubeApiClient.FormatRichOverview(v, v.DislikeStats, v.SponsorSegments),
                Type = ChannelItemType.Media,
                ContentType = ChannelMediaContentType.Episode,
                MediaType = ChannelMediaType.Video,
                IndexNumber = idx++,
                ParentIndexNumber = 1,
                PremiereDate = v.PublishedAt,
                CommunityRating = rating,
                RunTimeTicks = v.DurationSeconds > 0 ? TimeSpan.FromSeconds(v.DurationSeconds).Ticks : null,
                ImageUrl = !string.IsNullOrWhiteSpace(v.ThumbnailUrl) ? v.ThumbnailUrl : $"https://i.ytimg.com/vi/{v.VideoId}/hqdefault.jpg"
            };

            YouTubeIdKeys.SetVideoId(item, v.VideoId);
            if (!string.IsNullOrWhiteSpace(v.ChannelId))
            {
                YouTubeIdKeys.SetChannelId(item, v.ChannelId);
            }

            list.Add(item);
        }

        if (config.EnableSpeculativePrefetch)
        {
            foreach (var top in videos.Take(3))
            {
                client.PrefetchStreamInBackground(top.VideoId);
            }
        }

        return list;
    }

    public async Task<IEnumerable<MediaSourceInfo>> GetChannelItemMediaInfo(string id, CancellationToken cancellationToken)
    {
        var isAudio = id.StartsWith("ytm_", StringComparison.Ordinal);
        var videoId = isAudio
            ? id["ytm_".Length..]
            : (id.StartsWith("yt_", StringComparison.Ordinal) ? id["yt_".Length..] : id);
        if (!YouTubeIdKeys.IsValidYouTubeVideoId(videoId))
        {
            return Array.Empty<MediaSourceInfo>();
        }

        using var client = CreateClient();
        var streamInfo = await client.ResolveStreamAsync(videoId, cancellationToken).ConfigureAwait(false);
        if (streamInfo == null)
        {
            return Array.Empty<MediaSourceInfo>();
        }

        var internalServerUrl = ScheduledTasks.SyncYouTubeStrmTask.GetStrmServerBaseUrl(Config);
        if (isAudio)
        {
            var bitrate = (Config.YouTubeMusicPreferredBitrate > 0 ? Config.YouTubeMusicPreferredBitrate : 256) * 1000;
            return new[]
            {
                new MediaSourceInfo
                {
                    Id = videoId,
                    Name = $"{streamInfo.Title} (YouTube Music HQ Audio)",
                    Path = $"{internalServerUrl}/api/youtubePlugin/stream/{videoId}/audio.m4a",
                    Protocol = MediaProtocol.Http,
                    Container = "m4a",
                    IsRemote = true,
                    SupportsDirectPlay = true,
                    SupportsDirectStream = true,
                    SupportsTranscoding = true,
                    DefaultAudioStreamIndex = 0,
                    RunTimeTicks = streamInfo.DurationSeconds > 0 ? TimeSpan.FromSeconds(streamInfo.DurationSeconds).Ticks : null,
                    MediaStreams = new List<MediaStream>
                    {
                        new()
                        {
                            Type = MediaStreamType.Audio,
                            Index = 0,
                            Codec = "aac",
                            Channels = 2,
                            SampleRate = 44100,
                            BitRate = bitrate,
                            Language = "und",
                            Title = "YouTube Music Audio (AAC)",
                            IsDefault = true
                        }
                    }
                }
            };
        }

        var mediaStreams = new List<MediaStream>
        {
            new()
            {
                Type = MediaStreamType.Video,
                Index = 0,
                Codec = "h264",
                Width = streamInfo.Width > 0 ? streamInfo.Width : 1920,
                Height = streamInfo.Height > 0 ? streamInfo.Height : 1080,
                IsDefault = true
            }
        };

        var streamIdx = 1;
        var defaultAudioIdx = 1;

        // Audio Tracks (Multi-language Audio Dubs & Original Tracks)
        if (streamInfo.AudioTracks != null && streamInfo.AudioTracks.Count > 0)
        {
            var prefLang = Config.PreferredLanguage ?? "de";
            var hasDefault = false;

            foreach (var a in streamInfo.AudioTracks)
            {
                var isDefault = !hasDefault && (
                    a.Language.StartsWith(prefLang, StringComparison.OrdinalIgnoreCase) ||
                    (a.IsDefault && !streamInfo.AudioTracks.Any(at => at.Language.StartsWith(prefLang, StringComparison.OrdinalIgnoreCase)))
                );

                var currentIdx = streamIdx++;
                if (isDefault)
                {
                    hasDefault = true;
                    defaultAudioIdx = currentIdx;
                }

                mediaStreams.Add(new MediaStream
                {
                    Type = MediaStreamType.Audio,
                    Index = currentIdx,
                    Codec = a.Codec,
                    Channels = a.Channels > 0 ? a.Channels : 2,
                    SampleRate = a.SampleRate > 0 ? a.SampleRate : 44100,
                    BitRate = a.Bitrate > 0 ? a.Bitrate : 128000,
                    Language = !string.IsNullOrWhiteSpace(a.Language) ? a.Language : "und",
                    Title = a.Title,
                    IsDefault = isDefault
                });
            }
        }
        else
        {
            mediaStreams.Add(new MediaStream
            {
                Type = MediaStreamType.Audio,
                Index = streamIdx++,
                Codec = "aac",
                Language = "und",
                Title = "YouTube Audio",
                IsDefault = true
            });
        }

        // Subtitles (Official & Auto-Generated Captions)
        var subTracks = streamInfo.SubtitleTracks?.Select(st => (Lang: st.Language, Title: st.Title, IsDef: st.Language.StartsWith(Config.PreferredLanguage ?? "de", StringComparison.OrdinalIgnoreCase) && !st.IsAutoGenerated))
            ?? streamInfo.Subtitles?.Select(kv => (Lang: kv.Key, Title: $"YouTube ({kv.Key})", IsDef: false))
            ?? Enumerable.Empty<(string Lang, string Title, bool IsDef)>();

        foreach (var st in subTracks)
        {
            var subUrl = $"{internalServerUrl}/api/youtubePlugin/stream/{videoId}/subtitles/{Uri.EscapeDataString(st.Lang)}.vtt";
            mediaStreams.Add(new MediaStream
            {
                Type = MediaStreamType.Subtitle,
                Index = streamIdx++,
                Language = st.Lang,
                Title = st.Title,
                Codec = "vtt",
                IsDefault = st.IsDef,
                IsExternal = true,
                DeliveryMethod = MediaBrowser.Model.Dlna.SubtitleDeliveryMethod.External,
                Path = subUrl,
                DeliveryUrl = subUrl
            });
        }

        var directPlayUrl = !string.IsNullOrWhiteSpace(streamInfo.HlsManifestUrl)
            ? streamInfo.HlsManifestUrl
            : (!string.IsNullOrWhiteSpace(streamInfo.DirectStreamUrl) ? streamInfo.DirectStreamUrl : $"{internalServerUrl}/api/youtubePlugin/stream/{videoId}/play");

        var source = new MediaSourceInfo
        {
            Id = videoId,
            Name = $"{streamInfo.Title} ({streamInfo.Height}p Direct)",
            Path = directPlayUrl,
            Protocol = MediaProtocol.Http,
            Container = !string.IsNullOrWhiteSpace(streamInfo.HlsManifestUrl) ? "m3u8" : "mp4",
            IsRemote = true,
            SupportsDirectPlay = true,
            SupportsDirectStream = true,
            SupportsTranscoding = true,
            DefaultAudioStreamIndex = defaultAudioIdx,
            RunTimeTicks = streamInfo.DurationSeconds > 0 ? TimeSpan.FromSeconds(streamInfo.DurationSeconds).Ticks : null,
            MediaStreams = mediaStreams
        };

        return new[] { source };
    }

    public async Task<IEnumerable<ChannelItemInfo>> GetLatestMedia(ChannelLatestMediaSearch request, CancellationToken cancellationToken)
    {
        if (!Config.EnableStreamingChannel)
        {
            return Array.Empty<ChannelItemInfo>();
        }

        using var client = CreateClient();
        var userId = string.IsNullOrWhiteSpace(request.UserId) ? null : request.UserId;
        var account = Config.GetAccountForUser(userId);
        var effectiveKey = account != null && !string.IsNullOrWhiteSpace(account.RefreshToken) ? (account.JellyfinUser ?? userId) : null;
        var browseId = effectiveKey != null ? "FEsubscriptions" : "FEtrending";
        var videos = await client.GetBrowseFeedAsync(browseId, effectiveKey, 20, cancellationToken).ConfigureAwait(false);
        return await EnrichAndMapVideosAsync(client, videos, cancellationToken).ConfigureAwait(false);
    }

    public Task<DynamicImageResponse> GetChannelImage(ImageType type, CancellationToken cancellationToken)
    {
        var res = type switch { ImageType.Backdrop => "youtube_backdrop.png", ImageType.Thumb => "youtube_banner.png", ImageType.Logo => "youtube_logo.png", _ => "youtube_poster.png" };
        var asm = typeof(YouTubeChannel).Assembly;
        var fullRes = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(res, StringComparison.OrdinalIgnoreCase));
        var stream = fullRes != null ? asm.GetManifestResourceStream(fullRes) : null;
        return Task.FromResult(stream != null ? new DynamicImageResponse { HasImage = true, Stream = stream, Format = MediaBrowser.Model.Drawing.ImageFormat.Png } : new DynamicImageResponse { HasImage = false });
    }

    public IEnumerable<ImageType> GetSupportedChannelImages() => new[] { ImageType.Primary, ImageType.Thumb, ImageType.Backdrop };

    private static void AddPublicLibraryTabs(List<ChannelItemInfo> items, PluginConfiguration config)
    {
        if (config.PublicLibraryEnableTrending)
        {
            items.Add(new ChannelItemInfo { Id = "pub_trending", Name = "🔥 Trending (Public)", Overview = "Currently trending videos on YouTube", Type = ChannelItemType.Folder });
        }
        if (config.PublicLibraryEnableMostViewed)
        {
            items.Add(new ChannelItemInfo { Id = "pub_most_viewed", Name = "📈 Most Viewed (Public)", Overview = "Most viewed videos on YouTube", Type = ChannelItemType.Folder });
        }
        if (config.PublicLibraryEnableGaming)
        {
            items.Add(new ChannelItemInfo { Id = "pub_gaming", Name = "🎮 Gaming (Public)", Overview = "Popular gaming videos", Type = ChannelItemType.Folder });
        }
        if (config.PublicLibraryEnableMusic)
        {
            items.Add(new ChannelItemInfo { Id = "pub_music", Name = "🎵 Music (Public)", Overview = "Popular music videos", Type = ChannelItemType.Folder });
        }
        if (config.PublicLibraryEnableNews)
        {
            var country = !string.IsNullOrWhiteSpace(config.PublicLibraryNewsCountry)
                ? config.PublicLibraryNewsCountry.ToUpperInvariant()
                : "DE";
            items.Add(new ChannelItemInfo { Id = "pub_news", Name = $"📰 News ({country})", Overview = $"Top news stories ({country})", Type = ChannelItemType.Folder });
        }
        if (!string.IsNullOrWhiteSpace(config.PublicLibraryCustomChannels))
        {
            var tokens = config.PublicLibraryCustomChannels
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(t => !string.IsNullOrWhiteSpace(t));
            foreach (var token in tokens)
            {
                items.Add(new ChannelItemInfo
                {
                    Id = $"pub_ch_{token}",
                    Name = $"📺 {token} (Public)",
                    Overview = $"Public YouTube channel: {token}",
                    Type = ChannelItemType.Folder
                });
            }
        }
    }
}
