using Jellyfin.Plugin.AniworldBridge.Services;
using Xunit;

/// <summary>Die Folgenzahlen sind echte Werte von TMDB und AniWorld, Stand 30.12.2026.</summary>
public class OwnedEpisodesTests
{
    private static readonly int[] DemonSlayerTmdb = [26, 7, 11, 11, 8];
    private static readonly int[] DemonSlayerSite = [26, 18, 11, 8];
    private static readonly int[] BlackCloverTmdb = [170, 26];
    private static readonly int[] BlackCloverSite = [51, 51, 52, 16, 26];

    private static IEnumerable<SeasonSize> Sizes(int[] counts) => counts.Select((c, i) => new SeasonSize(i + 1, c));

    private static HashSet<(int, int)> Library(params int[] counts) =>
        [.. counts.SelectMany((c, i) => Enumerable.Range(1, c).Select(e => (i + 1, e)))];

    /// <summary>Was das Plugin zu einer ganzen Staffel der Seite sagt, wenn der Downloader keine Datei kennt.</summary>
    private static string Season(int season, int[] tmdb, int[] site, HashSet<(int, int)> library, bool wasSent = false)
    {
        var owned = new OwnedEpisodes(library, SeasonMapper.Compare(Sizes(tmdb), Sizes(site)));
        return string.Join(" ", Enumerable.Range(1, site[season - 1])
            .Select(e => owned.Find(season, e, e, library.Contains((season, e)), wasSent))
            .GroupBy(p => p).Select(g => $"{g.Key}:{g.Count()}"));
    }

    [Fact]
    public void NachTmdbGezaehlt_FehltDieGesuchteStaffel_WirdDasErkannt() =>
        // Bis hier hieß es fälschlich „vollständig“: Staffel 3 ist da, aber das Vergnügungsviertel statt des Schmiededorfs
        Assert.Equal("Taken:11", Season(3, DemonSlayerTmdb, DemonSlayerSite, Library(26, 7, 11)));

    [Fact]
    public void NachTmdbGezaehlt_StaffelIstDa_WirdNichtDoppeltGeladen()
    {
        Assert.Equal("Present:11", Season(3, DemonSlayerTmdb, DemonSlayerSite, Library(26, 7, 11, 11)));
        // Staffel 2 der Seite sind zwei Staffeln bei TMDB, die zweite davon fehlt hier
        Assert.Equal("Present:7 Missing:11", Season(2, DemonSlayerTmdb, DemonSlayerSite, Library(26, 7)));
    }

    [Fact]
    public void WieAufDerSeiteGezaehlt_GeltenDerenNummern()
    {
        Assert.Equal("Present:11", Season(3, DemonSlayerTmdb, DemonSlayerSite, Library(26, 18, 11)));
        Assert.Equal("Missing:8", Season(4, DemonSlayerTmdb, DemonSlayerSite, Library(26, 18, 11)));
        // Auch mitten im Laden: 12 Folgen passen nicht in die 7 von TMDB
        Assert.Equal("Present:12 Missing:6", Season(2, DemonSlayerTmdb, DemonSlayerSite, Library(26, 12)));
        Assert.Equal("Present:26", Season(5, BlackCloverTmdb, BlackCloverSite, Library(BlackCloverSite)));
        Assert.Equal("Missing:26", Season(5, BlackCloverTmdb, BlackCloverSite, Library(51, 20)));
    }

    [Fact]
    public void NurEineStaffelDa_LaesstSichNichtSagen()
    {
        // Elf Folgen unter Nummer 3 können beides sein
        HashSet<(int, int)> library = [.. Enumerable.Range(1, 11).Select(e => (3, e))];
        Assert.Equal("Unclear:11", Season(3, DemonSlayerTmdb, DemonSlayerSite, library));
        Assert.Equal("Missing:8", Season(4, DemonSlayerTmdb, DemonSlayerSite, library));
    }

    [Fact]
    public void SelbstGeladen_OderStaffelVonHandEingetragen_GiltDieNummerDerSeite()
    {
        Assert.Equal("Present:11", Season(3, DemonSlayerTmdb, DemonSlayerSite, Library(26, 7, 11), wasSent: true));
        Assert.Equal(Presence.Present, new OwnedEpisodes(Library(26, 7, 11), null).Find(3, 1, 1, false, false));
        Assert.Equal(Presence.Missing, new OwnedEpisodes(Library(26, 7), null).Find(3, 1, 1, false, false));
    }

