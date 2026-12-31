using System.Text.Json;
using Jellyfin.Plugin.AniworldBridge.Web;
using Xunit;

public class RequestsPageTests
{
    // Ausschnitt einer echten Antwort von Jellyfin Enhanced 12.20: eine fertige und eine laufende Serie, ein Film
    private const string Answer = """
        {"requests":[
          {"id":4,"type":"tv","title":"Avatar","tmdbId":284833,"mediaStatus":"Partially Available","requestStatus":2,"nextAirDate":"2027-05-21","isComingSoon":true,"canRemove":true},
          {"id":5,"type":"tv","title":"Lädt noch","tmdbId":1,"mediaStatus":"Approved","requestStatus":2,"nextAirDate":"2027-01-09","isComingSoon":true},
          {"id":6,"type":"movie","title":"Film","tmdbId":2,"mediaStatus":"Approved","requestStatus":2,"nextAirDate":null,"isComingSoon":true}],
         "totalPages":1,"totalResults":3,"canApproveRequests":true}
        """;

    private static JsonElement Adjust(bool onlyComingSoon) =>
        JsonDocument.Parse(RequestsPage.Adjust(Answer, onlyComingSoon, id => id is 4 or 6)).RootElement;

    [Fact]
    public void FertigeSerie_GiltAlsVerfuegbar_AndereBleibenWieSieSind()
    {
        var page = Adjust(false);
        var requests = page.GetProperty("requests").EnumerateArray().ToList();
        Assert.Equal(["Available", "Approved", "Approved"], requests.Select(r => r.GetProperty("mediaStatus").GetString()));
        Assert.Equal([false, true, true], requests.Select(r => r.GetProperty("isComingSoon").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, requests[0].GetProperty("nextAirDate").ValueKind);
        Assert.Equal((284833, 2, true), (requests[0].GetProperty("tmdbId").GetInt32(), requests[0].GetProperty("requestStatus").GetInt32(), requests[0].GetProperty("canRemove").GetBoolean()));
        Assert.Equal(3, page.GetProperty("totalResults").GetInt32());
    }

    [Fact]
    public void InDerListeDemnaechst_FehltSie()
    {
        var page = Adjust(true);
        Assert.Equal([5, 6], page.GetProperty("requests").EnumerateArray().Select(r => r.GetProperty("id").GetInt32()));
        Assert.Equal(2, page.GetProperty("totalResults").GetInt32());
    }

    [Theory]
    [InlineData("""{"requests":[],"totalPages":0}""")]
    [InlineData("""{"requests":[{"type":"tv","tmdbId":5}]}""")]
    [InlineData("""{"requests":[{"id":"4","type":7,"isComingSoon":"ja"},null,3]}""")]
    [InlineData("""{"error":true}""")]
    [InlineData("[]")]
    [InlineData("kein JSON")]
    [InlineData("")]
    public void Unerwartetes_BleibtUnveraendert(string json) => Assert.Same(json, RequestsPage.Adjust(json, false, _ => true));
}
