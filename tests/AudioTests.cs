using System.Text.Json;
using Jellyfin.Plugin.AniworldBridge.Clients;
using Jellyfin.Plugin.AniworldBridge.Services;
using Xunit;

public class AudioTests
{
    [Theory]
    // Je nach Vorlage steht hinter dem Titel nichts, das Jahr oder die IMDb-Nummer
    [InlineData("/Anime/Attack on Titan [imdbid-tt2560140]/Season 04/Attack on Titan S04E007.mkv", true)]
    [InlineData("/Anime/Attack on Titan (2013-2023) [imdbid-tt2560140]/Season 04/Attack on Titan S04E007.mkv", true)]
    [InlineData("/Anime/Attack on Titan/Season 04/Attack on Titan S04E07.mkv", true)]
    [InlineData("/Anime/Attack on Titan - 2013-2023/Attack on Titan S04E007.mkv", true)]
    // Diese Ordner fände der Downloader nicht
    [InlineData("/Anime/Attack on Titan (2013) [imdbid-tt2560140]/Season 04/Attack on Titan S04E007.mkv", false)]
    [InlineData("/Anime/Attack on Titan [imdbid-tt0000001]/Season 04/Attack on Titan S04E007.mkv", false)]
    [InlineData("/Anime/Shingeki no Kyojin/Season 04/Attack on Titan S04E007.mkv", false)]
    // Und diese Dateien auch nicht
    [InlineData("/Anime/Attack on Titan/Season 04/Attack On Titan S04E007.mkv", false)]
    [InlineData("/Anime/Attack on Titan/Season 04/Attack on Titan S04E7.mkv", false)]
    [InlineData("/Anime/Attack on Titan/Season 04/Attack on Titan S04E008.mkv", false)]
    [InlineData("/Anime/Attack on Titan/Season 04/Attack on Titan S03E007.mkv", false)]
    [InlineData("/Anime/Attack on Titan/Season 04/Attack on Titan S04E007.mp4", false)]
    [InlineData("/Anime/Attack on Titan/Season 04/Attack.on.Titan.S04E007.German.1080p.mkv", false)]
    [InlineData("/Anime/Attack on Titan/Season 04/Attack on Titan S04E007 German.mkv", false)]
    [InlineData("Attack on Titan S04E007.mkv", false)]
    [InlineData("", false)]
    public void NurWasDerDownloaderWiederfindet_WirdErgaenzt(string path, bool expected) =>
        Assert.Equal(expected, LibraryLookup.IsNamedByDownloader(path, new AwSeries("Attack on Titan", "2013-2023", "tt2560140"), 4, 7));

    [Fact]
    public void ZeichenDieEinDateinameNichtHabenDarf_FehlenAuchHier()
    {
        var series = new AwSeries("Fate/Kaleid Liner: What?", null, null);
        Assert.True(LibraryLookup.IsNamedByDownloader("/x/FateKaleid Liner What/Season 01/FateKaleid Liner What S01E102.mkv", series, 1, 102));
        Assert.False(LibraryLookup.IsNamedByDownloader("/x/FateKaleid Liner What [imdbid-tt2904426]/Season 01/FateKaleid Liner What S01E102.mkv", series, 1, 102));
        Assert.False(LibraryLookup.IsNamedByDownloader("/x/ S01E002.mkv", new AwSeries("?", null, null), 1, 2));
    }

    [Fact]
    public void SpracheOhneTon_HatKeineKuerzel()
    {
        Assert.Contains("deu", LibraryLookup.AudioCodes("German Dub"));
        Assert.Empty(LibraryLookup.AudioCodes("German Sub"));
    }

    [Theory]
    [InlineData(1429)]
    [InlineData(312949)]
    public void NummernOhneAnfrage_SindEindeutig(int tmdb)
    {
        Assert.NotEqual(ForwardEntry.IdFor(tmdb, true), ForwardEntry.IdFor(tmdb, false));
        Assert.Equal((tmdb, tmdb), (ForwardEntry.TmdbIdOf(ForwardEntry.IdFor(tmdb, true)), ForwardEntry.TmdbIdOf(ForwardEntry.IdFor(tmdb, false))));
    }

    [Fact]
    public void Auftrag_UeberstehtDasSpeichern()
    {
        var entry = Entry(ForwardState.Done) with { Audio = new AudioJob("German Dub", true, "https://x/staffel-1/episode-1", new() { ["https://x/staffel-1/episode-1"] = new AudioFile("/x/a.mkv", true, true) }) };
        var json = JsonSerializer.Serialize(entry);
        var read = JsonSerializer.Deserialize<ForwardEntry>(json)!;
        Assert.Equal(json, JsonSerializer.Serialize(read));
        Assert.Equal(new AudioFile("/x/a.mkv", true, true), read.Audio!.Files!.Values.Single());
    }

    [Fact]
    public void EintragAusFassung130_LaesstSichLesen()
    {
        var read = JsonSerializer.Deserialize<AudioJob>("""{"Language":"German Dub","File":"/x/a.mkv","Written":"2026-12-31T17:00:00Z","Confirmed":true}""")!;
        Assert.Equal(new AudioJob("German Dub", true), read);
    }

    [Fact]
    public void ObDieProbeGeladenWurde_BleibtAuchNachEinerStoerungBekannt()
    {
        const string Sample = "https://aniworld.to/anime/stream/test/staffel-2/episode-7";
        var sent = Entry(ForwardState.Sent) with { Jobs = [3], Seasons = new() { [2] = new SeasonProgress("German Dub", [], [7]) } };
        Assert.False(sent.HasLoaded(Sample));

        var done = DownloadTracker.Update(sent, [new AwQueueItem(3, "completed", 1, 1, $"[\"{Sample}\"]", "[]", null)], DateTime.UtcNow);
        Assert.True(done.HasLoaded(Sample));
        Assert.True(done.With(ForwardState.Error, UserText.Of(TextKey.NoSeasons, "AniWorld")).HasLoaded(Sample));
        Assert.False(done.HasLoaded("https://aniworld.to/anime/stream/test/staffel-1/episode-7"));
        Assert.False(Entry(ForwardState.Waiting).HasLoaded(Sample));

        var cancelled = DownloadTracker.Update(sent, [new AwQueueItem(3, "cancelled", 1, 0, $"[\"{Sample}\"]", "[]", null)], DateTime.UtcNow);
        Assert.False(cancelled.HasLoaded(Sample));
    }

    [Fact]
    public void OffeneAuftraegeBekommenKeineZweiteProbe()
    {
        Assert.True((Entry(ForwardState.Sent) with { Jobs = [7] }).IsOpenFor("German Dub"));
        Assert.True(Entry(ForwardState.Approval).IsOpenFor("German Dub"));
        Assert.True((Entry(ForwardState.NotFound) with { NextAttempt = DateTime.UtcNow.AddDays(7) }).IsOpenFor("German Dub"));
        Assert.False(Entry(ForwardState.Done).IsOpenFor("German Dub"));
        Assert.False(Entry(ForwardState.Error).IsOpenFor("German Dub"));
        Assert.False(Entry(ForwardState.Approval).IsOpenFor("English Dub"));
        Assert.False((Entry(ForwardState.Approval) with { Audio = null }).IsOpenFor("German Dub"));
    }

    private static ForwardEntry Entry(ForwardState state) =>
        new(-1_000_000_005, DateTime.UtcNow, "Test", null, state, string.Empty, DateTime.UtcNow, Audio: new AudioJob("German Dub"));
}
