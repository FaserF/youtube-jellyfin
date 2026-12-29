using FluentAssertions;
using Jellyfin.Plugin.YouTube.Providers;
using MediaBrowser.Model.Dto;
using Xunit;

namespace Jellyfin.Plugin.YouTube.Tests;

public class YouTubeIdKeysGuardTests
{
    [Fact]
    public void ExtractVideoId_ShouldRejectFederatedAndNonYouTubeStreamUrls()
    {
        const string embyStreamUrl = "https://stream.example.com/api/embyPlugin/stream/d2005c3b5f63b56fd77ebed26626a5ee/stream.mkv?profileId=blessed-media";
        YouTubeIdKeys.ExtractVideoIdFromUrlOrText(embyStreamUrl).Should().BeNull();
        YouTubeIdKeys.ExtractVideoIdFromUrlOrText("[EmbyEpisode-d2005c3b5f63b56fd77ebed26626a5ee]").Should().BeNull();
        YouTubeIdKeys.ExtractVideoIdFromUrlOrText("https://example.com/api/other/stream/abcdefghijk/play").Should().BeNull();
        YouTubeIdKeys.ExtractVideoIdFromUrlOrText("https://www.youtube.com/watch?v=tooLong123456").Should().BeNull();
        YouTubeIdKeys.ExtractVideoIdFromUrlOrText("https://stream.example.com/AnimeKai/Stream/consumet/hianime/149986.mkv").Should().BeNull();

        // Valid YouTube plugin stream URLs and watch links must still resolve
        YouTubeIdKeys.ExtractVideoIdFromUrlOrText("http://127.0.0.1:8096/api/youtubePlugin/stream/dQw4w9WgXcQ/master.m3u8?isTrailer=true")
            .Should().Be("dQw4w9WgXcQ");
        YouTubeIdKeys.ExtractVideoIdFromUrlOrText("https://www.youtube.com/watch?v=dQw4w9WgXcQ").Should().Be("dQw4w9WgXcQ");
        YouTubeIdKeys.ExtractVideoIdFromUrlOrText("[dQw4w9WgXcQ]").Should().Be("dQw4w9WgXcQ");
    }

    [Fact]
    public void ExtractVideoIdFromPath_ShouldIgnoreEmbyAnimeKaiAndMediathekStrmFiles()
    {
        const string embyStreamUrl = "https://stream.example.com/api/embyPlugin/stream/d2005c3b5f63b56fd77ebed26626a5ee/stream.mkv?profileId=blessed-media";
        var tempStrm = Path.Combine(Path.GetTempPath(), "S01E01 [EmbyEpisode-d2005c3b5f63b56fd77ebed26626a5ee].strm");
        try
        {
            File.WriteAllText(tempStrm, embyStreamUrl);
            YouTubeIdKeys.ExtractVideoIdFromPath(tempStrm).Should().BeNull();
            YouTubeIdKeys.IsYouTubeItem(null, tempStrm).Should().BeFalse();
            YouTubeIdKeys.IsYouTubeDto(new BaseItemDto { Path = tempStrm }).Should().BeFalse();
        }
        finally
        {
            if (File.Exists(tempStrm))
            {
                File.Delete(tempStrm);
            }
        }

        const string animeKaiStrm = "/data/animekai/tv/Show/Season 01/S01E01.strm";
        YouTubeIdKeys.ExtractVideoIdFromPath(animeKaiStrm).Should().BeNull();
        YouTubeIdKeys.IsYouTubeItem(null, animeKaiStrm).Should().BeFalse();

        const string mediathekStrm = "/data/mediathek/series/Show/Season 01/S01E01.strm";
        YouTubeIdKeys.ExtractVideoIdFromPath(mediathekStrm).Should().BeNull();
        YouTubeIdKeys.IsYouTubeItem(null, mediathekStrm).Should().BeFalse();

        const string directStreamStrm = "/data/streams/dexter/movies/Movie/Movie.strm";
        YouTubeIdKeys.ExtractVideoIdFromPath(directStreamStrm).Should().BeNull();
        YouTubeIdKeys.IsYouTubeItem(null, directStreamStrm).Should().BeFalse();
    }

    [Fact]
    public void ExtractVideoId_ShouldRejectMediaReleaseTagsInNonYouTubeStrmFiles()
    {
        YouTubeIdKeys.ExtractVideoIdFromUrlOrText("Show - S01E05 [WEBDL-1080p][bit]-Level.strm").Should().BeNull();
        YouTubeIdKeys.ExtractVideoIdFromUrlOrText("Show - S01E05 [WEB-DL-720p].mkv").Should().BeNull();
        YouTubeIdKeys.ExtractVideoIdFromUrlOrText("Show - S01E05 [x265-1080p].mkv").Should().BeNull();
        YouTubeIdKeys.ExtractVideoIdFromUrlOrText("https://stream.example.com/StreamHub/DirectStream/anime?aniListId=123&ep=1").Should().BeNull();

        var tempStrm = Path.Combine(Path.GetTempPath(), "Failure Frame - S01E05 - 005 [WEBDL-1080p][bit]-Level.strm");
        try
        {
            File.WriteAllText(tempStrm, "https://stream.example.com/AnimeKai/Stream/consumet/hianime/8182.mkv");
            YouTubeIdKeys.ExtractVideoIdFromPath(tempStrm).Should().BeNull();
            YouTubeIdKeys.IsYouTubeItem(null, tempStrm).Should().BeFalse();
        }
        finally
        {
            if (File.Exists(tempStrm))
            {
                File.Delete(tempStrm);
            }
        }
    }
}
