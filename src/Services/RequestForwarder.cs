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
            var movie = await seerr.GetMovieAsync(id, UserTexts.Language, cancellationToken).ConfigureAwait(false);
            return new RequestDetails(movie.Title ?? $"TMDB {id}", null, null);
        }

        var show = await seerr.GetTvAsync(id, "en", cancellationToken).ConfigureAwait(false);
        var german = await seerr.GetTvAsync(id, "de", cancellationToken).ConfigureAwait(false);
        // Ohne deutsche Übersetzung liefert TMDB den Originaltitel, oft in japanischer Schrift
        string?[] names = UserTexts.Language == UserTexts.German ? [german.Name, show.Name] : [show.Name, german.Name];
        var title = names.OfType<string>().FirstOrDefault(Titles.HasLatin) ?? names[0] ?? $"TMDB {id}";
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
            return entry.With(ForwardState.Ignored, UserText.Of(TextKey.MoviesIgnored)) with { NextAttempt = null };
        }

        var owned = library.Find(request.Media.TmdbId, show.ExternalIds?.ImdbId);
        var paths = await aniworld.GetPathsAsync(cancellationToken).ConfigureAwait(false);
        var home = owned.Folder is null ? null : paths.Find(p => p.IsFolder(owned.Folder));
        if (home is null && owned.Folder is not null)
        {
            return Later(entry, ForwardState.Error, UserText.Of(TextKey.WrongFolder, owned.Folder));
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
            return Later(entry, ForwardState.NotFound, UserText.Of(isAnime ? TextKey.AnimeNotFound : TextKey.NotFound));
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
            throw new ServiceException(UserText.Of(TextKey.NoSeasons, source.Name));
        }

        var seasons = listed.Where(s => !s.AreMovies).ToList();
        var sizes = seasons.Select(s => new SeasonSize(s.SeasonNumber, s.EpisodeCount ?? 0)).ToList();
        var ranges = link?.Season is { } only
            ? [.. seasons.Where(s => s.SeasonNumber == only).Select(s => new SeasonRange(only, 1, int.MaxValue))]
            : SeasonMapper.Map(requested, tmdb, sizes);
        if (ranges is not null && (entry.Corrected || !IsSameSeries(entry.SeriesUrl, match.Url)))
        {
            entry = await StopOutdatedAsync(
                entry, url => IsWanted(url, match.Url, ranges, sizes), cancellationToken).ConfigureAwait(false);
        }

        if (ranges is null)
        {
            return Later(entry, ForwardState.Error, UserText.Of(TextKey.SeasonsDiffer, source.Name));
        }

        if (ranges.Count == 0)
        {
            return Later(entry, ForwardState.NotFound, UserText.Of(TextKey.SeasonNotYet, source.Name));
        }

        var wanted = ranges.GroupBy(r => r.Season).ToDictionary(g => seasons.Find(s => s.SeasonNumber == g.Key)!, g => g.ToList());
        var expected = tmdb.Where(s => requested.Contains(s.Number)).Sum(s => s.Count);
        entry = entry with { Target = path is null ? null : new LibraryTarget(request.Media.TmdbId, show.ExternalIds?.ImdbId, path.Folder) };
        // Wer eine Staffel der Seite einträgt, legt damit auch fest, dass deren Nummern gelten
        var inLibrary = new OwnedEpisodes(owned.Episodes, link?.Season is null ? SeasonMapper.Compare(tmdb, sizes) : null);
        return await QueueAsync(request, entry, found, wanted, expected, inLibrary, path?.Id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Ob eine Folge zu dem gehört, was geladen werden soll.</summary>
    /// <param name="episodeUrl">Adresse der Folge.</param>
    /// <param name="seriesUrl">Adresse der gewünschten Serie.</param>
    /// <param name="ranges">Gewünschte Ausschnitte.</param>
    /// <param name="sizes">Folgenzahlen der Staffeln auf der Seite.</param>
    /// <returns>Ob sie dazugehört.</returns>
    public static bool IsWanted(string episodeUrl, string seriesUrl, IEnumerable<SeasonRange> ranges, IEnumerable<SeasonSize> sizes)
    {
        var key = EpisodeKey.Parse(episodeUrl);
        return IsSameSeries(episodeUrl, seriesUrl)
            && ranges.Any(r => r.Season == key.Season && r.Contains(key.Index, sizes.FirstOrDefault(s => s.Number == key.Season)?.Count));
    }

    // Dieselbe Seite hat mehrere Adressen, deshalb zählt nur, was SeriesLink daraus macht
    private static bool IsSameSeries(string? a, string? b) =>
        SeriesLink.Parse(a)?.Url is { } url && url.Equals(SeriesLink.Parse(b)?.Url, StringComparison.OrdinalIgnoreCase);

    /// <summary>Hält eigene Aufträge an, die nach einer neuen Zuordnung das Falsche laden.</summary>
    private async Task<ForwardEntry> StopOutdatedAsync(ForwardEntry entry, Predicate<string> isWanted, CancellationToken cancellationToken)
    {
        if (entry.OwnJobs is null)
        {
            return entry;
        }

        var stopped = new List<int>();
        var queue = await aniworld.GetQueueAsync(cancellationToken).ConfigureAwait(false);
        foreach (var job in queue.Items.Where(i => i.IsActive && entry.OwnJobs.Contains(i.Id) && !i.EpisodeUrls.TrueForAll(isWanted)))
        {
            try
            {
                await aniworld.StopAsync(job.Id, cancellationToken).ConfigureAwait(false);
                logger.LogInformation("{Title}: Stopped job {QueueId} because the assignment was corrected", entry.Title, job.Id);
                stopped.Add(job.Id);
            }
            catch (ServiceException ex)
            {
                // Vielleicht ist er gerade von selbst fertig geworden
                logger.LogWarning(ex, "Could not stop job {QueueId}", job.Id);
            }
        }

        return stopped.Count == 0 ? entry : entry with { Jobs = Without(entry.Jobs), OwnJobs = Without(entry.OwnJobs), CaptchaJob = null };

        List<int>? Without(List<int>? jobs) => jobs?.Except(stopped).ToList() is { Count: > 0 } rest ? rest : null;
    }

    private async Task<ForwardEntry> QueueAsync(
        SeerrRequest request,
        ForwardEntry entry,
        SeriesMatch found,
        Dictionary<AwSeason, List<SeasonRange>> wanted,
        int expected,
        OwnedEpisodes owned,
        int? pathId,
        CancellationToken cancellationToken)
    {
        var (source, match) = found;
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
        UserText? conflict = null;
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
                var presence = owned.Find(season.SeasonNumber, episode.Index, episode.EpisodeNumber, episode.Downloaded, before.Sent.Contains(episode.Index));
                if (presence == Presence.Present)
                {
                    present.Add(episode.Index);
                }
                else if (active.Contains(episode.Url))
                {
                    // Auch wenn jemand anderes sie eingereiht hat: der Verlauf zeigt dann deren Fortschritt
                    jobs.Add(active[episode.Url].First());
                    sent.Add(episode.Index);
                }
                else if (presence is Presence.Taken or Presence.Unclear)
                {
                    conflict ??= UserText.Of(presence == Presence.Taken ? TextKey.SeasonTaken : TextKey.SeasonUnclear, source.Name, season.SeasonNumber);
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

        if (conflict is not null)
        {
            // Lieber gar nichts laden als eine andere Staffel überschreiben oder etwas doppelt holen
            return Later(entry with { SeriesUrl = match.Url, Seasons = entry.SeriesUrl == match.Url ? entry.Seasons : null }, ForwardState.Error, conflict);
        }

        var count = load.Values.Sum(l => l.Count);
        if (request.Status == SeerrRequest.Pending && config.ApprovalLimit > 0 && count > config.ApprovalLimit)
        {
            return entry.With(ForwardState.Approval, UserText.Of(TextKey.TooMany, count, config.ApprovalLimit)) with { Needed = count, NextAttempt = null };
        }

        // „Erneut“ während des Ladens findet den eigenen Auftrag wieder. Er bleibt ein eigener, sonst dürfte ihn das Plugin nicht mehr anhalten
        var own = (entry.OwnJobs ?? []).Where(jobs.Contains).ToList();
        var sending = load.Where(l => l.Value.Count > 0).ToList();
        foreach (var (language, urls) in sending)
        {
            var queueId = await aniworld.DownloadAsync(
                new AwDownload(match.Title, match.Url, urls, language, config.Provider, pathId),
                cancellationToken).ConfigureAwait(false);
            logger.LogInformation("{Title}: Sent {Count} episodes ({Language}) as job {QueueId}", entry.Title, urls.Count, language, queueId);
            jobs.Add(queueId);
            own.Add(queueId);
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
        if (sending.Count > 0)
        {
            var detail = sending.Count == 1 ? sending[0].Key : string.Join(", ", sending.Select(l => $"{l.Key}: {l.Value.Count}"));
            return Later(entry, ForwardState.Sent, UserText.Of(pathId is null ? TextKey.SentWithoutFolder : TextKey.Sent, count, detail));
        }

        if (jobs.Count > 0)
        {
            return Later(entry, ForwardState.Sent, UserText.Of(TextKey.AlreadyQueued));
        }

        if (failed > 0)
        {
            return Later(entry, ForwardState.Error, UserText.Of(TextKey.GaveUp, failed, MaxFailures));
        }

        if (lost > 0)
        {
            return Later(entry, ForwardState.Cancelled, UserText.Of(TextKey.Lost, lost));
        }

        if (unavailable == total)
        {
            return Later(entry, ForwardState.NotFound, UserText.Of(TextKey.NoLanguage));
        }

        return entry.MoreExpected
            ? Later(entry, ForwardState.Done, UserText.Of(TextKey.UpToDate))
            : entry.With(ForwardState.Done, UserText.Of(TextKey.Complete)) with { NextAttempt = null };
    }

    private static ForwardEntry Later(ForwardEntry entry, ForwardState state, UserText text) =>
        entry.With(state, text) with { NextAttempt = DateTime.UtcNow + CheckAgain };
}
