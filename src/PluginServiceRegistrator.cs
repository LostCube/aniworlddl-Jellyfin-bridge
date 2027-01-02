using Jellyfin.Plugin.AniworldBridge.Clients;
using Jellyfin.Plugin.AniworldBridge.Services;
using Jellyfin.Plugin.AniworldBridge.Web;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.AniworldBridge;

public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<SeerrClient>();
        serviceCollection.AddSingleton<AniworldClient>();
        serviceCollection.AddSingleton<LibraryLookup>();
        serviceCollection.AddSingleton<LibraryRefresher>();
        serviceCollection.AddSingleton<AudioFinisher>();
        serviceCollection.AddSingleton<SeriesFinder>();
        serviceCollection.AddSingleton<MovieFinder>();
        serviceCollection.AddSingleton<MovieFiles>();
        serviceCollection.AddSingleton<MovieForwarder>();
        serviceCollection.AddSingleton<SeerrMarker>();
        serviceCollection.AddSingleton<RequestStore>();
        serviceCollection.AddSingleton<RequestForwarder>();
        serviceCollection.AddSingleton<SyncService>();
        serviceCollection.AddSingleton<IStartupFilter, WebScript>();
        serviceCollection.AddSingleton<IStartupFilter, RequestsPage>();
        serviceCollection.AddHostedService(p => p.GetRequiredService<SyncService>());
    }
}
