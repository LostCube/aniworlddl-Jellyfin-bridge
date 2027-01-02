using Jellyfin.Plugin.AniworldBridge.Clients;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>Titel und TMDB-Daten zu einer Anfrage, entweder die einer Serie oder die eines Films.</summary>
public record RequestDetails(string Title, SeerrTv? Show, SeerrTv? German, MovieDetails? Movie = null);

/// <summary>Was geladen werden soll: ganze Staffeln aus einer Anfrage oder einzelne Folgen, die in Jellyfin fehlen.</summary>
/// <param name="TmdbId">Nummer der Serie bei TMDB.</param>
/// <param name="Seasons">Angefragte Staffeln nach der Zählung von Seerr.</param>
/// <param name="IsPending">Ob die Anfrage noch nicht genehmigt ist.</param>
/// <param name="Gaps">Fehlende Folgen je Staffel nach der Zählung in Jellyfin, null bei einer Anfrage.</param>
/// <param name="IsMovie">Ob es ein Film ist.</param>
/// <param name="Is4k">Ob in 4K angefragt wurde.</param>
public record Order(
    int TmdbId, IReadOnlySet<int> Seasons, bool IsPending, IReadOnlyDictionary<int, List<int>>? Gaps = null, bool IsMovie = false, bool Is4k = false)
{
    public static Order From(SeerrRequest request) =>
        new(request.Media.TmdbId, (request.Seasons ?? []).Select(s => s.SeasonNumber).ToHashSet(), request.Status == SeerrRequest.Pending, null, request.IsMovie, request.Is4k);
}

