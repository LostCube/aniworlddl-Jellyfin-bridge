using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Jellyfin.Plugin.AniworldBridge.Services;
using Xunit;

public class MatroskaAudioTests
{
    private const uint Segment = 0x18538067, Info = 0x1549A966, Tracks = 0x1654AE6B, Cluster = 0x1F43B675;
    private static readonly string[] German = ["ger", "deu"];
    private static readonly byte[] Yes = [0x88, 0x81, 1], No = [0x88, 0x81, 0], NoLacing = [0x9C, 0x81, 0];

    // So sieht eine Datei aus, in die der Downloader eine Tonspur eingefügt hat: Nur bei den übrigen Spuren steht "nicht Standard"
    private static byte[] Downloaded => Video(Track(1, "und", No), Track(2, "jpn"), Track(2, "deu", No));

    [Fact]
    public void NeueSpurWirdStandard_AnOrtUndStelle()
    {
        var after = MatroskaAudio.WithDefault(Downloaded, German)!;

        Assert.Equal(Video(Track(1, "und", No), Track(2, "jpn", spare: No), Track(2, "deu", Yes)), after);
        // Eine Kennung, ein Wert und die Prüfsumme
        Assert.InRange(Downloaded.Zip(after).Count(b => b.First != b.Second), 3, 6);
    }

    [Fact]
    public void HinUndZurueck()
    {
        var german = MatroskaAudio.WithDefault(Downloaded, German)!;
        var japanese = MatroskaAudio.WithDefault(german, ["jpn"])!;
        Assert.Equal(Video(Track(1, "und", No), Track(2, "jpn", spare: Yes), Track(2, "deu", No)), japanese);
        Assert.Equal(german, MatroskaAudio.WithDefault(japanese, German));
    }

    [Fact]
    public void StehtEsSchonRichtig_AendertSichNichts()
    {
        var file = Video(Track(1, "und"), Track(2, "jpn", No), Track(2, "deu"));
        Assert.Equal(file, MatroskaAudio.WithDefault(file, German));
    }

    [Fact]
    public void VonMehrerenSpurenWirdNurDieNeuesteStandard()
    {
        var after = MatroskaAudio.WithDefault(Video(Track(2, "ger", Yes), Track(2, "eng", Yes), Track(2, "deu", No), Track(17, "deu", Yes)), German);
        Assert.Equal(Video(Track(2, "ger", No), Track(2, "eng", No), Track(2, "deu", Yes), Track(17, "deu", Yes)), after);
    }

    [Fact]
    public void OhnePruefsummeGehtEsAuch()
    {
        var after = MatroskaAudio.WithDefault(Video(false, Track(2, "jpn"), Track(2, "deu", No)), German);
        Assert.Equal(Video(false, Track(2, "jpn", spare: No), Track(2, "deu", Yes)), after);
    }

    [Fact]
    public void WasNichtSicherGeht_BleibtWieEsIst()
    {
        // Keine passende Spur
        Assert.Null(MatroskaAudio.WithDefault(Video(Track(2, "jpn"), Track(2, "eng", No)), German));
        Assert.Null(MatroskaAudio.WithDefault(Video(Track(1, "deu"), Track(2, "jpn")), German));
        // Kein Platz für die Angabe
        Assert.Null(MatroskaAudio.WithDefault(Video(Track(2, "jpn", spare: []), Track(2, "deu", No)), German));
        Assert.Null(MatroskaAudio.WithDefault(Video(Track(2, "jpn", spare: [0x9C, 0x81, 1]), Track(2, "deu", No)), German));
        // Die Spuren stehen erst hinter dem Bild oder sind abgeschnitten
        var tracks = Element(Tracks, Track(2, "jpn"), Track(2, "deu", No));
        Assert.Null(MatroskaAudio.WithDefault([.. Head, .. Element(Segment, Element(Cluster, [1, 2, 3]), tracks)], German));
        Assert.Null(MatroskaAudio.WithDefault(Downloaded[..^60], German));
    }

