using Jellyfin.Plugin.AniworldBridge.Services;
using Xunit;

public sealed class MovieFilesTests : IDisposable
{
    private static readonly DateTime Sent = DateTime.UtcNow.AddMinutes(-20);
    private readonly string _root = Directory.CreateTempSubdirectory("filme").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    private string Add(string path, int minutesAfter = 10)
    {
        var file = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, path);
        File.SetLastWriteTimeUtc(file, Sent.AddMinutes(minutesAfter));
        return file;
    }

    [Fact]
    public void Umbenennen_NachDemTitelBeiTmdb()
    {
        var file = Add("Detektiv Conan Film 28 - Der Flashback (2025)/Detektiv Conan Film 28 - Der Flashback (2025).mkv");
        Add("Oppenheimer (2023)/Oppenheimer (2023).mkv");
        Assert.Equal(file, MovieFiles.Find(_root, "Detektiv Conan Film 28 - Der Flashback", null, Sent));

        var target = MovieFiles.Rename(_root, file, "Detektiv Conan - Der Flashback (2025)", false);
        Assert.Equal(Path.Combine(_root, "Detektiv Conan - Der Flashback (2025)", "Detektiv Conan - Der Flashback (2025).mkv"), target);
        Assert.Equal("Detektiv Conan Film 28 - Der Flashback (2025)/Detektiv Conan Film 28 - Der Flashback (2025).mkv", File.ReadAllText(target));
        Assert.Equal(["Detektiv Conan - Der Flashback (2025)", "Oppenheimer (2023)"], Directory.GetDirectories(_root).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void FilmVonAniWorld_KommtAusDemOrdnerDerSerieHeraus()
    {
        var other = Add("Demon Slayer Kimetsu no Yaiba [imdbid-tt9335498]/Season 00/Demon Slayer Kimetsu no Yaiba S00E003.mkv");
        var file = Add("Demon Slayer Kimetsu no Yaiba [imdbid-tt9335498]/Season 00/Demon Slayer Kimetsu no Yaiba S00E001.mkv");
        Assert.Equal(file, MovieFiles.Find(_root, "Demon Slayer: Kimetsu no Yaiba", 1, Sent));
        Assert.Equal(Path.Combine(_root, "Mugen Train (2020)", "Mugen Train (2020).mkv"), MovieFiles.Rename(_root, file, "Mugen Train (2020)", false));
        Assert.True(File.Exists(other));

        // Erst wenn nichts mehr darin liegt, verschwindet der Ordner der Serie
        MovieFiles.Rename(_root, other, "Infinity Castle (2025)", false);
        Assert.Equal(["Infinity Castle (2025)", "Mugen Train (2020)"], Directory.GetDirectories(_root).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void Ordner_BehaeltSeineRechte()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        const UnixFileMode Shared = (UnixFileMode)0b111_111_101;
        var alone = Add("Film 1 (2020)/Film 1 (2020).mkv");
        File.SetUnixFileMode(Path.GetDirectoryName(alone)!, Shared);
        Assert.Equal(Shared, File.GetUnixFileMode(Path.GetDirectoryName(MovieFiles.Rename(_root, alone, "Der erste (2020)", false))!));

        // Liegt noch etwas daneben, entsteht ein neuer Ordner, aber nie mit weniger Rechten
        var shared = Add("Film 2 (2020)/Film 2 (2020).mkv");
        Add("Film 2 (2020)/poster.jpg");
        File.SetUnixFileMode(Path.GetDirectoryName(shared)!, Shared);
        Assert.Equal(Shared, File.GetUnixFileMode(Path.GetDirectoryName(MovieFiles.Rename(_root, shared, "Der zweite (2020)", false))!) & Shared);
        Assert.True(File.Exists(Path.Combine(_root, "Film 2 (2020)", "poster.jpg")));
    }

    [Fact]
    public void LeererOrdner_BleibtStehen_WennDerDownloaderIhnNochBraucht()
    {
        var file = Add("Serie/Season 00/Serie S00E001.mkv");
        MovieFiles.Rename(_root, file, "Film (2020)", true);
        Assert.True(Directory.Exists(Path.Combine(_root, "Serie", "Season 00")));
    }

    [Fact]
    public void VorhandenesWirdNieUeberschrieben()
    {
        var old = Add("Film (2020)/Film (2020).mkv");
        var file = Add("Film - Extra (2020)/Film - Extra (2020).mkv");
        Assert.Equal(file, MovieFiles.Rename(_root, file, "Film (2020)", false));
        Assert.Equal("Film (2020)/Film (2020).mkv", File.ReadAllText(old));
        Assert.Equal(old, MovieFiles.Rename(_root, old, "Film (2020)", false));
    }

    [Fact]
    public void NurDieNeueFertigeDateiZaehlt()
    {
        Add("Avatar (2009)/Avatar (2009).mkv", -600);
        Assert.Null(MovieFiles.Find(_root, "Avatar", null, Sent));
        Add("Avatar - Aufbruch (2009)/Avatar - Aufbruch (2009).temp_full.mkv");
        Add("Avatar - Aufbruch (2009)/Avatar - Aufbruch (2009).nfo");
        Assert.Null(MovieFiles.Find(_root, "Avatar - Aufbruch", null, Sent));
        var file = Add("Avatar - Aufbruch (2009)/Avatar - Aufbruch (2009).mkv");
        Assert.Equal(file, MovieFiles.Find(_root, "Avatar - Aufbruch", null, Sent));

        // Kommen zwei infrage, bleibt lieber alles, wie es ist
        Add("Avatar - Aufbruch [x]/Avatar - Aufbruch [x].mkv");
        Assert.Null(MovieFiles.Find(_root, "Avatar - Aufbruch", null, Sent));
    }

    [Fact]
    public void DateiOhneEigenenOrdner_WirdAuchGefunden()
    {
        var file = Add("Film (2020).mkv");
        Assert.Equal(file, MovieFiles.Find(_root, "Film", null, Sent));
        Assert.Equal(Path.Combine(_root, "Der Film (2020)", "Der Film (2020).mkv"), MovieFiles.Rename(_root, file, "Der Film (2020)", false));
        Assert.True(Directory.Exists(_root));
    }
}
