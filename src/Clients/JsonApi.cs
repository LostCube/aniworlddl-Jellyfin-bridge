using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MediaBrowser.Common.Net;

namespace Jellyfin.Plugin.AniworldBridge.Clients;

/// <summary>Gemeinsamer JSON-Zugriff für beide Dienste, beide nutzen den Header X-API-Key.</summary>
public abstract class JsonApi(IHttpClientFactory httpClientFactory, string serviceName, JsonSerializerOptions options)
{
    // Eine Staffel mit 50 Folgen braucht im Downloader rund 10 Sekunden, manche haben 200
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(3);
    private const int MaxReason = 200;

    protected abstract (string BaseUrl, string ApiKey) Endpoint { get; }

    /// <summary>Liest aus einer Fehlerantwort den Grund. Er steht in "error", bei Seerr meist in "message".</summary>
    /// <param name="body">Inhalt der Antwort.</param>
    /// <returns>Der Grund, oder null wenn keiner genannt ist.</returns>
    public static string? GetReason(byte[] body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            return json.RootElement.ValueKind == JsonValueKind.Object ? Shorten(Text("error") ?? Text("message")) : null;

            string? Text(string name) =>
                json.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;

            static string? Shorten(string? text)
            {
                var line = text is null ? null : string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                return line?.Length > MaxReason ? line[..MaxReason] + "…" : line;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Kein JSON, oder ein Text mit ungültigen Zeichen
            return null;
        }
    }

    protected Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken cancellationToken) =>
        RequestAsync(method, path, body, async (response, token) =>
        {
            await ThrowOnErrorAsync(response, token).ConfigureAwait(false);
            return await response.Content.ReadFromJsonAsync<T>(options, token).ConfigureAwait(false)
                ?? throw new ServiceException($"{serviceName} hat eine leere Antwort geschickt.");
        }, cancellationToken);

    /// <summary>Holt eine Datei, null wenn es sie gerade nicht gibt.</summary>
    /// <param name="path">Pfad beim Dienst.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <returns>Der Inhalt oder null.</returns>
    protected Task<byte[]?> GetFileAsync(string path, CancellationToken cancellationToken) =>
        RequestAsync(HttpMethod.Get, path, null, async (response, token) =>
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            await ThrowOnErrorAsync(response, token).ConfigureAwait(false);
            return await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        }, cancellationToken);

    private async Task ThrowOnErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            var hint = (int)response.StatusCode is 401 or 403 ? " (API-Key falsch oder ohne Berechtigung?)" : string.Empty;
            var reason = GetReason(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
            throw new ServiceException($"{serviceName} antwortet mit HTTP {(int)response.StatusCode}{hint}{(reason is null ? string.Empty : $": {reason}")}");
        }
    }

    private async Task<T> RequestAsync<T>(
        HttpMethod method, string path, object? body, Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        var (baseUrl, apiKey) = Endpoint;
        if (!Uri.TryCreate(baseUrl.TrimEnd('/') + path, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ServiceException($"{serviceName}: Die Adresse muss mit http:// oder https:// beginnen.");
        }

        using var request = new HttpRequestMessage(method, uri);
        request.Headers.TryAddWithoutValidation("X-API-Key", apiKey.Trim());
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: options);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        using var client = httpClientFactory.CreateClient(NamedClient.Default);
        // Sonst bricht der Client von sich aus schon nach 100 Sekunden ab
        client.Timeout = Timeout.InfiniteTimeSpan;
        try
        {
            using var response = await client.SendAsync(request, timeout.Token).ConfigureAwait(false);
            return await read(response, timeout.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new ServiceException($"{serviceName} ist nicht erreichbar: {ex.Message}", ex);
        }
        catch (JsonException ex)
        {
            throw new ServiceException($"{serviceName} hat keine gültige JSON-Antwort geschickt. Stimmt die Adresse?", ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ServiceException($"{serviceName} hat nicht rechtzeitig geantwortet.", ex);
        }
    }
}

/// <summary>Vorübergehendes Problem mit einem der Dienste, wird später erneut versucht.</summary>
public class ServiceException : Exception
{
    public ServiceException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}
