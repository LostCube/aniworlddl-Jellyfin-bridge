using System.Security.Claims;
using Jellyfin.Plugin.AniworldBridge.Clients;
using Jellyfin.Plugin.AniworldBridge.Configuration;
using Jellyfin.Plugin.AniworldBridge.Services;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.AniworldBridge.Api;

/// <summary>Schnittstelle für die Einstellungsseite, nur für Administratoren.</summary>
[ApiController]
[Authorize(Policy = Policies.RequiresElevation)]
[Route("AniworldBridge")]
public class HistoryController(SeerrClient seerr, AniworldClient aniworld, RequestStore store, SyncService sync, LibraryLookup library) : ControllerBase
{
    /// <summary>Verlauf und Zustand.</summary>
    /// <response code="200">Der aktuelle Stand.</response>
    /// <returns>Der aktuelle Stand.</returns>
    [HttpGet("Status")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<object> GetStatus() =>
        new
        {
            sync.LastSync,
            sync.LastError,
            Entries = store.GetAll().Where(e => !e.Hidden).Take(100).Select(e => new
            {
                e.RequestId,
                e.Title,
                e.RequestedBy,
                e.State,
                Message = e.GetMessage(),
                e.Updated,
                e.NextAttempt,
                Link = e.Link ?? e.SeriesUrl,
                Active = e.Jobs is not null,
                IsGap = e.Gaps is not null && e.Audio is null,
                IsAudio = e.Audio is not null,
                IsMovie = e.Movie is not null,
                IsByHand = e.Says(TextKey.MovieByHand),
                sync.Progress.GetValueOrDefault(e.RequestId)?.Percent
            })
        };

    /// <summary>Prüft beide Verbindungen mit den gespeicherten Einstellungen.</summary>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <response code="200">Ergebnis je Dienst.</response>
    /// <returns>Ergebnis je Dienst.</returns>
    [HttpPost("Test")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<object>> Test(CancellationToken cancellationToken)
    {
        var seerrResult = Check(async () => UserText.Of(TextKey.SeerrOk, (await seerr.GetOpenRequestsAsync(cancellationToken).ConfigureAwait(false)).Count));
        var aniworldResult = Check(async () =>
        {
            var ping = await aniworld.PingAsync(cancellationToken).ConfigureAwait(false);
            if (ping.Scope == "read")
            {
                return UserText.Of(TextKey.ReadOnlyKey);
            }

            var isReady = Plugin.Instance!.Configuration.Movies == MovieMode.Off
                || MovieForwarder.FindFolder(await aniworld.GetPathsAsync(cancellationToken).ConfigureAwait(false)) is not null;
            return UserText.Of(isReady ? TextKey.AniworldOk : TextKey.AniworldOkNoMovieFolder, ping.Version ?? "?");
        });
        return new { Seerr = await seerrResult.ConfigureAwait(false), Aniworld = await aniworldResult.ConfigureAwait(false) };
    }

    /// <summary>Bearbeitet eine Anfrage noch einmal und lädt alles, was fehlt.</summary>
    /// <param name="requestId">Nummer der Anfrage in Seerr.</param>
    /// <response code="204">Vorgemerkt.</response>
    /// <response code="404">Unbekannte Anfrage.</response>
    /// <returns>Kein Inhalt.</returns>
    [HttpPost("Retry/{requestId:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult Retry(int requestId) => Restart(requestId, entry => entry);

    /// <summary>Genehmigt eine Anfrage in Seerr, danach wird sie weitergegeben.</summary>
    /// <param name="requestId">Nummer der Anfrage in Seerr.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <response code="204">Genehmigt.</response>
    /// <response code="404">Unbekannte Anfrage.</response>
    /// <response code="502">Seerr hat die Genehmigung abgelehnt.</response>
    /// <returns>Kein Inhalt.</returns>
    [HttpPost("Approve/{requestId:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult> Approve(int requestId, CancellationToken cancellationToken)
    {
        if (store.Get(requestId) is not { } entry)
        {
            return NotFound();
        }

        if (entry.Audio is { } audio)
        {
            // Hier geht es nicht um Seerr: Die Probefolge ist gut, jetzt kommt der Rest
            if (entry.State == ForwardState.Approval)
            {
                sync.Restart(requestId, e => e with { Audio = audio with { Confirmed = true } });
            }

            return NoContent();
        }

        try
        {
            await seerr.ApproveAsync(requestId, cancellationToken).ConfigureAwait(false);
        }
        catch (ServiceException ex)
        {
            return Problem(UserTexts.Explain(ex), statusCode: StatusCodes.Status502BadGateway);
        }

        sync.Wake();
        return NoContent();
    }

    /// <summary>Löscht einen Eintrag aus dem Verlauf. Die Anfrage in Seerr und alle Dateien bleiben.</summary>
    /// <param name="requestId">Nummer der Anfrage in Seerr.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <response code="204">Gelöscht.</response>
    /// <response code="404">Unbekannte Anfrage.</response>
    /// <response code="409">Der Download läuft noch.</response>
    /// <returns>Kein Inhalt.</returns>
    [HttpDelete("History/{requestId:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult> Delete(int requestId, CancellationToken cancellationToken)
    {
        if (store.Get(requestId) is not { } entry)
        {
            return NotFound();
        }

        if (entry.Jobs is not null)
        {
            return Conflict();
        }

        await sync.DeleteAsync([entry], cancellationToken).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>Löscht alles aus dem Verlauf, was erledigt ist. Woran das Plugin noch arbeitet und was eine Antwort braucht, bleibt stehen.</summary>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <response code="204">Gelöscht.</response>
    /// <returns>Kein Inhalt.</returns>
    [HttpDelete("History")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> Clear(CancellationToken cancellationToken)
    {
        await sync.DeleteAsync(store.GetAll().Where(e => e.Hidden || e.IsSettled), cancellationToken).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>Ordnet einer Anfrage von Hand eine Serie, eine Staffel oder einen Film zu.</summary>
    /// <param name="requestId">Nummer der Anfrage in Seerr.</param>
    /// <param name="body">Der Link, leer für die automatische Suche.</param>
    /// <response code="204">Übernommen.</response>
    /// <response code="400">Der Link gehört zu keiner der Seiten, oder er führt zu einer Serie statt zu einem Film.</response>
    /// <response code="404">Unbekannte Anfrage.</response>
    /// <returns>Kein Inhalt.</returns>
    [HttpPost("Link/{requestId:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult Link(int requestId, [FromBody] LinkRequest body)
    {
        var url = string.IsNullOrWhiteSpace(body.Url) ? null : body.Url.Trim();
        var isMovie = store.Get(requestId)?.Movie is not null;
        return url is not null && (isMovie ? MovieLink.Parse(url) is null : SeriesLink.Parse(url) is null)
            ? BadRequest()
            : Restart(requestId, entry => entry with { Link = url, Corrected = entry.Corrected || url != entry.Link });
    }

    /// <summary>Sucht in Jellyfin nach Folgen, die mitten in einer Staffel fehlen.</summary>
    /// <response code="200">Die Serien mit Lücken.</response>
    /// <returns>Die Serien mit Lücken.</returns>
    [HttpGet("Gaps")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<IEnumerable<object>> GetGaps() =>
        library.FindGaps()
            .Select(g => new { g.TmdbId, g.Title, Seasons = g.Seasons.Select(s => new { Season = s.Key, Episodes = s.Value }), Active = store.Get(ForwardEntry.IdFor(g.TmdbId, false))?.Jobs is not null })
            .ToList<object>();

    /// <summary>Lädt die fehlenden Folgen einer Serie.</summary>
    /// <param name="tmdbId">Nummer der Serie bei TMDB.</param>
    /// <response code="204">Vorgemerkt.</response>
    /// <response code="404">Bei dieser Serie fehlt nichts.</response>
    /// <response code="409">Das Plugin ist noch nicht fertig eingerichtet.</response>
    /// <returns>Kein Inhalt.</returns>
    [HttpPost("Gaps/{tmdbId:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public ActionResult Fill(int tmdbId)
    {
        if (library.FindGaps().Find(g => g.TmdbId == tmdbId) is not { } gap)
        {
            return NotFound();
        }

        return sync.Fill(gap, Guid.TryParse(User.FindFirstValue("Jellyfin-UserId"), out var user) ? user : Guid.Empty) ? NoContent() : Conflict();
    }

    /// <summary>Sucht Folgen, denen die Tonspur in der eingestellten Sprache fehlt.</summary>
    /// <response code="200">Die Serien.</response>
    /// <response code="409">Eingestellt ist keine gesprochene Sprache.</response>
    /// <returns>Die Serien.</returns>
    [HttpGet("Audio")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public ActionResult<IEnumerable<object>> GetAudio()
    {
        var language = Plugin.Instance!.Configuration.Language;
        return LibraryLookup.AudioCodes(language) is { Length: > 0 } codes
            ? library.FindWithoutAudio(codes)
                .Select(s => new
                {
                    s.TmdbId,
                    s.Title,
                    Seasons = s.Files.Keys.GroupBy(f => f.Season, f => f.Episode).OrderBy(g => g.Key).Select(g => new { Season = g.Key, Episodes = g.Order() }),
                    Active = store.Get(ForwardEntry.IdFor(s.TmdbId, true))?.IsOpenFor(language) == true
                })
                .ToList<object>()
            : Conflict();
    }

    /// <summary>Lädt die Tonspur für eine Serie nach, zuerst für eine Probefolge.</summary>
    /// <param name="tmdbId">Nummer der Serie bei TMDB.</param>
    /// <response code="204">Vorgemerkt.</response>
    /// <response code="404">Bei dieser Serie fehlt nichts.</response>
    /// <response code="409">Das Plugin ist noch nicht fertig eingerichtet.</response>
    /// <returns>Kein Inhalt.</returns>
    [HttpPost("Audio/{tmdbId:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public ActionResult AddAudio(int tmdbId)
    {
        var language = Plugin.Instance!.Configuration.Language;
        var codes = LibraryLookup.AudioCodes(language);
        if (codes.Length == 0)
        {
            return Conflict();
        }

        if (library.FindWithoutAudio(codes).Find(s => s.TmdbId == tmdbId) is not { } series)
        {
            return NotFound();
        }

        return sync.AddAudio(series, language, Guid.TryParse(User.FindFirstValue("Jellyfin-UserId"), out var user) ? user : Guid.Empty) ? NoContent() : Conflict();
    }

    private static async Task<string> Check(Func<Task<UserText>> action)
    {
        try
        {
            return (await action().ConfigureAwait(false)).In(UserTexts.Language)!;
        }
        catch (ServiceException ex)
        {
            return UserTexts.Explain(ex);
        }
    }

    private ActionResult Restart(int requestId, Func<ForwardEntry, ForwardEntry> change)
    {
        return sync.Restart(requestId, entry => change(entry) with { Manual = true }) ? NoContent() : NotFound();
    }

    /// <summary>Inhalt von <see cref="Link"/>.</summary>
    /// <param name="Url">Der eingetragene Link.</param>
    public record LinkRequest(string? Url);
}
