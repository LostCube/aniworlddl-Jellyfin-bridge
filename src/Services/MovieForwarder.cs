using Jellyfin.Plugin.AniworldBridge.Clients;
using Jellyfin.Plugin.AniworldBridge.Configuration;
using MediaBrowser.Controller.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>Übersetzt eine Filmanfrage aus Seerr in einen Download, wenn kein Film in guter Qualität gewünscht ist.</summary>
public class MovieForwarder(AniworldClient aniworld, MovieFinder finder, LibraryLookup library, MovieFiles files, ILogger<MovieForwarder> logger)
{
    // So lange darf Jellyfin zum Einlesen brauchen
    private static readonly TimeSpan ArrivalTime = TimeSpan.FromHours(1);

    /// <summary>Wie lange nach einem Download nachgesehen wird, ob der Film in Jellyfin angekommen ist.</summary>
    /// <param name="entry">Der Eintrag. Einen fremden Auftrag liest Jellyfin von selbst ein, das dauert länger.</param>
    /// <returns>Die Pause.</returns>
    public static TimeSpan ArrivalPause(ForwardEntry entry) => entry.Movie?.Name is null ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(30);

    /// <summary>Der Ordner des Downloaders für Filme.</summary>
    /// <param name="paths">Alle Pfade des Downloaders.</param>
    /// <param name="source">Seite, von der der Film kommt.</param>
    /// <returns>Der Pfad, null wenn keiner für Filmseiten eingetragen ist.</returns>
    public static AwPath? FindFolder(IReadOnlyCollection<AwPath> paths, Source? source = null) =>
        paths.FirstOrDefault(p => source is not null && Source.Movies.Contains(source) && p.IsDefaultFor(source.Key))
            ?? Source.Movies.Select(s => paths.FirstOrDefault(p => p.IsDefaultFor(s.Key))).FirstOrDefault(p => p is not null);

    /// <summary>Ob eine Datei nach Laufzeit wirklich der gewünschte Film sein kann.</summary>
    /// <param name="minutes">Laufzeit der Datei.</param>
    /// <param name="expected">Laufzeit laut TMDB, null oder 0 wenn unbekannt.</param>
    /// <returns>Ob sie ungefähr passt. Andere Schnittfassungen sind erlaubt.</returns>
    public static bool IsPlausible(double minutes, int? expected) =>
        expected is not > 0 || Math.Abs(minutes - expected.Value) <= 15 || (minutes >= expected * 0.75 && minutes <= expected * 1.35);

