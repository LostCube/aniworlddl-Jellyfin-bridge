namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>Nummer und Folgenzahl einer Staffel.</summary>
public record SeasonSize(int Number, int Count);

/// <summary>Ausschnitt einer Staffel der Quelle: Folge From bis einschließlich To.</summary>
public record SeasonRange(int Season, int From, int To)
{
    /// <summary>
    /// Ob eine Folge dazugehört. Reicht der Ausschnitt bis ans Ende der Staffel, ist er nach oben offen: Fehlt
    /// der Quelle mittendrin eine Folge, hat die letzte eine höhere Nummer, als die Staffel Folgen zählt.
    /// </summary>
    /// <param name="index">Nummer der Folge ab Staffelbeginn.</param>
    /// <param name="count">Folgenzahl der ganzen Staffel, null wenn unbekannt.</param>
    /// <returns>Ob die Folge im Ausschnitt liegt.</returns>
    public bool Contains(int index, int? count) => index >= From && (index <= To || To >= count);
}

/// <summary>
/// Übersetzt Staffelnummern von Seerr (TMDB) in Staffeln der Quelle. Beide teilen Anime oft
/// verschieden ein: Staffel 2 von Black Clover ist auf AniWorld zum Beispiel Staffel 5.
/// </summary>
public static class SeasonMapper
{
    /// <summary>Sucht zu den angefragten Staffeln die passenden Folgen der Quelle.</summary>
    /// <param name="requested">Angefragte Staffelnummern aus Seerr.</param>
    /// <param name="tmdb">Reguläre Staffeln bei TMDB, ohne Specials.</param>
    /// <param name="site">Reguläre Staffeln der Quelle, ohne Filme.</param>
    /// <returns>
    /// Die passenden Ausschnitte. Leer, wenn es die Staffel dort noch nicht gibt. Null, wenn die
    /// Einteilungen nicht zusammenpassen und jede Wahl geraten wäre.
    /// </returns>
    public static List<SeasonRange>? Map(IReadOnlySet<int> requested, IEnumerable<SeasonSize> tmdb, IEnumerable<SeasonSize> site)
    {
        var theirs = Spans(tmdb);
        var ours = Spans(site);
        if (ours.Count == 0)
        {
            return [];
        }

        // Wer die ganze Serie will, bekommt alles, egal wie es eingeteilt ist
        if (theirs.Count > 0 && theirs.All(t => requested.Contains(t.Number)))
        {
            return [.. ours.Select(Whole)];
        }

        return Divides(theirs, ours) || Divides(ours, theirs)
            ? ByCounting(requested, theirs, ours)
            : ByNumber(requested, theirs, ours);
    }

    /// <summary>Stellt die Nummern beider Einteilungen gegenüber.</summary>
    /// <param name="tmdb">Reguläre Staffeln bei TMDB, ohne Specials.</param>
    /// <param name="site">Reguläre Staffeln der Quelle, ohne Filme.</param>
    /// <returns>Der Vergleich, oder null wenn die Folgenzahlen nicht zusammenpassen.</returns>
    public static SeasonNumbers? Compare(IEnumerable<SeasonSize> tmdb, IEnumerable<SeasonSize> site)
    {
        List<SeasonSpan> theirs = Spans(tmdb), ours = Spans(site);
        return Divides(theirs, ours) || Divides(ours, theirs) ? new SeasonNumbers(theirs, ours) : null;
    }

    /// <summary>Zählt die Folgen über alle Staffeln durch und schneidet den angefragten Bereich aus.</summary>
    private static List<SeasonRange> ByCounting(IReadOnlySet<int> requested, List<SeasonSpan> theirs, List<SeasonSpan> ours) =>
    [
        .. from t in theirs
           where requested.Contains(t.Number)
           // Die letzte TMDB-Staffel ist nach oben offen, die Quelle kann schon weiter sein
           let end = t == theirs[^1] ? int.MaxValue : t.End
           from o in ours
           let start = Math.Max(t.Start, o.Start)
           let stop = Math.Min(end, o.End)
           where start < stop
           select new SeasonRange(o.Number, start - o.Start + 1, stop - o.Start)
    ];

    /// <summary>Nimmt die gleiche Staffelnummer, aber nur solange die Längen bis dahin zusammenpassen.</summary>
    private static List<SeasonRange>? ByNumber(IReadOnlySet<int> requested, List<SeasonSpan> theirs, List<SeasonSpan> ours)
    {
        var ranges = new List<SeasonRange>();
        foreach (var season in requested.Order())
        {
            // Ist schon eine Staffel davor ganz anders lang, bedeutet auch diese Nummer etwas anderes
            if (theirs.Any(t => t.Number <= season && ours.Find(o => o.Number == t.Number) is { } o && IsDifferent(t, o)))
            {
                return null;
            }

            if (ours.Find(o => o.Number == season) is { } match)
            {
                ranges.Add(Whole(match));
            }
        }

        return ranges;

        // Zu kurz zählt nur, wenn die Quelle insgesamt feiner unterteilt. Sonst fehlen ihr bloß Folgen.
        bool IsDifferent(SeasonSpan t, SeasonSpan o) =>
            o.Count > (t.Count * 1.25) + 2 || (ours.Count > theirs.Count && o.Count < t.Count * 0.4);
    }

    /// <summary>
    /// Prüft, ob die feine Einteilung die grobe sauber unterteilt. Nur die letzte grobe Staffel
    /// darf an einer anderen Stelle enden, weil sie noch laufen kann.
    /// </summary>
    private static bool Divides(List<SeasonSpan> fine, List<SeasonSpan> coarse)
    {
        if (fine.Count == 0 || coarse.Count == 0)
        {
            return false;
        }

        var ends = fine.Select(f => f.End).ToHashSet();
        var last = coarse[^1];
        return coarse.SkipLast(1).All(c => ends.Contains(c.End))
            // Mindestens eine gemeinsame Grenze muss es geben, sonst wäre die Übereinstimmung Zufall
            && (coarse.Count > 1 || ends.Contains(last.End) || fine.Any(f => f.Start <= last.Start && last.End <= f.End));
    }

    private static SeasonRange Whole(SeasonSpan season) => new(season.Number, 1, season.Count);

    private static List<SeasonSpan> Spans(IEnumerable<SeasonSize> seasons)
    {
        var spans = new List<SeasonSpan>();
        foreach (var season in seasons.Where(s => s.Number > 0 && s.Count > 0).OrderBy(s => s.Number))
        {
            var start = spans.Count == 0 ? 0 : spans[^1].End;
            spans.Add(new SeasonSpan(season.Number, start, start + season.Count));
        }

        return spans;
    }
}
