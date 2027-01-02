using System.Globalization;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>Adresse eines Films.</summary>
/// <param name="Source">Seite, zu der er gehört.</param>
/// <param name="Url">Die Adresse, so wie der Downloader sie nennt.</param>
/// <param name="Number">Nummer unter den Filmen einer Serie, nur auf AniWorld.</param>
public sealed partial record MovieLink(Source Source, string Url, int? Number = null)
{
    private const string FilmPart = "/filme/film-";

    /// <summary>Gets die Serie, zu der ein Film auf AniWorld gehört.</summary>
    public string? SeriesUrl => Number is null ? null : Url[..Url.IndexOf(FilmPart, StringComparison.Ordinal)];

    /// <summary>Liest einen Link, wie man ihn aus dem Browser oder dem Downloader kopiert.</summary>
    /// <param name="text">Der eingetragene Text.</param>
    /// <returns>Der Link oder null, wenn er zu keinem Film auf einer der Seiten führt.</returns>
    public static MovieLink? Parse(string? text)
    {
        var match = Pattern().Match(text?.Trim() ?? string.Empty);
        if (!match.Success)
        {
            return null;
        }

        if (match.Groups["anime"] is { Success: true } anime)
        {
            var number = int.Parse(match.Groups["number"].Value, CultureInfo.InvariantCulture);
            return new MovieLink(Source.AniWorld, $"https://aniworld.to/anime/stream/{anime.Value}{FilmPart}{number}", number);
        }

        return match.Groups["palast"] is { Success: true } palast ? new MovieLink(Source.FilmPalast, $"https://filmpalast.to/stream/{palast.Value}")
            : match.Groups["filmo"] is { Success: true } filmo ? new MovieLink(Source.Filmo, $"https://filmo.to/movies/{filmo.Value}")
            : new MovieLink(Source.MegaKino, $"https://{match.Groups["kino"].Value}");
    }

    // MegaKino zieht oft um, deshalb bleibt dort der ganze Name der Seite stehen. Folgen von Serien enden auf FilmPalast mit "-s01e02"
    [GeneratedRegex(@"^https?://(?:www\.)?(?:filmpalast\.to/stream/(?![^/?#]*s\d+e\d+(?:-\d+)?(?:[/?#]|$))(?<palast>[^/?#\s]+)|filmo\.to/movies/(?<filmo>[\w-]+)|(?<kino>megakino[\w-]*\.[a-z0-9.-]+/(?!serials/)[\w-]+/\d+-[^/?#\s]+\.html)|aniworld\.to/anime/(?:stream/)?(?<anime>[a-z0-9-]+)/filme/film-(?<number>\d{1,4}))(?:[/?#].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Pattern();
}
