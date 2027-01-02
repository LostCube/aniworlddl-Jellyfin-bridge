using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.AniworldBridge.Clients;

public class AniworldClient(IHttpClientFactory httpClientFactory)
    : JsonApi(httpClientFactory, "AniWorld-Downloader", new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })
{
    protected override (string BaseUrl, string ApiKey) Endpoint =>
        (Plugin.Instance!.Configuration.AniworldUrl, Plugin.Instance.Configuration.AniworldApiKey);

    public Task<AwPing> PingAsync(CancellationToken cancellationToken) =>
        SendAsync<AwPing>(HttpMethod.Get, "/api/ping", null, cancellationToken);

    public async Task<List<AwHit>> SearchAsync(string site, string keyword, CancellationToken cancellationToken) =>
        (await SendAsync<AwSearch>(HttpMethod.Post, "/api/search", new { Keyword = keyword, Site = site }, cancellationToken).ConfigureAwait(false)).Results;

    public Task<AwSeries> GetSeriesAsync(string url, CancellationToken cancellationToken) =>
        SendAsync<AwSeries>(HttpMethod.Get, "/api/series?url=" + Uri.EscapeDataString(url), null, cancellationToken);

    public async Task<List<AwSeason>> GetSeasonsAsync(string url, CancellationToken cancellationToken) =>
        (await SendAsync<AwSeasons>(HttpMethod.Get, "/api/seasons?url=" + Uri.EscapeDataString(url), null, cancellationToken).ConfigureAwait(false)).Seasons;

    public async Task<List<AwEpisode>> GetEpisodesAsync(string url, CancellationToken cancellationToken) =>
        (await SendAsync<AwEpisodes>(HttpMethod.Get, "/api/episodes?url=" + Uri.EscapeDataString(url), null, cancellationToken).ConfigureAwait(false)).Episodes;

    public Task<AwQueue> GetQueueAsync(CancellationToken cancellationToken) =>
        SendAsync<AwQueue>(HttpMethod.Get, "/api/queue", null, cancellationToken);

    public async Task<List<AwPath>> GetPathsAsync(CancellationToken cancellationToken) =>
        (await SendAsync<AwPaths>(HttpMethod.Get, "/api/custom-paths", null, cancellationToken).ConfigureAwait(false)).Paths;

    public async Task<int> DownloadAsync(AwDownload download, CancellationToken cancellationToken) =>
        (await SendAsync<AwQueued>(HttpMethod.Post, "/api/download", download, cancellationToken).ConfigureAwait(false)).QueueId;

    /// <summary>Hält einen Auftrag sofort an, auch mitten in einer Folge.</summary>
    /// <param name="queueId">Nummer des Auftrags.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <returns>Die laufende Anfrage.</returns>
    public Task StopAsync(int queueId, CancellationToken cancellationToken) =>
        SendAsync<JsonElement>(HttpMethod.Post, $"/api/queue/{queueId}/force-cancel", null, cancellationToken);

    /// <summary>Bild der Seite, die gerade wissen will, ob ein Mensch davor sitzt.</summary>
    /// <param name="queueId">Nummer des Auftrags.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <returns>Ein JPEG, oder null wenn gerade nichts gefragt wird.</returns>
    public Task<byte[]?> GetCaptchaImageAsync(int queueId, CancellationToken cancellationToken) =>
        GetFileAsync($"/api/captcha/{queueId}/screenshot", cancellationToken);

    public Task ClickCaptchaAsync(int queueId, int x, int y, CancellationToken cancellationToken) =>
        SendAsync<JsonElement>(HttpMethod.Post, $"/api/captcha/{queueId}/click", new { X = x, Y = y }, cancellationToken);
}

public record AwPing(string? Version, string? Scope);

public record AwSearch(List<AwHit> Results);

public record AwHit(string Title, string Url);

/// <summary>Angaben zu einer Serie oder einem Film. Das Jahr ist bei Serien ein Text wie "2023-2026", bei Filmen oft eine Zahl.</summary>
public record AwSeries(string? Title, [property: JsonConverter(typeof(TextOrNumber))] string? ReleaseYear, string? Imdb);

/// <summary>Liest einen Wert, der mal als Text und mal als Zahl kommt.</summary>
public class TextOrNumber : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.Number ? reader.GetDouble().ToString(CultureInfo.InvariantCulture) : reader.GetString();

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}

public record AwSeasons(List<AwSeason> Seasons);

public record AwSeason(string Url, int SeasonNumber, int? EpisodeCount, bool AreMovies);

public record AwEpisodes(List<AwEpisode> Episodes);

