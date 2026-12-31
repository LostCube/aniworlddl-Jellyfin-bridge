using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Resolvers;
using MediaBrowser.Model.IO;

namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>
/// Blendet halbfertige Dateien des Downloaders aus. Jellyfin hält "Titel S01E002.temp_full.seg.hls_video.mp4"
/// sonst für eine Folge, wenn es die Serie während des Downloads einliest. Jellyfin findet diese Regel von selbst.
/// </summary>
public class PartialDownloadRule : IResolverIgnoreRule
{
    public static bool IsPartial(string name) => name.Contains(".temp_", StringComparison.Ordinal);

    public bool ShouldIgnore(FileSystemMetadata fileInfo, BaseItem? parent) => !fileInfo.IsDirectory && IsPartial(fileInfo.Name);
}