    [Fact]
    public void JederAbgeschnitteneAnfangIstUngefaehrlich()
    {
        var file = Downloaded;
        for (var length = 0; length <= file.Length; length++)
        {
            var start = file[..length];
            Assert.Equal(MatroskaAudio.HasLanguage(start, German), MatroskaAudio.WithDefault(start, German) is not null);
        }
    }

    [Fact]
    public void BeliebigeDatenSindUngefaehrlich()
    {
        var random = new Random(1);
        for (var i = 0; i < 3000; i++)
        {
            var data = new byte[random.Next(400)];
            random.NextBytes(data);
            Assert.False(MatroskaAudio.HasLanguage(data, German));

            // Und dasselbe mit einzelnen kaputten Stellen in einer echten Datei: höchstens die Länge muss stimmen
            var damaged = Downloaded;
            damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
            Assert.True(MatroskaAudio.WithDefault(damaged, German) is not { } after || after.Length == damaged.Length);
        }
    }

    [Fact]
    public void SprachenWerdenErkannt()
    {
        Assert.True(MatroskaAudio.HasLanguage(Downloaded, German));
        Assert.True(MatroskaAudio.HasLanguage(Downloaded, ["jpn"]));
        // Die Sprache des Bildes zählt nicht, der Downloader trägt dort die eingebauten Untertitel ein
        Assert.False(MatroskaAudio.HasLanguage(Video(Track(1, "deu"), Track(2, "jpn")), German));
        Assert.False(MatroskaAudio.HasLanguage("/gibt/es/nicht.mkv", German));
    }

    [Fact]
    public void InDerDateiAendertSichNurDieBeschreibung()
    {
        var path = Path.GetTempFileName();
        try
        {
            var body = new byte[3_000_000];
            new Random(2).NextBytes(body);
            byte[] before = [.. Downloaded, .. body];
            File.WriteAllBytes(path, before);

            Assert.True(MatroskaAudio.MakeDefault(path, German));
            Assert.Equal([.. MatroskaAudio.WithDefault(Downloaded, German)!, .. body], File.ReadAllBytes(path));

            // Ein zweites Mal gibt es nichts zu schreiben
            var time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(path, time);
            Assert.True(MatroskaAudio.MakeDefault(path, German));
            Assert.False(MatroskaAudio.MakeDefault(path, ["fra"]));
            Assert.Equal(time, File.GetLastWriteTimeUtc(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static byte[] Head => Element(0x1A45DFA3, Element(0x4282, "matroska"u8.ToArray()));

    private static byte[] Video(params byte[][] tracks) => Video(true, tracks);

    private static byte[] Video(bool hasChecksum, params byte[][] tracks)
    {
        var content = tracks.SelectMany(t => t).ToArray();
        byte[] checksum = hasChecksum ? Element(0xBF, Crc32(content)) : [];
        byte[] parts = [.. Element(Info, [1, 2, 3]), .. Element(Tracks, checksum, content), .. Element(Cluster, new byte[50])];

        // Länge unbekannt, so wie bei einer Aufnahme, die noch läuft
        return [.. Head, 0x18, 0x53, 0x80, 0x67, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, .. parts];
    }

    private static byte[] Track(byte type, string language, byte[]? flag = null, byte[]? spare = null) => Element(
        0xAE, Element(0xD7, [1]), Element(0x73C5, [9, 8, 7]), spare ?? NoLacing, Element(0x22B59C, Encoding.ASCII.GetBytes(language)), flag ?? [], Element(0x86, "A_AAC"u8.ToArray()), Element(0x83, [type]));

    private static byte[] Element(uint id, params byte[][] content)
    {
        var data = content.SelectMany(c => c).ToArray();
        var name = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(name, id);
        byte[] length = data.Length < 127 ? [(byte)(0x80 | data.Length)] : [(byte)(0x40 | (data.Length >> 8)), (byte)data.Length];
        return [.. name.SkipWhile(b => b == 0), .. length, .. data];
    }

    // Unabhängig nachgerechnet: gzip hängt dieselbe Prüfsumme an
    private static byte[] Crc32(byte[] data)
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Fastest, true))
        {
            gzip.Write(data);
        }

        return packed.ToArray()[^8..^4];
    }
}
