using Jellyfin.Plugin.AniworldBridge.Clients;
using Jellyfin.Plugin.AniworldBridge.Configuration;
using MediaBrowser.Model.Plugins;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>Fragt Seerr regelmäßig nach offenen Anfragen, gibt sie weiter und verfolgt die Downloads.</summary>
public class SyncService(
    SeerrClient seerr, AniworldClient aniworld, RequestForwarder forwarder, RequestStore store, LibraryRefresher refresher, AudioFinisher finisher, ILogger<SyncService> logger) : BackgroundService
{
    // Für eine Abfrage der Seite sind nur zwei Minuten Zeit, deshalb zählt bei laufenden Aufträgen jede Sekunde
    private const int SecondsWhileLoading = 10;
    private const int SecondsAfterError = 60;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private Exception? _lastError;

    /// <summary>Gets die letzte Störung in der eingestellten Sprache, null wenn alles läuft.</summary>
    public string? LastError => _lastError is { } error ? UserTexts.Explain(error) : null;

    /// <summary>Gets den Zeitpunkt des letzten erfolgreichen Abrufs.</summary>
    public DateTime? LastSync { get; private set; }

    /// <summary>Gets den Fortschritt laufender Downloads je Anfrage.</summary>
    public IReadOnlyDictionary<int, DownloadProgress> Progress { get; private set; } = new Dictionary<int, DownloadProgress>();

    public void Wake()
    {
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // Ein Durchlauf ist schon angefordert
        }
    }

    /// <summary>Nimmt sich eine Anfrage sofort noch einmal vor.</summary>
    /// <param name="requestId">Nummer der Anfrage in Seerr.</param>
    /// <param name="change">Was sich dabei am Stand ändert.</param>
    /// <returns>Ob es die Anfrage gibt.</returns>
    public bool Restart(int requestId, Func<ForwardEntry, ForwardEntry> change)
    {
        if (store.Get(requestId) is not { } entry)
        {
            return false;
        }

        store.Save(change(entry).With(ForwardState.Waiting, UserText.Of(TextKey.Retrying)) with { NextAttempt = DateTime.UtcNow, Attempts = 0 });
        Wake();
        return true;
    }

    /// <summary>Nimmt fehlende Folgen einer Serie auf, als hätte sie jemand angefragt.</summary>
    /// <param name="gap">Die Serie und was fehlt.</param>
    /// <param name="userId">Wer darum gebeten hat.</param>
    /// <returns>Ob es geklappt hat. Vor dem ersten Durchlauf geht es nicht, sonst gälte der Altbestand als neu.</returns>
    public bool Fill(SeriesGap gap, Guid userId) => Add(gap.TmdbId, gap.Title, gap.Seasons, null, userId);

    /// <summary>Lädt für vorhandene Folgen eine Tonspur nach.</summary>
    /// <param name="series">Die Serie und ihre Dateien.</param>
    /// <param name="language">Sprache, wie der Downloader sie nennt.</param>
    /// <param name="userId">Wer darum gebeten hat.</param>
    /// <returns>Ob es geklappt hat.</returns>
    public bool AddAudio(SeriesAudio series, string language, Guid userId)
    {
        var known = store.Get(ForwardEntry.IdFor(series.TmdbId, true));
        if (known?.IsOpenFor(language) == true)
        {
            // Sonst käme eine zweite Probe
            return true;
        }

        // Wer die Probe einer Serie schon genehmigt hat, braucht keine neue
        var audio = new AudioJob(language, known?.Audio is { Confirmed: true } before && before.Language == language);
        return Add(series.TmdbId, series.Title, series.Files.Keys.GroupBy(f => f.Season, f => f.Episode).ToDictionary(g => g.Key, g => g.Order().ToList()), audio, userId);
    }

    private bool Add(int tmdbId, string title, Dictionary<int, List<int>> seasons, AudioJob? audio, Guid userId)
    {
        if (store.IsNew)
        {
            return false;
        }

        // Dieselbe Serie behält ihren Eintrag, samt Link und laufendem Auftrag
        var id = ForwardEntry.IdFor(tmdbId, audio is not null);
        var entry = store.Get(id) ?? new ForwardEntry(id, DateTime.UtcNow, title, null, ForwardState.Waiting, string.Empty, DateTime.UtcNow);
        store.Save(entry.With(ForwardState.Waiting, UserText.Of(TextKey.Working)) with
        {
            Created = DateTime.UtcNow, Updated = DateTime.UtcNow, NextAttempt = DateTime.UtcNow, Attempts = 0, Manual = true, UserId = userId, Gaps = seasons, Audio = audio,
            Seasons = audio is null ? entry.Seasons : null
        });
        Wake();
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Der Host wartet sonst mit dem Start, bis hier zum ersten Mal gewartet wird
        await Task.Yield();
        Plugin.Instance!.ConfigurationChanged += OnConfigurationChanged;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                // Kein Fehler darf hier nach außen dringen: .NET beendet sonst den ganzen Server
                var seconds = SecondsAfterError;
                try
                {
                    var config = Plugin.Instance.Configuration;
                    if (config.Enabled && config.IsComplete)
                    {
                        await RunOnceAsync(config, stoppingToken).ConfigureAwait(false);
                    }

                    seconds = store.GetAll().Exists(e => e.Jobs is not null) ? SecondsWhileLoading : Math.Clamp(config.PollSeconds, 10, 3600);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    Report(ex);
                }

                await _wake.WaitAsync(TimeSpan.FromSeconds(seconds), stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Jellyfin wird beendet
        }
        finally
        {
            Plugin.Instance.ConfigurationChanged -= OnConfigurationChanged;
        }
    }

    private static ForwardEntry NewEntry(SeerrRequest request) => new(
        request.Id,
        request.CreatedAt,
        $"TMDB {request.Media.TmdbId}",
        request.RequestedBy?.DisplayName,
        ForwardState.Waiting,
        string.Empty,
        DateTime.UtcNow,
        UserId: request.RequestedBy?.JellyfinUser);

    /// <summary>Ob eine Anfrage jetzt an der Reihe ist.</summary>
    private static bool IsDue(ForwardEntry entry, bool pending, PluginConfiguration config)
    {
        if (entry.State == ForwardState.Approval)
        {
            // Genehmigt, oder die Einstellungen verlangen keine Genehmigung mehr
            return !pending || (!config.WaitForApproval && (config.ApprovalLimit <= 0 || !(entry.Needed > config.ApprovalLimit)));
        }

        // Solange noch Aufträge laufen, gibt es nichts nachzusehen
        return entry.NextAttempt <= DateTime.UtcNow && (entry.Jobs is null || entry.Manual);
    }

    private void OnConfigurationChanged(object? sender, BasePluginConfiguration configuration) => Wake();

    private async Task RunOnceAsync(PluginConfiguration config, CancellationToken cancellationToken)
    {
        try
        {
            await TrackDownloadsAsync(cancellationToken).ConfigureAwait(false);
            var requests = await seerr.GetOpenRequestsAsync(cancellationToken).ConfigureAwait(false);
            if (store.IsNew)
            {
                await RememberExistingAsync(requests, cancellationToken).ConfigureAwait(false);
            }

            CloseFinished(requests);
            foreach (var request in requests)
            {
                var entry = store.Get(request.Id);
                if (entry is null || entry.Created != request.CreatedAt)
                {
                    entry = NewEntry(request) with { NextAttempt = DateTime.UtcNow };
                }
                else if (entry.UserId is null && request.RequestedBy?.JellyfinUser is { } user)
                {
                    // Einträge aus älteren Fassungen kennen nur den Namen
                    entry = entry with { UserId = user };
                    store.Save(entry);
                }

                var pending = request.Status == SeerrRequest.Pending;
                if (!IsDue(entry, pending, config))
                {
                    continue;
                }

                if (pending && config.WaitForApproval)
                {
                    if (entry.State == ForwardState.Waiting)
                    {
                        store.Save(entry.With(ForwardState.Approval, UserText.Of(TextKey.WaitsForApproval)) with { Needed = null, NextAttempt = null, Updated = DateTime.UtcNow });
                    }

                    continue;
                }

                entry = await ProcessAsync(entry, request.Media.TmdbId, request.Type == "tv", Order.From(request), cancellationToken).ConfigureAwait(false);
                if (entry.Attempts > 0)
                {
                    // Ein Dienst ist gestört oder bremst: Pause bis zum nächsten Durchlauf statt weiter anzufragen
                    break;
                }

                if (pending && config.ApproveInSeerr && entry.State is ForwardState.Sent or ForwardState.Done)
                {
                    await ApproveAsync(request, cancellationToken).ConfigureAwait(false);
                }
            }

            foreach (var entry in store.GetAll().Where(e => e.Gaps is not null && e.State != ForwardState.Approval && IsDue(e, false, config)))
            {
                var tmdbId = ForwardEntry.TmdbIdOf(entry.RequestId);
                var result = await ProcessAsync(entry, tmdbId, true, new Order(tmdbId, new HashSet<int>(), false, entry.Gaps), cancellationToken).ConfigureAwait(false);
                if (result.Attempts > 0)
                {
                    break;
                }
            }

            _lastError = null;
            LastSync = DateTime.UtcNow;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            Report(ex);
        }
    }

    private void Report(Exception ex)
    {
        // Dieselbe Störung nur einmal melden, nicht alle 30 Sekunden
        if (_lastError?.Message != ex.Message)
        {
            logger.LogError(ex, "Sync failed");
        }

        _lastError = ex;
    }

    /// <summary>Beim allerersten Durchlauf soll nicht der ganze Altbestand heruntergeladen werden.</summary>
    private async Task RememberExistingAsync(List<SeerrRequest> requests, CancellationToken cancellationToken)
    {
        var existing = new List<ForwardEntry>();
        foreach (var request in requests)
        {
            var entry = NewEntry(request).With(ForwardState.Ignored, UserText.Of(TextKey.BeforeSetup));
            try
            {
                entry = entry with { Title = (await forwarder.DescribeAsync(request.Media.TmdbId, request.Type == "tv", cancellationToken).ConfigureAwait(false)).Title };
            }
            catch (ServiceException)
            {
                // Dann bleibt es bei der TMDB-Nummer, ein fehlender Titel soll die Einrichtung nicht aufhalten
            }

            existing.Add(entry);
        }

        store.Save(existing);
    }

    /// <summary>Holt den Stand laufender Downloads in den Verlauf.</summary>
    private async Task TrackDownloadsAsync(CancellationToken cancellationToken)
    {
        var tracked = store.GetAll().Where(e => e.Jobs is not null).ToList();
        if (tracked.Count == 0)
        {
            Progress = new Dictionary<int, DownloadProgress>();
            return;
        }

        var queue = await aniworld.GetQueueAsync(cancellationToken).ConfigureAwait(false);
        var progress = tracked.ToDictionary(e => e.RequestId, e => DownloadTracker.GetProgress(e, queue));
        Progress = progress.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value!);
        var stopped = new List<AwQueueItem>();
        foreach (var job in queue.Items.Where(i => i.IsStuckOnCaptcha && tracked.Any(e => e.OwnJobs?.Contains(i.Id) == true)))
        {
            try
            {
                await aniworld.StopAsync(job.Id, cancellationToken).ConfigureAwait(false);
                logger.LogWarning("Stopped job {QueueId} because nobody answers the captcha", job.Id);
                stopped.Add(job);
            }
            catch (ServiceException ex)
            {
                // Vielleicht ist er gerade von selbst fertig geworden, der nächste Durchlauf sieht es
                logger.LogWarning(ex, "Could not stop job {QueueId}", job.Id);
            }
        }

        foreach (var entry in tracked)
        {
            var updated = stopped.Exists(j => entry.Jobs!.Contains(j.Id))
                ? DownloadTracker.Stopped(entry, stopped, DateTime.UtcNow)
                : DownloadTracker.Update(entry, queue.Items, DateTime.UtcNow);
            if (updated.Audio is not null)
            {
                // Noch vor dem Einlesen, damit Jellyfin gleich die richtige Standardspur sieht
                var jobs = queue.Items.Where(i => updated.Jobs?.Contains(i.Id) == true);
                updated = finisher.Finish(updated, updated.Jobs is null ? null : jobs.SelectMany(i => i.IsActive ? i.EpisodeUrls.Take(i.CurrentEpisode) : i.EpisodeUrls));
                if (updated is { State: ForwardState.Done, Jobs: null })
                {
                    // Probe prüfen oder nachsehen, ob noch etwas offen ist
                    updated = updated with { NextAttempt = DateTime.UtcNow };
                }
            }

            if (updated != entry)
            {
                store.Replace(entry, (updated with { Updated = DateTime.UtcNow }).FinishedSince(entry));
            }

            // Fehlt der Auftrag schon in der Warteschlange, ist unbekannt, wie viel ankam: dann lieber einmal zu viel einlesen
            refresher.Report(entry.RequestId, entry.Target, progress[entry.RequestId]?.Loaded ?? int.MaxValue, updated.Jobs is null, DateTime.UtcNow);
        }
    }

    /// <summary>Hört auf nachzusehen, sobald eine Anfrage in Seerr erledigt, abgelehnt oder gelöscht ist.</summary>
    private void CloseFinished(List<SeerrRequest> open)
    {
        var ids = open.Select(r => r.Id).ToHashSet();
        var closed = store.GetAll()
            .Where(e => e.Gaps is null && !ids.Contains(e.RequestId) && (e.NextAttempt is not null || IsUnfinished(e)))
            .ToList();
        if (closed.Count > 0)
        {
            store.Save(closed.Select(e => IsUnfinished(e)
                ? e.With(ForwardState.Ignored, UserText.Of(TextKey.Closed)) with { NextAttempt = null }
                : e with { NextAttempt = null }));
        }

        // Laufende Downloads werden noch zu Ende verfolgt
        static bool IsUnfinished(ForwardEntry e) => e.Jobs is null && e.State is not (ForwardState.Done or ForwardState.Cancelled or ForwardState.Ignored);
    }

    private async Task ApproveAsync(SeerrRequest request, CancellationToken cancellationToken)
    {
        try
        {
            await seerr.ApproveAsync(request.Id, cancellationToken).ConfigureAwait(false);
        }
        catch (ServiceException ex)
        {
            // Der Download läuft trotzdem, beim nächsten Nachsehen kommt ein neuer Versuch
            logger.LogWarning(ex, "Could not approve request {Id} in Seerr", request.Id);
        }
    }

    private async Task<ForwardEntry> ProcessAsync(ForwardEntry entry, int tmdbId, bool isSeries, Order order, CancellationToken cancellationToken)
    {
        var before = entry;

        // Ein fälliger NextAttempt bleibt stehen, damit es nach einem Absturz mittendrin hier weitergeht
        var working = entry.With(ForwardState.Waiting, UserText.Of(TextKey.Working)) with { NextAttempt = DateTime.UtcNow, Updated = DateTime.UtcNow };
        store.Save(working);
        try
        {
            var details = await forwarder.DescribeAsync(tmdbId, isSeries, cancellationToken).ConfigureAwait(false);
            entry = entry with { Title = details.Title };
            entry = await forwarder.ForwardAsync(order, details, entry, cancellationToken).ConfigureAwait(false) with { Attempts = 0, Corrected = false };
            // Braucht „Erneut“ erst eine Genehmigung, gilt es danach weiter
            entry = entry with { Manual = entry.Manual && entry.State == ForwardState.Approval };
            logger.LogInformation("Request {Id} ({Title}): {Message}", entry.RequestId, entry.Title, entry.Message);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Wartezeit verdoppelt sich: 1, 2, 4 ... höchstens 60 Minuten
            var attempts = entry.Attempts + 1;
            var delay = TimeSpan.FromMinutes(Math.Min(60, Math.Pow(2, Math.Min(attempts, 7) - 1)));
            logger.LogWarning(ex, "Request {Id} failed, trying again in {Delay}", entry.RequestId, delay);
            entry = ex is ServiceException known
                ? entry.With(ForwardState.Error, known.Text)
                : entry with { State = ForwardState.Error, Text = null, Message = ex.Message };
            entry = entry with { NextAttempt = DateTime.UtcNow + delay, Attempts = attempts };
        }

        entry = (entry with { Updated = DateTime.UtcNow }).FinishedSince(before);
        if (!store.Replace(working, entry) && store.Get(entry.RequestId) is { } changed)
        {
            // Währenddessen kam „Erneut“ oder ein Link dazu: das gilt weiter, nur das schon Erledigte wird ergänzt
            store.Save(changed with
            {
                Title = entry.Title, SeriesUrl = entry.SeriesUrl, Seasons = entry.Seasons, Jobs = entry.Jobs, OwnJobs = entry.OwnJobs, Target = entry.Target, Audio = entry.Audio
            });
        }

        return entry;
    }
}