    [Theory]
    // Gleiche Einteilung, die Seite ist bei der laufenden Staffel im Rückstand oder voraus
    [InlineData(new[] { 12, 12 }, new[] { 12, 5 }, new[] { 12, 5 }, 2, "Present:5")]
    [InlineData(new[] { 12, 12 }, new[] { 12, 5 }, new[] { 12, 3 }, 2, "Present:3 Missing:2")]
    [InlineData(new[] { 12, 3 }, new[] { 12, 8 }, new[] { 12, 6 }, 2, "Present:6 Missing:2")]
    // Zahlen passen nicht zusammen: dann zählt wie bisher die Nummer
    [InlineData(new[] { 25, 24, 12 }, new[] { 24, 25, 13 }, new[] { 25, 24, 12 }, 3, "Present:12 Missing:1")]
    // Bei TMDB eine einzige Staffel, auf der Seite zwei
    [InlineData(new[] { 24 }, new[] { 12, 12 }, new[] { 24 }, 2, "Present:12")]
    [InlineData(new[] { 24 }, new[] { 12, 12 }, new[] { 12 }, 2, "Missing:12")]
    [InlineData(new[] { 24 }, new[] { 12, 12 }, new[] { 12, 12 }, 2, "Present:12")]
    public void GewoehnlicheFaelle_BleibenEindeutig(int[] tmdb, int[] site, int[] library, int season, string expected) =>
        Assert.Equal(expected, Season(season, tmdb, site, Library(library)));

    [Fact]
    public void LeereBibliothek_LaedtAlles() => Assert.Equal("Missing:18", Season(2, DemonSlayerTmdb, DemonSlayerSite, []));

    [Fact]
    public void DurchgezaehlteFolgen_BrauchenKeinenVergleich()
    {
        // One Piece: Staffel 23, Folge 25 heißt im Dateinamen 1180
        var numbers = SeasonMapper.Compare(Sizes([61, 16]), Sizes([30, 31, 16]));
        Assert.Equal(Presence.Present, new OwnedEpisodes(new HashSet<(int, int)> { (3, 77) }, numbers).Find(3, 16, 77, false, false));
        Assert.Equal(Presence.Missing, new OwnedEpisodes(new HashSet<(int, int)> { (2, 16) }, numbers).Find(3, 16, 77, false, false));
    }

    [Theory]
    [InlineData("https://aniworld.to/anime/stream/naruto/staffel-2/episode-3", true)]
    [InlineData("https://aniworld.to/anime/naruto/staffel-2/episode-3", true)]
    [InlineData("https://aniworld.to/anime/stream/naruto/staffel-2/episode-14", true)]
    [InlineData("https://aniworld.to/anime/stream/naruto/staffel-1/episode-3", false)]
    [InlineData("https://aniworld.to/anime/stream/naruto-shippuden/staffel-2/episode-3", false)]
    [InlineData("https://serienstream.to/serie/naruto/staffel-2/episode-3", false)]
    [InlineData("https://aniworld.to/anime/stream/naruto/filme/film-1", false)]
    public void KorrigierteZuordnung_FalscheFolgenWerdenErkannt(string episode, bool wanted) =>
        Assert.Equal(wanted, RequestForwarder.IsWanted(episode, "https://aniworld.to/anime/stream/naruto", [new SeasonRange(2, 1, 13)], Sizes([12, 13])));

    [Fact]
    public void Fertig_GiltNurBeimWechsel_NichtBeiJederPruefung()
    {
        var now = new DateTime(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc);
        var loading = new ForwardEntry(1, now, "Test", null, ForwardState.Downloading, string.Empty, now);
        var done = (loading with { State = ForwardState.Done, Updated = now.AddMinutes(1) }).FinishedSince(loading);
        Assert.Equal(now.AddMinutes(1), done.Finished);
        Assert.Equal(now.AddMinutes(1), (done with { Updated = now.AddDays(1) }).FinishedSince(done).Finished);
        Assert.Null((loading with { State = ForwardState.Cancelled }).FinishedSince(loading).Finished);
    }
}
