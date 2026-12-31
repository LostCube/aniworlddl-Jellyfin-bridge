using Jellyfin.Plugin.AniworldBridge.Clients;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>Titel und TMDB-Daten zu einer Anfrage. Bei Filmen gibt es nur den Titel.</summary>
public record RequestDetails(string Title, SeerrTv? Show, SeerrTv? German);

/// <summary>Übersetzt eine einzelne Seerr-Anfrage in Downloads.</summary>
public class RequestForwarder(SeerrClient seerr, AniworldClient aniworld, SeriesFinder finder, LibraryLookup library, ILogger<RequestForwarder> logger)
{
    // Danach muss sich jemand den Fehler im Downloader ansehen
    private const int MaxFailures = 3;

    /// <summary>Abstand, in dem offene Anfragen noch einmal geprüft werden.</summary>
    public static readonly TimeSpan CheckAgain = TimeSpan.FromHours(24);

    /// <summary>
    /// Ob in einem Ordner nur Anime liegen. Ist er auch der Standard für SerienStream, liegt dort alles
    /// zusammen und der Ordner sagt nichts über eine Serie aus.
    /// </summary>
    /// <param name="path">Der Pfad im Downloader, null wenn die Serie noch fehlt.</param>
    /// <returns>Ob es ein reiner Anime-Ordner ist.</returns>
    public static bool IsAnimeFolder(AwPath? path) =>
        path is not null && path.IsDefaultFor(Source.AniWorld.Key) && !path.IsDefaultFor(Source.SerienStream.Key);

    /// <summary>Holt den Titel und die TMDB-Daten zu einer Anfrage.</summary>
    /// <param name="request">Die Anfrage aus Seerr.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <returns>Die Angaben zur Anfrage.</returns>
    public async Task<RequestDetails> DescribeAsync(SeerrRequest request, CancellationToken cancellationToken)
    {
        var id = request.Media.TmdbId;
        if (request.Type != "tv")
        {
            var movie = await seerr.GetMovieAsync(id, cancellationToken).ConfigureAwait(false);
            return new RequestDetails(movie.Title ?? $"TMDB {id}", null, null);
        }

        var show = await seerr.GetTvAsync(id, "en", cancellationToken).ConfigureAwait(false);
        var german = await seerr.GetTvAsync(id, "de", cancellationToken).ConfigureAwait(false);
        // Ohne deutsche Übersetzung liefert TMDB den Originaltitel, oft in japanischer Schrift
        var title = new[] { german.Name, show.Name }.OfType<string>().FirstOrDefault(Titles.HasLatin) ?? german.Name ?? $"TMDB {id}";
        return new RequestDetails(title, show, german);
    }

