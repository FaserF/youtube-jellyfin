using FluentAssertions;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.YouTube.Api;
using Jellyfin.Plugin.YouTube.Data;
using Jellyfin.Plugin.YouTube.Models;
using Jellyfin.Plugin.YouTube.Virtual;
using Xunit;

namespace Jellyfin.Plugin.YouTube.Tests;

public class SelfHostedYouTubeTests
{
    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ", YouTubeLinkKind.Video, "dQw4w9WgXcQ")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ?t=42", YouTubeLinkKind.Video, "dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/shorts/abcDEF12345", YouTubeLinkKind.Video, "abcDEF12345")]
    [InlineData("https://www.youtube.com/channel/UC_x5XG1OV2P6uZZ5FSM9Ttw", YouTubeLinkKind.Channel, "UC_x5XG1OV2P6uZZ5FSM9Ttw")]
    [InlineData("https://www.youtube.com/@mkbhd", YouTubeLinkKind.Handle, "@mkbhd")]
    [InlineData("https://www.youtube.com/playlist?list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf", YouTubeLinkKind.Playlist, "PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf")]
    public void LinkResolver_ShouldParseAllYouTubeUrlFormats(string url, YouTubeLinkKind expectedKind, string expectedValue)
    {
        var parsed = YouTubeLinkResolver.Parse(url);
        parsed.Kind.Should().Be(expectedKind);
        parsed.Value.Should().Be(expectedValue);
    }

    [Fact]
    public async Task SqliteUserDataStore_ShouldPersistSubsPlaylistsLikesAndHistory()
    {
        var tempDb = Path.Combine(Path.GetTempPath(), $"yt_test_{Guid.NewGuid():N}.db");
        try
        {
            var store = new SqliteYouTubeUserDataStore(tempDb);
            await store.InitializeAsync(TestContext.Current.CancellationToken);

            await store.SubscribeAsync("user1", new YouTubeChannelItem { ChannelId = "UC123", Title = "Fireship" }, TestContext.Current.CancellationToken);
            (await store.IsSubscribedAsync("user1", "UC123", TestContext.Current.CancellationToken)).Should().BeTrue();
            (await store.GetSubscriptionsAsync("user1", TestContext.Current.CancellationToken)).Should().ContainSingle(s => s.Title == "Fireship");

            var vid = new YouTubeVideoItem { VideoId = "v1234567890", Title = "Test Video", ChannelId = "UC123", ChannelTitle = "Fireship", DurationSeconds = 120 };
            await store.AddToPlaylistAsync("user1", "WL", vid, TestContext.Current.CancellationToken);
            (await store.GetPlaylistItemsAsync("user1", "WL", TestContext.Current.CancellationToken)).Should().ContainSingle(v => v.VideoId == "v1234567890");

            await store.SetLikeAsync("user1", vid, true, TestContext.Current.CancellationToken);
            (await store.IsLikedAsync("user1", "v1234567890", TestContext.Current.CancellationToken)).Should().BeTrue();

            await store.RecordPlaybackAsync("user1", vid, 45, TestContext.Current.CancellationToken);
            var hist = await store.GetHistoryAsync("user1", 10, TestContext.Current.CancellationToken);
            hist.Should().ContainSingle(h => h.VideoId == "v1234567890" && h.PositionSeconds == 45);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(tempDb)) File.Delete(tempDb);
        }
    }

    [Fact]
    public void VirtualStore_ShouldMapChannelsAndPlaylistsAsFolders()
    {
        var store = new YouTubeVirtualStore();
        var ch = store.RegisterChannel(new YouTubeChannelItem { ChannelId = "UC123", Title = "Fireship" });
        var pl = store.RegisterPlaylist(new YouTubePlaylistItem { PlaylistId = "PL123", Title = "Watch Later" });

        var chDto = YouTubeVirtualStore.ToBaseItemDto(ch);
        var plDto = YouTubeVirtualStore.ToBaseItemDto(pl);

        chDto.Type.Should().Be(BaseItemKind.Series);
        chDto.IsFolder.Should().BeTrue();
        plDto.Type.Should().Be(BaseItemKind.Series);
        plDto.IsFolder.Should().BeTrue();
    }
}
