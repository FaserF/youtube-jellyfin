using System.Security.Claims;
using Jellyfin.Plugin.YouTube.Filters;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.YouTube.Tests;

public class YouTubePlaybackFilterTests
{
    [Fact]
    public async Task OnActionExecutionAsync_EmptyGuidUserClaim_DoesNotCallGetUserByIdAndContinues()
    {
        var itemId = Guid.NewGuid();
        var episode = new Episode
        {
            Id = itemId,
            Name = "Episode 7",
            Path = "/data/tv/Show/Season 01/Show - S01E07.strm"
        };

        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(m => m.GetItemById(itemId)).Returns(episode);

        var userManager = new Mock<IUserManager>();
        userManager
            .Setup(m => m.GetUserById(Guid.Empty))
            .Throws(new ArgumentException("Guid can't be empty", "id"));

        var services = new ServiceCollection()
            .AddSingleton(userManager.Object)
            .BuildServiceProvider();

        var httpContext = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim("Jellyfin-UserId", Guid.Empty.ToString()) },
                authenticationType: "ApiKey"))
        };
        httpContext.Request.Path = $"/Videos/{itemId:N}/stream";

        var routeData = new RouteData();
        routeData.Values["itemId"] = itemId.ToString("N");
        var actionContext = new ActionContext(httpContext, routeData, new ActionDescriptor());
        var executingContext = new ActionExecutingContext(
            actionContext,
            new List<IFilterMetadata>(),
            new Dictionary<string, object?> { ["itemId"] = itemId },
            controller: new object());

        var nextCalled = false;
        var filter = new YouTubePlaybackFilter(libraryManager.Object);
        await filter.OnActionExecutionAsync(executingContext, () =>
        {
            nextCalled = true;
            return Task.FromResult(new ActionExecutedContext(actionContext, new List<IFilterMetadata>(), new object()));
        });

        Assert.True(nextCalled);
        Assert.Null(executingContext.Result);
        userManager.Verify(m => m.GetUserById(It.IsAny<Guid>()), Times.Never);
    }
}
