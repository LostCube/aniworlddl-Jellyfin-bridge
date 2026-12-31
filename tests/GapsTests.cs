using Jellyfin.Plugin.AniworldBridge.Services;
using Xunit;

public class GapsTests
{
    private static string Missing(params (int Season, int[] Episodes)[] seasons) =>
        string.Join(" ", LibraryLookup.Missing(seasons.SelectMany(s => s.Episodes.Select(e => (s.Season, e)))).Select(m => $"S{m.Key}:{string.Join(",", m.Value)}"));

    [Fact]
    public void LueckenMittendrinUndAmAnfang() =>
        Assert.Equal("S1:3 S3:1,2", Missing((1, [1, 2, 4, 5]), (2, [1, 2, 3]), (3, [3, 4, 5])));

    [Fact]
    public void AmEndeFehltNichtsErkennbares() => Assert.Equal(string.Empty, Missing((1, [1, 2, 3])));

    [Fact]
    public void DurchgezaehlteSerie_BeginntNichtBeiEins() =>
        // One Piece, Staffel 13 beginnt bei Folge 382
        Assert.Equal("S13:384", Missing((13, [382, 383, 385, 386])));

    [Fact]
    public void EinzelneSpaeteFolge_IstKeineLuecke() => Assert.Equal(string.Empty, Missing((2, [12])));

    [Fact]
    public void SpecialsUndLeeres_ZaehlenNicht()
    {
        Assert.Equal(string.Empty, Missing((0, [1, 5, 9])));
        Assert.Empty(LibraryLookup.Missing([]));
    }

    [Fact]
    public void ZaehltJellyfinAnders_WirdDieLueckeNichtFalschGefuellt()
    {
        // Demon Slayer nach TMDB gezählt: Folge 5 der dritten Staffel ist auf AniWorld eine andere als hier
        SeasonSize[] tmdb = [new(1, 26), new(2, 7), new(3, 11), new(4, 11), new(5, 8)], site = [new(1, 26), new(2, 18), new(3, 11), new(4, 8)];
        HashSet<(int, int)> library = [.. Enumerable.Range(1, 26).Select(e => (1, e)), .. Enumerable.Range(1, 7).Select(e => (2, e)), .. Enumerable.Range(1, 11).Where(e => e != 5).Select(e => (3, e))];
        var owned = new OwnedEpisodes(library, SeasonMapper.Compare(tmdb, site), true);
        Assert.Equal(Presence.Unclear, owned.Find(3, 5, 5, false, false));

        // Wie auf der Seite gezählt passt die Nummer
        library = [.. Enumerable.Range(1, 26).Select(e => (1, e)), .. Enumerable.Range(1, 18).Select(e => (2, e)), .. Enumerable.Range(1, 11).Where(e => e != 5).Select(e => (3, e))];
        Assert.Equal(Presence.Missing, new OwnedEpisodes(library, SeasonMapper.Compare(tmdb, site), true).Find(3, 5, 5, false, false));
    }
}
