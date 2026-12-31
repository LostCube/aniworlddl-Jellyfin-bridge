using System.Globalization;
using System.Text;

namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>Hilfen zum Suchen und Vergleichen von Serientiteln.</summary>
public static class Titles
{
    private const int MaxTerms = 12;
    private static readonly string[] Breaks = [": ", ", ", "! ", "? ", " - ", " – ", " -", " ~"];

    /// <summary>
    /// Suchbegriffe vom genauesten zum allgemeinsten. Die Seiten suchen nur nach zusammenhängendem
    /// Text: schon ein anderer Apostroph oder ein abweichendes Wort ergibt null Treffer.
    /// </summary>
    /// <param name="titles">Bekannte Titel der Serie.</param>
    /// <returns>Suchbegriffe ohne Wiederholungen.</returns>
    public static List<string> SearchTerms(IReadOnlyCollection<string> titles) =>
    [
        .. titles.Concat(titles.Select(Head)).Concat(titles.Select(FirstWords))
            .Where(t => t.Length >= 3 || (t.Length == 2 && t.All(char.IsAsciiDigit)))
            .SelectMany(t => new[] { t, t.Replace('\'', '’'), t.Replace('’', '\'') })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxTerms)
    ];

    /// <summary>Anteil gemeinsamer Wörter mit dem ähnlichsten bekannten Titel, von 0 bis 1.</summary>
    /// <param name="title">Titel eines Treffers.</param>
    /// <param name="known">Bekannte Titel der Serie.</param>
    /// <returns>Ähnlichkeit von 0 bis 1.</returns>
    public static double Similarity(string title, IEnumerable<string> known)
    {
        var words = Words(title);
        return known.Select(Words)
            .Select(k => (double)k.Intersect(words).Count() / Math.Max(1, Math.Max(k.Count, words.Count)))
            .DefaultIfEmpty(0)
            .Max();
    }

    public static bool IsSame(string title, IEnumerable<string> known) =>
        known.Any(k => string.Concat(Fold(k).Split(' ')) == string.Concat(Fold(title).Split(' ')));

    /// <summary>Ob ein Titel in lateinischer Schrift lesbar ist. Reine Zifferntitel wie "1899" sind es auch.</summary>
    /// <param name="title">Der Titel.</param>
    /// <returns>Ob die Seiten ihn so führen könnten.</returns>
    public static bool HasLatin(string title) =>
        title.Any(char.IsAsciiLetter) || (title.Any(char.IsAsciiDigit) && !title.Any(char.IsLetter));

    /// <summary>Startjahr aus Angaben wie "2023-10-22" oder "2023-2026".</summary>
    /// <param name="text">Datum oder Zeitraum.</param>
    /// <returns>Das Jahr oder null.</returns>
    public static int? Year(string? text) =>
        text?.Length >= 4 && int.TryParse(text.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var year) ? year : null;

    /// <summary>"Frieren: Beyond Journey's End" wird zu "Frieren".</summary>
    private static string Head(string title)
    {
        var cut = Breaks.Select(b => title.IndexOf(b, StringComparison.Ordinal)).Where(i => i > 0).DefaultIfEmpty(title.Length).Min();
        return title[..cut].Trim();
    }

    private static string FirstWords(string title) =>
        string.Join(' ', title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(3)).TrimEnd(',', ':', '!', '?');

    private static HashSet<string> Words(string title) => [.. Fold(title).Split(' ', StringSplitOptions.RemoveEmptyEntries)];

    /// <summary>Kleinbuchstaben ohne Akzente, Satzzeichen werden zu Leerzeichen, Apostrophe entfallen.</summary>
    private static string Fold(string title)
    {
        var result = new StringBuilder();
        foreach (var c in title.Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(c))
            {
                result.Append(char.ToLowerInvariant(c));
            }
            else if (c is not ('\'' or '’') && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                result.Append(' ');
            }
        }

        return result.ToString();
    }
}
