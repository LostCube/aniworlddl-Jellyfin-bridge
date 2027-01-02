using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.AniworldBridge.Clients;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AniworldBridge.Services;

[JsonConverter(typeof(JsonStringEnumConverter<ForwardState>))]
public enum ForwardState
{
    /// <summary>Wird gerade bearbeitet oder soll beim nächsten Durchlauf bearbeitet werden.</summary>
    Waiting,

    /// <summary>Braucht erst eine Genehmigung.</summary>
    Approval,

    /// <summary>Jemand muss noch wählen, in welcher Qualität ein Film kommen soll.</summary>
    Choice,

    /// <summary>An den Downloader übergeben, steht dort in der Warteschlange.</summary>
    Sent,

    /// <summary>Der Downloader lädt gerade.</summary>
    Downloading,

    /// <summary>Der Downloader wartet, bis jemand ein Captcha löst.</summary>
    Captcha,

    /// <summary>Alles Verfügbare ist da.</summary>
    Done,

    /// <summary>Im Downloader abgebrochen.</summary>
    Cancelled,

    /// <summary>In der Quelle nicht (oder noch nicht) vorhanden.</summary>
    NotFound,

    /// <summary>Etwas hat nicht geklappt, der Grund steht in der Meldung.</summary>
    Error,

    /// <summary>Wird bewusst nicht weitergegeben, z. B. ein Film in guter Qualität.</summary>
    Ignored
}

/// <summary>Was von einer Staffel der Quelle schon erledigt ist.</summary>
/// <param name="Language">Sprache, in der die Staffel geladen wird.</param>
/// <param name="Present">Folgen, die schon einmal vorhanden waren. Fehlen sie später, wurden sie gelöscht.</param>
/// <param name="Sent">Folgen, die an den Downloader übergeben wurden.</param>
/// <param name="Failed">Wie oft einzelne Folgen fehlgeschlagen sind.</param>
public record SeasonProgress(string? Language, List<int> Present, List<int> Sent, Dictionary<int, int>? Failed = null)
{
    public static readonly SeasonProgress Empty = new(null, [], []);
}

/// <summary>Eine Datei, die eine Tonspur bekommen soll.</summary>
/// <param name="Path">Pfad in Jellyfin.</param>
/// <param name="IsDone">Ob die Tonspur in der Datei ist.</param>
/// <param name="KeptDefault">Ob sie Standard werden sollte, sich das aber nicht eintragen ließ.</param>
public record AudioFile(string Path, bool IsDone = false, bool KeptDefault = false);

/// <summary>Nachladen einer Tonspur. Zuerst kommt eine Probefolge, der Rest nach einer Bestätigung.</summary>
/// <param name="Language">Sprache, wie der Downloader sie nennt.</param>
/// <param name="Confirmed">Ob jemand die Probefolge für gut befunden hat.</param>
/// <param name="Sample">Adresse der Probefolge.</param>
/// <param name="Files">Die übergebenen Folgen nach ihrer Adresse.</param>
public record AudioJob(string Language, bool Confirmed = false, string? Sample = null, Dictionary<string, AudioFile>? Files = null);

/// <summary>In welcher Qualität ein Film kommen soll.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MovieQuality>))]
public enum MovieQuality
{
    /// <summary>Gleich über den Downloader.</summary>
    Streaming,

    /// <summary>In guter Qualität. Der Downloader lässt die Finger davon.</summary>
    Good
}

/// <summary>Gesetzt, wenn ein Film angefragt ist und keine Serie.</summary>
/// <param name="Quality">Die gewünschte Qualität, null solange niemand gewählt hat.</param>
/// <param name="Name">So sollen Ordner und Datei am Ende heißen, null bei einem Auftrag, den jemand selbst gestartet hat.</param>
/// <param name="PageTitle">Titel auf der Seite, danach benennt der Downloader die Datei zuerst.</param>
/// <param name="Sent">Wann er zuletzt an den Downloader ging.</param>
/// <param name="Path">Wo der Film in Jellyfin liegt, falls es ihn dort nicht unter seiner TMDB-Nummer gibt.</param>
public record MovieJob(MovieQuality? Quality = null, string? Name = null, string? PageTitle = null, DateTime Sent = default, string? Path = null);

