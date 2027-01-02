using Jellyfin.Plugin.AniworldBridge.Clients;

namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>Eine Seite des Downloaders: ihr Schlüssel in der API und ihr Name für Meldungen.</summary>
public sealed record Source(string Key, string Name)
{
    public static readonly Source AniWorld = new("aniworld", "AniWorld");

    public static readonly Source SerienStream = new("sto", "SerienStream");

    public static readonly Source FilmPalast = new("filmpalast", "FilmPalast");

    public static readonly Source MegaKino = new("megakino", "MegaKino");

    public static readonly Source Filmo = new("filmo", "Filmo");

    /// <summary>Die Filmseiten in der Reihenfolge, in der gesucht wird.</summary>
    public static readonly IReadOnlyList<Source> Movies = [FilmPalast, MegaKino, Filmo];
}

/// <summary>Eine gefundene Serie und die Seite, auf der sie steht.</summary>
public sealed record SeriesMatch(Source Source, AwHit Series);

/// <summary>Findet zu einer Serie aus Seerr die passende Serie auf AniWorld oder SerienStream.</summary>
public class SeriesFinder(AniworldClient aniworld)
{
    // So viele Suchtreffer je Suchbegriff werden im Detail geprüft
    private const int MaxHitsPerSearch = 8;

    // Darunter lohnt es bei Serien, die wohl kein Anime sind, nicht, die IMDb-ID eines Treffers abzurufen
    private const double MinSimilarity = 0.5;

    /// <summary>
    /// Sucht immer zuerst auf AniWorld. SerienStream kommt nur für Serien infrage, die dort fehlen
    /// und kein Anime sind. Ist AniWorld gestört, bricht die Suche mit einem Fehler ab, statt auszuweichen.
    /// </summary>
    /// <param name="show">Angaben zur Serie auf Englisch.</param>
    /// <param name="german">Angaben zur Serie auf Deutsch.</param>
    /// <param name="isAnime">Ob die Serie sicher ein Anime ist.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <returns>Die Serie oder null.</returns>
    public async Task<SeriesMatch?> FindAsync(SeerrTv show, SeerrTv german, bool isAnime, CancellationToken cancellationToken)
    {
        var anime = await FindOnAsync(Source.AniWorld, show, german, !isAnime && !show.IsAnimated, cancellationToken).ConfigureAwait(false);
        if (anime is not null || isAnime)
        {
            return anime;
        }

        return await FindOnAsync(Source.SerienStream, show, german, false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sucht auf einer Seite.</summary>
    /// <param name="source">Die Seite.</param>
    /// <param name="show">Angaben zur Serie auf Englisch.</param>
    /// <param name="german">Angaben zur Serie auf Deutsch.</param>
    /// <param name="suspicious">Ob ein gleicher Titel allein nicht reicht: Realverfilmungen heißen oft genau wie der Anime.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <returns>Die Serie oder null.</returns>
    private async Task<SeriesMatch?> FindOnAsync(Source source, SeerrTv show, SeerrTv german, bool suspicious, CancellationToken cancellationToken)
    {
        // AniWorld führt fast alles unter dem englischen Titel, SerienStream oft unter dem deutschen
        string[] titles = [.. new[] { show.Name, german.Name, show.OriginalName }.OfType<string>().Where(Titles.HasLatin).Distinct()];
        var imdb = show.ExternalIds?.ImdbId;
        var year = Titles.Year(show.FirstAirDate);
        var seen = new HashSet<string>();
        ServiceException? unreadable = null;

        foreach (var term in Titles.SearchTerms(titles))
        {
            AwHit? sameTitle = null;
            var hits = (await aniworld.SearchAsync(source.Key, term, cancellationToken).ConfigureAwait(false))
                .Where(h => !seen.Contains(h.Url))
                .Select(h => (Hit: h, Similarity: Titles.Similarity(h.Title, titles)))
                .Where(h => !suspicious || h.Similarity >= MinSimilarity)
                .OrderByDescending(h => h.Similarity)
                .Take(MaxHitsPerSearch);
            foreach (var (hit, _) in hits)
            {
                seen.Add(hit.Url);
                AwSeries series;
                try
                {
                    series = await aniworld.GetSeriesAsync(hit.Url, cancellationToken).ConfigureAwait(false);
                }
                catch (ServiceException ex)
                {
                    // Eine defekte Seite soll die übrigen Treffer nicht verhindern
                    unreadable = ex;
                    continue;
                }

                var comparable = !string.IsNullOrEmpty(imdb) && !string.IsNullOrEmpty(series.Imdb);
                if (comparable && series.Imdb == imdb)
                {
                    return new SeriesMatch(source, hit);
                }

                // Sonst zählen gleicher Titel und gleiches Startjahr, solange die IMDb-ID bei einem Verdacht nicht widerspricht
                if (!(suspicious && comparable)
                    && Titles.IsSame(hit.Title, titles)
                    && year is not null
                    && Titles.Year(series.ReleaseYear) is { } found
                    && Math.Abs(found - year.Value) <= 1)
                {
                    sameTitle ??= hit;
                }
            }

            if (sameTitle is not null)
            {
                return new SeriesMatch(source, sameTitle);
            }
        }

        // Die nicht lesbare Seite könnte die richtige gewesen sein, also bald noch einmal versuchen
        return unreadable is null ? null : throw unreadable;
    }
}
