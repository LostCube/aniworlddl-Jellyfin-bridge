using System.Text.Json;

namespace Jellyfin.Plugin.AniworldBridge.Clients;

public class SeerrClient(IHttpClientFactory httpClientFactory)
    : JsonApi(httpClientFactory, "Seerr", new JsonSerializerOptions(JsonSerializerDefaults.Web))
{
    private const int PageSize = 100;

    protected override (string BaseUrl, string ApiKey) Endpoint =>
        (Plugin.Instance!.Configuration.SeerrUrl, Plugin.Instance.Configuration.SeerrApiKey);

    /// <summary>
    /// Alle ausstehenden und genehmigten Anfragen, älteste zuerst. Der Filter "unavailable" reicht nicht:
    /// er verschweigt neue Staffeln von Serien, die Seerr noch für vollständig hält.
    /// </summary>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <returns>Die offenen Anfragen.</returns>
    public async Task<List<SeerrRequest>> GetOpenRequestsAsync(CancellationToken cancellationToken)
    {
        var all = new List<SeerrRequest>();
        foreach (var filter in new[] { "pending", "approved" })
        {
            SeerrPage page;
            var skip = 0;
            do
            {
                page = await SendAsync<SeerrPage>(
                    HttpMethod.Get,
                    $"/api/v1/request?filter={filter}&sort=added&sortDirection=asc&take={PageSize}&skip={skip}",
                    null,
                    cancellationToken).ConfigureAwait(false);
                all.AddRange(page.Results);
                skip += PageSize;
            }
            while (page.Results.Count == PageSize);
        }

        return [.. all.DistinctBy(r => r.Id).OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)];
    }

    public Task<SeerrTv> GetTvAsync(int tmdbId, string language, CancellationToken cancellationToken) =>
        SendAsync<SeerrTv>(HttpMethod.Get, $"/api/v1/tv/{tmdbId}?language={language}", null, cancellationToken);

    public Task<SeerrMovie> GetMovieAsync(int tmdbId, string language, CancellationToken cancellationToken) =>
        SendAsync<SeerrMovie>(HttpMethod.Get, $"/api/v1/movie/{tmdbId}?language={language}", null, cancellationToken);

    public Task ApproveAsync(int requestId, CancellationToken cancellationToken) =>
        SendAsync<JsonElement>(HttpMethod.Post, $"/api/v1/request/{requestId}/approve", null, cancellationToken);
}

public record SeerrPage(List<SeerrRequest> Results);

public record SeerrRequest(int Id, int Status, DateTime CreatedAt, string Type, SeerrMedia Media, List<SeerrSeason>? Seasons, SeerrUser? RequestedBy)
{
    public const int Pending = 1;
}

public record SeerrMedia(int TmdbId);

public record SeerrSeason(int SeasonNumber, int EpisodeCount);

public record SeerrUser(string? DisplayName, string? JellyfinUserId)
{
    /// <summary>Gets das Jellyfin-Konto dahinter, null bei Konten, die es nur in Seerr gibt.</summary>
    public Guid? JellyfinUser => Guid.TryParse(JellyfinUserId, out var id) ? id : null;
}

public record SeerrMovie(string? Title);

public record SeerrTv(
    string? Name,
    string? OriginalName,
    string? OriginalLanguage,
    string? FirstAirDate,
    List<SeerrTag>? Genres,
    List<SeerrTag>? Keywords,
    List<SeerrSeason>? Seasons,
    SeerrExternalIds? ExternalIds)
{
    // Dieselbe TMDB-Kennung, an der auch Seerr selbst Anime erkennt
    private const int AnimeKeyword = 210024;
    private const int AnimationGenre = 16;

    public bool IsAnimated => Genres?.Any(g => g.Id == AnimationGenre) ?? false;

    public bool IsAnime => (Keywords?.Any(k => k.Id == AnimeKeyword) ?? false) || (OriginalLanguage == "ja" && IsAnimated);
}

public record SeerrTag(int Id);

public record SeerrExternalIds(string? ImdbId);
