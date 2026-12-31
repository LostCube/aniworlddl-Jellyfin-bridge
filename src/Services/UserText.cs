using System.Globalization;
using Jellyfin.Plugin.AniworldBridge.Clients;

namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>Alle Meldungen, die das Plugin selbst zeigt. Die Texte dazu stehen in <see cref="UserTexts"/>.</summary>
public enum TextKey
{
    // Stand einer Anfrage
    Working,
    Retrying,
    BeforeSetup,
    Closed,
    MoviesIgnored,
    WaitsForApproval,
    TooMany,
    Sent,
    SentWithoutFolder,
    AlreadyQueued,
    Loading,
    Asking,
    NeedsHuman,
    Loaded,
    LoadedMoreToCome,
    Complete,
    UpToDate,
    CancelledInDownloader,
    Lost,
    SomeFailed,
    GaveUp,
    NoLanguage,
    NotFound,
    AnimeNotFound,
    SeasonNotYet,
    EpisodesNotThere,
    SeasonsDiffer,
    SeasonTaken,
    SeasonUnclear,
    WrongFolder,
    AudioCheck,
    AudioCheckKeptDefault,
    AudioNotYet,
    AudioElsewhere,
    AudioOtherNames,
    AudioComplete,
    AdminSeesReason,

    // Störungen
    HttpError,
    HttpForbidden,
    BadAddress,
    Unreachable,
    TimedOut,
    NoJson,
    EmptyAnswer,
    NoSeasons,

    // Verbindungstest
    SeerrOk,
    AniworldOk,
    ReadOnlyKey
}

/// <summary>
/// Eine Meldung für Nutzer, gespeichert als Schlüssel mit Werten statt als fertiger Satz. So steht nach
/// einem Wechsel der Sprache auch der ganze Verlauf in der neuen.
/// </summary>
/// <param name="Key">Name aus <see cref="TextKey"/>. Als Text, damit ein unbekannter Schlüssel aus einer neueren Fassung nicht den Verlauf unlesbar macht.</param>
/// <param name="Values">Die Werte für die Lücken im Satz.</param>
public sealed record UserText(string Key, string[] Values)
{
    public static UserText Of(TextKey key, params object[] values) =>
        new(key.ToString(), [.. values.Select(v => Convert.ToString(v, CultureInfo.InvariantCulture) ?? string.Empty)]);

    /// <summary>Der fertige Satz.</summary>
    /// <param name="language">"en" oder "de".</param>
    /// <returns>Der Satz, oder null wenn diese Fassung den Schlüssel nicht kennt.</returns>
    public string? In(string language) => UserTexts.Render(this, language);

    // Felder vergleicht ein Record nur nach Adresse. Der Verlauf würde sonst bei jeder Abfrage als geändert gelten
    public bool Equals(UserText? other) => other is not null && Key == other.Key && Values.SequenceEqual(other.Values);

    public override int GetHashCode() => HashCode.Combine(Key, Values.Length);
}

/// <summary>
/// Die Texte in beiden Sprachen. Steht in einem Satz ein "|", gilt der Teil davor, wenn der erste Wert 1 ist.
/// </summary>
public static class UserTexts
{
    public const string English = "en";
    public const string German = "de";

