using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.AniworldBridge.Clients;
using Jellyfin.Plugin.AniworldBridge.Services;
using Xunit;

public class UserTextTests
{
    public static TheoryData<TextKey> Keys => [.. Enum.GetValues<TextKey>()];

    [Theory]
    [MemberData(nameof(Keys))]
    public void JederText_IstInBeidenSprachenDa_MitDenselbenWerten(TextKey key)
    {
        // Werte, die in keinem Satz vorkommen. Beim zweiten Durchlauf gilt die Einzahl
        foreach (var first in new[] { "«a»", "1" })
        {
            var text = UserText.Of(key, first, "«b»", "«c»");
            string english = text.In("en")!, german = text.In("de")!;
            Assert.False(string.IsNullOrWhiteSpace(english) || string.IsNullOrWhiteSpace(german));
            Assert.Equal(Marks(english), Marks(german));
            Assert.DoesNotContain('|', english + german);
            Assert.DoesNotMatch("[„äöüß]", english);
        }

        static string Marks(string sentence) => string.Concat(Regex.Matches(sentence, "«.»").Select(m => m.Value).Distinct().Order());
    }

    [Theory]
    [InlineData(1, "1 Folge geladen.", "1 episode downloaded.")]
    [InlineData(12, "12 Folgen geladen.", "12 episodes downloaded.")]
    [InlineData(0, "0 Folgen geladen.", "0 episodes downloaded.")]
    public void EinzahlUndMehrzahl(int count, string german, string english)
    {
        var text = UserText.Of(TextKey.Loaded, count);
        Assert.Equal((german, english), (text.In("de"), text.In("en")));
    }

    [Fact]
    public void UnbekannterSchluesselAusNeuererFassung_IstKeinFehler()
    {
        Assert.Null(new UserText("GibtEsNochNicht", []).In("de"));
        Assert.Null(new UserText(nameof(TextKey.Loading), ["3"]).In("de"));
    }

    [Fact]
    public void Verlauf_BehaeltDieMeldungBeimSpeichern_UndAlteEintraegeBleibenLesbar()
    {
        var entry = new ForwardEntry(1, DateTime.UtcNow, "Test", null, ForwardState.Waiting, string.Empty, DateTime.UtcNow)
            .With(ForwardState.Done, UserText.Of(TextKey.LoadedMoreToCome, 13));
        var read = JsonSerializer.Deserialize<ForwardEntry>(JsonSerializer.Serialize(entry))!;
        Assert.Equal(entry, read);
        Assert.Equal("13 Folgen geladen. Neue kommen automatisch nach.", read.Text!.In("de"));
        Assert.Equal("13 episodes downloaded. New ones follow automatically.", read.Message);

        // So steht es in Dateien der Fassung 1.0.1.0
        var old = RequestStore.Read("""[{"RequestId":7,"Created":"2026-12-30T18:00:00Z","Title":"Test","State":"Done","Message":"Vollständig vorhanden.","Updated":"2026-12-30T18:00:00Z"}]""")![7];
        Assert.Null(old.Text);
        Assert.Equal("Vollständig vorhanden.", old.GetMessage());
    }

    [Fact]
    public void Stoerung_LaesstSichInBeidenSprachenErklaeren()
    {
        var error = new ServiceException(UserText.Of(TextKey.HttpError, "Seerr", 500, ": kaputt"));
        Assert.Equal("Seerr answers with HTTP 500: kaputt", error.Message);
        Assert.Equal("Seerr antwortet mit HTTP 500: kaputt", error.Text.In("de"));
    }
}
