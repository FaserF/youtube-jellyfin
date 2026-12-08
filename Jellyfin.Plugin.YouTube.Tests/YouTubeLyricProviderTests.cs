using System.Net;
using System.Text;
using FluentAssertions;
using Jellyfin.Plugin.YouTube.Providers;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Model.Lyrics;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.YouTube.Tests;

public class YouTubeLyricProviderTests
{
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_handler(request));
    }

    [Fact]
    public void NormalizeTrackAndArtist_StripsYouTubeNoiseAndSplitsArtist()
    {
        var (title, artist) = YouTubeLyricProvider.NormalizeTrackAndArtist(
            "Linkin Park - Numb (Official Music Video) [HD]",
            null);

        artist.Should().Be("Linkin Park");
        title.Should().Be("Numb");
    }

    [Fact]
    public async Task GetLyrics_ReturnsSyncedLrc_WhenLrcLibReturnsSyncedLyrics()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"syncedLyrics":"[00:10.00] Line one","plainLyrics":"Line one"}""",
                Encoding.UTF8,
                "application/json")
        });

        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient("YouTube")).Returns(new HttpClient(handler));

        var provider = new YouTubeLyricProvider(factory.Object, NullLogger<YouTubeLyricProvider>.Instance);
        var result = await provider.GetLyrics(
            new LyricSearchRequest
            {
                SongName = "Numb (Official Video)",
                ArtistNames = new[] { "Linkin Park" }
            },
            CancellationToken.None);

        result.Should().NotBeNull();
        result!.Format.Should().Be("lrc");
        using var reader = new StreamReader(result.Stream, Encoding.UTF8);
        reader.ReadToEnd().Should().Contain("[00:10.00] Line one");
    }

    [Fact]
    public async Task GetLyrics_FallsBackToPlainText_WhenOnlyPlainLyricsAvailable()
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/api/get", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """[{"syncedLyrics":null,"plainLyrics":"Plain line only"}]""",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient("YouTube")).Returns(new HttpClient(handler));

        var provider = new YouTubeLyricProvider(factory.Object, NullLogger<YouTubeLyricProvider>.Instance);
        var result = await provider.GetLyrics(
            new LyricSearchRequest { SongName = "Some Track", ArtistNames = new[] { "Some Artist" } },
            CancellationToken.None);

        result.Should().NotBeNull();
        result!.Format.Should().Be("txt");
        using var reader = new StreamReader(result.Stream, Encoding.UTF8);
        reader.ReadToEnd().Should().Be("Plain line only");
    }
}