    private static readonly Dictionary<TextKey, (string English, string German)> All = new()
    {
        [TextKey.Working] = ("Being processed …", "Wird gerade bearbeitet …"),
        [TextKey.Retrying] = ("Trying again …", "Wird erneut versucht …"),
        [TextKey.BeforeSetup] = (
            "Was already there before the plugin was set up. “Retry” picks it up.",
            "Bestand schon vor der Einrichtung des Plugins. „Erneut“ holt sie nach."),
        [TextKey.Closed] = ("No longer open in Seerr.", "In Seerr nicht mehr offen."),
        [TextKey.MoviesIgnored] = ("Movies are not passed on.", "Filme werden nicht weitergegeben."),
        [TextKey.WaitsForApproval] = ("Waiting for your approval.", "Wartet auf deine Genehmigung."),
        [TextKey.TooMany] = (
            "{0} episodes at once, that is more than {1}. It starts after your approval.",
            "{0} Folgen auf einmal, das sind mehr als {1}. Nach deiner Genehmigung geht es los."),
        [TextKey.Sent] = (
            "1 episode sent to the downloader ({1}).|{0} episodes sent to the downloader ({1}).",
            "1 Folge an den Downloader übergeben ({1}).|{0} Folgen an den Downloader übergeben ({1})."),
        [TextKey.SentWithoutFolder] = (
            "1 episode sent to the downloader ({1}). Careful: The downloader has no default folder, so the file ends up in its general download folder.|{0} episodes sent to the downloader ({1}). Careful: The downloader has no default folder, so the files end up in its general download folder.",
            "1 Folge an den Downloader übergeben ({1}). Achtung: Im Downloader ist kein Standardordner eingetragen, die Datei landet im allgemeinen Download-Ordner.|{0} Folgen an den Downloader übergeben ({1}). Achtung: Im Downloader ist kein Standardordner eingetragen, die Dateien landen im allgemeinen Download-Ordner."),
        [TextKey.AlreadyQueued] = ("Already in the downloader's queue.", "Steht schon in der Warteschlange des Downloaders."),
        [TextKey.Loading] = ("{0} of {1} episodes done.", "{0} von {1} Folgen fertig."),
        [TextKey.Asking] = (
            "{0} wants to know whether you are human. Please confirm now with “Solve captcha”.",
            "{0} will wissen, ob ein Mensch davor sitzt. Bitte jetzt mit „Captcha lösen“ bestätigen."),
        [TextKey.NeedsHuman] = (
            "{1} wants a confirmation by hand, 1 episode is waiting for it. Click “Solve captcha” when you have a moment.|{1} wants a confirmation by hand, {0} episodes are waiting for it. Click “Solve captcha” when you have a moment.",
            "{1} verlangt eine Bestätigung von Hand, 1 Folge wartet darauf. Klick auf „Captcha lösen“, wenn du gerade Zeit hast.|{1} verlangt eine Bestätigung von Hand, {0} Folgen warten darauf. Klick auf „Captcha lösen“, wenn du gerade Zeit hast."),
        [TextKey.Loaded] = ("1 episode downloaded.|{0} episodes downloaded.", "1 Folge geladen.|{0} Folgen geladen."),
        [TextKey.LoadedMoreToCome] = (
            "1 episode downloaded. New ones follow automatically.|{0} episodes downloaded. New ones follow automatically.",
            "1 Folge geladen. Neue kommen automatisch nach.|{0} Folgen geladen. Neue kommen automatisch nach."),
        [TextKey.Complete] = ("Complete.", "Vollständig vorhanden."),
        [TextKey.UpToDate] = (
            "All episodes released so far are here, new ones follow automatically.",
            "Alle bisher verfügbaren Folgen sind da, neue kommen automatisch nach."),
        [TextKey.CancelledInDownloader] = (
            "Cancelled in the downloader, {0} of {1} episodes are here. “Retry” downloads the rest.",
            "Im Downloader abgebrochen, {0} von {1} Folgen sind da. „Erneut“ lädt den Rest."),
        [TextKey.Lost] = (
            "1 episode that was sent did not arrive, it was probably cancelled. “Retry” downloads it again.|{0} episodes that were sent did not arrive, they were probably cancelled. “Retry” downloads them again.",
            "1 übergebene Folge ist nicht angekommen, vermutlich abgebrochen. „Erneut“ lädt sie noch einmal.|{0} übergebene Folgen sind nicht angekommen, vermutlich abgebrochen. „Erneut“ lädt sie noch einmal."),
        [TextKey.SomeFailed] = (
            "{0} of {1} episodes failed, the downloader has the details.",
            "{0} von {1} Folgen fehlgeschlagen, Details stehen im Downloader."),
        [TextKey.GaveUp] = (
            "1 episode failed {1} times. Please check the downloader.|{0} episodes failed {1} times. Please check the downloader.",
            "1 Folge ließ sich {1}-mal nicht laden. Bitte im Downloader nachsehen.|{0} Folgen ließen sich {1}-mal nicht laden. Bitte im Downloader nachsehen."),
        [TextKey.NoLanguage] = (
            "No episode is available in one of your languages yet.",
            "Noch keine Folge in einer gewünschten Sprache verfügbar."),
        [TextKey.NotFound] = (
            "Found neither on AniWorld nor on SerienStream. Use “Link” to assign the series yourself.",
            "Weder auf AniWorld noch auf SerienStream gefunden. Mit „Link“ kannst du die Serie selbst zuordnen."),
        [TextKey.AnimeNotFound] = (
            "Not found on AniWorld, and anime is never downloaded from SerienStream. Use “Link” to assign the series yourself.",
            "Auf AniWorld nicht gefunden, und Anime werden nicht über SerienStream geladen. Mit „Link“ kannst du die Serie selbst zuordnen."),
        [TextKey.SeasonNotYet] = ("{0} does not have this season yet.", "Die Staffel gibt es auf {0} noch nicht."),
        [TextKey.EpisodesNotThere] = (
            "{1} does not have the missing episode either.|{1} does not have the missing episodes either.",
            "Die fehlende Folge gibt es auch auf {1} nicht.|Die fehlenden Folgen gibt es auch auf {1} nicht."),
        [TextKey.SeasonsDiffer] = (
            "Seerr and {0} split the seasons differently. Please enter the right season with “Link”.",
            "Seerr und {0} teilen die Staffeln verschieden ein. Bitte trag mit „Link“ die richtige Staffel ein."),
        [TextKey.SeasonTaken] = (
            "{0} counts the seasons differently from Seerr. The one you want is season {1} there, but Jellyfin already has a different season under that number. Nothing is downloaded, so that nothing gets mixed up. Please rename the existing episodes the way {0} counts them first.",
            "{0} zählt die Staffeln anders als Seerr. Gesucht ist dort Staffel {1}, unter dieser Nummer liegt in Jellyfin aber schon eine andere. Damit nichts durcheinandergerät, wird nichts geladen. Benenne die vorhandenen Folgen zuerst nach der Zählung von {0} um."),
        [TextKey.SeasonUnclear] = (
            "{0} counts the seasons differently from Seerr, and it is not certain whether Jellyfin already has this one. Nothing is downloaded for now. Use “Link” with the address of the season on {0} to say which one you mean.",
            "{0} zählt die Staffeln anders als Seerr, und es ist nicht sicher, ob diese schon in Jellyfin liegt. Deshalb wird vorerst nichts geladen. Mit „Link“ und der Adresse der Staffel auf {0} legst du fest, welche gemeint ist."),
        [TextKey.WrongFolder] = (
            "The series is in “{0}”, but the downloader has no path with that name. Nothing is downloaded, so that nothing ends up in the wrong folder.",
            "Die Serie liegt in „{0}“, aber der Downloader hat keinen Pfad mit diesem Namen. Damit nichts im falschen Ordner landet, wird nichts geladen."),
        [TextKey.AudioCheck] = (
            "{0} is ready as a sample. Please watch a moment of it with the new audio track: If sound and picture match, “Approve” adds the audio to the other episodes. Without your approval they stay as they are.",
            "{0} ist als Probe fertig. Sieh sie dir kurz mit der neuen Tonspur an: Passen Ton und Bild zusammen, ergänzt „Genehmigen“ den Ton bei den übrigen Folgen. Ohne Genehmigung bleiben sie, wie sie sind."),
        [TextKey.AudioCheckKeptDefault] = (
            "{0} is ready as a sample, but the original audio is still the default. Jellyfin probably may not change files in this folder. Please watch a moment of it with the new audio track: If sound and picture match, “Approve” adds the audio to the other episodes.",
            "{0} ist als Probe fertig, Standard ist aber weiter der Originalton. Vermutlich darf Jellyfin in diesem Ordner keine Dateien ändern. Sieh sie dir kurz mit der neuen Tonspur an: Passen Ton und Bild zusammen, ergänzt „Genehmigen“ den Ton bei den übrigen Folgen."),
        [TextKey.AudioNotYet] = (
            "{1} does not have 1 episode in {2} yet. It is checked again every week.|{1} does not have {0} episodes in {2} yet. They are checked again every week.",
            "1 Folge gibt es auf {1} noch nicht in {2}. Das wird jede Woche neu geprüft.|{0} Folgen gibt es auf {1} noch nicht in {2}. Das wird jede Woche neu geprüft."),
        [TextKey.AudioElsewhere] = (
            "The downloader did not add the audio to your file, it probably created a second one. Nothing more is downloaded. Please check the folder of this series.",
            "Der Downloader hat den Ton nicht in deine Datei eingefügt, vermutlich hat er eine zweite angelegt. Weiter wird nichts geladen. Bitte sieh im Ordner dieser Serie nach."),
        [TextKey.AudioOtherNames] = (
            "1 episode stays as it is: Its file or folder is not named the way the downloader names it, so it would create a second one.|{0} episodes stay as they are: Their files or folder are not named the way the downloader names them, so it would create second ones.",
            "1 Folge bleibt, wie sie ist: Ihre Datei oder ihr Ordner heißt anders, als der Downloader sie nennt, und er würde eine zweite anlegen.|{0} Folgen bleiben, wie sie sind: Ihre Dateien oder ihr Ordner heißen anders, als der Downloader sie nennt, und er würde zweite anlegen."),
        [TextKey.AudioComplete] = ("The audio is there for all episodes now.", "Die Tonspur ist jetzt bei allen Folgen da."),
        [TextKey.AdminSeesReason] = (
            "That did not work. An admin can see the reason in the history.",
            "Das hat nicht geklappt. Ein Admin sieht den Grund im Verlauf."),

        // Der letzte Wert ist leer oder ": " und der Grund, den der Dienst nennt
        [TextKey.HttpError] = ("{0} answers with HTTP {1}{2}", "{0} antwortet mit HTTP {1}{2}"),
        [TextKey.HttpForbidden] = (
            "{0} answers with HTTP {1} (wrong API key or missing permission?){2}",
            "{0} antwortet mit HTTP {1} (API-Key falsch oder ohne Berechtigung?){2}"),
        [TextKey.BadAddress] = (
            "{0}: The address must start with http:// or https://.",
            "{0}: Die Adresse muss mit http:// oder https:// beginnen."),
        [TextKey.Unreachable] = ("{0} cannot be reached: {1}", "{0} ist nicht erreichbar: {1}"),
        [TextKey.TimedOut] = ("{0} did not answer in time.", "{0} hat nicht rechtzeitig geantwortet."),
        [TextKey.NoJson] = (
            "{0} did not send a valid JSON answer. Is the address right?",
            "{0} hat keine gültige JSON-Antwort geschickt. Stimmt die Adresse?"),
        [TextKey.EmptyAnswer] = ("{0} sent an empty answer.", "{0} hat eine leere Antwort geschickt."),
        [TextKey.NoSeasons] = ("{0} is not listing any seasons right now.", "{0} zeigt gerade keine Staffeln an."),

        [TextKey.SeerrOk] = ("OK, 1 open request|OK, {0} open requests", "OK, 1 offene Anfrage|OK, {0} offene Anfragen"),
        [TextKey.AniworldOk] = ("OK, version {0}", "OK, Version {0}"),
        [TextKey.ReadOnlyKey] = (
            "The API key is read-only. Please create one with write access.",
            "Der API-Key darf nur lesen. Bitte einen mit Schreibrecht anlegen.")
    };

    /// <summary>Gets die eingestellte Sprache des Plugins.</summary>
    public static string Language => Plugin.Instance?.Configuration.DisplayLanguage == German ? German : English;

    /// <summary>Setzt die Werte in den Satz ein.</summary>
    /// <param name="text">Die Meldung.</param>
    /// <param name="language">"en" oder "de".</param>
    /// <returns>Der Satz, oder null wenn Schlüssel oder Werte nicht zu dieser Fassung passen.</returns>
    public static string? Render(UserText text, string language)
    {
        if (!Enum.TryParse<TextKey>(text.Key, out var key) || !All.TryGetValue(key, out var both))
        {
            return null;
        }

        var forms = (language == German ? both.German : both.English).Split('|');
        try
        {
            return string.Format(CultureInfo.InvariantCulture, forms[text.Values is ["1", ..] ? 0 : ^1], [.. text.Values]);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Erklärt einen Fehler in der eingestellten Sprache, soweit das Plugin ihn kennt.</summary>
    /// <param name="exception">Der Fehler.</param>
    /// <returns>Die Erklärung.</returns>
    public static string Explain(Exception exception) =>
        (exception as ServiceException)?.Text.In(Language) ?? exception.Message;
}
