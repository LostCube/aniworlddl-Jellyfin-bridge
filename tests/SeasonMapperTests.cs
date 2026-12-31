using Jellyfin.Plugin.AniworldBridge.Services;
using Xunit;

/// <summary>Die Folgenzahlen sind echte Werte von TMDB und den Seiten, Stand 30.12.2026.</summary>
public class SeasonMapperTests
{
    private static SeasonSize[] Seasons(params int[] counts) => [.. counts.Select((c, i) => new SeasonSize(i + 1, c))];

    private static string Map(int[] requested, SeasonSize[] tmdb, SeasonSize[] site)
    {
        var ranges = SeasonMapper.Map(requested.ToHashSet(), tmdb, site);
        return ranges is null ? "unklar" : ranges.Count == 0 ? "noch nicht da" : string.Join(" ", ranges.Select(r => $"S{r.Season}:{r.From}-{r.To}"));
    }

    [Theory]
    [InlineData(1, "S1:1-51 S2:1-51 S3:1-52 S4:1-16")]
    [InlineData(2, "S5:1-13")]
    public void BlackClover_QuelleTeiltFeiner(int season, string expected) =>
        Assert.Equal(expected, Map([season], Seasons(170, 26), Seasons(51, 51, 52, 16, 13)));

    [Theory]
    [InlineData(1, "S1:1-26")]
    [InlineData(2, "S2:1-7")]
    [InlineData(3, "S2:8-18")]
    [InlineData(4, "S3:1-11")]
    [InlineData(5, "S4:1-8")]
    public void DemonSlayer_QuelleFasstZusammen(int season, string expected) =>
        Assert.Equal(expected, Map([season], Seasons(26, 7, 11, 11, 8), Seasons(26, 18, 11, 8)));

    [Fact]
    public void DemonSlayer_MehrereStaffelnZugleich() =>
        Assert.Equal("S2:8-18 S4:1-8", Map([3, 5], Seasons(26, 7, 11, 11, 8), Seasons(26, 18, 11, 8)));

    [Fact]
    public void DemonSlayer_FehltDerQuelleEineFolge_WirdNichtGeraten() =>
        Assert.Equal("unklar", Map([3], Seasons(26, 7, 11, 11, 8), Seasons(26, 17, 11, 8)));

    [Fact]
    public void BlackClover_FehltDerQuelleEineFolge_WirdNichtGeraten() =>
        Assert.Equal("unklar", Map([2], Seasons(170, 26), Seasons(51, 51, 52, 15, 13)));

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void NewKids_OhneGemeinsameGrenze_WirdNichtGeraten(int season) =>
        Assert.Equal("unklar", Map([season], Seasons(9, 7, 19), Seasons(19)));

    [Theory]
    [InlineData(3, "S3:1-39")]
    [InlineData(4, "S4:1-26")]
    public void Beyblade_GleicheStaffelnAberFolgenFehlen(int season, string expected) =>
        Assert.Equal(expected, Map([season], Seasons(51, 51, 52, 38), Seasons(51, 51, 39, 26)));

    [Theory]
    [InlineData(5, "S5:1-26")]
    [InlineData(13, "S13:1-4")]
    [InlineData(14, "noch nicht da")]
    public void PawPatrol_DoppelfolgenZaehlenHalb(int season, string expected) =>
        Assert.Equal(expected, Map([season], Seasons(47, 47, 50, 45, 49, 47, 47, 47, 42, 49, 50, 20, 19, 22), Seasons(26, 26, 26, 26, 26, 26, 27, 26, 26, 26, 24, 6, 4)));

    [Fact]
    public void NeueStaffelNurBeiTmdb() => Assert.Equal("noch nicht da", Map([2], Seasons(12, 1), Seasons(12)));

    [Fact]
    public void LaufendeStaffel_LiefertWasEsGibt() => Assert.Equal("S2:1-1", Map([2], Seasons(12, 12), Seasons(12, 1)));

    [Fact]
    public void LaufendeStaffel_QuelleIstWeiterAlsTmdb() => Assert.Equal("S2:1-8", Map([2], Seasons(12, 3), Seasons(12, 8)));

    [Fact]
    public void GanzeSerie_NimmtAllesDerQuelle() => Assert.Equal("S1:1-24 S2:1-23 S3:1-12", Map([1], Seasons(59), Seasons(24, 23, 12)));

    [Fact]
    public void AngekuendigteStaffelOhneFolgen() => Assert.Equal("noch nicht da", Map([3], Seasons(12, 12, 0), Seasons(12, 12)));

    [Fact]
    public void NurSpecialsAngefragt() => Assert.Equal("noch nicht da", Map([0], Seasons(12, 12), Seasons(12, 12)));

    [Fact]
    public void QuelleOhneStaffeln() => Assert.Equal("noch nicht da", Map([1], Seasons(12), []));

    [Theory]
    // Von 12 Folgen fehlt der Seite eine: Sie zählt 11, die letzte heißt trotzdem 12
    [InlineData(11, 11, 12, true)]
    [InlineData(7, 18, 8, false)]
    [InlineData(7, null, 8, false)]
    public void Ausschnitt_IstNurAmStaffelendeNachObenOffen(int to, int? count, int index, bool expected) =>
        Assert.Equal(expected, new SeasonRange(1, 1, to).Contains(index, count));

    [Fact]
    public void KleineAbweichungBeiGleicherEinteilung() => Assert.Equal("S3:1-13", Map([3], Seasons(25, 24, 12), Seasons(24, 25, 13)));
}
