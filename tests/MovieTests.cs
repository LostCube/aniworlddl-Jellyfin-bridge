using System.Text.Json;
using Jellyfin.Plugin.AniworldBridge.Clients;
using Jellyfin.Plugin.AniworldBridge.Services;
using Xunit;

public class MovieTests
{
    private static readonly DateTime Now = new(2027, 1, 2, 15, 0, 0, DateTimeKind.Utc);

    [Theory]
    // Links der Titel auf der Seite, rechts die bei TMDB
    [InlineData("Detektiv Conan Film 28 - Der Flashback des Einäugigen", "Detektiv Conan: Der Flashback des Einäugigen", true)]
    [InlineData("Detektiv Conan - 27. Film: Das 1-Million-Dollar-Pentagramm", "Detektiv Conan: Das 1-Million-Dollar-Pentagramm", true)]
    [InlineData("Detective Conan Movie 28: One-Eyed Flashback", "Detective Conan: One-Eyed Flashback", true)]
    [InlineData("F1 - Der Film", "F1", true)]
    [InlineData("Fast & Furious 10", "Fast and Furious 10", true)]
    [InlineData("One Piece: Film Z[Movie]", "One Piece Z", true)]
    [InlineData("Avatar", "Avatar: The Way of Water", false)]
    [InlineData("Wicked: Teil 2", "Wicked", false)]
    [InlineData("Detektiv Conan - Die Halloween-Braut", "Detektiv Conan: Der Flashback des Einäugigen", false)]
    [InlineData("Movie", "Film", false)]
    public void GleicherFilm(string site, string tmdb, bool same) => Assert.Equal(same, Titles.IsSameFilm(site, [tmdb]));

    [Theory]
    [InlineData("Detektiv Conan", true)]
    [InlineData("Detektiv Conan: Die Serie", false)]
    [InlineData("Naruto", false)]
    [InlineData("", false)]
    public void SerieZumFilm(string series, bool fits) => Assert.Equal(fits, Titles.IsPartOf(series, ["Detective Conan: One-Eyed Flashback", "Detektiv Conan: Der Flashback des Einäugigen"]));

    [Theory]
    [InlineData("Detektiv Conan: Der Flashback des Einäugigen", "Detektiv Conan - Der Flashback des Einäugigen")]
    [InlineData("Re:ZERO", "ReZERO")]
    [InlineData("Was ist los?", "Was ist los")]
    [InlineData("AC/DC  live...", "ACDC live")]
    public void Dateiname(string title, string name) => Assert.Equal(name, Titles.FileName(title));

    [Theory]
    [InlineData("https://filmpalast.to/stream/oppenheimer", "FilmPalast", "https://filmpalast.to/stream/oppenheimer")]
    [InlineData("http://www.filmpalast.to/stream/oppenheimer/?x=1", "FilmPalast", "https://filmpalast.to/stream/oppenheimer")]
    [InlineData("https://filmo.to/movies/der-90-geburtstag-oder-dinner-for-one", "Filmo", "https://filmo.to/movies/der-90-geburtstag-oder-dinner-for-one")]
    [InlineData("https://megakino34.com/films/3133-oppenheimer.html", "MegaKino", "https://megakino34.com/films/3133-oppenheimer.html")]
    [InlineData("https://aniworld.to/anime/detektiv-conan/filme/film-34", "AniWorld", "https://aniworld.to/anime/stream/detektiv-conan/filme/film-34")]
    [InlineData("https://aniworld.to/anime/stream/detektiv-conan/filme/film-34", "AniWorld", "https://aniworld.to/anime/stream/detektiv-conan/filme/film-34")]
    public void Filmlink(string text, string site, string url)
    {
        var link = MovieLink.Parse(text)!;
        Assert.Equal((site, url), (link.Source.Name, link.Url));
        Assert.Equal(site == "AniWorld" ? "https://aniworld.to/anime/stream/detektiv-conan" : null, link.SeriesUrl);
    }

    [Theory]
    [InlineData("https://filmpalast.to/stream/arcane-s02e09")]
    [InlineData("https://filmpalast.to/stream/narcoss01e10-189")]
    [InlineData("https://megakino34.com/serials/3980-sherlock-staffel-1.html")]
    [InlineData("https://aniworld.to/anime/stream/detektiv-conan")]
    [InlineData("https://aniworld.to/anime/stream/detektiv-conan/staffel-1/episode-1")]
    [InlineData("https://serienstream.to/serie/chernobyl")]
    [InlineData("https://example.com/stream/oppenheimer")]
    [InlineData("oppenheimer")]
    [InlineData(null)]
    public void KeinFilmlink(string? text) => Assert.Null(MovieLink.Parse(text));

