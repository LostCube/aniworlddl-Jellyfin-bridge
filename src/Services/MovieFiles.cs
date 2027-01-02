using System.Globalization;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>Sorgt dafür, dass Jellyfin einen geladenen Film als genau den erkennt, der angefragt wurde.</summary>
public class MovieFiles(ILibraryManager libraryManager, LibraryLookup library, IProviderManager providerManager, IFileSystem fileSystem, ILogger<MovieFiles> logger)
{
    private static readonly string[] Extensions = [".mkv", ".mp4"];

    /// <summary>
    /// Benennt die fertige Datei und ihren Ordner nach dem Titel bei TMDB. Die Seiten schreiben oft etwas dazu,
    /// „Detektiv Conan Film 28 - …“ findet Jellyfin dort nicht. Ein Film von AniWorld hieße sonst „… S00E034“.
    /// </summary>
    /// <param name="entry">Der Eintrag mit dem eben geladenen Film.</param>
    /// <param name="isFolderInUse">Ob der Downloader in denselben Ordner noch etwas lädt.</param>
    /// <returns>Der Eintrag mit dem Pfad der Datei, oder derselbe, wenn sie sich nicht finden ließ.</returns>
    public ForwardEntry Rename(ForwardEntry entry, bool isFolderInUse)
    {
        if (entry.Movie is not { Name: { } name, PageTitle: { } title } movie || entry.Target is null)
        {
            return entry;
        }

        foreach (var root in library.FindRoots(entry.Target.Folder))
        {
            string? file = null;
            try
            {
                file = Find(root, title, MovieLink.Parse(entry.SeriesUrl)?.Number, movie.Sent);
                if (file is not null)
                {
                    return entry with { Movie = movie with { Path = Rename(root, file, name, isFolderInUse) } };
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Could not rename the file of {Title}", entry.Title);
                return entry with { Movie = movie with { Path = file } };
            }
        }

        logger.LogInformation("{Title}: No new file for it in {Folder}", entry.Title, entry.Target.Folder);
        return entry;
    }

    /// <summary>Trägt bei einem Film die richtige Nummer ein, falls Jellyfin ihn nicht oder falsch erkannt hat.</summary>
    /// <param name="path">Pfad der Datei in Jellyfin.</param>
    /// <param name="details">Der Film, der es sein soll.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <returns>Ob Jellyfin die Datei schon kennt.</returns>
    public async Task<bool> IdentifyAsync(string path, MovieDetails details, CancellationToken cancellationToken)
    {
        if (libraryManager.FindByPath(path, false) is not Movie item)
        {
            return false;
        }

        logger.LogInformation("{Path}: Jellyfin took it for {Name}, now it is TMDB {TmdbId}", path, item.Name, details.TmdbId);
        item.ProviderIds = new Dictionary<string, string> { [nameof(MetadataProvider.Tmdb)] = details.TmdbId.ToString(CultureInfo.InvariantCulture) };
        if (!string.IsNullOrEmpty(details.ImdbId))
        {
            item.SetProviderId(MetadataProvider.Imdb, details.ImdbId);
        }

        // Wie „Identifizieren“ in Jellyfin: alles Bisherige verwerfen und neu holen
        await item.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
        providerManager.QueueRefresh(
            item.Id,
            new MetadataRefreshOptions(new DirectoryService(fileSystem))
            {
                MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
                ImageRefreshMode = MetadataRefreshMode.FullRefresh,
                ReplaceAllMetadata = true,
                ReplaceAllImages = true,
                RemoveOldMetadata = true
            },
            RefreshPriority.High);
        return true;
    }

    /// <summary>Sucht die Datei, die ein Auftrag angelegt hat.</summary>
    /// <param name="root">Ordner der Filme.</param>
    /// <param name="title">Titel auf der Seite, damit beginnen Ordner und Datei.</param>
    /// <param name="number">Nummer bei einem Film von AniWorld.</param>
    /// <param name="sent">Wann er übergeben wurde.</param>
    /// <returns>Der Pfad oder null, auch wenn mehrere infrage kommen.</returns>
    public static string? Find(string root, string title, int? number, DateTime sent)
    {
        var start = Titles.FileName(title.Replace(":", string.Empty, StringComparison.Ordinal));
        string[] endings = number is null ? [] : [string.Create(CultureInfo.InvariantCulture, $"S00E{number:000}"), string.Create(CultureInfo.InvariantCulture, $"S00E{number:00}")];
        var files = Directory.EnumerateDirectories(root).Where(StartsRight)
            .SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
            .Concat(Directory.EnumerateFiles(root))
            .Where(f => Extensions.Contains(Path.GetExtension(f).ToLowerInvariant()) && StartsRight(f) && !PartialDownloadRule.IsPartial(Path.GetFileName(f)))
            .Where(f => number is null || endings.Any(e => Path.GetFileNameWithoutExtension(f).EndsWith(e, StringComparison.Ordinal)))
            .Where(f => File.GetLastWriteTimeUtc(f) >= sent.AddMinutes(-5))
            .Take(2)
            .ToList();
        return files is [var file] ? file : null;

        // Doppelte Leerzeichen entstehen, wo der Downloader ein Zeichen weglässt
        bool StartsRight(string path) => Titles.FileName(Path.GetFileName(path)).StartsWith(start, StringComparison.Ordinal);
    }

    /// <summary>Verschiebt eine Datei in einen Ordner gleichen Namens.</summary>
    /// <param name="root">Ordner der Filme.</param>
    /// <param name="file">Die Datei.</param>
    /// <param name="name">Name für Ordner und Datei, ohne Endung.</param>
    /// <param name="isFolderInUse">Ob der alte Ordner noch gebraucht wird, auch wenn er leer ist.</param>
    /// <returns>Der neue Pfad, oder der alte, wenn dort schon etwas liegt.</returns>
    public static string Rename(string root, string file, string name, bool isFolderInUse)
    {
        var old = Path.GetDirectoryName(file)!;
        var folder = Path.Combine(root, name);
        var target = Path.Combine(folder, name + Path.GetExtension(file));
        if (file == target || File.Exists(target))
        {
            return file;
        }

        if (!Directory.Exists(folder))
        {
            if (!isFolderInUse && old.Length > root.Length && Directory.EnumerateFileSystemEntries(old).Take(2).Count() == 1)
            {
                // Den Ordner selbst umbenennen, dann gehört er weiter dem Downloader und lässt sich ändern wie vorher
                Directory.Move(old, folder);
                file = Path.Combine(folder, Path.GetFileName(file));
                old = Path.GetDirectoryName(old)!;
            }
            else
            {
                Directory.CreateDirectory(folder);
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(folder, File.GetUnixFileMode(folder) | File.GetUnixFileMode(old));
                }
            }
        }

        File.Move(file, target);

        // Was der Downloader angelegt hat und nun leer ist, etwa „Serie/Season 00“
        for (var rest = old; !isFolderInUse && rest.Length > root.Length && !Directory.EnumerateFileSystemEntries(rest).Any(); rest = Path.GetDirectoryName(rest)!)
        {
            Directory.Delete(rest);
        }

        return target;
    }
}
