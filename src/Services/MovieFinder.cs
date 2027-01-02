using Jellyfin.Plugin.AniworldBridge.Clients;

namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>Ein Film, so wie Seerr ihn kennt.</summary>
/// <param name="TmdbId">Nummer bei TMDB.</param>
/// <param name="Title">Titel in der eingestellten Sprache.</param>
/// <param name="Titles">Alle Titel in lateinischer Schrift.</param>
/// <param name="Year">Erscheinungsjahr.</param>
/// <param name="Minutes">Laufzeit, null wenn unbekannt.</param>
/// <param name="ImdbId">Nummer bei IMDb.</param>
/// <param name="IsAnime">Ob es ein Anime ist.</param>
public record MovieDetails(int TmdbId, string Title, IReadOnlyList<string> Titles, int? Year, int? Minutes, string? ImdbId, bool IsAnime);

/// <summary>Ein gefundener Film.</summary>
/// <param name="Link">Seite und Adresse.</param>
/// <param name="Page">Angaben der Seite. Bei AniWorld sind es die der Serie, zu der er gehört.</param>
/// <param name="Languages">Sprachen, in denen es ihn gibt.</param>
public record MovieMatch(MovieLink Link, AwSeries Page, List<string> Languages);

/// <summary>Findet einen Film aus Seerr auf den Seiten des Downloaders.</summary>
/// <param name="aniworld">Zugriff auf den Downloader.</param>
public class MovieFinder(AniworldClient aniworld)
{
    private const int MaxTerms = 6;
    private const int MaxHits = 3;

    /// <summary>Sucht auf den Filmseiten. Es zählt die erste, die den Film in der bevorzugten Sprache hat.</summary>
    /// <param name="movie">Der Film.</param>
    /// <param name="languages">Gewünschte Sprachen, die liebste zuerst.</param>
    /// <param name="failures">Wie oft es schon gescheitert ist. Dann ist eine andere Seite dran, denn meist liegt es an toten Links.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <returns>Der Film, auch wenn es ihn nur in einer anderen Sprache gibt, oder null.</returns>
    public async Task<MovieMatch?> FindAsync(MovieDetails movie, IReadOnlyList<string> languages, int failures, CancellationToken cancellationToken)
    {
        var found = new List<MovieMatch>();
        foreach (var source in Source.Movies)
        {
            if (await FindOnAsync(source, movie, cancellationToken).ConfigureAwait(false) is { } match)
            {
                found.Add(match);
                if (failures == 0 && languages.Take(1).All(match.Languages.Contains))
                {
                    break;
                }
            }
        }

        return Choose(found, languages, failures);
    }

    /// <summary>Wählt unter den Treffern: zuerst nach der Sprache, und nach einem Fehlschlag reihum.</summary>
    /// <param name="found">Der Film auf verschiedenen Seiten.</param>
    /// <param name="languages">Gewünschte Sprachen, die liebste zuerst.</param>
    /// <param name="failures">Wie oft es schon gescheitert ist.</param>
    /// <returns>Die Wahl, null wenn es nichts zu wählen gibt.</returns>
    public static MovieMatch? Choose(IReadOnlyCollection<MovieMatch> found, IReadOnlyList<string> languages, int failures)
    {
        var best = found.GroupBy(m => languages.TakeWhile(l => !m.Languages.Contains(l)).Count()).MinBy(g => g.Key)?.ToList();
        return best?[failures % best.Count];
    }

    /// <summary>Sucht einen Anime-Film auf AniWorld. Er steht dort unter den Filmen einer Serie.</summary>
    /// <param name="movie">Der Film.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <returns>Der Film oder null.</returns>
    public async Task<MovieMatch?> FindOnAniWorldAsync(MovieDetails movie, CancellationToken cancellationToken)
    {
        var seen = new HashSet<string>();
        foreach (var term in Titles.SearchTerms(movie.Titles).Take(MaxTerms))
        {
            var series = (await aniworld.SearchAsync(Source.AniWorld.Key, term, cancellationToken).ConfigureAwait(false))
                .Where(h => seen.Add(h.Url) && Titles.IsPartOf(h.Title, movie.Titles))
                .OrderByDescending(h => Titles.Similarity(h.Title, movie.Titles))
                .Take(MaxHits);
            foreach (var hit in series)
            {
                var films = await TryAsync(() => aniworld.GetEpisodesAsync(hit.Url + "/filme", cancellationToken)).ConfigureAwait(false);

                // Die Seite nennt bei Filmen kein Jahr, deshalb gilt nur ein eindeutiger Titel
                if (films?.Where(f => IsFilm(f, hit.Title, movie.Titles)).ToList() is [var film] && MovieLink.Parse(film.Url) is { } link)
                {
                    return new MovieMatch(link, await aniworld.GetSeriesAsync(hit.Url, cancellationToken).ConfigureAwait(false), film.AvailableLanguages);
                }
            }
        }

        return null;
    }