    /// <summary>Bearbeitet eine Anfrage und liefert ihren neuen Stand.</summary>
    /// <param name="movie">Der Film.</param>
    /// <param name="is4k">Ob er in 4K angefragt ist.</param>
    /// <param name="entry">Der bisherige Stand.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <returns>Der neue Stand.</returns>
    public async Task<ForwardEntry> ForwardAsync(MovieDetails movie, bool is4k, ForwardEntry entry, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance!.Configuration;
        var job = entry.Movie ?? new MovieJob();
        var progress = entry.Seasons?.GetValueOrDefault(0, SeasonProgress.Empty) ?? SeasonProgress.Empty;
        var isLoaded = progress.Present.Count > 0;
        if (library.FindMovie(movie.TmdbId, movie.ImdbId) is { } item)
        {
            return Arrived(entry, item, movie, isLoaded);
        }

        if (isLoaded && job.Name is not null && entry.State == ForwardState.Done && !entry.Manual)
        {
            return await WaitForJellyfinAsync(entry, movie, cancellationToken).ConfigureAwait(false);
        }

        if (config.Movies == MovieMode.Off)
        {
            return entry.With(ForwardState.Ignored, UserText.Of(TextKey.MoviesIgnored)) with { NextAttempt = null };
        }

        if (is4k)
        {
            return entry.With(ForwardState.Ignored, UserText.Of(TextKey.Movie4K)) with { NextAttempt = null };
        }

        if (library.FindUnknownMovie(movie.Titles, movie.Year) is { } unknown)
        {
            return entry.With(ForwardState.Done, UserText.Of(TextKey.MoviePresent)) with { NextAttempt = null, Movie = job with { Name = null, Path = unknown.Path } };
        }

        if (job.Quality == MovieQuality.Good)
        {
            return entry.With(ForwardState.Ignored, UserText.Of(TextKey.MovieByHand)) with { NextAttempt = null };
        }

        var paths = await aniworld.GetPathsAsync(cancellationToken).ConfigureAwait(false);
        if (FindFolder(paths) is null)
        {
            return RequestForwarder.Later(entry, ForwardState.Error, UserText.Of(TextKey.MovieNoFolder));
        }

        // Auf AniWorld stehen Filme bei ihrer Serie. Wer so einen schon von Hand geladen hat, braucht keinen zweiten
        var special = movie.IsAnime ? await finder.FindOnAniWorldAsync(movie, cancellationToken).ConfigureAwait(false) : null;
        if (special is not null && library.FindSpecial(special.Page, special.Link.Number!.Value) is { } present)
        {
            return entry.With(ForwardState.Done, UserText.Of(TextKey.MovieSpecial, special.Page.Title ?? string.Empty)) with
            {
                NextAttempt = null, SeriesUrl = special.Link.Url, Movie = job with { Name = null, Path = present.Path }
            };
        }

        if (isLoaded && entry.State == ForwardState.Done && !entry.Manual && IsArriving(entry))
        {
            // Ein fremder Auftrag ist eben fertig geworden
            return Arriving(entry);
        }

        string[] languages = [.. new[] { config.Language, config.FallbackLanguage }.Where(l => !string.IsNullOrEmpty(l)).Distinct()];
        var failures = progress.Failed?.GetValueOrDefault(0) ?? 0;
        var known = entry.Manual || failures > 0 ? null : MovieLink.Parse(entry.SeriesUrl);
        var match = MovieLink.Parse(entry.Link) is { } link
            ? await finder.ReadAsync(link, null, cancellationToken).ConfigureAwait(false)
            : (known is null ? null : await finder.TryReadAsync(known, cancellationToken).ConfigureAwait(false))
                ?? Better(await finder.FindAsync(movie, languages, failures, cancellationToken).ConfigureAwait(false), special, languages);
        if (match is null)
        {
            return RequestForwarder.Later(entry, ForwardState.NotFound, UserText.Of(TextKey.NotFound));
        }

        if (entry.SeriesUrl != match.Link.Url && failures == 0)
        {
            progress = SeasonProgress.Empty;
        }

        entry = entry with { SeriesUrl = match.Link.Url, Seasons = new() { [0] = progress }, MoreExpected = false, Needed = null };
        var queue = (await aniworld.GetQueueAsync(cancellationToken).ConfigureAwait(false)).Items.FindAll(i => i.IsActive);
        if (entry.Corrected)
        {
            await StopWrongAsync(entry, queue, match.Link.Url, cancellationToken).ConfigureAwait(false);
        }

        var active = queue.Find(i => i.EpisodeUrls.Contains(match.Link.Url) || (special is not null && i.EpisodeUrls.Contains(special.Link.Url)));
        var language = languages.FirstOrDefault(match.Languages.Contains);
        if (active is null && language is null)
        {
            return RequestForwarder.Later(entry, ForwardState.NotFound, UserText.Of(TextKey.NoLanguage));
        }

        if (active is null && config.Movies == MovieMode.Ask && job.Quality is null)
        {
            // Erst jetzt, sonst fragte es auch nach Filmen, die der Downloader gar nicht hat
            return RequestForwarder.Later(entry, ForwardState.Choice, UserText.Of(TextKey.MovieChoice));
        }

        if (active is null && !entry.Manual && failures >= RequestForwarder.MaxFailures)
        {
            return RequestForwarder.Later(entry, ForwardState.Error, UserText.Of(TextKey.GaveUp, failures, RequestForwarder.MaxFailures));
        }

        if (active is null && !entry.Manual && failures == 0 && progress.Sent.Count > 0)
        {
            return RequestForwarder.Later(entry, ForwardState.Cancelled, UserText.Of(TextKey.Lost, 1));
        }

        entry = entry with { Seasons = new() { [0] = progress with { Present = [], Sent = [0], Failed = entry.Manual ? null : progress.Failed } } };
        if (active is not null && entry.OwnJobs?.Contains(active.Id) != true)
        {
            // Jemand hat ihn selbst eingereiht. Der Verlauf zeigt den Fortschritt, die Datei bleibt aber, wo und wie sie ist
            return RequestForwarder.Later(
                entry with { Jobs = [active.Id], OwnJobs = null, Target = null, Movie = job with { Name = null, Path = null } }, ForwardState.Sent, UserText.Of(TextKey.AlreadyQueued));
        }

        var folder = FindFolder(paths, match.Link.Source)!;
        entry = entry with
        {
            Target = new LibraryTarget(movie.TmdbId, movie.ImdbId, folder.Folder, true),
            Movie = job with
            {
                Name = Titles.FileName(movie.Title) + (movie.Year is { } year ? $" ({year})" : string.Empty),
                PageTitle = match.Page.Title,
                Sent = active is null ? DateTime.UtcNow : job.Sent,
                Path = null
            }
        };
        if (active is not null)
        {
            return RequestForwarder.Later(entry with { Jobs = [active.Id], OwnJobs = [active.Id] }, ForwardState.Sent, UserText.Of(TextKey.AlreadyQueued));
        }

        var queueId = await aniworld.DownloadAsync(
            new AwDownload(entry.Title, match.Link.SeriesUrl ?? match.Link.Url, [match.Link.Url], language!, config.Provider, folder.Id), cancellationToken).ConfigureAwait(false);
        logger.LogInformation("{Title}: Sent the movie from {Source} ({Language}) as job {QueueId}", entry.Title, match.Link.Source.Name, language, queueId);
        return RequestForwarder.Later(entry with { Jobs = [queueId], OwnJobs = [queueId] }, ForwardState.Sent, UserText.Of(TextKey.Sent, 1, language!));
    }

