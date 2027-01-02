using System.Text.Json;
using Jellyfin.Plugin.AniworldBridge.Services;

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

    /// <summary>Liest eine einzelne Anfrage, auch wenn sie schon erledigt ist.</summary>
    /// <param name="requestId">Nummer der Anfrage.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <returns>Die Anfrage, oder null wenn sie gelöscht wurde.</returns>
    public Task<SeerrRequest?> GetRequestAsync(int requestId, CancellationToken cancellationToken) =>
        FindAsync<SeerrRequest>($"/api/v1/request/{requestId}", cancellationToken);

    /// <summary>Setzt einen Film oder einzelne Staffeln auf „verfügbar“. Seerr schließt damit auch die Anfrage ab.</summary>
    /// <param name="mediaId">Nummer des Titels in Seerr, nicht die von TMDB.</param>
    /// <param name="seasons">Die Staffeln, leer bei einem Film.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <returns>Die laufende Anfrage.</returns>
    public Task MarkAvailableAsync(int mediaId, IEnumerable<int> seasons, CancellationToken cancellationToken) =>
        SendAsync<JsonElement>(
            HttpMethod.Post,
            $"/api/v1/media/{mediaId}/available",
            new { Is4k = false, Seasons = seasons.Select(s => new { SeasonNumber = s }) },
            cancellationToken);

    /// <summary>Setzt eine Serie auf „teilweise verfügbar“. Ihre Staffeln behalten ihren Stand.</summary>
    /// <param name="mediaId">Nummer der Serie in Seerr, nicht die von TMDB.</param>
    /// <param name="cancellationToken">Abbruch.</param>
    /// <returns>Die laufende Anfrage.</returns>
    public Task MarkPartialAsync(int mediaId, CancellationToken cancellationToken) =>
        SendAsync<JsonElement>(HttpMethod.Post, $"/api/v1/media/{mediaId}/partial", new { Is4k = false }, cancellationToken);
}

public record SeerrPage(List<SeerrRequest> Results);

public record SeerrRequest(
    int Id, int Status, DateTime CreatedAt, string Type, SeerrMedia Media, List<SeerrSeason>? Seasons, SeerrUser? RequestedBy, bool Is4k = false)
{
    public const int Pending = 1;
    public const int Declined = 3;
    public const int Completed = 5;

    public bool IsMovie => Type == "movie";
}

/// <summary>Was Seerr über einen Titel weiß. Id ist seine eigene Nummer, TmdbId die von TMDB.</summary>
public record SeerrMedia(int Id, int TmdbId, int Status, List<SeerrMediaSeason>? Seasons)
{
    public const int Available = 5;
    public const int Blocklisted = 6;

    public bool HasSeason(int number) => Seasons?.Exists(s => s.SeasonNumber == number && s.Status == Available) == true;
}

public record SeerrMediaSeason(int SeasonNumber, int Status);

public record SeerrSeason(int SeasonNumber, int EpisodeCount);

public record SeerrUser(string? DisplayName, string? JellyfinUserId)
{
    /// <summary>Gets das Jellyfin-Konto dahinter, null bei Konten, die es nur in Seerr gibt.</summary>
    public Guid? JellyfinUser => Guid.TryParse(JellyfinUserId, out var id) ? id : null;
}

public record SeerrMovie(
    string? Title,
    string? OriginalTitle,
    string? OriginalLanguage,
    string? ReleaseDate,
    int? Runtime,
    List<SeerrTag>? Genres,
    List<SeerrTag>? Keywords,
    SeerrExternalIds? ExternalIds,
    SeerrMedia? MediaInfo)
{
    public bool IsAnime => SeerrTag.AreAnime(Genres, Keywords, OriginalLanguage);
}

public record SeerrTv(
    string? Name,
    string? OriginalName,
    string? OriginalLanguage,
    string? FirstAirDate,
    List<SeerrTag>? Genres,
    List<SeerrTag>? Keywords,
    List<SeerrSeason>? Seasons,
    SeerrExternalIds? ExternalIds,
    SeerrMedia? MediaInfo = null,
    SeerrEpisode? LastEpisodeToAir = null,
    SeerrEpisode? NextEpisodeToAir = null)
{
    public bool IsAnimated => SeerrTag.AreAnimated(Genres);

    public bool IsAnime => SeerrTag.AreAnime(Genres, Keywords, OriginalLanguage);

    /// <summary>Gets die regulären Staffeln mit so vielen Folgen, wie bisher gelaufen sind. TMDB führt oft schon die kommenden.</summary>
    public List<SeasonSize> Aired =>
        [.. (Seasons ?? []).Where(s => s.SeasonNumber > 0).Select(s => new SeasonSize(s.SeasonNumber, Math.Clamp(CountAired(s), 0, s.EpisodeCount)))];

    private int CountAired(SeerrSeason season)
    {
        // Ist keine nächste Folge bekannt, zählt die letzte. Nummern über die ganze Serie hinweg sind größer als die Staffel und gelten als „alle“
        var (current, count) = NextEpisodeToAir is { } next ? (next.SeasonNumber, next.EpisodeNumber - 1)
            : LastEpisodeToAir is { } last ? (last.SeasonNumber, last.EpisodeNumber)
            : (int.MaxValue, 0);
        return season.SeasonNumber < current ? season.EpisodeCount : season.SeasonNumber == current ? count : 0;
    }
}

public record SeerrEpisode(int SeasonNumber, int EpisodeNumber);

public record SeerrTag(int Id)
{
    // Dieselbe TMDB-Kennung, an der auch Seerr selbst Anime erkennt
    private const int AnimeKeyword = 210024;
    private const int AnimationGenre = 16;

    public static bool AreAnimated(IEnumerable<SeerrTag>? genres) => genres?.Any(g => g.Id == AnimationGenre) ?? false;

    public static bool AreAnime(IEnumerable<SeerrTag>? genres, IEnumerable<SeerrTag>? keywords, string? language) =>
        (keywords?.Any(k => k.Id == AnimeKeyword) ?? false) || (language == "ja" && AreAnimated(genres));
}

public record SeerrExternalIds(string? ImdbId);
