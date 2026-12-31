using System.Globalization;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.AniworldBridge.Clients;

/// <summary>Staffel und Folge aus einer Adresse wie …/staffel-2/episode-8. Gezählt wird immer ab Staffelbeginn.</summary>
public readonly partial record struct EpisodeKey(int Season, int Index)
{
    public static EpisodeKey Parse(string url)
    {
        var match = Pattern().Match(url);
        return match.Success
            ? new EpisodeKey(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture))
            : default;
    }

    [GeneratedRegex(@"/staffel-(\d{1,4})/episode-(\d{1,5})(?:/|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Pattern();
}