/// <summary>Bearbeitungsstand einer Anfrage aus Seerr.</summary>
/// <param name="RequestId">Nummer in Seerr.</param>
/// <param name="Created">Erstellzeit in Seerr. Nach einer Neuinstallation von Seerr beginnen die Nummern wieder bei 1, die Zeit unterscheidet sie.</param>
/// <param name="Title">Titel der Serie.</param>
/// <param name="RequestedBy">Name, unter dem angefragt wurde.</param>
/// <param name="State">Zustand.</param>
/// <param name="Message">Erklärung auf Englisch, oder in Einträgen aus älteren Fassungen auf Deutsch. Gezeigt wird <see cref="GetMessage"/>.</param>
/// <param name="Updated">Letzte Bearbeitung.</param>
/// <param name="NextAttempt">Wann wieder nachgesehen wird, null für nie.</param>
/// <param name="Attempts">Fehlversuche in Folge, weil ein Dienst nicht antwortet.</param>
/// <param name="Manual">Von Hand mit „Erneut“ angestoßen: dann zählt nur, was wirklich fehlt.</param>
/// <param name="SeriesUrl">Zugeordnete Serie der Quelle, auf die sich <paramref name="Seasons"/> bezieht.</param>
/// <param name="Seasons">Fortschritt je Staffel der Quelle.</param>
/// <param name="Link">Von Hand eingetragener Link, ersetzt die Suche.</param>
/// <param name="Jobs">Laufende Aufträge im Downloader, null wenn keine offen sind.</param>
/// <param name="OwnJobs">Aufträge, die das Plugin selbst angelegt hat. Nur diese darf es anhalten.</param>
/// <param name="CaptchaJob">Auftrag, bei dem die Seite gerade wissen will, ob ein Mensch davor sitzt.</param>
/// <param name="UserId">Jellyfin-Konto, das angefragt hat.</param>
/// <param name="Target">Serie und Ordner in Jellyfin, damit neue Folgen gleich eingelesen werden.</param>
/// <param name="MoreExpected">Ob noch Folgen erscheinen, die es in der Quelle noch nicht gibt.</param>
/// <param name="Needed">Anzahl der Folgen, über die im Zustand <see cref="ForwardState.Approval"/> entschieden wird.</param>
/// <param name="Text">Dieselbe Erklärung als Schlüssel mit Werten, damit sie in jeder Sprache erscheinen kann.</param>
/// <param name="Corrected">Die Zuordnung wurde gerade von Hand geändert: Eigene Aufträge, die nicht mehr dazu passen, werden angehalten.</param>
/// <param name="Finished">Wann zuletzt ein Download fertig wurde. Die tägliche Prüfung ändert daran nichts.</param>
/// <param name="Gaps">Fehlende Folgen je Staffel, wenn der Eintrag eine Lücke in Jellyfin schließt. Dazu gibt es keine Anfrage in Seerr, die Nummer ist deshalb negativ.</param>
/// <param name="Audio">Gesetzt, wenn zu den Folgen in <paramref name="Gaps"/> nur eine Tonspur fehlt.</param>
/// <param name="Movie">Gesetzt, wenn es um einen Film geht.</param>
/// <param name="Followed">In Seerr ist die Anfrage erledigt, das Plugin sieht trotzdem weiter nach, etwa nach neuen Folgen.</param>
/// <param name="TmdbId">Nummer bei TMDB, null bei Einträgen aus älteren Fassungen.</param>
/// <param name="Hidden">Aus dem Verlauf gelöscht. Der Stand bleibt, solange es die Anfrage in Seerr gibt, sonst würde alles noch einmal geladen.</param>
public record ForwardEntry(
    int RequestId,
    DateTime Created,
    string Title,
    string? RequestedBy,
    ForwardState State,
    string Message,
    DateTime Updated,
    DateTime? NextAttempt = null,
    int Attempts = 0,
    bool Manual = false,
    string? SeriesUrl = null,
    Dictionary<int, SeasonProgress>? Seasons = null,
    string? Link = null,
    List<int>? Jobs = null,
    List<int>? OwnJobs = null,
    int? CaptchaJob = null,
    Guid? UserId = null,
    LibraryTarget? Target = null,
    bool MoreExpected = false,
    int? Needed = null,
    UserText? Text = null,
    bool Corrected = false,
    DateTime? Finished = null,
    Dictionary<int, List<int>>? Gaps = null,
    AudioJob? Audio = null,
    MovieJob? Movie = null,
    bool Followed = false,
    int? TmdbId = null,
    bool Hidden = false)
{
    private const int AudioOffset = 1_000_000_000;

    /// <summary>
    /// Gets a value indicating whether hier nichts mehr zu tun ist. Eine fertige Serie zählt dazu, auch wenn noch Folgen
    /// erscheinen: Der Eintrag kommt von selbst wieder, sobald es etwas Neues gibt. Ein Film, den jemand von Hand
    /// besorgen muss, ist dagegen noch offen.
    /// </summary>
    [JsonIgnore]
    public bool IsSettled =>
        Jobs is null
        && !Says(TextKey.MovieByHand)
        && (State is ForwardState.Done or ForwardState.Cancelled or ForwardState.Ignored || (State is ForwardState.NotFound or ForwardState.Error && NextAttempt is null));

    /// <summary>Nummer eines Eintrags, zu dem es keine Anfrage in Seerr gibt.</summary>
    /// <param name="tmdbId">Nummer der Serie bei TMDB.</param>
    /// <param name="isAudio">Ob eine Tonspur nachgeladen wird, sonst fehlen Folgen.</param>
    /// <returns>Eine negative Nummer.</returns>
    public static int IdFor(int tmdbId, bool isAudio) => isAudio ? -tmdbId - AudioOffset : -tmdbId;

    /// <summary>Die Serie zu einer Nummer aus <see cref="IdFor"/>.</summary>
    /// <param name="requestId">Die negative Nummer.</param>
    /// <returns>Nummer bei TMDB.</returns>
    public static int TmdbIdOf(int requestId) => -requestId % AudioOffset;

    /// <summary>Ob eine Tonspur schon geladen wird, auf eine Genehmigung wartet oder weiter nach ihr gesucht wird.</summary>
    /// <param name="language">Sprache, wie der Downloader sie nennt.</param>
    /// <returns>Ob der Eintrag noch offen ist.</returns>
    public bool IsOpenFor(string language) =>
        Audio?.Language == language && (Jobs is not null || NextAttempt is not null || State == ForwardState.Approval);

    /// <summary>Ob der Downloader eine Folge schon als geladen gemeldet hat.</summary>
    /// <param name="episodeUrl">Adresse der Folge.</param>
    /// <returns>Ob sie geladen wurde.</returns>
    public bool HasLoaded(string episodeUrl)
    {
        var key = EpisodeKey.Parse(episodeUrl);
        return Seasons?.GetValueOrDefault(key.Season)?.Present.Contains(key.Index) == true;
    }

    /// <summary>Merkt sich die Zeit, wenn der Eintrag gerade fertig geworden ist.</summary>
    /// <param name="before">Der Stand davor.</param>
    /// <returns>Der Eintrag.</returns>
    public ForwardEntry FinishedSince(ForwardEntry before) =>
        State == ForwardState.Done && before.State != ForwardState.Done ? this with { Finished = Updated } : this;

    /// <summary>Setzt einen neuen Zustand samt Erklärung.</summary>
    /// <param name="state">Der Zustand.</param>
    /// <param name="text">Die Erklärung.</param>
    /// <returns>Der geänderte Eintrag.</returns>
    public ForwardEntry With(ForwardState state, UserText text)
    {
        var fitting = Movie is null ? text : text.ForMovie();
        return this with { State = state, Text = fitting, Message = fitting.In(UserTexts.English) ?? fitting.Key };
    }

    /// <summary>Ob gerade diese Erklärung gilt.</summary>
    /// <param name="key">Der Schlüssel.</param>
    /// <returns>Ob sie es ist.</returns>
    public bool Says(TextKey key) => Text?.Key == key.ToString();

    /// <summary>Die Erklärung in der eingestellten Sprache.</summary>
    /// <returns>Der Satz für den Verlauf.</returns>
    public string GetMessage() => Text?.In(UserTexts.Language) ?? Message;

    /// <summary>Ob jemand den Stand dieser Anfrage sehen darf: wer angefragt hat und Admins.</summary>
    /// <param name="userId">Das Jellyfin-Konto.</param>
    /// <param name="isAdmin">Ob es ein Admin ist.</param>
    /// <returns>Ob es erlaubt ist.</returns>
    public bool IsVisibleTo(Guid userId, bool isAdmin) =>
        isAdmin || (UserId is { } owner && owner != Guid.Empty && owner == userId);

    /// <summary>Ob jemand gefragt wird, in welcher Qualität der Film kommen soll. Admins erst, wenn der Anfragende eine Weile nicht antwortet.</summary>
    /// <param name="userId">Das Jellyfin-Konto.</param>
    /// <param name="isAdmin">Ob es ein Admin ist.</param>
    /// <param name="now">Aktuelle Zeit.</param>
    /// <returns>Ob die Frage erscheint.</returns>
    public bool AsksForQuality(Guid userId, bool isAdmin, DateTime now) =>
        State == ForwardState.Choice
        && IsVisibleTo(userId, isAdmin)
        && (UserId == userId || UserId is null || UserId == Guid.Empty || now - Created >= TimeSpan.FromHours(1));

    /// <summary>Ob jemand die Abfrage der Seite zu dieser Anfrage beantworten darf.</summary>
    /// <param name="userId">Das Jellyfin-Konto.</param>
    /// <param name="isAdmin">Ob es ein Admin ist.</param>
    /// <param name="everyone">Ob laut Einstellung alle dürfen.</param>
    /// <returns>Ob es erlaubt ist.</returns>
    public bool MayAnswerCaptcha(Guid userId, bool isAdmin, bool everyone) =>
        IsVisibleTo(userId, isAdmin) || (everyone && State == ForwardState.Captcha);
}