/// <summary>Eine Folge. EpisodeNumber kann über die ganze Serie durchgezählt sein, Index zählt immer ab Staffelbeginn.</summary>
public record AwEpisode(string Url, int EpisodeNumber, bool Downloaded, List<string> AvailableLanguages, string? TitleDe = null, string? TitleEn = null)
{
    public int Index => EpisodeKey.Parse(Url).Index;
}

/// <summary>Alle Aufträge und der Fortschritt der Datei, die gerade entsteht. Der Downloader lädt immer nur eine.</summary>
public record AwQueue(List<AwQueueItem> Items, AwFileProgress? FfmpegProgress = null);

public record AwFileProgress(double Percent, bool Active);

/// <summary>Ein Auftrag im Downloader. Episodes und Errors enthalten selbst JSON: Listen aus Adressen oder Objekten mit "url".</summary>
public record AwQueueItem(
    int Id,
    string Status,
    int TotalEpisodes,
    int CurrentEpisode,
    string? Episodes,
    string? Errors,
    string? CaptchaUrl,
    string? SeriesUrl = null,
    string? CompletedAt = null)
{
    public bool IsActive => Status is "queued" or "running";

    public List<string> EpisodeUrls => [.. Read(Episodes).Select(e => e.Url)];

    /// <summary>Gets die fehlgeschlagenen Folgen. "failed" heißt, dass keine einzige geklappt hat, auch wenn die Fehlerliste nach einem Absturz leer ist.</summary>
    public List<string> FailedUrls => Status == "failed" ? EpisodeUrls : [.. Read(Errors).Select(e => e.Url).Distinct()];

    /// <summary>Gets die Folgen, bei denen niemand die Abfrage „Bist du ein Mensch?“ der Seite beantwortet hat.</summary>
    public List<string> CaptchaUrls => [.. Read(Errors).Where(e => IsCaptcha(e.Error)).Select(e => e.Url).Distinct()];

    /// <summary>
    /// Gets a value indicating whether der Auftrag an der Abfrage hängt und offenbar niemand da ist: Zwei Folgen
    /// nacheinander sind daran gescheitert und die nächste wartet schon wieder. Jede blockiert den Downloader zwei Minuten.
    /// </summary>
    public bool IsStuckOnCaptcha =>
        Status == "running"
        && !string.IsNullOrEmpty(CaptchaUrl)
        && CurrentEpisode >= 2
        && EpisodeUrls.Take(CurrentEpisode).TakeLast(2).All(CaptchaUrls.Contains);

    /// <summary>Gets die Folgen, die ein beendeter Auftrag wirklich geladen hat. CurrentEpisode zählt bei Abbruch die erledigten.</summary>
    public List<string> LoadedUrls => [.. (Status == "cancelled" ? EpisodeUrls.Take(CurrentEpisode) : EpisodeUrls).Except(FailedUrls)];

    private static bool IsCaptcha(string error) =>
        error.Contains("captcha", StringComparison.OrdinalIgnoreCase) || error.Contains("verification timed out", StringComparison.OrdinalIgnoreCase);

    private static List<(string Url, string Error)> Read(string? json)
    {
        using var list = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "[]" : json);
        return
        [
            .. list.RootElement.EnumerateArray()
                .Select(e => e.ValueKind == JsonValueKind.String ? (Url: e.GetString(), Error: null) : (Url: Text(e, "url"), Error: Text(e, "error")))
                .Where(e => e.Url is not null)
                .Select(e => (e.Url!, e.Error ?? string.Empty))
        ];

        static string? Text(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}

public record AwPaths(List<AwPath> Paths);

public record AwPath(int Id, string Name, string Path, string? DefaultSites)
{
    /// <summary>Gets den Namen des Ordners, z. B. "Serien" bei /app/Serien oder D:\Medien\Serien.</summary>
    public string Folder => Path.TrimEnd('/', '\\').Split('/', '\\')[^1];

    public bool IsDefaultFor(string site) =>
        (DefaultSites ?? string.Empty).Split(',', StringSplitOptions.TrimEntries).Contains(site);

    /// <summary>
    /// Derselbe Ordner heißt in den Containern verschieden, etwa /data/tvshows/Kids in Jellyfin
    /// und /app/Kids im Downloader. Gleich ist nur der letzte Teil.
    /// </summary>
    /// <param name="folder">Name des Ordners in Jellyfin.</param>
    /// <returns>Ob dieser Pfad gemeint ist.</returns>
    public bool IsFolder(string folder) =>
        folder.Equals(Folder, StringComparison.OrdinalIgnoreCase) || folder.Equals(Name, StringComparison.OrdinalIgnoreCase);
}

public record AwDownload(string Title, string SeriesUrl, List<string> Episodes, string Language, string Provider, int? CustomPathId);

public record AwQueued(int QueueId);