    /// <summary>Bearbeitet eine Anfrage und liefert ihren neuen Stand.</summary>
    /// <param name="request">Die Anfrage aus Seerr.</param>
    /// <param name="details">Die Angaben aus <see cref="DescribeAsync"/>.</param>
    /// <param name="entry">Der bisherige Stand.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <returns>Der neue Stand.</returns>
    public async Task<ForwardEntry> ForwardAsync(SeerrRequest request, RequestDetails details, ForwardEntry entry, CancellationToken cancellationToken)
    {
        if (details is not { Show: { } show, German: { } german })
        {
            return entry with { State = ForwardState.Ignored, Message = "Filme werden nicht weitergegeben.", NextAttempt = null };
        }

        var owned = library.Find(request.Media.TmdbId, show.ExternalIds?.ImdbId);
        var paths = await aniworld.GetPathsAsync(cancellationToken).ConfigureAwait(false);
        var home = owned.Folder is null ? null : paths.Find(p => p.IsFolder(owned.Folder));
        if (home is null && owned.Folder is not null)
        {
            return Later(entry, ForwardState.Error, $"Die Serie liegt in „{owned.Folder}“, aber der Downloader hat keinen Pfad mit diesem Namen. Damit nichts im falschen Ordner landet, wird nichts geladen.");
        }

        // Was im Anime-Ordner liegt, gilt als Anime, auch wenn TMDB es nicht so führt
        var isAnime = show.IsAnime || IsAnimeFolder(home);

        // Beim Nachsehen gilt die frühere Zuordnung weiter, nur „Erneut“ sucht neu
        var link = SeriesLink.Parse(entry.Link ?? (entry.Manual ? null : entry.SeriesUrl));
        var found = link is null
            ? await finder.FindAsync(show, german, isAnime, cancellationToken).ConfigureAwait(false)
            : new SeriesMatch(link.Source, new AwHit((await aniworld.GetSeriesAsync(link.Url, cancellationToken).ConfigureAwait(false)).Title ?? entry.Title, link.Url));
        if (found is null)
        {
            return Later(entry, ForwardState.NotFound, isAnime
                ? "Auf AniWorld nicht gefunden, und Anime werden nicht über SerienStream geladen. Mit „Link“ kannst du die Serie selbst zuordnen."
                : "Weder auf AniWorld noch auf SerienStream gefunden. Mit „Link“ kannst du die Serie selbst zuordnen.");
        }

        var (source, match) = found;
        // Ein Anime gehört auch dann in den Anime-Ordner, wenn der eingetragene Link zu SerienStream führt
        var path = home ?? paths.Find(p => p.IsDefaultFor(isAnime ? Source.AniWorld.Key : source.Key));
        var requested = (request.Seasons ?? []).Select(s => s.SeasonNumber).ToHashSet();
        var tmdb = (show.Seasons ?? []).Where(s => s.SeasonNumber > 0).Select(s => new SeasonSize(s.SeasonNumber, s.EpisodeCount)).ToList();
        var listed = await aniworld.GetSeasonsAsync(match.Url, cancellationToken).ConfigureAwait(false);
        if (listed.Count == 0)
        {
            // Eine Serie ganz ohne Staffeln gibt es nicht: Die Seite hat gerade etwas anderes ausgeliefert, also bald noch einmal
            throw new ServiceException($"{source.Name} zeigt gerade keine Staffeln an.");
        }

        var seasons = listed.Where(s => !s.AreMovies).ToList();
        var ranges = link?.Season is { } only
            ? [.. seasons.Where(s => s.SeasonNumber == only).Select(s => new SeasonRange(only, 1, int.MaxValue))]
            : SeasonMapper.Map(requested, tmdb, seasons.Select(s => new SeasonSize(s.SeasonNumber, s.EpisodeCount ?? 0)));
        if (ranges is null)
        {
            return Later(entry, ForwardState.Error, $"Seerr und {source.Name} teilen die Staffeln verschieden ein. Bitte trag mit „Link“ die richtige Staffel ein.");
        }

        if (ranges.Count == 0)
        {
            return Later(entry, ForwardState.NotFound, $"Die Staffel gibt es auf {source.Name} noch nicht.");
        }

        var wanted = ranges.GroupBy(r => r.Season).ToDictionary(g => seasons.Find(s => s.SeasonNumber == g.Key)!, g => g.ToList());
        var expected = tmdb.Where(s => requested.Contains(s.Number)).Sum(s => s.Count);
        entry = entry with { Target = path is null ? null : new LibraryTarget(request.Media.TmdbId, show.ExternalIds?.ImdbId, path.Folder) };
        return await QueueAsync(request, entry, match, wanted, expected, owned.Episodes, path?.Id, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ForwardEntry> QueueAsync(
        SeerrRequest request,
        ForwardEntry entry,
        AwHit match,
        Dictionary<AwSeason, List<SeasonRange>> wanted,
        int expected,
        HashSet<(int Season, int Episode)> owned,
        int? pathId,
        CancellationToken cancellationToken)
    {
        var config = Plugin.Instance!.Configuration;
        string[] languages = [.. new[] { config.Language, config.FallbackLanguage }.Where(l => !string.IsNullOrEmpty(l)).Distinct()];

        // Erst alles lesen, dann senden: bricht das Lesen ab, ist noch nichts halb eingereiht
        var active = (await aniworld.GetQueueAsync(cancellationToken).ConfigureAwait(false)).Items
            .Where(i => i.IsActive)
            .SelectMany(i => i.EpisodeUrls.Select(url => (Url: url, i.Id)))
            .ToLookup(e => e.Url, e => e.Id);
        var progress = entry.SeriesUrl == match.Url ? new Dictionary<int, SeasonProgress>(entry.Seasons ?? []) : [];
        var load = languages.ToDictionary(l => l, _ => new List<string>());
        var jobs = new HashSet<int>();
        var total = 0;
        var unavailable = 0;
        var failed = 0;
        var lost = 0;
        foreach (var (season, ranges) in wanted)
        {
            var episodes = (await aniworld.GetEpisodesAsync(season.Url, cancellationToken).ConfigureAwait(false))
                .Where(e => ranges.Any(r => r.Contains(e.Index, season.EpisodeCount)))
                .ToList();
            var before = progress.GetValueOrDefault(season.SeasonNumber, SeasonProgress.Empty);
            var present = new SortedSet<int>(before.Present);
            var sent = new SortedSet<int>(before.Sent);

            // Eine Sprache pro Staffel, damit nicht mittendrin zwischen Dub und Sub gewechselt wird
            var language = new[] { entry.Manual ? null : before.Language }.Concat(languages)
                .FirstOrDefault(l => l is not null && languages.Contains(l) && episodes.Any(e => e.AvailableLanguages.Contains(l)));

            total += episodes.Count;
            foreach (var episode in episodes)
            {
                var failures = before.Failed?.GetValueOrDefault(episode.Index) ?? 0;
                if (episode.Downloaded || owned.Contains((season.SeasonNumber, episode.EpisodeNumber)))
                {
                    present.Add(episode.Index);
                }
                else if (active.Contains(episode.Url))
                {
                    // Auch wenn jemand anderes sie eingereiht hat: der Verlauf zeigt dann deren Fortschritt
                    jobs.Add(active[episode.Url].First());
                    sent.Add(episode.Index);
                }
                else if (!entry.Manual && present.Contains(episode.Index))
                {
                    // War schon einmal da und wurde gelöscht: das soll so bleiben
                }
                else if (language is null || !episode.AvailableLanguages.Contains(language))
                {
                    unavailable++;
                }
                else if (!entry.Manual && failures >= MaxFailures)
                {
                    failed++;
                }
                else if (entry.Manual || failures > 0 || !sent.Contains(episode.Index))
                {
                    load[language].Add(episode.Url);
                    sent.Add(episode.Index);
                }
                else
                {
                    // Übergeben, aber weder da noch als Fehler bekannt: abgebrochen oder aus der Warteschlange entfernt
                    lost++;
                }
            }

            progress[season.SeasonNumber] = new SeasonProgress(language ?? before.Language, [.. present], [.. sent], entry.Manual ? null : before.Failed);
        }

        var count = load.Values.Sum(l => l.Count);
        if (request.Status == SeerrRequest.Pending && config.ApprovalLimit > 0 && count > config.ApprovalLimit)
        {
            return entry with
            {
                State = ForwardState.Approval,
                Message = $"{count} Folgen auf einmal, das sind mehr als {config.ApprovalLimit}. Nach deiner Genehmigung geht es los.",
                Needed = count,
                NextAttempt = null
            };
        }

        var parts = new List<string>();
        // „Erneut“ während des Ladens findet den eigenen Auftrag wieder. Er bleibt ein eigener, sonst dürfte ihn das Plugin nicht mehr anhalten
        var own = (entry.OwnJobs ?? []).Where(jobs.Contains).ToList();
        foreach (var (language, urls) in load.Where(l => l.Value.Count > 0))
        {
            var queueId = await aniworld.DownloadAsync(
                new AwDownload(match.Title, match.Url, urls, language, config.Provider, pathId),
                cancellationToken).ConfigureAwait(false);
            logger.LogInformation("{Title}: {Count} Folgen ({Language}) als Auftrag {QueueId} übergeben", entry.Title, urls.Count, language, queueId);
            jobs.Add(queueId);
            own.Add(queueId);
            parts.Add($"{urls.Count} {(urls.Count == 1 ? "Folge" : "Folgen")} ({language})");
        }

        entry = entry with
        {
            SeriesUrl = match.Url,
            Seasons = progress,
            Jobs = jobs.Count == 0 ? null : [.. jobs],
            OwnJobs = own.Count == 0 ? null : own,
            MoreExpected = unavailable > 0 || total < expected,
            Needed = null
        };
        if (parts.Count > 0)
        {
            var warning = pathId is null ? " Achtung: Im Downloader ist kein Standardordner eingetragen, die Dateien landen im allgemeinen Download-Ordner." : string.Empty;
            return Later(entry, ForwardState.Sent, string.Join(", ", parts) + " an den Downloader übergeben." + warning);
        }

        if (jobs.Count > 0)
        {
            return Later(entry, ForwardState.Sent, "Steht schon in der Warteschlange des Downloaders.");
        }

        if (failed > 0)
        {
            return Later(entry, ForwardState.Error, $"{failed} {(failed == 1 ? "Folge ließ" : "Folgen ließen")} sich {MaxFailures}-mal nicht laden. Bitte im Downloader nachsehen.");
        }

        if (lost > 0)
        {
            return Later(entry, ForwardState.Cancelled, $"{lost} {(lost == 1 ? "übergebene Folge ist" : "übergebene Folgen sind")} nicht angekommen, vermutlich abgebrochen. „Erneut“ lädt sie noch einmal.");
        }

        if (unavailable == total)
        {
            return Later(entry, ForwardState.NotFound, "Noch keine Folge in einer gewünschten Sprache verfügbar.");
        }

        return entry.MoreExpected
            ? Later(entry, ForwardState.Done, "Alle bisher verfügbaren Folgen sind da, neue kommen automatisch nach.")
            : entry with { State = ForwardState.Done, Message = "Vollständig vorhanden.", NextAttempt = null };
    }

    private static ForwardEntry Later(ForwardEntry entry, ForwardState state, string message) =>
        entry with { State = state, Message = message, NextAttempt = DateTime.UtcNow + CheckAgain };
}
