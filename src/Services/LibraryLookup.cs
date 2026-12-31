using System.Globalization;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>Was Jellyfin von einer Serie schon hat.</summary>
/// <param name="Episodes">Vorhandene Folgen als Paare aus Staffel und Folge.</param>
/// <param name="Folder">Name des Ordners, in dem die Serie liegt, z. B. "Kids". Null, wenn sie noch fehlt.</param>
public record LibrarySeries(HashSet<(int Season, int Episode)> Episodes, string? Folder);

/// <summary>
/// Schlägt in der Jellyfin-Bibliothek nach, was schon vorhanden ist. Das läuft über TMDB- und
/// IMDb-ID und damit unabhängig von Ordnernamen und in allen Bibliotheken.
/// </summary>
public class LibraryLookup(ILibraryManager libraryManager)
{
    public LibrarySeries Find(int tmdbId, string? imdbId)
    {
        var copies = FindSeries(tmdbId, imdbId)
            .Select(s => (Folder: Path.GetFileName(Path.GetDirectoryName(s.Path)), Episodes: GetEpisodes(s.Id)))
            .OrderByDescending(c => c.Episodes.Count)
            .ToList();

        // Liegt die Serie mehrfach vor, zählt der Ordner mit den meisten Folgen
        return new LibrarySeries([.. copies.SelectMany(c => c.Episodes)], copies.FirstOrDefault().Folder);
    }

    /// <summary>Alle Einträge einer Serie in Jellyfin, meist genau einer.</summary>
    /// <param name="tmdbId">Nummer bei TMDB.</param>
    /// <param name="imdbId">Nummer bei IMDb.</param>
    /// <returns>Die Einträge.</returns>
    public List<BaseItem> FindSeries(int tmdbId, string? imdbId)
    {
        var tmdb = tmdbId.ToString(CultureInfo.InvariantCulture);
        return
        [
            .. libraryManager.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Series], Recursive = true })
                .Where(s => s.GetProviderId(MetadataProvider.Tmdb) == tmdb
                    || (!string.IsNullOrEmpty(imdbId) && s.GetProviderId(MetadataProvider.Imdb) == imdbId))
        ];
    }

    private HashSet<(int Season, int Episode)> GetEpisodes(Guid seriesId)
    {
        var found = new HashSet<(int, int)>();
        var episodes = libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Episode],
            AncestorIds = [seriesId],
            IsVirtualItem = false,
            Recursive = true
        });
        foreach (var episode in episodes.OfType<Episode>())
        {
            if (episode.ParentIndexNumber is { } season && episode.IndexNumber is { } first)
            {
                // Doppelfolgen wie S01E01-E02 zählen für jede enthaltene Folge
                for (var number = first; number <= (episode.IndexNumberEnd ?? first); number++)
                {
                    found.Add((season, number));
                }
            }
        }

        return found;
    }
}
