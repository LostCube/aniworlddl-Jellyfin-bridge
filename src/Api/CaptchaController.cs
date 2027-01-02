using System.Reflection;
using System.Security.Claims;
using Jellyfin.Plugin.AniworldBridge.Clients;
using Jellyfin.Plugin.AniworldBridge.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.AniworldBridge.Api;

/// <summary>
/// Lässt angemeldete Nutzer die Abfrage einer Seite beantworten und die Qualität ihrer Filme wählen. Sie brauchen
/// dafür weder Adminrechte noch Zugang zum Downloader. Wer nicht zuständig ist, bekommt überall 404.
/// </summary>
/// <param name="aniworld">Zugriff auf den Downloader.</param>
/// <param name="store">Stand der Anfragen.</param>
/// <param name="sync">Stößt Anfragen neu an.</param>
[ApiController]
[Authorize]
[Route("AniworldBridge")]
public class CaptchaController(AniworldClient aniworld, RequestStore store, SyncService sync) : ControllerBase
{
    // So lange steht nach dem Ende noch „fertig“ da
    private static readonly TimeSpan ShowFinished = TimeSpan.FromMinutes(5);

    private bool IsAdmin => User.IsInRole("Administrator");

    private Guid UserId => Guid.TryParse(User.FindFirstValue("Jellyfin-UserId"), out var id) ? id : Guid.Empty;

