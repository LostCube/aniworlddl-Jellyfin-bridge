using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Jellyfin.Plugin.AniworldBridge.Services;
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
            return json.RootElement.ValueKind == JsonValueKind.Object ? Shorten(Read("error") ?? Read("message")) : null;

            string? Read(string name) =>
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
        RequestAsync(method, path, body, ReadAsync<T>, cancellationToken);

    /// <summary>Liest etwas, das es vielleicht nicht mehr gibt.</summary>
    /// <typeparam name="T">Art der Antwort.</typeparam>
    /// <param name="path">Pfad beim Dienst.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <returns>Die Antwort oder null.</returns>
    protected Task<T?> FindAsync<T>(string path, CancellationToken cancellationToken)
        where T : class =>
        RequestAsync(
            HttpMethod.Get,
            path,
            null,
            async (response, token) => response.StatusCode == HttpStatusCode.NotFound ? null : await ReadAsync<T>(response, token).ConfigureAwait(false),
            cancellationToken);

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

    private async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await ThrowOnErrorAsync(response, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<T>(options, cancellationToken).ConfigureAwait(false)
            ?? throw new ServiceException(UserText.Of(TextKey.EmptyAnswer, serviceName));
    }

    private async Task ThrowOnErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            var reason = GetReason(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
            var status = (int)response.StatusCode;
            throw new ServiceException(UserText.Of(
                status is 401 or 403 ? TextKey.HttpForbidden : TextKey.HttpError, serviceName, status, reason is null ? string.Empty : $": {reason}"));
        }
    }

    private async Task<T> RequestAsync<T>(
        HttpMethod method, string path, object? body, Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        var (baseUrl, apiKey) = Endpoint;
        if (!Uri.TryCreate(baseUrl.TrimEnd('/') + path, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ServiceException(UserText.Of(TextKey.BadAddress, serviceName));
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
            throw new ServiceException(UserText.Of(TextKey.Unreachable, serviceName, ex.Message), ex);
        }
        catch (JsonException ex)
        {
            throw new ServiceException(UserText.Of(TextKey.NoJson, serviceName), ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ServiceException(UserText.Of(TextKey.TimedOut, serviceName), ex);
        }
    }
}

/// <summary>Vorübergehendes Problem mit einem der Dienste, wird später erneut versucht.</summary>
public class ServiceException(UserText text, Exception? inner = null) : Exception(text.In(UserTexts.English), inner)
{
    /// <summary>Gets die Erklärung, die sich in jeder Sprache zeigen lässt.</summary>
    public UserText Text { get; } = text;
}
