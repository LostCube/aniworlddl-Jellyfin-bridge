using System.Text.Json;
using Jellyfin.Plugin.AniworldBridge.Clients;
using Jellyfin.Plugin.AniworldBridge.Services;
using Xunit;

public class DownloadTrackerTests
{
    private static readonly DateTime Now = new(2026, 12, 30, 18, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Tomorrow = Now.AddDays(1);

    private static string Url(int episode, int season = 1) => $"https://aniworld.to/anime/stream/test/staffel-{season}/episode-{episode}";

    private static AwQueueItem Job(int id, string status, int episodes, int current = 0, int[]? failed = null, string? captcha = null) => new(
        id,
        status,
        episodes,
        current,
        JsonSerializer.Serialize(Enumerable.Range(1, episodes).Select(e => Url(e))),
        JsonSerializer.Serialize((failed ?? []).Select(e => new { url = Url(e), error = "kaputt" })),
        captcha);

    /// <summary>Auftrag, bei dem die Abfrage „Bist du ein Mensch?“ für einzelne Folgen unbeantwortet blieb. Text wie vom Downloader 5.8.5.</summary>
    private static AwQueueItem Asked(int id, string status, int episodes, int current, int[] unanswered, int[]? broken = null, bool waiting = true) =>
        Job(id, status, episodes, current, captcha: waiting ? "https://x" : null) with
        {
            Errors = JsonSerializer.Serialize(
                unanswered.Select(e => new { url = Url(e), error = $"Player verification timed out for {Url(e)}. Retry and complete verification in the queue's CAPTCHA viewer." })
                    .Concat((broken ?? []).Select(e => new { url = Url(e), error = "Download failed for all providers. VOE: HTTP 404" })))
        };

    private static ForwardEntry Sent(int episodes, params int[] jobs) =>
        Entry(false, jobs) with
        {
            SeriesUrl = "https://serienstream.to/serie/test",
            Seasons = new() { [1] = new SeasonProgress("German Dub", [], [.. Enumerable.Range(1, episodes)]) }
        };

    private static ForwardEntry Entry(bool moreExpected, params int[] jobs) =>
        new(1, Now, "Test", null, ForwardState.Sent, "übergeben", Now, Tomorrow, Jobs: [.. jobs], MoreExpected: moreExpected);

    [Fact]
    public void Laedt_OhneNeueFolge_GiltNichtAlsGeaendert()
    {
        // Sonst würde der Verlauf alle zehn Sekunden neu gespeichert
        var entry = DownloadTracker.Update(Entry(false, 7), [Job(7, "running", 5, 2)], Now);
        Assert.Equal(entry, DownloadTracker.Update(entry, [Job(7, "running", 5, 2)], Now));
        Assert.NotEqual(entry, DownloadTracker.Update(entry, [Job(7, "running", 5, 3)], Now));
    }

    [Fact]
    public void WartetNoch_BleibtUnveraendert()
    {
        var entry = Entry(false, 7);
        Assert.Equal(entry, DownloadTracker.Update(entry, [Job(7, "queued", 12), Job(8, "running", 3)], Now));
    }

    [Fact]
    public void Laedt_ZeigtFortschrittUeberAlleAuftraege()
    {
        var entry = DownloadTracker.Update(Entry(false, 7, 8), [Job(7, "completed", 10, 10), Job(8, "running", 5, 2)], Now);
        Assert.Equal((ForwardState.Downloading, "12 of 15 episodes done."), (entry.State, entry.Message));
        Assert.NotNull(entry.Jobs);
    }

    [Fact]
    public void Captcha_WirdGemeldet() =>
        Assert.Equal(ForwardState.Captcha, DownloadTracker.Update(Entry(false, 7), [Job(7, "running", 5, 2, captcha: "https://x")], Now).State);

    [Fact]
    public void Fertig_OhneOffeneFolgen_HoertAufNachzusehen()
    {
        var entry = DownloadTracker.Update(Entry(false, 7), [Job(7, "completed", 3, 3)], Now);
        Assert.Equal(ForwardState.Done, entry.State);
        Assert.Null(entry.NextAttempt);
        Assert.Null(entry.Jobs);
        Assert.Equal([1, 2, 3], entry.Seasons![1].Present);
    }

    [Fact]
    public void Fertig_LaufendeSerie_SiehtWeiterNach() =>
        Assert.Equal(Tomorrow, DownloadTracker.Update(Entry(true, 7), [Job(7, "completed", 3, 3)], Now).NextAttempt);

    [Fact]
    public void Fehlgeschlagen_ZaehltMitUndVersuchtEsSpaeterErneut()
    {
        var entry = DownloadTracker.Update(Entry(false, 7), [Job(7, "completed", 3, 3, [2])], Now);
        entry = DownloadTracker.Update(entry with { Jobs = [8] }, [Job(8, "failed", 2, 2, [1, 2])], Now);
        Assert.Equal((ForwardState.Error, Now.AddHours(6)), (entry.State, entry.NextAttempt!.Value));
        Assert.Equal(2, entry.Seasons![1].Failed![2]);
        Assert.Equal([1, 3], entry.Seasons![1].Present);
    }

    [Fact]
    public void Fehlgeschlagen_OhneFehlerliste_GiltNichtAlsFertig()
    {
        var entry = DownloadTracker.Update(Entry(false, 7), [Job(7, "failed", 3)], Now);
        Assert.Equal((ForwardState.Error, "3 of 3 episodes failed, the downloader has the details."), (entry.State, entry.Message));
        Assert.False(entry.Seasons![1].Present.Count > 0);
    }

    [Fact]
    public void Abgebrochen_MerktSichNurDieFertigenFolgen()
    {
        var entry = DownloadTracker.Update(Entry(false, 7), [Job(7, "cancelled", 5, 2)], Now);
        Assert.Equal(ForwardState.Cancelled, entry.State);
        Assert.Equal([1, 2], entry.Seasons![1].Present);
    }

    [Theory]
    [InlineData(0, new int[0], false)]
    [InlineData(1, new[] { 1 }, false)]
    [InlineData(2, new[] { 1, 2 }, true)]
    [InlineData(3, new[] { 1, 3 }, false)]
    [InlineData(4, new[] { 1, 3, 4 }, true)]
    public void Abfrage_HaengtErstNachZweiFolgenHintereinander(int current, int[] unanswered, bool stuck) =>
        Assert.Equal(stuck, Asked(7, "running", 13, current, unanswered).IsStuckOnCaptcha);

    [Fact]
    public void Abfrage_LaedtGeradeOderIstBeendet_WirdNichtAngehalten()
    {
        Assert.False(Asked(7, "running", 13, 2, [1, 2], waiting: false).IsStuckOnCaptcha);
        Assert.False(Asked(7, "cancelled", 13, 2, [1, 2]).IsStuckOnCaptcha);
        Assert.False(Asked(7, "running", 13, 2, [], [1, 2]).IsStuckOnCaptcha);
    }

    [Fact]
    public void Angehalten_BehaeltFertigeUndGibtDenRestWiederFrei()
    {
        var entry = DownloadTracker.Stopped(Sent(5, 7), [Asked(7, "running", 5, 3, [2, 3])], Now);
        Assert.Equal((ForwardState.Captcha, Tomorrow), (entry.State, entry.NextAttempt!.Value));
        Assert.Equal("SerienStream wants a confirmation by hand, 4 episodes are waiting for it. Click “Solve captcha” when you have a moment.", entry.Message);
        Assert.Null(entry.Jobs);
        Assert.Equal([1], entry.Seasons![1].Present);
        Assert.Equal([1], entry.Seasons![1].Sent);
        Assert.Null(entry.Seasons![1].Failed);
    }

    [Fact]
    public void Angehalten_AndereAuftraegeLaufenWeiter()
    {
        var entry = DownloadTracker.Stopped(Sent(5, 7, 8), [Asked(7, "running", 5, 2, [1, 2])], Now);
        Assert.Equal([8], entry.Jobs!);
        entry = DownloadTracker.Update(entry, [Asked(7, "cancelled", 5, 2, [1, 2]), Job(8, "completed", 2, 2)], Now);
        Assert.Equal((ForwardState.Done, Tomorrow), (entry.State, entry.NextAttempt!.Value));
    }

    [Fact]
    public void Abfrage_VonSelbstZuEnde_ZaehltNichtAlsFehlschlag()
    {
        var entry = DownloadTracker.Update(Sent(1, 7), [Asked(7, "failed", 1, 1, [1], waiting: false)], Now);
        Assert.Equal((ForwardState.Captcha, Tomorrow), (entry.State, entry.NextAttempt!.Value));
        Assert.Contains("1 episode is waiting", entry.Message, StringComparison.Ordinal);
        Assert.Empty(entry.Seasons![1].Sent);
        Assert.Empty(entry.Seasons![1].Failed ?? []);
    }

    [Fact]
    public void Abfrage_UndEchterFehler_ZaehltNurDenFehler()
    {
        var entry = DownloadTracker.Update(Sent(4, 7), [Asked(7, "completed", 4, 4, [2], [3], false)], Now);
        Assert.Equal((ForwardState.Captcha, Now.AddHours(6)), (entry.State, entry.NextAttempt!.Value));
        Assert.Equal([1, 4], entry.Seasons![1].Present);
        Assert.Equal([1, 3, 4], entry.Seasons![1].Sent);
        Assert.Equal([3], entry.Seasons![1].Failed!.Keys);
    }

    [Fact]
    public void Abfrage_VonHandAbgebrochen_BleibtAbgebrochen()
    {
        var entry = DownloadTracker.Update(Sent(13, 7), [Asked(7, "cancelled", 13, 2, [1, 2], waiting: false)], Now);
        Assert.Equal((ForwardState.Cancelled, Tomorrow), (entry.State, entry.NextAttempt!.Value));
        Assert.Equal(13, entry.Seasons![1].Sent.Count);
        Assert.Empty(entry.Seasons![1].Failed ?? []);
    }

    [Fact]
    public void Abfrage_Laeuft_MerktSichDenAuftrag_UndVergisstIhnDanach()
    {
        var entry = DownloadTracker.Update(Sent(5, 7), [Asked(7, "running", 5, 0, [])], Now);
        Assert.Equal(7, entry.CaptchaJob);
        Assert.Null(DownloadTracker.Update(entry, [Asked(7, "running", 5, 0, [], waiting: false)], Now).CaptchaJob);
        Assert.Null(DownloadTracker.Stopped(entry, [Asked(7, "running", 5, 2, [1, 2])], Now).CaptchaJob);
        Assert.Null(DownloadTracker.Update(entry, [Job(7, "completed", 5, 5)], Now).CaptchaJob);
        Assert.Null(DownloadTracker.Update(entry, [], Now).CaptchaJob);
    }

    [Theory]
    [InlineData("queued", 0, 40.0, 0, 0)]
    [InlineData("running", 0, 50.0, 5, 0)]
    [InlineData("running", 4, 50.0, 45, 4)]
    [InlineData("running", 9, 100.0, 100, 9)]
    [InlineData("completed", 10, 0.0, 100, 10)]
    public void Fortschritt_ZaehltDieAngefangeneFolgeMit(string status, int current, double file, int percent, int loaded) =>
        Assert.Equal(new DownloadProgress(percent, loaded, status == "completed" ? 10 : current, 10), DownloadTracker.GetProgress(Sent(10, 7), new AwQueue([Job(7, status, 10, current)], new AwFileProgress(file, true))));

    [Fact]
    public void Fortschritt_FehlgeschlageneSindNichtDa_UndOhneAuftragGibtEsKeinen()
    {
        Assert.Equal(2, DownloadTracker.GetProgress(Sent(10, 7), new AwQueue([Job(7, "running", 10, 4, [1, 3])]))!.Loaded);
        Assert.Equal(75, DownloadTracker.GetProgress(Sent(4, 7, 8), new AwQueue([Job(7, "completed", 3, 3), Job(8, "queued", 1)]))!.Percent);
        Assert.Null(DownloadTracker.GetProgress(Sent(10, 7), new AwQueue([Job(8, "running", 10, 4)])));
    }

    [Theory]
    [InlineData(0, 0, false, 0, false)]
    [InlineData(0, 1, false, 0, true)]
    [InlineData(1, 2, false, 5, false)]
    [InlineData(1, 9, false, 31, true)]
    [InlineData(1, 1, false, 31, false)]
    [InlineData(1, 13, true, 2, true)]
    [InlineData(13, 13, true, 2, false)]
    public void Einlesen_BeiDerErstenFolgeAmEndeUndDazwischenSelten(int before, int loaded, bool finished, int minutes, bool due) =>
        Assert.Equal(due, LibraryRefresher.IsDue(before, Now, loaded, finished, Now.AddMinutes(minutes)));

    [Theory]
    [InlineData("Avatar - Die sieben Häfen S01E009.temp_full.seg.hls_video.mp4", true)]
    [InlineData("Oshi No Ko S01E001.temp_full.mkv", true)]
    [InlineData("Oshi No Ko S01E001.new.mkv", true)]
    [InlineData("Oshi No Ko S01E001 [German Dub].convert.mp4", true)]
    [InlineData("something.new.mkv", false)]
    [InlineData("New.Girl.S01E03.Brand.New.mkv", false)]
    [InlineData("Avatar - Die sieben Häfen S01E009.mkv", false)]
    [InlineData("Template S01E001.mkv", false)]
    public void HalbfertigeDateien(string name, bool partial) => Assert.Equal(partial, PartialDownloadRule.IsPartial(name));

    [Fact]
    public void Abfrage_FuerAlleGiltNurSolangeGefragtWird()
    {
        var other = new Guid("22222222-2222-2222-2222-222222222222");
        Assert.True((Sent(5, 7) with { State = ForwardState.Captcha }).MayAnswerCaptcha(other, false, true));
        Assert.False((Sent(5, 7) with { State = ForwardState.Downloading }).MayAnswerCaptcha(other, false, true));
    }

    [Fact]
    public void Abfrage_NurWerAngefragtHatUndAdmins()
    {
        Guid owner = new("11111111-1111-1111-1111-111111111111"), other = new("22222222-2222-2222-2222-222222222222");
        var entry = Sent(5, 7) with { UserId = owner, State = ForwardState.Captcha };
        Assert.True(entry.MayAnswerCaptcha(owner, false, false));
        Assert.False(entry.MayAnswerCaptcha(other, false, false));
        Assert.True(entry.MayAnswerCaptcha(other, true, false));
        Assert.True(entry.MayAnswerCaptcha(other, false, true));

        // Ohne bekanntes Konto darf auch ein leeres Konto nicht durchrutschen
        Assert.False((entry with { UserId = null }).MayAnswerCaptcha(Guid.Empty, false, false));
        Assert.False((entry with { UserId = Guid.Empty }).MayAnswerCaptcha(Guid.Empty, false, false));
    }

    [Theory]
    [InlineData("<html><body><p>a</p></body></html>", true)]
    [InlineData("<html><body><script>'</body>'</script></BODY></html>", true)]
    [InlineData("kein HTML", false)]
    public void Skript_KommtVorDasLetzteSeitenende(string html, bool expected)
    {
        var result = Jellyfin.Plugin.AniworldBridge.Web.WebScript.Insert(html, "de");
        Assert.Equal(expected, result.Contains("AniworldBridge/client.js?v=", StringComparison.Ordinal) && result.Contains("&amp;lang=de\"", StringComparison.Ordinal));
        Assert.Equal(html.Length, result.Replace(System.Text.RegularExpressions.Regex.Match(result, "<script defer[^>]*></script>").Value is { Length: > 0 } tag ? tag : "\0", string.Empty, StringComparison.Ordinal).Length);
        Assert.True(!expected || result.EndsWith("</script></body></html>", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Abfrage_Laeuft_NenntDieSeite() =>
        Assert.StartsWith("SerienStream wants to know", DownloadTracker.Update(Sent(5, 7), [Asked(7, "running", 5, 0, [])], Now).Message, StringComparison.Ordinal);

    [Fact]
    public void AusDerWarteschlangeVerschwunden_SiehtSofortNach()
    {
        var entry = DownloadTracker.Update(Entry(false, 7), [], Now);
        Assert.Null(entry.Jobs);
        Assert.Equal(Now, entry.NextAttempt);
    }

    [Fact]
    public void EinerVonZweiAuftraegenVerschwunden_SiehtSofortNach()
    {
        var entry = DownloadTracker.Update(Entry(false, 7, 8), [Job(8, "completed", 2, 2)], Now);
        Assert.Equal((ForwardState.Done, Now), (entry.State, entry.NextAttempt!.Value));
        Assert.Null(entry.Jobs);
    }

    [Theory]
    [InlineData("https://aniworld.to/anime/stream/black-clover", "AniWorld", "https://aniworld.to/anime/stream/black-clover", null)]
    [InlineData(" https://www.aniworld.to/anime/stream/black-clover/staffel-5/episode-3?x=1 ", "AniWorld", "https://aniworld.to/anime/stream/black-clover", 5)]
    [InlineData("https://aniworld.to/anime/black-clover", "AniWorld", "https://aniworld.to/anime/stream/black-clover", null)]
    [InlineData("https://aniworld.to/anime/black-clover/staffel-5", "AniWorld", "https://aniworld.to/anime/stream/black-clover", 5)]
    [InlineData("https://s.to/serie/stream/chernobyl/staffel-1", "SerienStream", "https://serienstream.to/serie/chernobyl", 1)]
    [InlineData("http://serienstream.to/serie/chernobyl/", "SerienStream", "https://serienstream.to/serie/chernobyl", null)]
    public void Link_WirdErkannt(string text, string source, string url, int? season)
    {
        var link = SeriesLink.Parse(text);
        Assert.Equal((source, url, season), (link!.Source.Name, link.Url, link.Season));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("naruto")]
    [InlineData("https://aniworld.to/animes")]
    [InlineData("https://aniworld.to/anime/stream")]
    [InlineData("https://aniworld.to/anime/stream/")]
    [InlineData("https://example.org/anime/stream/naruto")]
    [InlineData("https://aniworld.to.example.org/anime/stream/naruto")]
    [InlineData("javascript:alert(1)//https://aniworld.to/anime/stream/naruto")]
    public void Link_FremdesWirdAbgelehnt(string? text) => Assert.Null(SeriesLink.Parse(text));

    [Theory]
    [InlineData("https://aniworld.to/anime/stream/one-piece/staffel-23/episode-25", 23, 25)]
    [InlineData("https://aniworld.to/anime/stream/one-piece/filme/film-3", 0, 0)]
    public void Folgenadresse(string url, int season, int index) => Assert.Equal(new EpisodeKey(season, index), EpisodeKey.Parse(url));
}