/// <summary>Übersetzt eine einzelne Seerr-Anfrage in Downloads.</summary>
public class RequestForwarder(
    SeerrClient seerr, AniworldClient aniworld, SeriesFinder finder, LibraryLookup library, AudioFinisher finisher, MovieForwarder movies, ILogger<RequestForwarder> logger)
{
    // Danach muss sich jemand den Fehler im Downloader ansehen
    public const int MaxFailures = 3;

    /// <summary>Abstand, in dem offene Anfragen noch einmal geprüft werden.</summary>
    public static readonly TimeSpan CheckAgain = TimeSpan.FromHours(24);

    // Eine Synchronfassung kommt oft erst Monate später
    private static readonly TimeSpan CheckAudioAgain = TimeSpan.FromDays(7);

    /// <summary>
    /// Ob in einem Ordner nur Anime liegen. Ist er auch der Standard für SerienStream, liegt dort alles
    /// zusammen und der Ordner sagt nichts über eine Serie aus.
    /// </summary>
    /// <param name="path">Der Pfad im Downloader, null wenn die Serie noch fehlt.</param>
    /// <returns>Ob es ein reiner Anime-Ordner ist.</returns>
    public static bool IsAnimeFolder(AwPath? path) =>
        path is not null && path.IsDefaultFor(Source.AniWorld.Key) && !path.IsDefaultFor(Source.SerienStream.Key);

    /// <summary>Holt den Titel und die TMDB-Daten zu einer Anfrage.</summary>
    /// <param name="id">Nummer bei TMDB.</param>
    /// <param name="isSeries">Ob es eine Serie ist, sonst ein Film.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <returns>Die Angaben zur Anfrage.</returns>
    public async Task<RequestDetails> DescribeAsync(int id, bool isSeries, CancellationToken cancellationToken)
    {
        if (!isSeries)
        {
            var english = await seerr.GetMovieAsync(id, "en", cancellationToken).ConfigureAwait(false);
            var translated = await seerr.GetMovieAsync(id, "de", cancellationToken).ConfigureAwait(false);
            var name = ChooseTitle(id, english.Title, translated.Title);
            return new RequestDetails(name, null, null, new MovieDetails(
                id,
                name,
                // Die Filmseiten sind deutsch
                [.. new[] { translated.Title, english.Title, english.OriginalTitle }.OfType<string>().Where(Titles.HasLatin).Distinct()],
                Titles.Year(english.ReleaseDate),
                english.Runtime,
                english.ExternalIds?.ImdbId,
                english.IsAnime));
        }

        var show = await seerr.GetTvAsync(id, "en", cancellationToken).ConfigureAwait(false);
        var german = await seerr.GetTvAsync(id, "de", cancellationToken).ConfigureAwait(false);
        return new RequestDetails(ChooseTitle(id, show.Name, german.Name), show, german);
    }

    /// <summary>Bearbeitet eine Anfrage und liefert ihren neuen Stand.</summary>
    /// <param name="order">Was geladen werden soll.</param>
    /// <param name="details">Die Angaben aus <see cref="DescribeAsync"/>.</param>
    /// <param name="entry">Der bisherige Stand.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <returns>Der neue Stand.</returns>
    public async Task<ForwardEntry> ForwardAsync(Order order, RequestDetails details, ForwardEntry entry, CancellationToken cancellationToken)
    {
        if (details is not { Show: { } show, German: { } german })
        {
            return await movies.ForwardAsync(details.Movie!, order.Is4k, entry, cancellationToken).ConfigureAwait(false);
        }

        var owned = library.Find(order.TmdbId, show.ExternalIds?.ImdbId);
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
        var tmdb = (show.Seasons ?? []).Where(s => s.SeasonNumber > 0).Select(s => new SeasonSize(s.SeasonNumber, s.EpisodeCount)).ToList();
        var listed = await aniworld.GetSeasonsAsync(match.Url, cancellationToken).ConfigureAwait(false);
        if (listed.Count == 0)
        {
            // Eine Serie ganz ohne Staffeln gibt es nicht: Die Seite hat gerade etwas anderes ausgeliefert, also bald noch einmal
            throw new ServiceException(UserText.Of(TextKey.NoSeasons, source.Name));
        }

        var seasons = listed.Where(s => !s.AreMovies).ToList();
        var sizes = seasons.Select(s => new SeasonSize(s.SeasonNumber, s.EpisodeCount ?? 0)).ToList();
        Dictionary<(int Season, int Episode), string?>? files = null;
        if (entry.Audio is not null)
        {
            entry = finisher.Finish(entry);
            var audio = entry.Audio!;
            var codes = LibraryLookup.AudioCodes(audio.Language);

            // Maßgeblich ist, was in den Dateien steht. Jellyfin hat sie vielleicht noch nicht neu eingelesen
            var lacking = (library.FindWithoutAudio(codes).Find(s => s.TmdbId == order.TmdbId)?.Files ?? [])
                .Where(f => !MatroskaAudio.HasLanguage(f.Value, codes))
                .ToDictionary();
            if (lacking.Count > 0 && audio is { Confirmed: false, Sample: { } url } && audio.Files?.GetValueOrDefault(url) is { IsDone: true } sample)
            {
                var text = UserText.Of(sample.KeptDefault ? TextKey.AudioCheckKeptDefault : TextKey.AudioCheck, Path.GetFileNameWithoutExtension(sample.Path));
                return entry.With(ForwardState.Approval, text) with { NextAttempt = null };
            }

            // Geladen, aber nicht in dieser Datei. „Erneut“ darf es noch einmal versuchen
            if (!entry.Manual && audio.Files?.Any(f => !f.Value.IsDone && entry.HasLoaded(f.Key)) == true)
            {
                return entry.With(ForwardState.Error, UserText.Of(TextKey.AudioElsewhere)) with { NextAttempt = null };
            }

            if (lacking.Count == 0)
            {
                return entry.With(ForwardState.Done, UserText.Of(TextKey.AudioComplete)) with { NextAttempt = null };
            }

            var page = await aniworld.GetSeriesAsync(match.Url, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrEmpty(page.Title))
            {
                throw new ServiceException(UserText.Of(TextKey.NoSeasons, source.Name));
            }

            files = lacking.ToDictionary(f => f.Key, f => LibraryLookup.IsNamedByDownloader(f.Value, page, f.Key.Season, f.Key.Episode) ? f.Value : null);
            order = order with { Gaps = files.Keys.GroupBy(f => f.Season, f => f.Episode).ToDictionary(g => g.Key, g => g.ToList()) };
        }

        if (order.Gaps is { } gaps)
        {
            if (entry.Corrected)
            {
                entry = await StopOutdatedAsync(entry, url => IsSameSeries(url, match.Url), cancellationToken).ConfigureAwait(false);
            }

            var places = seasons.Where(s => gaps.ContainsKey(s.SeasonNumber))
                .ToDictionary(s => s, s => (Func<AwEpisode, bool>)(e => gaps[s.SeasonNumber].Contains(e.EpisodeNumber)));
            var around = new OwnedEpisodes(owned.Episodes, link?.Season is null ? SeasonMapper.Compare(tmdb, sizes) : null, true);
            return await QueueAsync(order, WithTarget(), found, places, 0, around, path?.Id, cancellationToken, files).ConfigureAwait(false);
        }

        var ranges = link?.Season is { } only
            ? [.. seasons.Where(s => s.SeasonNumber == only).Select(s => new SeasonRange(only, 1, int.MaxValue))]
            : SeasonMapper.Map(order.Seasons, tmdb, sizes);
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

        var wanted = ranges.GroupBy(r => r.Season).ToDictionary(
            g => seasons.Find(s => s.SeasonNumber == g.Key)!,
            g => (Func<AwEpisode, bool>)(e => g.Any(r => r.Contains(e.Index, seasons.Find(s => s.SeasonNumber == g.Key)!.EpisodeCount))));
        var expected = tmdb.Where(s => order.Seasons.Contains(s.Number)).Sum(s => s.Count);
        // Wer eine Staffel der Seite einträgt, legt damit auch fest, dass deren Nummern gelten
        var inLibrary = new OwnedEpisodes(owned.Episodes, link?.Season is null ? SeasonMapper.Compare(tmdb, sizes) : null);
        return await QueueAsync(order, WithTarget(), found, wanted, expected, inLibrary, path?.Id, cancellationToken).ConfigureAwait(false);

        ForwardEntry WithTarget() =>
            entry with { Target = path is null ? null : new LibraryTarget(order.TmdbId, show.ExternalIds?.ImdbId, path.Folder) };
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

    /// <summary>Der Titel in der eingestellten Sprache. Ohne Übersetzung liefert TMDB den Originaltitel, oft in japanischer Schrift.</summary>
    private static string ChooseTitle(int id, string? english, string? german)
    {
        string?[] names = UserTexts.Language == UserTexts.German ? [german, english] : [english, german];
        return names.OfType<string>().FirstOrDefault(Titles.HasLatin) ?? names[0] ?? $"TMDB {id}";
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

    // files: Dateien, denen nur die Tonspur fehlt. Ohne Pfad, wenn der Downloader sie unter ihrem Namen nicht wiederfände
    private async Task<ForwardEntry> QueueAsync(
        Order order,
        ForwardEntry entry,
        SeriesMatch found,
        Dictionary<AwSeason, Func<AwEpisode, bool>> wanted,
        int expected,
        OwnedEpisodes owned,
        int? pathId,
        CancellationToken cancellationToken,
        Dictionary<(int Season, int Episode), string?>? files = null)
    {
        var (source, match) = found;
        var config = Plugin.Instance!.Configuration;
        string[] languages = entry.Audio is not null ? [entry.Audio.Language] : [.. new[] { config.Language, config.FallbackLanguage }.Where(l => !string.IsNullOrEmpty(l)).Distinct()];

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
        var renamed = 0;
        UserText? conflict = null;
        var candidates = new List<(int Season, AwEpisode Episode)>();
        foreach (var (season, isWanted) in wanted)
        {
            var episodes = (await aniworld.GetEpisodesAsync(season.Url, cancellationToken).ConfigureAwait(false))
                .Where(isWanted)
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
                if (presence == Presence.Present && files is null)
                {
                    present.Add(episode.Index);
                }
                else if (active.Contains(episode.Url))
                {
                    // Auch wenn jemand anderes sie eingereiht hat: der Verlauf zeigt dann deren Fortschritt
                    jobs.Add(active[episode.Url].First());
                    sent.Add(episode.Index);
                }
                else if (files is not null && (!episode.Downloaded || files[(season.SeasonNumber, episode.EpisodeNumber)] is null))
                {
                    // Der Downloader fände diese Datei nicht wieder und legte daneben eine zweite an
                    renamed++;
                }
                else if (presence is Presence.Taken or Presence.Unclear)
                {
                    conflict ??= UserText.Of(presence == Presence.Taken ? TextKey.SeasonTaken : TextKey.SeasonUnclear, source.Name, season.SeasonNumber);
                }
                else if (files is null && !entry.Manual && present.Contains(episode.Index))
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
                    if (files is not null)
                    {
                        // Welche davon an der Reihe sind, zeigt sich nach der Schleife
                        candidates.Add((season.SeasonNumber, episode));
                        continue;
                    }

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

        if (files is not null && entry.Audio is { } audio)
        {
            // Dazu kommen Folgen, die die Seite gar nicht führt
            unavailable += files.Count - total;
            if (!audio.Confirmed)
            {
                // Erst eine einzige Probefolge. Wurde die letzte abgebrochen, kommt nicht am nächsten Tag von selbst eine andere
                candidates = jobs.Count == 0 && lost == 0 ? [.. candidates.Take(1)] : [];
            }

            var handed = (audio.Files ?? []).Where(f => !f.Value.IsDone).ToDictionary();
            foreach (var (number, episode) in candidates)
            {
                var season = progress[number];
                load[audio.Language].Add(episode.Url);
                handed[episode.Url] = new AudioFile(files[(number, episode.EpisodeNumber)]!);
                progress[number] = season with
                {
                    Present = [.. season.Present.Where(i => i != episode.Index)],
                    Sent = [.. season.Sent.Append(episode.Index).Distinct().Order()]
                };
            }

            if (candidates.Count > 0)
            {
                entry = entry with { Audio = audio with { Sample = audio.Confirmed ? audio.Sample : candidates[0].Episode.Url, Files = handed } };
            }
        }

        var count = load.Values.Sum(l => l.Count);
        if (order.IsPending && config.ApprovalLimit > 0 && count > config.ApprovalLimit)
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

        if (entry.Audio is not null)
        {
            var (state, text) = renamed > 0 ? (ForwardState.Error, UserText.Of(TextKey.AudioOtherNames, renamed))
                : unavailable > 0 ? (ForwardState.NotFound, UserText.Of(TextKey.AudioNotYet, unavailable, source.Name, entry.Audio.Language))
                : (ForwardState.Done, UserText.Of(TextKey.AudioComplete));
            return entry.With(state, text) with { NextAttempt = unavailable > 0 ? DateTime.UtcNow + CheckAudioAgain : null };
        }

        if (total == 0 && order.Gaps is { } gaps)
        {
            return entry.With(ForwardState.NotFound, UserText.Of(TextKey.EpisodesNotThere, gaps.Values.Sum(g => g.Count), source.Name)) with { NextAttempt = null };
        }

        if (unavailable == total)
        {
            return Later(entry, ForwardState.NotFound, UserText.Of(TextKey.NoLanguage));
        }

        return entry.MoreExpected
            ? Later(entry, ForwardState.Done, UserText.Of(TextKey.UpToDate))
            : entry.With(ForwardState.Done, UserText.Of(TextKey.Complete)) with { NextAttempt = null };
    }

    public static ForwardEntry Later(ForwardEntry entry, ForwardState state, UserText text) =>
        entry.With(state, text) with { NextAttempt = DateTime.UtcNow + CheckAgain };
}
