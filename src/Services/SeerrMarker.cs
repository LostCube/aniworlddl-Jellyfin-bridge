using System.Globalization;
using System.Text.Json;
using Jellyfin.Plugin.AniworldBridge.Clients;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>Ein fertiger Titel, der in Seerr noch abzuhaken ist.</summary>
/// <param name="TmdbId">Nummer bei TMDB, 0 solange nur die Adresse der Serie bekannt ist.</param>
/// <param name="ImdbId">Nummer bei IMDb.</param>
/// <param name="IsMovie">Ob es ein Film ist.</param>
/// <param name="Url">Adresse der Serie auf der Seite.</param>
/// <param name="Since">Seit wann er hier steht.</param>
/// <param name="Next">Wann das nächste Mal nachgesehen wird.</param>
/// <param name="Loaded">So viele Folgen müssen je Staffel der Seite erst in Jellyfin angekommen sein.</param>
/// <param name="Path">Wo ein Film liegt, den Jellyfin nicht unter seiner TMDB-Nummer führt.</param>
/// <param name="Watched">
/// Staffeln, die schon abgehakt sind, aber in Jellyfin unter dieser Nummer fehlen. Seerr hält sie deshalb jede Nacht
/// für gelöscht. Bei einem Film leer statt null.
/// </param>
/// <param name="Episodes">So viele Folgen hatte die Serie beim Abhaken.</param>
public record Mark(
    int TmdbId,
    string? ImdbId,
    bool IsMovie,
    string? Url,
    DateTime Since,
    DateTime Next,
    Dictionary<int, int>? Loaded = null,
    string? Path = null,
    List<int>? Watched = null,
    int Episodes = 0);

/// <summary>Alles, was sich <see cref="SeerrMarker"/> merkt.</summary>
/// <param name="Until">Bis zu diesem Zeitpunkt sind die fertigen Aufträge des Downloaders erfasst, so wie er ihn schreibt.</param>
/// <param name="Marks">Was noch abzuhaken oder im Auge zu behalten ist.</param>
public record MarkState(string Until, List<Mark> Marks);

/// <summary>
/// Hakt in Seerr ab, was der Downloader fertig geladen hat, auch von Hand gestartete Aufträge. Seerr schafft das allein nicht,
/// wenn es Staffeln anders zählt als AniWorld.
/// </summary>
public class SeerrMarker(SeerrClient seerr, AniworldClient aniworld, LibraryLookup library, RequestStore store, ILogger<SeerrMarker> logger)
{
    private static readonly TimeSpan CheckQueue = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan CheckWatched = TimeSpan.FromHours(1);
    private static readonly TimeSpan GiveUp = TimeSpan.FromDays(1);
    private MarkState? _state;
    private DateTime _nextQueueCheck;

    private static string FilePath => System.IO.Path.Combine(Plugin.Instance!.DataFolderPath, "seerr.json");

    /// <summary>Merkt einen Titel vor, der gerade fertig geworden ist.</summary>
    /// <param name="entry">Der Eintrag aus dem Verlauf.</param>
    public void Add(ForwardEntry entry)
    {
        if (Load() is { } state && FromEntry(entry, DateTime.UtcNow) is { } mark)
        {
            Save(state with { Marks = Merge(state.Marks, mark) });
        }
    }

    /// <summary>Hakt ab, was inzwischen in Jellyfin angekommen ist.</summary>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <returns>Die laufende Arbeit.</returns>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        if (Load() is not { } state)
        {
            // Beim ersten Mal kommt alles dran, was im Verlauf schon fertig ist. Nach und nach, denn jede Serie
            // kostet einige Abrufe auf der Seite, und AniWorld sperrt bei zu vielen auf einmal
            var marks = store.GetAll().Select(e => FromEntry(e, now)).OfType<Mark>().Aggregate(new List<Mark>(), Merge);
            state = new MarkState(Stamp(now), [.. marks.Select((m, i) => m with { Next = now.AddMinutes(i) })]);
            Save(state);
        }

        if (_nextQueueCheck <= now)
        {
            _nextQueueCheck = now + CheckQueue;
            var (until, finished) = FromQueue((await aniworld.GetQueueAsync(cancellationToken).ConfigureAwait(false)).Items, state.Until, now);
            if (until != state.Until)
            {
                state = new MarkState(until, finished.Aggregate(state.Marks, Merge));
                Save(state);
            }
        }