/// <summary>Merkt sich dauerhaft, welche Anfragen schon bearbeitet wurden.</summary>
/// <param name="logger">Protokoll.</param>
public class RequestStore(ILogger<RequestStore> logger)
{
    private readonly Lock _lock = new();
    private Dictionary<int, ForwardEntry>? _entries;

    private static string FilePath => Path.Combine(Plugin.Instance!.DataFolderPath, "requests.json");

    /// <summary>
    /// Gets a value indicating whether noch nie ein Durchlauf stattgefunden hat. Es zählt nur die Datei:
    /// die Einstellungsseite liest den Verlauf schon, bevor die Zugangsdaten eingetragen sind.
    /// </summary>
    public bool IsNew => !File.Exists(FilePath);

    /// <summary>Liest den gespeicherten Verlauf.</summary>
    /// <param name="json">Inhalt der Datei.</param>
    /// <returns>Die Einträge, oder null wenn die Datei beschädigt ist, etwa leer nach einem Stromausfall.</returns>
    public static Dictionary<int, ForwardEntry>? Read(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<ForwardEntry>>(json)?.ToDictionary(e => e.RequestId);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public ForwardEntry? Get(int requestId)
    {
        lock (_lock)
        {
            return Load().GetValueOrDefault(requestId);
        }
    }

    public List<ForwardEntry> GetAll()
    {
        lock (_lock)
        {
            return [.. Load().Values.OrderByDescending(e => e.Created).ThenByDescending(e => e.RequestId)];
        }
    }

    public void Save(params IEnumerable<ForwardEntry> entries)
    {
        lock (_lock)
        {
            var all = Load();
            foreach (var entry in entries)
            {
                all[entry.RequestId] = entry;
            }

            // Erst daneben schreiben, dann tauschen: ein Absturz hinterlässt so keine halbe Datei
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(all.Values));
            File.Move(temp, FilePath, true);
        }
    }

