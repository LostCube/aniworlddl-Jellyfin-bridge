using Jellyfin.Plugin.AniworldBridge.Clients;

namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>Fortschritt eines laufenden Downloads.</summary>
/// <param name="Percent">Prozent über alle Folgen, einschließlich der angefangenen.</param>
/// <param name="Loaded">Folgen, die schon da sind.</param>
public record DownloadProgress(int Percent, int Loaded);

/// <summary>Überträgt den Stand der Aufträge im Downloader in den Verlauf.</summary>
public static class DownloadTracker
{
    // Fehlgeschlagene Downloads liegen meist an einem Hoster, der einige Stunden später wieder geht
    private static readonly TimeSpan RetryFailed = TimeSpan.FromHours(6);

    /// <summary>Berechnet den Fortschritt einer Anfrage mit laufenden Aufträgen.</summary>
    /// <param name="entry">Der Stand der Anfrage.</param>
    /// <param name="queue">Die Warteschlange des Downloaders.</param>
    /// <returns>Der Fortschritt, null wenn keiner der Aufträge mehr da ist.</returns>
    public static DownloadProgress? GetProgress(ForwardEntry entry, AwQueue queue)
    {
        var jobs = queue.Items.Where(i => entry.Jobs?.Contains(i.Id) == true).ToList();
        var total = jobs.Sum(j => j.TotalEpisodes);
        if (total == 0)
        {
            return null;
        }

        var file = queue.FfmpegProgress is { Active: true } progress ? Math.Clamp(progress.Percent / 100, 0, 1) : 0;
        var done = jobs.Sum(j => j.IsActive ? j.CurrentEpisode + (j.Status == "running" ? file : 0) : j.TotalEpisodes);
        return new DownloadProgress((int)Math.Clamp(done / total * 100, 0, 100), jobs.Sum(j => j.EpisodeUrls.Take(j.CurrentEpisode).Except(j.FailedUrls).Count()));
    }

    /// <summary>Berechnet den neuen Stand einer Anfrage mit laufenden Aufträgen.</summary>
    /// <param name="entry">Der bisherige Stand.</param>
    /// <param name="queue">Alle Aufträge des Downloaders.</param>
    /// <param name="now">Aktuelle Zeit.</param>
    /// <returns>Der neue Stand, oder ein gleicher, wenn sich nichts geändert hat.</returns>
    public static ForwardEntry Update(ForwardEntry entry, IEnumerable<AwQueueItem> queue, DateTime now)
    {
        var jobs = queue.Where(i => entry.Jobs?.Contains(i.Id) == true).ToList();
        if (jobs.Count == 0)
        {
            // Verlauf im Downloader geleert: gleich nachsehen, was angekommen ist
            return entry with { Jobs = null, OwnJobs = null, CaptchaJob = null, NextAttempt = now };
        }

        var isMissingJob = jobs.Count < entry.Jobs!.Count;
        var total = jobs.Sum(j => j.TotalEpisodes);
        if (jobs.Any(j => j.IsActive))
        {
            var done = jobs.Sum(j => j.IsActive ? j.CurrentEpisode : j.TotalEpisodes);
            return jobs.Find(j => j.IsActive && !string.IsNullOrEmpty(j.CaptchaUrl)) is { } asking
                ? entry with { State = ForwardState.Captcha, Message = $"{Site(entry)} will wissen, ob ein Mensch davor sitzt. Bitte jetzt mit „Captcha lösen“ bestätigen.", CaptchaJob = asking.Id }
                : jobs.Any(j => j.Status == "running")
                    ? entry with { State = ForwardState.Downloading, Message = $"{done} von {total} Folgen fertig.", CaptchaJob = null }
                    : entry with { CaptchaJob = null };
        }

        // Von Hand abgebrochen heißt: nicht wieder anfangen, auch nicht mit den Folgen, die vorher gescheitert sind
        var finished = jobs.Where(j => j.Status != "cancelled").ToList();
        var captcha = finished.SelectMany(j => j.CaptchaUrls).ToHashSet();
        var failed = finished.SelectMany(j => j.FailedUrls).Except(captcha).ToHashSet();
        var loaded = jobs.SelectMany(j => j.LoadedUrls).ToList();
        entry = entry with { Jobs = null, OwnJobs = null, CaptchaJob = null, Seasons = Record(entry.Seasons ?? [], loaded, failed, captcha) };
        if (captcha.Count > 0)
        {
            return NeedsHuman(entry, captcha.Count, now + (failed.Count > 0 ? RetryFailed : RequestForwarder.CheckAgain));
        }

        if (failed.Count > 0)
        {
            return entry with { State = ForwardState.Error, Message = $"{failed.Count} von {total} Folgen fehlgeschlagen, Details stehen im Downloader.", NextAttempt = now + RetryFailed };
        }

        if (loaded.Count < total)
        {
            return entry with { State = ForwardState.Cancelled, Message = $"Im Downloader abgebrochen, {loaded.Count} von {total} Folgen sind da. „Erneut“ lädt den Rest." };
        }

        var message = total == 1 ? "1 Folge geladen." : $"{total} Folgen geladen.";
        if (isMissingJob)
        {
            // Ein weiterer Auftrag wurde aus der Warteschlange gelöscht: gleich nachsehen, was davon angekommen ist
            return entry with { State = ForwardState.Done, Message = message, NextAttempt = now };
        }

        return entry.MoreExpected
            ? entry with { State = ForwardState.Done, Message = message + " Neue kommen automatisch nach." }
            : entry with { State = ForwardState.Done, Message = message, NextAttempt = null };
    }

