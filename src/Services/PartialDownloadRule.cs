using System.Text.RegularExpressions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Resolvers;
using MediaBrowser.Model.IO;

namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>
/// Blendet halbfertige Dateien des Downloaders aus. Jellyfin hält "Titel S01E002.temp_full.seg.hls_video.mp4"
/// sonst für eine Folge, wenn es die Serie während des Downloads einliest. Jellyfin findet diese Regel von selbst.
/// </summary>
public partial class PartialDownloadRule : IResolverIgnoreRule
{
    public static bool IsPartial(string name) => name.Contains(".temp_", StringComparison.Ordinal) || Unfinished().IsMatch(name);

    public bool ShouldIgnore(FileSystemMetadata fileInfo, BaseItem? parent) => !fileInfo.IsDirectory && IsPartial(fileInfo.Name);

    // So heißt eine Folge oder ein Film, während der Downloader die Datei umwandelt. Nur mit Folgennummer oder Jahr, denn die Regel gilt auch
    // für alle anderen Bibliotheken. Nur kleingeschrieben wie beim Downloader: "S01E03.Brand.New.mkv" ist eine fertige Folge
    [GeneratedRegex(@"(?:S\d{2,}E\d{2,}.*|\(\d{4}\))\.(?:new|convert|seg)\.[^.]+$")]
    private static partial Regex Unfinished();
}
