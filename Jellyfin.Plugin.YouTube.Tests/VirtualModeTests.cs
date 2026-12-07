using FluentAssertions;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.YouTube.Configuration;
using Jellyfin.Plugin.YouTube.Models;
using Jellyfin.Plugin.YouTube.Search;
using Jellyfin.Plugin.YouTube.Virtual;
using Xunit;

namespace Jellyfin.Plugin.YouTube.Tests;

public class VirtualModeTests
{
    [Fact]
    public void CreateVirtualGuid_ShouldSeparateVideoAndAudio()
    {
        var v = YouTubeVirtualStore.CreateVirtualGuid(YouTubeVirtualKind.Video, "dQw4w9WgXcQ");
        var a = YouTubeVirtualStore.CreateVirtualGuid(YouTubeVirtualKind.Audio, "dQw4w9WgXcQ");

        v.Should().NotBe(Guid.Empty);
        v.Should().NotBe(a);
    }

    [Fact]
    public void ToBaseItemDto_ShouldModelYouTubeVideoAndMusicDistinctly()
    {
        var store = new YouTubeVirtualStore();
        var item = new YouTubeVideoItem
        {
            VideoId = "dQw4w9WgXcQ",
            Title = "Test Video",
            ChannelTitle = "TestChannel",
            DurationSeconds = 212
        };

        var vidDto = YouTubeVirtualStore.ToBaseItemDto(store.Register(item, YouTubeVirtualKind.Video));
        var audDto = YouTubeVirtualStore.ToBaseItemDto(store.Register(item, YouTubeVirtualKind.Audio));

        vidDto.Type.Should().Be(BaseItemKind.Episode);
        vidDto.MediaType.Should().Be(MediaType.Video);
        audDto.Type.Should().Be(BaseItemKind.Audio);
        audDto.MediaType.Should().Be(MediaType.Audio);
        audDto.Artists.Should().Contain("TestChannel");
    }

    [Fact]
    public void IsYouTubeQuery_ShouldMatchYtPrefixOnly()
    {
        YouTubeSearchProvider.IsYouTubeQuery("yt lofi beats").Should().BeTrue();
        YouTubeSearchProvider.IsYouTubeQuery("youtube documentary").Should().BeTrue();
        YouTubeSearchProvider.IsYouTubeQuery("inception").Should().BeFalse();
    }
}
