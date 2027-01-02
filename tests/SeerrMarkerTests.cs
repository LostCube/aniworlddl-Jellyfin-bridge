using System.Text.Json;
using Jellyfin.Plugin.AniworldBridge.Clients;
using Jellyfin.Plugin.AniworldBridge.Services;
using Xunit;

public class SeerrMarkerTests
{
    private static readonly DateTime Now = new(2027, 1, 2, 15, 0, 0, DateTimeKind.Utc);

    private static HashSet<(int Season, int Episode)> Owned(params (int Season, int From, int To)[] parts) =>
        [.. parts.SelectMany(p => Enumerable.Range(p.From, p.To - p.From + 1).Select(e => (p.Season, e)))];

    private static List<SeasonSize> Sizes(params int[] counts) => [.. counts.Select((c, i) => new SeasonSize(i + 1, c))];

    [Fact]
    public void EineStaffelBeiTmdb_DreiAufDerSeite()
    {
        // Oshi no Ko
        Assert.Equal([1], SeasonMapper.Covered(Owned((1, 1, 11), (2, 1, 13), (3, 1, 11)), Sizes(35), Sizes(11, 13, 11)));
        Assert.Empty(SeasonMapper.Covered(Owned((1, 1, 11), (2, 1, 13), (3, 1, 10)), Sizes(35), Sizes(11, 13, 11)));
        // TMDB zählt eine Zusammenfassung mit
        Assert.Equal([1], SeasonMapper.Covered(Owned((1, 1, 11), (2, 1, 13), (3, 1, 11)), Sizes(36), Sizes(11, 13, 11)));
    }

    [Fact]
    public void VerschiedenEingeteilt_NurGanzeStaffelnZaehlen()
    {
        // Demon Slayer: bei TMDB fünf Staffeln, auf der Seite vier
        int[] tmdb = [26, 7, 11, 11, 8], site = [26, 18, 11, 8];
        Assert.Equal([1, 2, 3, 4, 5], SeasonMapper.Covered(Owned((1, 1, 26), (2, 1, 18), (3, 1, 11), (4, 1, 8)), Sizes(tmdb), Sizes(site)));
        Assert.Equal([1, 2, 5], SeasonMapper.Covered(Owned((1, 1, 26), (2, 1, 17), (3, 1, 10), (4, 1, 8)), Sizes(tmdb), Sizes(site)));
        Assert.Equal([5], SeasonMapper.Covered(Owned((4, 1, 8)), Sizes(tmdb), Sizes(site)));
    }

    [Fact]
    public void ZaehltJellyfinWieSeerr_IstNichtsZuTun() =>
        Assert.Empty(SeasonMapper.Covered(Owned((1, 1, 26), (2, 1, 7), (3, 1, 11), (4, 1, 11), (5, 1, 8)), Sizes(26, 7, 11, 11, 8), Sizes(26, 18, 11, 8)));

    [Fact]
    public void LaufendeStaffel_IstVollstaendig_WennAllesErschieneneDaIst()
    {
        Assert.Equal([1, 2], SeasonMapper.Covered(Owned((1, 1, 12), (2, 1, 5)), Sizes(12, 5), Sizes(12, 5)));
        // Die sechste Folge gibt es auf der Seite schon, aber noch nicht in Jellyfin
        Assert.Equal([1], SeasonMapper.Covered(Owned((1, 1, 12), (2, 1, 5)), Sizes(12, 5), Sizes(12, 6)));
        // Noch nichts erschienen
        Assert.Equal([1], SeasonMapper.Covered(Owned((1, 1, 12)), Sizes(12, 0), Sizes(12)));
    }

    [Fact]
    public void FehltDerSeiteDieHaelfte_IstNichtsVollstaendig()
    {
        Assert.Empty(SeasonMapper.Covered(Owned((1, 1, 10)), Sizes(22), Sizes(10)));
        Assert.Equal([1], SeasonMapper.Covered(Owned((1, 1, 24), (2, 1, 10)), Sizes(24, 22), Sizes(24, 10)));
    }

