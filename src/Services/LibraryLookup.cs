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

/// <summary>Folgen, die mitten in einer Serie fehlen.</summary>
/// <param name="TmdbId">Nummer bei TMDB.</param>
/// <param name="ImdbId">Nummer bei IMDb.</param>
/// <param name="Title">Titel in Jellyfin.</param>
/// <param name="Seasons">Fehlende Folgen je Staffel, so wie Jellyfin sie zählt.</param>
public record SeriesGap(int TmdbId, string? ImdbId, string Title, Dictionary<int, List<int>> Seasons);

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

    /// <summary>Sucht in allen Serien nach Folgen, die mitten in einer Staffel fehlen. Fragt nur Jellyfin.</summary>
    /// <returns>Die Serien mit Lücken nach Titel.</returns>
    public List<SeriesGap> FindGaps() =>
    [
        .. AllSeries()
            .Select(s => (Series: s, Tmdb: int.TryParse(s.GetProviderId(MetadataProvider.Tmdb), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0))
            .Where(s => s.Tmdb > 0)
            // Liegt eine Serie doppelt vor, kann die eine Kopie die Lücken der anderen füllen
            .GroupBy(s => s.Tmdb, s => s.Series)
            .Select(g => new SeriesGap(g.Key, g.First().GetProviderId(MetadataProvider.Imdb), g.First().Name, Missing(g.SelectMany(s => GetEpisodes(s.Id)))))
            .Where(g => g.Seasons.Count > 0)
            .OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase)
    ];

    /// <summary>Welche Nummern zwischen der ersten und der letzten Folge einer Staffel fehlen.</summary>
    /// <param name="episodes">Vorhandene Folgen als Paare aus Staffel und Folge.</param>
    /// <returns>Fehlende Folgen je Staffel, nur Staffeln mit Lücken.</returns>
    public static Dictionary<int, List<int>> Missing(IEnumerable<(int Season, int Episode)> episodes)
    {
        var result = new Dictionary<int, List<int>>();
        foreach (var season in episodes.Where(e => e.Season > 0 && e.Episode > 0).GroupBy(e => e.Season, e => e.Episode).OrderBy(g => g.Key))
        {
            var numbers = season.ToHashSet();
            // Beginnt eine Staffel mit einer hohen Nummer, ist die Serie über alle Staffeln durchgezählt: Dann ist unbekannt, was davor fehlt
            var first = numbers.Min() <= numbers.Count ? 1 : numbers.Min();
            var missing = Enumerable.Range(first, numbers.Max() - first).Where(n => !numbers.Contains(n)).ToList();
            if (missing.Count > 0)
            {
                result[season.Key] = missing;
            }
        }

        return result;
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
            .. AllSeries()
                .Where(s => s.GetProviderId(MetadataProvider.Tmdb) == tmdb
                    || (!string.IsNullOrEmpty(imdbId) && s.GetProviderId(MetadataProvider.Imdb) == imdbId))
        ];
    }

    private IReadOnlyList<BaseItem> AllSeries() =>
        libraryManager.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Series], Recursive = true });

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