    /// <summary>Berechnet den Stand, nachdem Aufträge angehalten wurden, die an der Abfrage der Seite hängen.</summary>
    /// <param name="entry">Der bisherige Stand.</param>
    /// <param name="stopped">Die angehaltenen Aufträge, so wie sie vorher aussahen.</param>
    /// <param name="now">Aktuelle Zeit.</param>
    /// <returns>Der neue Stand.</returns>
    public static ForwardEntry Stopped(ForwardEntry entry, IEnumerable<AwQueueItem> stopped, DateTime now)
    {
        var jobs = stopped.Where(i => entry.Jobs?.Contains(i.Id) == true).ToList();
        var loaded = jobs.SelectMany(j => j.EpisodeUrls.Take(j.CurrentEpisode).Except(j.FailedUrls)).ToList();
        var open = jobs.SelectMany(j => j.EpisodeUrls).Except(loaded).ToHashSet();
        var others = (entry.Jobs ?? []).Except(jobs.Select(j => j.Id)).ToList();
        entry = entry with
        {
            Jobs = others.Count == 0 ? null : others,
            CaptchaJob = null,
            Seasons = Record(entry.Seasons ?? [], loaded, [], open),
            MoreExpected = true
        };
        return NeedsHuman(entry, open.Count, now + RequestForwarder.CheckAgain);
    }

    /// <summary>
    /// Ohne Mensch geht es nicht weiter. Einmal am Tag gibt es trotzdem einen neuen Versuch,
    /// denn die Seite fragt nicht immer.
    /// </summary>
    private static ForwardEntry NeedsHuman(ForwardEntry entry, int episodes, DateTime nextAttempt) => entry with
    {
        State = ForwardState.Captcha,
        Message = $"{Site(entry)} verlangt eine Bestätigung von Hand, {(episodes == 1 ? "1 Folge wartet" : $"{episodes} Folgen warten")} darauf. Klick auf „Captcha lösen“, wenn du gerade Zeit hast.",
        NextAttempt = nextAttempt
    };

    private static string Site(ForwardEntry entry) => SeriesLink.Parse(entry.SeriesUrl)?.Source.Name ?? "Die Seite";

    /// <summary>Hält je Staffel fest, was angekommen ist, was wie oft fehlgeschlagen ist und was noch einmal übergeben werden soll.</summary>
    private static Dictionary<int, SeasonProgress> Record(
        Dictionary<int, SeasonProgress> seasons, IEnumerable<string> loaded, IEnumerable<string> failed, IEnumerable<string> open)
    {
        var result = new Dictionary<int, SeasonProgress>(seasons);
        foreach (var group in loaded.Select(EpisodeKey.Parse).GroupBy(k => k.Season))
        {
            var season = result.GetValueOrDefault(group.Key, SeasonProgress.Empty);
            result[group.Key] = season with { Present = [.. season.Present.Union(group.Select(k => k.Index)).Order()] };
        }

        foreach (var group in failed.Select(EpisodeKey.Parse).GroupBy(k => k.Season))
        {
            var season = result.GetValueOrDefault(group.Key, SeasonProgress.Empty);
            var counts = new Dictionary<int, int>(season.Failed ?? []);
            foreach (var key in group)
            {
                counts[key.Index] = counts.GetValueOrDefault(key.Index) + 1;
            }

            result[group.Key] = season with { Failed = counts };
        }

        foreach (var group in open.Select(EpisodeKey.Parse).GroupBy(k => k.Season))
        {
            var season = result.GetValueOrDefault(group.Key, SeasonProgress.Empty);
            result[group.Key] = season with { Sent = [.. season.Sent.Except(group.Select(k => k.Index))] };
        }

        return result;
    }
}