    [Fact]
    public void DurchgezaehlteFolgen_ZaehlenNachAnzahl() =>
        Assert.Equal([1, 2], SeasonMapper.Covered(Owned((1, 1, 61), (2, 62, 77)), Sizes(61, 16), Sizes(61, 16)));

    [Theory]
    [InlineData(null, null, 24, 12, 0)]
    [InlineData("2,6", null, 24, 5, 0)]
    [InlineData("1,13", null, 12, 0, 0)]
    [InlineData("3,1", "2,12", 24, 12, 0)]
    [InlineData(null, "2,7", 24, 7, 0)]
    [InlineData("2,1156", null, 24, 12, 0)]
    public void Erschienen_ZaehltBisZurNaechstenFolge(string? next, string? last, params int[] counts)
    {
        var show = new SeerrTv(null, null, null, null, null, null, [new(0, 9), new(1, 24), new(2, 12), new(3, 0)], null, null, Episode(last), Episode(next));
        Assert.Equal(counts, show.Aired.Select(s => s.Count));

        static SeerrEpisode? Episode(string? text) => text?.Split(',') is [var s, var e] ? new SeerrEpisode(int.Parse(s), int.Parse(e)) : null;
    }

    [Fact]
    public void Warteschlange_AuchVonHandGestartetes_JedeSerieNurEinmal()
    {
        static AwQueueItem Job(int id, string status, string series, string[] episodes, string completed, string errors = "[]") =>
            new(id, status, episodes.Length, episodes.Length, JsonSerializer.Serialize(episodes), errors, null, series, completed);

        const string Conan = "https://aniworld.to/anime/stream/detektiv-conan", Star = "https://serienstream.to/serie/star-wars";
        var (until, marks) = SeerrMarker.FromQueue(
            [
                Job(1, "completed", Conan, [Conan + "/staffel-1/episode-1"], "2027-01-02 08:00:00"),
                Job(2, "completed", Conan, [Conan + "/staffel-1/episode-1", Conan + "/staffel-1/episode-2", Conan + "/staffel-2/episode-1"], "2027-01-02 09:30:00", $$"""[{"url":"{{Conan}}/staffel-1/episode-2","error":"x"}]"""),
                Job(3, "completed", Conan, [Conan + "/filme/film-34"], "2027-01-02 09:40:00"),
                Job(4, "failed", Star, [Star + "/staffel-1/episode-1"], "2027-01-02 09:50:00"),
                Job(5, "completed", "https://filmpalast.to/stream/oppenheimer", ["https://filmpalast.to/stream/oppenheimer"], "2027-01-02 09:45:00"),
                Job(6, "running", Star, [Star + "/staffel-1/episode-2"], "2027-01-02 10:00:00")
            ],
            "2027-01-02 09:00:00",
            Now);
        Assert.Equal("2027-01-02 09:50:00", until);
        var mark = Assert.Single(marks);
        Assert.Equal((Conan, 0), (mark.Url, mark.TmdbId));
        Assert.Equal([new(1, 1), new(2, 1)], mark.Loaded!);

        Assert.Equal(("2027-01-02 09:50:00", 0), (SeerrMarker.FromQueue([], until, Now).Until, SeerrMarker.FromQueue([], until, Now).Marks.Count));
    }

    [Fact]
    public void Vormerken_FuehrtGleichesZusammen()
    {
        Mark known = new(85937, "tt9335498", false, "https://aniworld.to/anime/stream/a", Now, Now), manual = new(0, null, false, "https://aniworld.to/anime/stream/a", Now.AddHours(1), Now);
        var merged = Assert.Single(SeerrMarker.Merge([known], manual));
        Assert.Equal((85937, "tt9335498", Now.AddHours(1)), (merged.TmdbId, merged.ImdbId, merged.Since));

        // Dieselbe Nummer kann bei TMDB ein Film und eine Serie sein
        Assert.Equal(2, SeerrMarker.Merge([known], new Mark(85937, null, true, null, Now, Now)).Count);
        Assert.Equal(2, SeerrMarker.Merge([manual], new Mark(0, null, false, "https://aniworld.to/anime/stream/b", Now, Now)).Count);
    }
}