        if (state.Marks.Where(m => m.Next <= now).MinBy(m => m.Next) is { } mark)
        {
            Mark? rest;
            try
            {
                rest = mark.IsMovie
                    ? await MarkMovieAsync(mark, now, cancellationToken).ConfigureAwait(false)
                    : await MarkSeriesAsync(mark, now, cancellationToken).ConfigureAwait(false);
            }
            catch (ServiceException ex)
            {
                logger.LogWarning(ex, "Could not mark TMDB {TmdbId} in Seerr yet", mark.TmdbId);
                rest = WaitMore(mark, now);
            }

            Save(state with { Marks = [.. state.Marks.Where(m => m != mark), .. rest is null ? Array.Empty<Mark>() : [rest]] });
        }
    }

    /// <summary>Sucht in der Warteschlange nach Serien, die seit dem letzten Mal fertig geworden sind.</summary>
    /// <param name="jobs">Alle Aufträge.</param>
    /// <param name="until">Bis hierhin sind sie schon erfasst.</param>
    /// <param name="now">Aktuelle Zeit.</param>
    /// <returns>Der neue Stand und die Serien.</returns>
    public static (string Until, List<Mark> Marks) FromQueue(IEnumerable<AwQueueItem> jobs, string until, DateTime now)
    {
        var finished = jobs.Where(j => !j.IsActive && string.CompareOrdinal(j.CompletedAt, until) > 0).ToList();
        return (
            finished.Select(j => j.CompletedAt!).Append(until).Max(StringComparer.Ordinal)!,
            [
                .. finished
                    .Select(j => (Link: SeriesLink.Parse(j.SeriesUrl), Loaded: CountBySeason(j.LoadedUrls.Select(EpisodeKey.Parse).Where(k => k.Season > 0).Distinct())))
                    .Where(j => j.Link is not null && j.Loaded.Count > 0)
                    .Select(j => new Mark(0, null, false, j.Link!.Url, now, now, j.Loaded))
            ]);
    }

    /// <summary>Nimmt einen Titel auf. Steht er schon da, gilt der neue Stand.</summary>
    /// <param name="marks">Die bisherigen Titel.</param>
    /// <param name="mark">Der neue.</param>
    /// <returns>Die neue Liste.</returns>
    public static List<Mark> Merge(List<Mark> marks, Mark mark)
    {
        var same = marks.Find(m => m.IsMovie == mark.IsMovie && ((m.TmdbId > 0 && m.TmdbId == mark.TmdbId) || (m.Url is not null && m.Url == mark.Url)));
        return
        [
            .. marks.Where(m => m != same),
            mark with { TmdbId = mark.TmdbId > 0 ? mark.TmdbId : same?.TmdbId ?? 0, ImdbId = mark.ImdbId ?? same?.ImdbId, Url = mark.Url ?? same?.Url }
        ];
    }

    private static Mark? FromEntry(ForwardEntry entry, DateTime now)
    {
        var tmdbId = entry.TmdbId ?? entry.Target?.TmdbId ?? (entry.RequestId < 0 ? ForwardEntry.TmdbIdOf(entry.RequestId) : 0);
        if (entry.State != ForwardState.Done || entry.Audio is not null || Plugin.Instance?.Configuration.MarkInSeerr != true)
        {
            return null;
        }

        // Ein Film aus eigenem Auftrag bekommt in Jellyfin noch seine richtige Nummer, nur bei einem fremden zählt der Pfad
        var isOwn = entry.Movie?.Name is not null;
        return entry.Movie is not null ? (tmdbId > 0 ? new Mark(tmdbId, entry.Target?.ImdbId, true, null, now, now, Path: isOwn ? null : entry.Movie.Path) : null)
            : SeriesLink.Parse(entry.SeriesUrl) is { } link
                ? new Mark(tmdbId, entry.Target?.ImdbId, false, link.Url, now, now, (entry.Seasons ?? []).Where(s => s.Key > 0).ToDictionary(s => s.Key, s => s.Value.Present.Count))
                : null;
    }

    private static Dictionary<int, int> CountBySeason(IEnumerable<EpisodeKey> episodes) => episodes.GroupBy(k => k.Season).ToDictionary(g => g.Key, g => g.Count());

    private static string Stamp(DateTime time) => time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>Noch nicht so weit. Nach einem Tag ist Schluss, dann liegt es wohl in keiner Bibliothek.</summary>
    private static Mark? WaitMore(Mark mark, DateTime now) =>
        mark.Watched is not null ? mark with { Next = now + CheckWatched }
            : now - mark.Since > GiveUp ? null
            : mark with { Next = now + (now - mark.Since < TimeSpan.FromMinutes(10) ? TimeSpan.FromSeconds(20) : TimeSpan.FromMinutes(30)) };

    private async Task<Mark?> MarkMovieAsync(Mark mark, DateTime now, CancellationToken cancellationToken)
    {
        var isKnown = library.FindMovie(mark.TmdbId, mark.ImdbId) is not null;
        if (!isKnown && !File.Exists(mark.Path))
        {
            // War er schon abgehakt, wurde er inzwischen gelöscht
            return mark.Watched is null ? WaitMore(mark, now) : null;
        }

        var movie = await seerr.GetMovieAsync(mark.TmdbId, "en", cancellationToken).ConfigureAwait(false);
        if (movie.MediaInfo is not { } media)
        {
            return WaitMore(mark, now);
        }

        if (media.Status is not (SeerrMedia.Available or SeerrMedia.Blocklisted))
        {
            await seerr.MarkAvailableAsync(media.Id, [], cancellationToken).ConfigureAwait(false);
            logger.LogInformation("Seerr: {Title} is available", movie.Title);
        }

        return isKnown || media.Status == SeerrMedia.Blocklisted ? null : mark with { Watched = [], Next = now + CheckWatched };
    }

    private async Task<Mark?> MarkSeriesAsync(Mark mark, DateTime now, CancellationToken cancellationToken)
    {
        if (mark.TmdbId == 0)
        {
            // Ein von Hand gestarteter Auftrag nennt nur die Seite, die nennt die IMDb-Nummer, und Jellyfin kennt den Rest
            var imdb = mark.ImdbId ?? (await aniworld.GetSeriesAsync(mark.Url!, cancellationToken).ConfigureAwait(false)).Imdb;
            mark = mark with { ImdbId = imdb };
            var series = string.IsNullOrEmpty(imdb) ? null : library.FindSeries(0, imdb).Find(s => s.GetProviderId(MetadataProvider.Tmdb) is not null);
            if (!int.TryParse(series?.GetProviderId(MetadataProvider.Tmdb), NumberStyles.None, CultureInfo.InvariantCulture, out var tmdbId))
            {
                return WaitMore(mark, now);
            }

            mark = mark with { TmdbId = tmdbId };
        }

        var owned = library.Find(mark.TmdbId, mark.ImdbId).Episodes;
        if (mark.Loaded?.Any(l => owned.Count(o => o.Season == l.Key) < l.Value) == true)
        {
            return WaitMore(mark, now);
        }

        var show = await seerr.GetTvAsync(mark.TmdbId, "en", cancellationToken).ConfigureAwait(false);
        if (show.MediaInfo is not { } media)
        {
            return WaitMore(mark, now);
        }

        var open = show.Aired.Where(s => s.Count > 0 && !media.HasSeason(s.Number)).Select(s => s.Number).ToList();
        if (media.Status == SeerrMedia.Blocklisted || (open.Count == 0 && mark.Watched is null))
        {
            return null;
        }

        // Solange nichts gelöscht wurde, reicht das Ergebnis vom letzten Mal
        var count = owned.Count(o => o.Season > 0);
        var covered = mark.Watched is { } watched && count >= mark.Episodes
            ? watched
            : SeasonMapper.Covered(owned, show.Aired, (await aniworld.GetSeasonsAsync(mark.Url!, cancellationToken).ConfigureAwait(false))
                .Where(s => !s.AreMovies).Select(s => new SeasonSize(s.SeasonNumber, s.EpisodeCount ?? 0)));
        var ready = covered.Where(open.Contains).ToList();
        if (ready.Count > 0)
        {
            await seerr.MarkAvailableAsync(media.Id, ready, cancellationToken).ConfigureAwait(false);

            // Das setzt auch die ganze Serie auf „verfügbar“. Fehlt noch eine Staffel, könnte sie dann niemand mehr anfragen
            var isWhole = (show.Seasons ?? []).TrueForAll(s => s.SeasonNumber <= 0 || s.EpisodeCount == 0 || ready.Contains(s.SeasonNumber) || media.HasSeason(s.SeasonNumber));
            if (!isWhole && media.Status != SeerrMedia.Available)
            {
                await seerr.MarkPartialAsync(media.Id, cancellationToken).ConfigureAwait(false);
            }

            logger.LogInformation("Seerr: {Title}, seasons {Seasons} are available", show.Name, string.Join(", ", ready));
        }

        var unknown = covered.Where(n => !owned.Any(o => o.Season == n)).ToList();
        return unknown.Count == 0 ? null : mark with { Watched = unknown, Episodes = count, Loaded = null, Next = now + CheckWatched };
    }

    private MarkState? Load()
    {
        if (_state is null && File.Exists(FilePath))
        {
            try
            {
                _state = JsonSerializer.Deserialize<MarkState>(File.ReadAllText(FilePath));
            }
            catch (JsonException)
            {
                // Nach einem Absturz beschädigt: dann wie beim ersten Mal
            }
        }

        return _state;
    }

    private void Save(MarkState state)
    {
        _state = state;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state));
        File.Move(temp, FilePath, true);
    }
}
