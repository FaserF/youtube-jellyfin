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
    }
}