    [Theory]
    [InlineData("""{"title":"Oppenheimer","release_year":2023,"imdb":null}""", "2023")]
    [InlineData("""{"title":"Naruto","release_year":"2002-2007","imdb":"tt0409591"}""", "2002-2007")]
    [InlineData("""{"title":"X","release_year":null,"imdb":null}""", null)]
    public void Erscheinungsjahr_KommtAlsTextOderZahl(string json, string? year) =>
        Assert.Equal(year, JsonSerializer.Deserialize<AwSeries>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })!.ReleaseYear);

    [Theory]
    [InlineData(110, 109, true)]
    [InlineData(18, 11, true)]
    [InlineData(18, 90, false)]
    [InlineData(181, 94, false)]
    [InlineData(181, 210, true)]
    [InlineData(95, 180, false)]
    [InlineData(null, 3, true)]
    [InlineData(0, 3, true)]
    public void Laufzeit_ErkenntFalscheDateien(int? expected, double minutes, bool plausible) => Assert.Equal(plausible, MovieForwarder.IsPlausible(minutes, expected));

    [Fact]
    public void Filmordner_GehoertZuEinerFilmseite()
    {
        AwPath anime = new(1, "Anime", "/app/Anime", "aniworld"), filme = new(2, "Filme", "/app/Filme", "megakino,filmpalast"), kino = new(3, "Kino", "/app/Kino", "filmo");
        Assert.Null(MovieForwarder.FindFolder([anime]));
        Assert.Equal(2, MovieForwarder.FindFolder([anime, filme, kino])!.Id);
        Assert.Equal(3, MovieForwarder.FindFolder([anime, filme, kino], Source.Filmo)!.Id);
        // Auch ein Anime-Film gehört zu den Filmen
        Assert.Equal(2, MovieForwarder.FindFolder([anime, filme, kino], Source.AniWorld)!.Id);
        Assert.Equal(3, MovieForwarder.FindFolder([anime, kino], Source.FilmPalast)!.Id);
    }

    [Fact]
    public void Meldungen_SprechenVomFilmUndNichtVonFolgen()
    {
        ForwardEntry movie = Entry(new MovieJob()), series = Entry(null);
        Assert.Equal("1 Folge geladen.", series.With(ForwardState.Done, UserText.Of(TextKey.Loaded, 1)).Text!.In("de"));
        Assert.Equal("Geladen, Jellyfin liest den Film gerade ein.", movie.With(ForwardState.Done, UserText.Of(TextKey.Loaded, 1)).Text!.In("de"));
        // Ohne eigene Fassung gilt die allgemeine
        Assert.Equal("In Seerr nicht mehr offen.", movie.With(ForwardState.Ignored, UserText.Of(TextKey.Closed)).Text!.In("de"));
        foreach (var key in new[] { TextKey.Sent, TextKey.Loading, TextKey.Loaded, TextKey.SomeFailed, TextKey.GaveUp, TextKey.Lost, TextKey.CancelledInDownloader, TextKey.NoLanguage, TextKey.NotFound, TextKey.NeedsHuman })
        {
            var text = movie.With(ForwardState.Error, UserText.Of(key, 1, 3, "x")).Text!;
            Assert.DoesNotContain("Folge", text.In("de")!, StringComparison.Ordinal);
            Assert.DoesNotContain("episode", text.In("en")!, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Download_EinesFilms_WirdWieEineFolgeVerfolgt()
    {
        const string Url = "https://filmpalast.to/stream/oppenheimer";
        var entry = Entry(new MovieJob(MovieQuality.Streaming)) with { State = ForwardState.Sent, Jobs = [7], SeriesUrl = Url, Seasons = new() { [0] = new("German Dub", [], [0]) } };
        AwQueueItem Job(string status, string errors = "[]") => new(7, status, 1, status == "running" ? 0 : 1, JsonSerializer.Serialize(new[] { Url }), errors, null);

        Assert.Equal("Der Film lädt gerade.", DownloadTracker.Update(entry, [Job("running")], Now).Text!.In("de"));
        Assert.Equal(40, DownloadTracker.GetProgress(entry, new AwQueue([Job("running")], new AwFileProgress(40, true)))!.Percent);

        var done = DownloadTracker.Update(entry, [Job("completed")], Now);
        Assert.Equal((ForwardState.Done, 0), (done.State, Assert.Single(done.Seasons![0].Present)));

        var failed = DownloadTracker.Update(entry, [Job("failed", $$"""[{"url":"{{Url}}","error":"403"}]""")], Now);
        Assert.Equal((ForwardState.Error, 1, Now.AddHours(6)), (failed.State, failed.Seasons![0].Failed![0], failed.NextAttempt));
    }

    [Theory]
    [InlineData("Oppenheimer (2023).temp_full.seg.hls_video.mp4", true)]
    [InlineData("Oppenheimer (2023).new.mkv", true)]
    [InlineData("Oppenheimer (2023).convert.mp4", true)]
    [InlineData("Oppenheimer (2023).mkv", false)]
    [InlineData("The.New.World.(2005).German.mkv", false)]
    public void HalbfertigeFilme_BleibenVerborgen(string name, bool partial) => Assert.Equal(partial, PartialDownloadRule.IsPartial(name));

    [Fact]
    public void Qualitaet_FragtDenAnfragendenSofort_AdminsNachEinerStunde()
    {
        Guid owner = Guid.NewGuid(), other = Guid.NewGuid();
        var entry = Entry(new MovieJob()) with { State = ForwardState.Choice, UserId = owner };
        Assert.True(entry.AsksForQuality(owner, false, Now));
        Assert.False(entry.AsksForQuality(other, true, Now.AddMinutes(59)));
        Assert.True(entry.AsksForQuality(other, true, Now.AddMinutes(60)));
        Assert.False(entry.AsksForQuality(other, false, Now.AddDays(1)));
        // Ein Konto, das es nur in Seerr gibt, kann niemand fragen
        Assert.True((entry with { UserId = null }).AsksForQuality(other, true, Now));
        Assert.False((entry with { State = ForwardState.Sent }).AsksForQuality(owner, true, Now));
    }

    [Fact]
    public void Verlauf_BehaeltDenFilmBeimSpeichern()
    {
        var entry = Entry(new MovieJob(MovieQuality.Good, "A (2020)", "A", Now, "/data/movies/A (2020)/A (2020).mkv")) with { TmdbId = 5, Followed = true, Hidden = true };
        Assert.Equal(entry, JsonSerializer.Deserialize<ForwardEntry>(JsonSerializer.Serialize(entry)));
    }

    [Fact]
    public void Verlauf_AusFrueherenFassungen_BleibtLesbar()
    {
        var old = RequestStore.Read("""[{"RequestId":7,"Created":"2026-12-30T18:00:00Z","Title":"Test","State":"Ignored","Message":"Movies are not passed on.","Updated":"2026-12-30T18:00:00Z","Text":{"Key":"MoviesIgnored","Values":[]},"Target":{"TmdbId":3,"ImdbId":null,"Folder":"Serien"}}]""")![7];
        Assert.True(old.Says(TextKey.MoviesIgnored));
        Assert.Equal((null, false, false, null, false), (old.Movie, old.Followed, old.Hidden, old.TmdbId, old.Target!.IsMovie));
    }

    [Theory]
    [InlineData(ForwardState.Done, true, true)]
    [InlineData(ForwardState.Ignored, false, true)]
    [InlineData(ForwardState.Cancelled, true, true)]
    [InlineData(ForwardState.Error, false, true)]
    [InlineData(ForwardState.Error, true, false)]
    [InlineData(ForwardState.NotFound, true, false)]
    [InlineData(ForwardState.Choice, true, false)]
    [InlineData(ForwardState.Approval, false, false)]
    [InlineData(ForwardState.Captcha, true, false)]
    [InlineData(ForwardState.Waiting, true, false)]
    public void Leeren_LaesstStehen_WoranNochGearbeitetWird(ForwardState state, bool checksAgain, bool settled)
    {
        var entry = Entry(null) with { State = state, NextAttempt = checksAgain ? Now : null };
        Assert.Equal(settled, entry.IsSettled);
        Assert.False((entry with { Jobs = [1] }).IsSettled);
    }

    [Fact]
    public void Leeren_LaesstFilmeStehen_DieNochJemandBesorgenMuss() =>
        Assert.False(Entry(new MovieJob(MovieQuality.Good)).With(ForwardState.Ignored, UserText.Of(TextKey.MovieByHand)).IsSettled);

    [Fact]
    public void NachEinemFehlschlag_KommtDieNaechsteSeiteDran()
    {
        static MovieMatch On(string url, params string[] languages) => new(MovieLink.Parse(url)!, new AwSeries("X", "2020", null), [.. languages]);
        MovieMatch a = On("https://filmpalast.to/stream/x", "English Dub"), b = On("https://megakino34.com/films/1-x.html", "German Dub"), c = On("https://filmo.to/movies/x", "English Dub", "German Dub");
        string[] languages = ["German Dub", "English Dub"];
        Assert.Equal([b, c, b], Enumerable.Range(0, 3).Select(failures => MovieFinder.Choose([a, b, c], languages, failures)!));
        // Gibt es ihn nur auf einer, bleibt es dabei
        Assert.Equal([a, a], Enumerable.Range(0, 2).Select(failures => MovieFinder.Choose([a], languages, failures)!));
        Assert.Equal(a, MovieFinder.Choose([a], ["German Sub"], 0));
        Assert.Null(MovieFinder.Choose([], languages, 1));
    }

    private static ForwardEntry Entry(MovieJob? movie) => new(1, Now, "Test", null, ForwardState.Waiting, string.Empty, Now, Movie: movie);
}