    public void Remove(IReadOnlyCollection<int> requestIds)
    {
        lock (_lock)
        {
            foreach (var id in requestIds)
            {
                Load().Remove(id);
            }

            Save();
        }
    }

    /// <summary>Speichert nur, wenn der Eintrag seit dem Lesen nicht über die Einstellungsseite geändert wurde.</summary>
    /// <param name="read">Der gelesene Eintrag.</param>
    /// <param name="updated">Der neue Eintrag.</param>
    /// <returns>Ob gespeichert wurde.</returns>
    public bool Replace(ForwardEntry read, ForwardEntry updated)
    {
        lock (_lock)
        {
            if (!ReferenceEquals(Load().GetValueOrDefault(read.RequestId), read))
            {
                return false;
            }

            Save(updated);
            return true;
        }
    }

    private Dictionary<int, ForwardEntry> Load()
    {
        if (_entries is null && File.Exists(FilePath))
        {
            _entries = Read(File.ReadAllText(FilePath));
            if (_entries is null)
            {
                // Beiseitelegen statt überschreiben. Danach ist es wie beim ersten Start: Offene Anfragen zählen als Altbestand
                var damaged = FilePath + ".damaged";
                File.Move(FilePath, damaged, true);
                logger.LogError("The history was damaged and is now in {File}. Open requests count as already there again, \"Retry\" picks them up", damaged);
            }
        }

        return _entries ??= [];
    }
}