    /// <summary>Das Skript für die Weboberfläche.</summary>
    /// <response code="200">Das Skript.</response>
    /// <returns>Das Skript.</returns>
    [HttpGet("client.js")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult GetScript()
    {
        // Die Adresse enthält eine Kennung der Fassung, deshalb darf der Browser sie behalten
        Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        return File(Assembly.GetExecutingAssembly().GetManifestResourceStream("Jellyfin.Plugin.AniworldBridge.Web.client.js")!, "text/javascript; charset=utf-8");
    }

    /// <summary>Was dieser Nutzer gerade sehen soll, die eigenen Anfragen zuerst: offene Abfragen, laufende und eben beendete Downloads.</summary>
    /// <response code="200">Die Anfragen.</response>
    /// <returns>Die Anfragen.</returns>
    [HttpGet("Mine")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<IEnumerable<object>> GetMine()
    {
        var config = Plugin.Instance!.Configuration;
        var recently = DateTime.UtcNow - ShowFinished;
        return store.GetAll()
            .Where(e => e.State == ForwardState.Captcha ? config.AskUsers && IsAllowed(e)
                : e.State == ForwardState.Choice ? e.AsksForQuality(UserId, IsAdmin, DateTime.UtcNow)
                : config.ShowProgress && e.IsVisibleTo(UserId, IsAdmin) && (e.Jobs is not null || (e.State == ForwardState.Done && e.Finished > recently)))
            .OrderByDescending(e => e.UserId == UserId)
            .Select(e => new
            {
                e.RequestId,
                e.Title,
                e.State,
                Message = GetMessage(e),
                Mine = e.UserId == UserId,
                IsMovie = e.Movie is not null,
                e.RequestedBy,
                Percent = GetPercent(e),
                sync.Progress.GetValueOrDefault(e.RequestId)?.Done,
                sync.Progress.GetValueOrDefault(e.RequestId)?.Total
            })
            .ToList<object>();
    }

    /// <summary>Legt fest, ob der Downloader einen Film gleich laden soll oder ob er in guter Qualität gewünscht ist.</summary>
    /// <param name="requestId">Nummer der Anfrage in Seerr.</param>
    /// <param name="quality">Die Qualität.</param>
    /// <response code="204">Übernommen, oder schon entschieden.</response>
    /// <response code="404">Unbekannt, kein Film oder nicht erlaubt.</response>
    /// <returns>Kein Inhalt.</returns>
    [HttpPost("Movie/{requestId:int}/{quality}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult Choose(int requestId, MovieQuality quality)
    {
        if (!Enum.IsDefined(quality) || store.Get(requestId) is not { Movie: not null } entry || !entry.IsVisibleTo(UserId, IsAdmin))
        {
            return NotFound();
        }

        // Auch später noch, wenn jemand nicht länger auf die gute Qualität warten will
        if (entry.State == ForwardState.Choice || entry.Says(TextKey.MovieByHand))
        {
            sync.Restart(requestId, e => e with { Movie = e.Movie! with { Quality = quality } });
        }

        return NoContent();
    }

    /// <summary>Stand einer Anfrage.</summary>
    /// <param name="requestId">Nummer der Anfrage in Seerr.</param>
    /// <response code="200">Der Stand.</response>
    /// <response code="404">Unbekannt oder nicht erlaubt.</response>
    /// <returns>Der Stand.</returns>
    [HttpGet("Captcha/{requestId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<object> GetState(int requestId) =>
        Find(requestId) is { } entry
            ? new { entry.State, Message = GetMessage(entry), Active = entry.Jobs is not null, Percent = GetPercent(entry) }
            : NotFound();

    /// <summary>Aktuelles Bild der Abfrage.</summary>
    /// <param name="requestId">Nummer der Anfrage in Seerr.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <response code="200">Das Bild.</response>
    /// <response code="404">Es wartet gerade keine Abfrage.</response>
    /// <returns>Das Bild.</returns>
    [HttpGet("Captcha/{requestId:int}/Image")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> GetImage(int requestId, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        return Find(requestId)?.CaptchaJob is { } job && await aniworld.GetCaptchaImageAsync(job, cancellationToken).ConfigureAwait(false) is { } image
            ? File(image, "image/jpeg")
            : NotFound();
    }

    /// <summary>Gibt einen Klick an die Seite weiter.</summary>
    /// <param name="requestId">Nummer der Anfrage in Seerr.</param>
    /// <param name="click">Stelle im Bild.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <response code="204">Weitergegeben.</response>
    /// <response code="404">Es wartet gerade keine Abfrage.</response>
    /// <returns>Kein Inhalt.</returns>
    [HttpPost("Captcha/{requestId:int}/Click")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> Click(int requestId, [FromBody] ClickRequest click, CancellationToken cancellationToken)
    {
        if (Find(requestId)?.CaptchaJob is not { } job)
        {
            return NotFound();
        }

        await aniworld.ClickCaptchaAsync(job, click.X, click.Y, cancellationToken).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>Startet Folgen neu, die wegen einer unbeantworteten Abfrage angehalten wurden.</summary>
    /// <param name="requestId">Nummer der Anfrage in Seerr.</param>
    /// <response code="204">Vorgemerkt, oder läuft schon.</response>
    /// <response code="404">Unbekannt oder nicht erlaubt.</response>
    /// <returns>Kein Inhalt.</returns>
    [HttpPost("Captcha/{requestId:int}/Start")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult Start(int requestId)
    {
        if (Find(requestId) is not { } entry)
        {
            return NotFound();
        }

        if (entry is { State: ForwardState.Captcha, Jobs: null })
        {
            // Kein „Erneut“: Was gelöscht oder abgebrochen wurde, soll hier nicht wiederkommen
            sync.Restart(requestId, e => e);
        }

        return NoContent();
    }

    private bool IsAllowed(ForwardEntry entry) =>
        entry.MayAnswerCaptcha(UserId, IsAdmin, Plugin.Instance!.Configuration.CaptchaForEveryone);

    // Die Gründe der Dienste können Pfade und Adressen enthalten, die gehen nur Admins etwas an
    private string GetMessage(ForwardEntry entry) =>
        entry.State == ForwardState.Error && !IsAdmin ? UserText.Of(TextKey.AdminSeesReason).In(UserTexts.Language)! : entry.GetMessage();

    private int? GetPercent(ForwardEntry entry) =>
        entry.State == ForwardState.Done ? 100 : sync.Progress.GetValueOrDefault(entry.RequestId)?.Percent;

    private ForwardEntry? Find(int requestId) => store.Get(requestId) is { } entry && IsAllowed(entry) ? entry : null;

    /// <summary>Stelle im Bild, in Bildpunkten.</summary>
    /// <param name="X">Abstand von links.</param>
    /// <param name="Y">Abstand von oben.</param>
    public record ClickRequest(int X, int Y);
}
