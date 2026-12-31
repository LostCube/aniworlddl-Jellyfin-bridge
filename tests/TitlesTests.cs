using Jellyfin.Plugin.AniworldBridge.Services;
using Xunit;

public class TitlesTests
{
    [Theory]
    // Links der Titel bei TMDB, rechts der bei AniWorld. Die Seite findet nur zusammenhängenden Text.
    [InlineData("So I'm a Spider, So What?", "So I’m a Spider, So What?")]
    [InlineData("As a Reincarnated Aristocrat, I'll Use My Appraisal Skill to Rise in the World", "As a Reincarnated Aristocrat, I’ll Use My Appraisal Skill to Rise in the New World")]
    [InlineData("Re:ZERO -Starting Life in Another World-", "Re:ZERO - Starting Life in Another World")]
    [InlineData("Frieren: Beyond Journey's End", "Frieren: Beyond Journey’s End")]
    [InlineData("The Aristocrat's Otherworldly Adventure: Serving Gods Who Go Too Far", "The Aristocrat’s Otherworldly Adventure: Serving Gods Who Go Too Far")]
    public void EinSuchbegriffTrifftDenTitelDerSeite(string tmdb, string site) =>
        Assert.Contains(Titles.SearchTerms([tmdb]), term => site.Contains(term, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void GenauerTitelKommtZuerst() => Assert.Equal("Naruto", Titles.SearchTerms(["Naruto", "Naruto Shippuden"])[0]);

    [Fact]
    public void KeineZuKurzenOderDoppeltenBegriffe()
    {
        var terms = Titles.SearchTerms(["K", "One Piece", "One Piece"]);
        Assert.Equal(["One Piece"], terms);
    }

    [Theory]
    [InlineData("1899")]
    [InlineData("24")]
    public void ReineZifferntitelWerdenGesucht(string title) => Assert.Equal([title], Titles.SearchTerms([.. new[] { title }.Where(Titles.HasLatin)]));

    [Theory]
    [InlineData("進撃の巨人")]
    [InlineData("86―エイティシックス―")]
    public void FremdeSchriftWirdNichtGesucht(string title) => Assert.False(Titles.HasLatin(title));

    [Theory]
    [InlineData("Pokémon", "Pokemon", true)]
    [InlineData("Dr. STONE", "Dr. Stone", true)]
    [InlineData("Naruto", "Naruto Shippuden", false)]
    public void GleicherTitel(string a, string b, bool same) => Assert.Equal(same, Titles.IsSame(a, [b]));

    [Fact]
    public void AehnlichsterTrefferLiegtVorn()
    {
        string[] hits = ["Boruto: Naruto Next Generations", "Naruto Shippuden", "Naruto"];
        Assert.Equal("Naruto", hits.OrderByDescending(h => Titles.Similarity(h, ["Naruto"])).First());
    }

    [Theory]
    [InlineData("2023-2026", 2023)]
    [InlineData("2023-10-22", 2023)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Startjahr(string? text, int? year) => Assert.Equal(year, Titles.Year(text));
}
