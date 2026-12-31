namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>Nach welcher Einteilung die Folgen in Jellyfin nummeriert sind.</summary>
public enum Numbering
{
    /// <summary>Lässt sich an den vorhandenen Folgen nicht erkennen.</summary>
    Unclear,

    /// <summary>Wie auf der Seite, von der geladen wird.</summary>
    Site,

    /// <summary>Wie bei Seerr, also nach TMDB oder TheTVDB.</summary>
    Tmdb
}

/// <summary>Ob es eine Folge in Jellyfin schon gibt.</summary>
public enum Presence
{
    Missing,
    Present,

    /// <summary>Unter ihrer Nummer liegt schon eine andere Folge.</summary>
    Taken,

    /// <summary>Vielleicht, das ist nicht sicher zu erkennen.</summary>
    Unclear
}

/// <summary>Lage einer Staffel in der durchgezählten Serie: nach Folge Start bis einschließlich End.</summary>
public sealed record SeasonSpan(int Number, int Start, int End)
{
    public int Count => End - Start;
}

/// <summary>
/// Stellt zwei Einteilungen derselben Serie gegenüber. Staffel 3 von Demon Slayer ist auf AniWorld zum
/// Beispiel das Schmiededorf, bei TMDB das Vergnügungsviertel. Beide haben 11 Folgen.
/// </summary>
/// <param name="tmdb">Einteilung bei Seerr.</param>
/// <param name="site">Einteilung der Seite.</param>
public sealed class SeasonNumbers(IReadOnlyList<SeasonSpan> tmdb, IReadOnlyList<SeasonSpan> site)
{
    /// <summary>Unter welcher Nummer Seerr eine Folge der Seite führt.</summary>
    /// <param name="season">Staffel auf der Seite.</param>
    /// <param name="index">Folge ab Staffelbeginn.</param>
    /// <returns>Staffel und Folge bei Seerr.</returns>
    public (int Season, int Episode) ToTmdb(int season, int index)
    {
        if (Find(site, season) is not { } own)
        {
            return (season, index);
        }

        // Die letzte Staffel ist nach oben offen, die Seite kann schon weiter sein
        var position = own.Start + index;
        var other = tmdb.FirstOrDefault(t => position > t.Start && position <= t.End) ?? tmdb[^1];
        return (other.Number, position - other.Start);
    }

    /// <summary>Erkennt an Zahl und Nummern der vorhandenen Folgen, nach welcher Einteilung sie gezählt sind.</summary>
    /// <param name="owned">Vorhandene Folgen als Paare aus Staffel und Folge.</param>
    /// <returns>Die Einteilung.</returns>
    public Numbering Detect(IEnumerable<(int Season, int Episode)> owned)
    {
        // Sicher ist es, wenn die Nummern nur in eine Einteilung passen, wahrscheinlich, wenn eine Staffel nur nach einer vollständig ist
        bool onlySite = false, onlyTmdb = false, fullSite = false, fullTmdb = false;
        foreach (var season in owned.Where(o => o.Season > 0).GroupBy(o => o.Season))
        {
            SeasonSpan? here = Find(site, season.Key), there = Find(tmdb, season.Key);
            int siteSize = here?.Count ?? 0, tmdbSize = there?.Count ?? 0;

            // Beginnt die Staffel an derselben Stelle und ist es die letzte, kann eine Seite bloß im Rückstand sein
            var isSameStart = here is not null && here.Start == there?.Start;
            var siteMayLag = isSameStart && here == site[^1];
            var tmdbMayLag = isSameStart && there == tmdb[^1];

            var count = season.Distinct().Count();
            var last = season.Max(o => o.Episode);
            onlySite |= last <= siteSize && last > tmdbSize && !tmdbMayLag;
            onlyTmdb |= last <= tmdbSize && last > siteSize && !siteMayLag;
            if (last <= siteSize && last <= tmdbSize && siteSize != tmdbSize)
            {
                fullSite |= count == siteSize && !siteMayLag;
                fullTmdb |= count == tmdbSize && !tmdbMayLag;
            }
        }

        return onlySite || onlyTmdb ? Decide(onlySite, onlyTmdb) : Decide(fullSite, fullTmdb);

        static Numbering Decide(bool site, bool tmdb) =>
            site == tmdb ? Numbering.Unclear : site ? Numbering.Site : Numbering.Tmdb;
    }

    private static SeasonSpan? Find(IReadOnlyList<SeasonSpan> seasons, int number) => seasons.FirstOrDefault(s => s.Number == number);
}

/// <summary>Beantwortet für einzelne Folgen der Seite, ob Jellyfin sie schon hat.</summary>
/// <param name="owned">Vorhandene Folgen als Paare aus Staffel und Folge.</param>
/// <param name="numbers">Vergleich der Einteilungen, null wenn die Nummern der Seite gelten sollen.</param>
/// <param name="fillsGap">Ob eine bestimmte Nummer gefüllt werden soll. Zählt Jellyfin anders als die Seite, steckt dort eine andere Folge dahinter.</param>
public sealed class OwnedEpisodes(IReadOnlySet<(int Season, int Episode)> owned, SeasonNumbers? numbers, bool fillsGap = false)
{
    private readonly Numbering _numbering = numbers?.Detect(owned) ?? Numbering.Site;

    /// <summary>Sucht eine Folge der Seite in Jellyfin.</summary>
    /// <param name="season">Staffel auf der Seite.</param>
    /// <param name="index">Folge ab Staffelbeginn.</param>
    /// <param name="number">Nummer im Dateinamen, manche Serien sind über alle Staffeln durchgezählt.</param>
    /// <param name="isOnDisk">Ob der Downloader eine Datei mit dieser Nummer findet.</param>
    /// <param name="wasSent">Ob das Plugin diese Folge selbst übergeben hat. Dann gehört die Nummer sicher zu ihr.</param>
    /// <returns>Ob es sie gibt.</returns>
    public Presence Find(int season, int index, int number, bool isOnDisk, bool wasSent)
    {
        var bySite = isOnDisk || owned.Contains((season, number));
        var other = numbers?.ToTmdb(season, index) ?? (season, index);
        if (_numbering == Numbering.Site || wasSent || number != index || other == (season, index))
        {
            return bySite ? Presence.Present : Presence.Missing;
        }

        if (fillsGap)
        {
            return Presence.Unclear;
        }

        var byTmdb = owned.Contains(other);
        return bySite == byTmdb ? (bySite ? Presence.Present : Presence.Missing)
            : _numbering == Numbering.Unclear ? Presence.Unclear
            : byTmdb ? Presence.Present : Presence.Taken;
    }
}
