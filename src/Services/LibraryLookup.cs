using System.Globalization;
using System.Text.RegularExpressions;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.AniworldBridge.Clients;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>Was Jellyfin von einer Serie schon hat.</summary>
/// <param name="Episodes">Vorhandene Folgen als Paare aus Staffel und Folge.</param>
/// <param name="Folder">Name des Ordners, in dem die Serie liegt, z. B. "Kids". Null, wenn sie noch fehlt.</param>
public record LibrarySeries(HashSet<(int Season, int Episode)> Episodes, string? Folder);

/// <summary>Folgen, die da sind, aber nicht in der gewünschten Sprache.</summary>
/// <param name="TmdbId">Nummer bei TMDB.</param>
/// <param name="Title">Titel in Jellyfin.</param>
/// <param name="Files">Dateien nach Staffel und Folge.</param>
public record SeriesAudio(int TmdbId, string Title, Dictionary<(int Season, int Episode), string> Files);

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
public partial class LibraryLookup(ILibraryManager libraryManager)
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

    /// <summary>Welche Kürzel eine gesprochene Sprache in den Dateien hat.</summary>
    /// <param name="language">Sprache, wie der Downloader sie nennt, z. B. "German Dub".</param>
    /// <returns>Die Kürzel, leer wenn es keine gesprochene Sprache ist.</returns>
    public static string[] AudioCodes(string language) => language switch
    {
        "German Dub" => ["ger", "deu"],
        "English Dub" => ["eng"],
        _ => []
    };

    /// <summary>Sucht Folgen, denen die Tonspur in einer Sprache fehlt. Folgen mit unbekannter Sprache zählen nicht, sie könnte es schon sein.</summary>
    /// <param name="codes">Kürzel der Sprache.</param>
    /// <returns>Die Serien nach Titel.</returns>
    public List<SeriesAudio> FindWithoutAudio(IReadOnlyCollection<string> codes)
    {
        var candidates = codes.Select(code => libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Episode], IsVirtualItem = false, Recursive = true, HasNoAudioTrackWithLanguage = code
        }).OfType<Episode>().ToDictionary(e => e.Id)).Aggregate((a, b) => a.Where(e => b.ContainsKey(e.Key)).ToDictionary());
        var series = AllSeries().ToDictionary(s => s.Id);
        return
        [
            .. candidates.Values
                .Where(e => e.ParentIndexNumber > 0 && e.IndexNumber > 0 && e.IndexNumberEnd is null && !string.IsNullOrEmpty(e.Path) && series.ContainsKey(e.SeriesId))
                .Where(e => e.GetMediaStreams().Where(s => s.Type == MediaStreamType.Audio).ToList() is { Count: > 0 } audio
                    && audio.TrueForAll(s => s.Language is { Length: 3 } known and not ("und" or "mul" or "mis") && !codes.Contains(known)))
                .GroupBy(e => int.TryParse(series[e.SeriesId].GetProviderId(MetadataProvider.Tmdb), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0)
                .Where(g => g.Key > 0)
                .Select(g => new SeriesAudio(
                    g.Key, series[g.First().SeriesId].Name, g.GroupBy(e => (e.ParentIndexNumber!.Value, e.IndexNumber!.Value)).ToDictionary(e => e.Key, e => e.First().Path)))
                .OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase)
        ];
    }

    /// <summary>
    /// Ob der Downloader eine Datei wiederfindet. Nur dann ergänzt er den Ton, sonst legt er daneben eine zweite an.
    /// Er sucht genau den Namen, den er heute vergeben würde, deshalb zählt auch die Großschreibung.
    /// </summary>
    /// <param name="path">Pfad der Datei.</param>
    /// <param name="series">Die Serie, so wie die Seite sie führt.</param>
    /// <param name="season">Staffel.</param>
    /// <param name="episode">Folge.</param>
    /// <returns>Ob Datei und Ordner passen.</returns>
    public static bool IsNamedByDownloader(string path, AwSeries series, int season, int episode)
    {
        var title = ForbiddenInNames().Replace(series.Title ?? string.Empty, string.Empty).Trim();
        var name = Path.GetFileName(path);
        if (title.Length == 0
            || (name != string.Create(CultureInfo.InvariantCulture, $"{title} S{season:00}E{episode:000}.mkv")
                && name != string.Create(CultureInfo.InvariantCulture, $"{title} S{season:00}E{episode:00}.mkv")))
        {
            return false;
        }

        // Was hinter dem Titel steht, bestimmt seine Vorlage. Stehen dort Jahr oder IMDb-Nummer, müssen es die der Seite sein
        string[] details = [series.ReleaseYear ?? string.Empty, series.Imdb ?? string.Empty];
        return (Path.GetDirectoryName(path) ?? string.Empty).Split('/', '\\')
            .Where(folder => folder.StartsWith(title, StringComparison.Ordinal))
            .Select(folder => details.Where(d => d.Length > 0).Aggregate(folder[title.Length..], (rest, d) => rest.Replace(d, string.Empty, StringComparison.Ordinal)))
            .Any(rest => !rest.Any(char.IsAsciiDigit));
    }

    [GeneratedRegex(@"[<>:""/\\|?*]")]
    private static partial Regex ForbiddenInNames();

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
