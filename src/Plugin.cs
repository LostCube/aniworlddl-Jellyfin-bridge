using Jellyfin.Plugin.AniworldBridge.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.AniworldBridge;

public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "aniworlddl-Jellyfin-bridge";

    public override string Description => "Gibt Serien- und Anime-Anfragen aus Seerr automatisch an den AniWorld-Downloader weiter.";

    public override Guid Id => new("6f0b7c1e-3d5a-4b7e-9a52-1c8e4f7d2a90");

    public IEnumerable<PluginPageInfo> GetPages() =>
    [
        new PluginPageInfo
        {
            Name = "AniworldBridge",
            DisplayName = "aniworlddl-Jellyfin-bridge",
            EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.html",
            EnableInMainMenu = true,
            MenuIcon = "cloud_download"
        }
    ];
}
