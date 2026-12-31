using System.Globalization;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>Von Hand eingetragener Link zu einer Serie oder zu einer einzelnen Staffel.</summary>
/// <param name="Source">Seite, zu der der Link gehört.</param>
/// <param name="Url">Adresse der Serie, ohne Staffel und Folge.</param>
/// <param name="Season">Staffel aus dem Link, null für die ganze Serie.</param>
public sealed partial record SeriesLink(Source Source, string Url, int? Season)
{
    /// <summary>Liest einen Link, wie man ihn aus dem Browser oder dem Downloader kopiert.</summary>
    /// <param name="text">Der eingetragene Text.</param>
    /// <returns>Der Link oder null, wenn er zu keiner der beiden Seiten passt.</returns>
    public static SeriesLink? Parse(string? text)
    {
        var match = Pattern().Match(text?.Trim() ?? string.Empty);
        if (!match.Success)
        {
            return null;
        }

        var season = match.Groups["season"];
        return new SeriesLink(
            match.Groups["anime"].Success ? Source.AniWorld : Source.SerienStream,
            match.Groups["anime"].Success ? $"https://aniworld.to/anime/stream/{match.Groups["anime"].Value}" : $"https://serienstream.to/serie/{match.Groups["serie"].Value}",
            season.Success ? int.Parse(season.Value, CultureInfo.InvariantCulture) : null);
    }

    // AniWorld zeigt im Browser /anime/<serie>, der Downloader nennt dieselbe Seite /anime/stream/<serie>
    [GeneratedRegex(@"^https?://(?:www\.)?(?:aniworld\.to/anime/(?:stream/)?(?!stream(?:[/?#]|$))(?<anime>[a-z0-9-]+)|(?:s\.to|serienstream\.(?:to|cx))/serie/(?:stream/)?(?<serie>[a-z0-9-]+))(?:/staffel-(?<season>\d{1,4}))?(?:[/?#].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Pattern();
}
