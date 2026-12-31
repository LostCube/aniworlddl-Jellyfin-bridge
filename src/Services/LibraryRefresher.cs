using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>Wohin ein Auftrag lädt und welche Serie es ist.</summary>
/// <param name="TmdbId">Nummer bei TMDB.</param>
/// <param name="ImdbId">Nummer bei IMDb.</param>
/// <param name="Folder">Name des Ordners, z. B. "Serien".</param>
public record LibraryTarget(int TmdbId, string? ImdbId, string Folder);

/// <summary>
/// Lässt Jellyfin neue Folgen gleich einlesen und ihre Metadaten holen. Von selbst wartet es,
/// bis im Ordner eine Minute lang nichts passiert, also bis zum Ende des ganzen Downloads.
/// </summary>
public class LibraryRefresher(ILibraryManager libraryManager, LibraryLookup library, ILogger<LibraryRefresher> logger)
{
    // Öfter nicht: Streamyfin schickt für neu eingelesene Folgen Nachrichten aufs Handy
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(30);
    private readonly Dictionary<int, (int Loaded, DateTime At)> _done = [];

    /// <summary>Ob es Zeit zum Einlesen ist: bei der ersten Folge, am Ende und dazwischen ab und zu.</summary>
    /// <param name="before">So viele Folgen waren es beim letzten Einlesen.</param>
    /// <param name="at">Zeit des letzten Einlesens.</param>
    /// <param name="loaded">So viele sind es jetzt.</param>
    /// <param name="finished">Ob der Download beendet ist.</param>
    /// <param name="now">Aktuelle Zeit.</param>
    /// <returns>Ob eingelesen werden soll.</returns>
    public static bool IsDue(int before, DateTime at, int loaded, bool finished, DateTime now) =>
        loaded > before && (before == 0 || finished || now - at >= Pause);

    /// <summary>Meldet den Stand eines Downloads und liest bei Bedarf ein.</summary>
    /// <param name="requestId">Nummer der Anfrage.</param>
    /// <param name="target">Serie und Ordner, null bei Einträgen aus älteren Fassungen.</param>
    /// <param name="loaded">Fertige Folgen.</param>
    /// <param name="finished">Ob der Download beendet ist.</param>
    /// <param name="now">Aktuelle Zeit.</param>
    public void Report(int requestId, LibraryTarget? target, int loaded, bool finished, DateTime now)
    {
        var (before, at) = _done.GetValueOrDefault(requestId);
        if (target is not null && IsDue(before, at, loaded, finished, now))
        {
            _done[requestId] = (loaded, now);
            Refresh(target);
        }

        if (finished)
        {
            _done.Remove(requestId);
        }
    }

    private void Refresh(LibraryTarget target)
    {
        IReadOnlyList<BaseItem> items = library.FindSeries(target.TmdbId, target.ImdbId);
        if (items.Count == 0)
        {
            // Ist die Serie noch neu, kennt Jellyfin nur den Ordner darüber
            var locations = libraryManager.GetVirtualFolders()
                .SelectMany(f => f.Locations)
                .Where(l => target.Folder.Equals(Path.GetFileName(l.TrimEnd('/', '\\')), StringComparison.OrdinalIgnoreCase))
                .ToList();
            items = [.. locations.Select(l => libraryManager.FindByPath(l, true)).OfType<BaseItem>()];
            if (items.Count == 0 && locations.Count > 0)
            {
                // Für eine bisher leere Bibliothek gibt es noch nicht einmal diesen Eintrag
                logger.LogInformation("Neue Folgen: Alle Bibliotheken werden eingelesen");
                libraryManager.QueueLibraryScan();
            }
        }

        foreach (var item in items)
        {
            logger.LogInformation("Neue Folgen: {Name} wird eingelesen", item.Name);
            item.ChangedExternally();
        }
    }
}
