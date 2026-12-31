using System.Text;
using Jellyfin.Plugin.AniworldBridge.Clients;
using Jellyfin.Plugin.AniworldBridge.Services;
using Xunit;

public class ClientTests
{
    [Theory]
    [InlineData("/app/Anime")]
    [InlineData("/app/Anime/")]
    [InlineData(@"D:\Medien\Anime")]
    [InlineData(@"D:\Medien\Anime\")]
    [InlineData("D:/Medien/Anime")]
    public void Pfad_NenntDenOrdner(string path) => Assert.True(new AwPath(1, "Beliebiger Name", path, null).IsFolder("anime"));

    [Theory]
    [InlineData("aniworld", true)]
    [InlineData("aniworld,megakino", true)]
    [InlineData("aniworld,sto", false)]
    [InlineData("sto", false)]
    [InlineData("", false)]
    public void Ordner_NurFuerAnimeSagtEtwasUeberDieSerie(string sites, bool expected) =>
        Assert.Equal(expected, RequestForwarder.IsAnimeFolder(new AwPath(1, "Serien", "/app/Serien", sites)));

    [Fact]
    public void Ordner_UnbekanntSagtNichts() => Assert.False(RequestForwarder.IsAnimeFolder(null));

    [Theory]
    [InlineData("""{"error":"English Sub downloads are disabled"}""", "English Sub downloads are disabled")]
    [InlineData("""{"message":"Request not found.","errors":[]}""", "Request not found.")]
    [InlineData("""{"error":"","message":null}""", null)]
    [InlineData("""["error"]""", null)]
    [InlineData("<html>502 Bad Gateway</html>", null)]
    [InlineData("", null)]
    [InlineData("""{"error":"\ud800"}""", null)]
    [InlineData("""{"error":"Zeile 1\n  Zeile 2"}""", "Zeile 1 Zeile 2")]
    public void Fehlerantwort_NenntDenGrund(string body, string? reason) => Assert.Equal(reason, JsonApi.GetReason(Encoding.UTF8.GetBytes(body)));

    [Fact]
    public void Fehlerantwort_LangerGrundWirdGekuerzt() =>
        Assert.Equal(201, JsonApi.GetReason(Encoding.UTF8.GetBytes("{\"error\":\"" + new string('x', 5000) + "\"}"))!.Length);
}