    /// <summary>Liest einen Film, dessen Adresse schon feststeht.</summary>
    /// <param name="link">Die Adresse.</param>
    /// <param name="page">Die Angaben der Seite, falls schon gelesen.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <returns>Der Film, null wenn dort keiner ist.</returns>
    public async Task<MovieMatch?> ReadAsync(MovieLink link, AwSeries? page, CancellationToken cancellationToken)
    {
        page ??= await aniworld.GetSeriesAsync(link.SeriesUrl ?? link.Url, cancellationToken).ConfigureAwait(false);
        if (link.SeriesUrl is null && !(await aniworld.GetSeasonsAsync(link.Url, cancellationToken).ConfigureAwait(false)).Exists(s => s.AreMovies))
        {
            // Eine Serie kann genauso heißen wie ein Film
            return null;
        }

        var films = await aniworld.GetEpisodesAsync(link.SeriesUrl is null ? link.Url : link.SeriesUrl + "/filme", cancellationToken).ConfigureAwait(false);
        return films.Find(f => MovieLink.Parse(f.Url)?.Url == link.Url) is { } film ? new MovieMatch(link, page, film.AvailableLanguages) : null;
    }

    /// <summary>Wie <see cref="ReadAsync"/>, aber null, wenn die Seite nicht mehr geht.</summary>
    /// <param name="link">Die Adresse.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <returns>Der Film oder null.</returns>
    public Task<MovieMatch?> TryReadAsync(MovieLink link, CancellationToken cancellationToken) => TryAsync(() => ReadAsync(link, null, cancellationToken));

    private static bool IsFilm(AwEpisode film, string series, IReadOnlyList<string> titles) =>
        new[] { film.TitleDe, film.TitleEn }.Any(t => !string.IsNullOrEmpty(t) && (Titles.IsSameFilm(t, titles) || Titles.IsSameFilm($"{series} {t}", titles)));

    /// <summary>Eine defekte Seite soll die übrigen Treffer nicht verhindern. Ist dagegen der Downloader selbst nicht erreichbar, bricht die Suche ab.</summary>
    private static async Task<T?> TryAsync<T>(Func<Task<T>> read)
        where T : class?
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (ServiceException ex) when (ex.Text.Key == nameof(TextKey.HttpError))
        {
            return null;
        }
    }

    private async Task<MovieMatch?> FindOnAsync(Source source, MovieDetails movie, CancellationToken cancellationToken)
    {
        var seen = new HashSet<string>();
        foreach (var term in Titles.SearchTerms(movie.Titles).Take(MaxTerms))
        {
            var hits = await TryAsync(() => aniworld.SearchAsync(source.Key, term, cancellationToken)).ConfigureAwait(false) ?? [];
            var candidates = new List<(MovieLink Link, AwSeries Page, int Distance)>();
            foreach (var hit in hits.Where(h => seen.Add(h.Url) && Titles.IsSameFilm(h.Title, movie.Titles)).Take(MaxHits))
            {
                if (MovieLink.Parse(hit.Url) is { } link
                    && await TryAsync(() => aniworld.GetSeriesAsync(hit.Url, cancellationToken)).ConfigureAwait(false) is { } page
                    && Titles.Year(page.ReleaseYear) is { } year
                    && movie.Year is { } expected
                    // Ein Jahr Unterschied kommt zwischen Festival und Kinostart vor, dann muss aber der Titel genau stimmen
                    && Math.Abs(year - expected) is var distance
                    && distance <= (Titles.IsSame(hit.Title, movie.Titles) ? 1 : 0))
                {
                    candidates.Add((link, page, distance));
                }
            }

            foreach (var (link, page, _) in candidates.OrderBy(c => c.Distance))
            {
                if (await TryAsync(() => ReadAsync(link, page, cancellationToken)).ConfigureAwait(false) is { } match)
                {
                    return match;
                }
            }
        }

        return null;
    }
}
