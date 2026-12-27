using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Jellyfin.Plugin.YouTube.Api;
using Jellyfin.Plugin.YouTube.Configuration;
using Jellyfin.Plugin.YouTube.Controllers;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.YouTube.Tests;

public partial class IssueFixesTests
{
    [Fact]
    public void UiAndChannelMetadata_ShouldNotContainSmartTubeBranding()
    {
        var channel = CreateChannel();

        channel.Description.Should().NotContainEquivalentOf("SmartTube");

        var jsPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Jellyfin.Plugin.YouTube", "Features", "Script", "youtubePlugin.js"));
        if (File.Exists(jsPath))
        {
            File.ReadAllText(jsPath).Should().NotContainEquivalentOf("SmartTube");
        }
    }

    [Fact]
    public async Task RequestDeviceCode_ShouldSurfaceUpstreamError_WhenGoogleRejectsClient()
    {
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"error":"invalid_client","error_description":"The OAuth client was not found."}""", Encoding.UTF8, "application/json")
        }));

        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient("YouTube")).Returns(new HttpClient(handler));

        var controller = new YouTubePluginController(
            factory.Object,
            new Mock<ILibraryManager>().Object,
            new Mock<IUserManager>().Object,
            new Mock<ILogger<YouTubePluginController>>().Object,
            Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);

        var result = await controller.RequestDeviceCode(
            new YouTubePluginController.DeviceCodeRequest { ClientId = "bad-client.apps.googleusercontent.com" },
            TestContext.Current.CancellationToken);

        var obj = result.Result.Should().BeOfType<ObjectResult>().Subject;
        obj.StatusCode.Should().Be(StatusCodes.Status502BadGateway);
        JsonSerializer.Serialize(obj.Value).Should().Contain("invalid_client");
    }

    [Fact]
    public async Task PlayOrProxyStream_HeadRequest_ShouldReturnMp4ContentType_ForPlayEndpoint()
    {
        const string innertubePlayerJson = """
        {
          "videoDetails": { "videoId": "dQw4w9WgXcQ", "title": "Test Video", "lengthSeconds": "212", "author": "Test" },
          "streamingData": {
            "formats": [
              { "itag": 18, "url": "https://rr1---sn.googlevideo.com/videoplayback?mime=video/mp4", "mimeType": "video/mp4; codecs=\"avc1.42001E\"", "width": 640, "height": 360, "bitrate": 500000 }
            ]
          }
        }
        """;

        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(innertubePlayerJson, Encoding.UTF8, "application/json")
        }));

        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient("YouTube")).Returns(new HttpClient(handler));

        var httpCtx = new DefaultHttpContext();
        httpCtx.Request.Method = HttpMethods.Head;
        httpCtx.Request.Path = "/api/youtubePlugin/stream/dQw4w9WgXcQ/play";

        var controller = new YouTubePluginController(
            factory.Object,
            new Mock<ILibraryManager>().Object,
            new Mock<IUserManager>().Object,
            new Mock<ILogger<YouTubePluginController>>().Object,
            Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = httpCtx }
        };

        var exp = DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeSeconds();
        var sig = Jellyfin.Plugin.YouTube.Helpers.ProxySecurityHelper.ComputeStreamSignature("dQw4w9WgXcQ", exp);
        var res = await controller.PlayOrProxyStream("dQw4w9WgXcQ", false, exp: exp, sig: sig, cancellationToken: TestContext.Current.CancellationToken);
        res.Should().BeOfType<OkResult>();
        httpCtx.Response.ContentType.Should().Be("video/mp4");
    }

    [Fact]
    public async Task YouTubePlaybackFilter_UncachedStream_ShouldRedirectToPlayNotMasterM3u8()
    {
        const string freshVideoId = "Zx9_TestVid1";
        var itemId = Guid.NewGuid();
        var item = new MediaBrowser.Controller.Entities.TV.Episode
        {
            Id = itemId,
            Name = "Uncached Video",
            Path = $"/data/youtube/Test/Season 1/Ep [YouTubeVideo-{freshVideoId}].strm"
        };
        item.ProviderIds[Jellyfin.Plugin.YouTube.Providers.YouTubeIdKeys.Video] = freshVideoId;

        var libMgr = new Mock<ILibraryManager>();
        libMgr.Setup(l => l.GetItemById(itemId)).Returns(item);

        var filter = new Jellyfin.Plugin.YouTube.Filters.YouTubePlaybackFilter(libMgr.Object);
        var httpCtx = new DefaultHttpContext();
        httpCtx.Request.Path = $"/Videos/{itemId:N}/stream";
        httpCtx.Request.Scheme = "https";
        httpCtx.Request.Host = new HostString("jf.example.com");

        var actionCtx = new ActionContext(httpCtx, new Microsoft.AspNetCore.Routing.RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        var executingCtx = new Microsoft.AspNetCore.Mvc.Filters.ActionExecutingContext(
            actionCtx,
            [],
            new Dictionary<string, object?> { ["itemId"] = itemId },
            new object());

        await filter.OnActionExecutionAsync(executingCtx, () => Task.FromResult(
            new Microsoft.AspNetCore.Mvc.Filters.ActionExecutedContext(actionCtx, [], new object())));

        var redirect = executingCtx.Result.Should().BeOfType<RedirectResult>().Subject;
        redirect.Url.Should().Be($"https://jf.example.com/api/youtubePlugin/stream/{freshVideoId}/play");
    }

    [Fact]
    public async Task YouTubeApiClient_SendAsync_ShouldFallbackToDirectAndCooldownWhenProxyUnreachable()
    {
        YouTubeApiClient.ResetRuntimeCircuitBreakersForTests();
        try
        {
            var proxyCalls = 0;
            var directCalls = 0;

            var proxyHandler = new StubHttpMessageHandler((_, _) =>
            {
                proxyCalls++;
                throw new HttpRequestException("Connection refused (easyproxy-sports:1080)");
            });
            var directHandler = new StubHttpMessageHandler((_, _) =>
            {
                directCalls++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"ok\":true}", Encoding.UTF8, "application/json")
                });
            });

            using var proxyClient = new HttpClient(proxyHandler);
            using var directClient = new HttpClient(directHandler);
            using var apiClient = new YouTubeApiClient(
                directClient,
                proxyClient,
                "socks5://easyproxy-sports:1080",
                new Mock<ILogger<YouTubeApiClient>>().Object);

            using var req1 = new HttpRequestMessage(HttpMethod.Post, "https://www.youtube.com/youtubei/v1/browse")
            {
                Content = new StringContent("{\"browseId\":\"FEhistory\"}", Encoding.UTF8, "application/json")
            };
            using var resp1 = await apiClient.SendAsync(req1, TestContext.Current.CancellationToken);
            resp1.StatusCode.Should().Be(HttpStatusCode.OK);
            proxyCalls.Should().Be(1);
            directCalls.Should().Be(1);

            // Second call during cooldown should skip the dead proxy completely.
            using var req2 = new HttpRequestMessage(HttpMethod.Get, "https://www.youtube.com/youtubei/v1/browse");
            using var resp2 = await apiClient.SendAsync(req2, TestContext.Current.CancellationToken);
            resp2.StatusCode.Should().Be(HttpStatusCode.OK);
            proxyCalls.Should().Be(1);
            directCalls.Should().Be(2);
        }
        finally
        {
            YouTubeApiClient.ResetRuntimeCircuitBreakersForTests();
        }
    }

    [Fact]
    public void YouTubeApiClient_DataApiDisabled_ShouldTripCooldownOnAccessNotConfigured()
    {
        YouTubeApiClient.ResetRuntimeCircuitBreakersForTests();
        try
        {
            YouTubeApiClient.IsDataApiDisabled().Should().BeFalse();

            using var directClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
            using var apiClient = new YouTubeApiClient(directClient, new Mock<ILogger<YouTubeApiClient>>().Object);

            var method = typeof(YouTubeApiClient).GetMethod(
                "HandleDataApiErrorResponse",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            method.Should().NotBeNull();

            method!.Invoke(apiClient, new object?[]
            {
                HttpStatusCode.Forbidden,
                "{\"error\":{\"code\":403,\"message\":\"YouTube Data API v3 has not been used in project 861556708454 before or it is disabled.\"}}",
                "playlists",
                "fabian"
            });

            YouTubeApiClient.IsDataApiDisabled().Should().BeTrue();
        }
        finally
        {
            YouTubeApiClient.ResetRuntimeCircuitBreakersForTests();
        }
    }

    [Fact]
    public async Task PlayOrProxyAudioStream_ShouldProxyWithCorsHeadersInsteadOf302Redirect()
    {
        const string videoId = "mUs1cTest01";
        const string innertubePlayerJson = """
        {
          "playabilityStatus": { "status": "OK" },
          "videoDetails": { "videoId": "mUs1cTest01", "title": "Test Song", "lengthSeconds": "180", "author": "Artist" },
          "streamingData": {
            "formats": [
              { "itag": 18, "url": "https://rr1---sn.googlevideo.com/videoplayback?mime=video/mp4", "mimeType": "video/mp4; codecs=\"avc1.42001E\"", "width": 640, "height": 360, "bitrate": 500000 }
            ],
            "adaptiveFormats": [
              { "itag": 140, "url": "https://rr2---sn.googlevideo.com/videoplayback?mime=audio/mp4", "mimeType": "audio/mp4; codecs=\"mp4a.40.2\"", "bitrate": 128000 }
            ]
          }
        }
        """;

        var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.RequestUri != null && req.RequestUri.Host.Contains("googlevideo.com", StringComparison.OrdinalIgnoreCase))
            {
                var audioResp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(new byte[] { 1, 2, 3, 4 })
                };
                audioResp.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/mp4");
                return Task.FromResult(audioResp);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(innertubePlayerJson, Encoding.UTF8, "application/json")
            });
        });

        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient("YouTube")).Returns(() => new HttpClient(handler, disposeHandler: false));

        var httpCtx = new DefaultHttpContext();
        httpCtx.Request.Method = HttpMethods.Get;
        httpCtx.Request.Path = $"/api/youtubePlugin/stream/{videoId}/audio.m4a";
        httpCtx.Response.Body = new MemoryStream();

        var controller = new YouTubePluginController(
            factory.Object,
            new Mock<ILibraryManager>().Object,
            new Mock<IUserManager>().Object,
            new Mock<ILogger<YouTubePluginController>>().Object,
            Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = httpCtx }
        };

        var exp = DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeSeconds();
        var sig = Jellyfin.Plugin.YouTube.Helpers.ProxySecurityHelper.ComputeStreamSignature(videoId, exp);
        await controller.PlayOrProxyAudioStream(videoId, exp: exp, sig: sig, cancellationToken: TestContext.Current.CancellationToken);

        httpCtx.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        httpCtx.Response.Headers["Access-Control-Allow-Origin"].ToString().Should().Be("*");
        httpCtx.Response.Headers["Location"].ToString().Should().BeEmpty();
        httpCtx.Response.Body.Length.Should().Be(4);
    }
}