    /// <summary>Hält den eigenen Auftrag an, der nach einem neuen Link den falschen Film lädt.</summary>
    private async Task StopWrongAsync(ForwardEntry entry, IEnumerable<AwQueueItem> queue, string url, CancellationToken cancellationToken)
    {
        foreach (var job in queue.Where(i => entry.OwnJobs?.Contains(i.Id) == true && !i.EpisodeUrls.Contains(url)))
        {
            try
            {
                await aniworld.StopAsync(job.Id, cancellationToken).ConfigureAwait(false);
                logger.LogInformation("{Title}: Stopped job {QueueId} because the link was corrected", entry.Title, job.Id);
            }
            catch (ServiceException ex)
            {
                // Vielleicht ist er gerade von selbst fertig geworden
                logger.LogWarning(ex, "Could not stop job {QueueId}", job.Id);
            }
        }
    }

    /// <summary>Die Filmseiten haben Vorrang, denn dort stimmt der Dateiname. AniWorld hilft aus, wenn sie den Film nicht in der Sprache haben.</summary>
    private static MovieMatch? Better(MovieMatch? movie, MovieMatch? special, string[] languages) =>
        movie is not null && (special is null || languages.Any(movie.Languages.Contains) || !languages.Any(special.Languages.Contains)) ? movie : special;

    private static bool IsArriving(ForwardEntry entry) => DateTime.UtcNow - (entry.Finished ?? entry.Updated) < ArrivalTime;

    private static ForwardEntry Arriving(ForwardEntry entry) =>
        entry.With(ForwardState.Done, UserText.Of(TextKey.Loaded, 1)) with { NextAttempt = DateTime.UtcNow + ArrivalPause(entry) };

    private static ForwardEntry Arrived(ForwardEntry entry, BaseItem item, MovieDetails movie, bool isLoaded)
    {
        if (!isLoaded)
        {
            return entry.With(ForwardState.Done, UserText.Of(TextKey.MoviePresent)) with { NextAttempt = null };
        }

        if (item.RunTimeTicks is not { } ticks)
        {
            // Jellyfin hat die Datei noch nicht untersucht
            return IsArriving(entry) ? Arriving(entry) : entry.With(ForwardState.Done, UserText.Of(TextKey.MovieReady)) with { NextAttempt = null };
        }

        var minutes = TimeSpan.FromTicks(ticks).TotalMinutes;
        return IsPlausible(minutes, movie.Minutes)
            ? entry.With(ForwardState.Done, UserText.Of(TextKey.MovieReady)) with { NextAttempt = null }
            : entry.With(ForwardState.Error, UserText.Of(TextKey.MovieLooksWrong, Math.Round(minutes), movie.Minutes!.Value)) with { NextAttempt = null };
    }

    private async Task<ForwardEntry> WaitForJellyfinAsync(ForwardEntry entry, MovieDetails movie, CancellationToken cancellationToken)
    {
        if (entry.Movie?.Path is { } path)
        {
            await files.IdentifyAsync(path, movie, cancellationToken).ConfigureAwait(false);
        }

        return IsArriving(entry) ? Arriving(entry)
            : entry.With(ForwardState.Error, UserText.Of(TextKey.MovieNotInLibrary, entry.Target?.Folder ?? "?")) with { NextAttempt = null };
    }
}
