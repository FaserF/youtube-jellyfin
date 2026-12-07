using Jellyfin.Plugin.YouTube.Channels;
using Jellyfin.Plugin.YouTube.Data;
using Jellyfin.Plugin.YouTube.Filters;
using Jellyfin.Plugin.YouTube.Providers;
using Jellyfin.Plugin.YouTube.Search;
using Jellyfin.Plugin.YouTube.Services;
using Jellyfin.Plugin.YouTube.Virtual;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.YouTube;

public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddHttpClient("YouTube");
        serviceCollection.AddSingleton<IYouTubeUserDataStore>(sp =>
            YouTubeUserDataStoreFactory.Create(
                sp.GetRequiredService<IServerApplicationPaths>(),
                sp.GetRequiredService<ILoggerFactory>().CreateLogger("YouTubeUserDataStore")));
        serviceCollection.AddSingleton<YouTubeVirtualStore>();
        serviceCollection.AddSingleton<YouTubeRecommendationService>();
        serviceCollection.AddHostedService<YouTubeStartupService>();
        serviceCollection.AddHostedService<YouTubeHomeSectionsService>();
        serviceCollection.AddSingleton<YouTubePlaylistAndCollectionSyncService>();
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<YouTubePlaylistAndCollectionSyncService>());
        serviceCollection.AddSingleton<IChannel, YouTubeChannel>();
        serviceCollection.AddSingleton<YouTubeMediaSourceProvider>();
        serviceCollection.AddSingleton<IMediaSourceProvider>(sp => sp.GetRequiredService<YouTubeMediaSourceProvider>());
        serviceCollection.AddSingleton<MediaBrowser.Controller.MediaSegments.IMediaSegmentProvider, YouTubeMediaSegmentProvider>();
        serviceCollection.AddSingleton<IInternalSearchProvider, YouTubeSearchProvider>();
        serviceCollection.AddSingleton<YouTubeGlobalSearchFilter>();
        serviceCollection.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(options =>
        {
            options.Filters.Add<YouTubePlaybackFilter>();
            options.Filters.AddService<YouTubeGlobalSearchFilter>();
        });
    }
}
