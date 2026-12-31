using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>
/// Liest und ändert die Beschreibung der Tonspuren am Anfang einer MKV-Datei. Welche Spur Standard ist, steht dort in
/// wenigen Byte. Sie lassen sich an Ort und Stelle ändern, Bild und Ton bleiben unberührt.
/// </summary>
public static class MatroskaAudio
{
    private const uint Segment = 0x18538067;
    private const uint Cluster = 0x1F43B675;
    private const uint Tracks = 0x1654AE6B;
    private const uint TrackEntry = 0xAE;
    private const uint TrackType = 0x83;
    private const uint Language = 0x22B59C;
    private const uint FlagDefault = 0x88;
    private const uint FlagLacing = 0x9C;
    private const uint Checksum = 0xBF;

    // Die Beschreibung steht gleich am Anfang, meist nach ein paar hundert Byte
    private const int StartLength = 1 << 20;

    /// <summary>Ob eine Datei eine Tonspur in einer Sprache hat.</summary>
    /// <param name="path">Pfad der Datei.</param>
    /// <param name="codes">Kürzel der Sprache.</param>
    /// <returns>Ob es sie gibt. Falsch auch dann, wenn sich die Datei nicht lesen lässt.</returns>
    public static bool HasLanguage(string path, IReadOnlyCollection<string> codes)
    {
        try
        {
            using var stream = Open(path, FileAccess.Read);
            return HasLanguage(ReadStart(stream), codes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Ob im Anfang einer Datei eine Tonspur in einer Sprache beschrieben ist.</summary>
    /// <param name="start">Der Anfang der Datei.</param>
    /// <param name="codes">Kürzel der Sprache.</param>
    /// <returns>Ob es sie gibt.</returns>
    public static bool HasLanguage(byte[] start, IReadOnlyCollection<string> codes) =>
        FindTracks(start) is { } tracks && ReadAudio(start, tracks).Exists(t => codes.Contains(t.Language));

    /// <summary>Trägt die Tonspur in einer Sprache als einzigen Standard ein.</summary>
    /// <param name="path">Pfad der Datei.</param>
    /// <param name="codes">Kürzel der Sprache.</param>
    /// <returns>Ob sie jetzt Standard ist. Ist die Datei anders aufgebaut als erwartet, bleibt sie unverändert.</returns>
    public static bool MakeDefault(string path, IReadOnlyCollection<string> codes)
    {
        using var stream = Open(path, FileAccess.ReadWrite);
        var before = ReadStart(stream);
        if (WithDefault(before, codes) is not { } after)
        {
            return false;
        }

        if (!after.AsSpan().SequenceEqual(before))
        {
            var tracks = FindTracks(before)!.Value;
            stream.Position = tracks.Data;
            stream.Write(after, tracks.Data, tracks.End - tracks.Data);
            stream.Flush(true);
        }

        return true;
    }

    /// <summary>Berechnet den Anfang einer Datei mit einer anderen Standardspur. Die Länge bleibt gleich.</summary>
    /// <param name="start">Der Anfang der Datei.</param>
    /// <param name="codes">Kürzel der Sprache, die Standard werden soll.</param>
    /// <returns>Der neue Anfang, null wenn es nicht geht.</returns>
    public static byte[]? WithDefault(byte[] start, IReadOnlyCollection<string> codes)
    {
        if (FindTracks(start) is not { } tracks)
        {
            return null;
        }

        var audio = ReadAudio(start, tracks);
        // Der Downloader hängt die neue Spur hinten an
        var wanted = audio.FindLastIndex(t => codes.Contains(t.Language));
        if (wanted < 0)
        {
            return null;
        }

        var result = (byte[])start.Clone();
        for (var i = 0; i < audio.Count; i++)
        {
            var (_, flag, lacing) = audio[i];

            // Fehlt die Angabe, gilt die Spur als Standard
            if ((flag is null || flag.Value.Number(start) != 0) == (i == wanted))
            {
                continue;
            }

            if (flag is { } present && present.Data < present.End)
            {
                Array.Clear(result, present.Data, present.End - present.Data);
                result[present.End - 1] = i == wanted ? (byte)1 : (byte)0;
            }
            else if (flag is null && lacing is { } spare && spare.End - spare.Start == 3 && spare.Number(start) == 0)
            {
                // Für eine neue Angabe ist kein Platz. „Kein Lacing“ ist nur ein Hinweis für Abspieler und genauso lang
                result[spare.Start] = (byte)FlagDefault;
            }
            else
            {
                return null;
            }
        }

        if (Children(start, tracks.Data, tracks.End).FirstOrDefault() is { Id: Checksum, IsWhole: true } sum && sum.End - sum.Data == 4)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(sum.Data), Crc32(result.AsSpan(sum.End, tracks.End - sum.End)));
        }

        return result;
    }

    private static FileStream Open(string path, FileAccess access) =>
        new(path, FileMode.Open, access, FileShare.ReadWrite | FileShare.Delete);

    private static byte[] ReadStart(FileStream stream)
    {
        var start = new byte[(int)Math.Min(stream.Length, StartLength)];
        stream.ReadExactly(start);
        return start;
    }

    private static Element? FindTracks(byte[] start)
    {
        foreach (var segment in Children(start, 0, start.Length).Where(e => e.Id == Segment))
        {
            foreach (var part in Children(start, segment.Data, segment.End).TakeWhile(e => e.Id != Cluster))
            {
                if (part.Id == Tracks)
                {
                    return part.IsWhole ? part : null;
                }
            }
        }

        return null;
    }

    private static List<(string Language, Element? Default, Element? Lacing)> ReadAudio(byte[] start, Element tracks)
    {
        var audio = new List<(string, Element?, Element?)>();
        foreach (var entry in Children(start, tracks.Data, tracks.End).Where(e => e.Id == TrackEntry))
        {
            Element? type = null, language = null, isDefault = null, lacing = null;
            foreach (var field in Children(start, entry.Data, entry.End))
            {
                switch (field.Id)
                {
                    case TrackType: type = field; break;
                    case Language: language = field; break;
                    case FlagDefault: isDefault = field; break;
                    case FlagLacing: lacing = field; break;
                }
            }

            if (type?.Number(start) == 2)
            {
                // Ohne Angabe gilt laut Format Englisch
                audio.Add((language is { } l ? Encoding.ASCII.GetString(start, l.Data, l.End - l.Data).TrimEnd('\0') : "eng", isDefault, lacing));
            }
        }

        return audio;
    }

    /// <summary>Die Elemente eines Abschnitts der Reihe nach, jedes aus Kennung, Länge und Inhalt.</summary>
    private static IEnumerable<Element> Children(byte[] data, int start, int end)
    {
        var position = start;
        while (ReadNumber(data, position, end, true) is { Value: { } id } head && ReadNumber(data, head.Next, end, false) is { } size)
        {
            // Bei unbekannter Länge, oder wenn der Rest nicht mitgelesen wurde, geht es bis zum Ende
            var isWhole = size.Value <= (ulong)(end - size.Next);
            var next = isWhole ? size.Next + (int)size.Value!.Value : end;
            yield return new Element((uint)id, position, size.Next, next, isWhole);
            position = next;
        }
    }

    /// <summary>Liest eine Zahl, deren Länge die führenden Nullen im ersten Byte angeben. Eine Kennung behält diese Markierung.</summary>
    private static (ulong? Value, int Next)? ReadNumber(byte[] data, int position, int end, bool isId)
    {
        if (position >= end)
        {
            return null;
        }

        var length = BitOperations.LeadingZeroCount((uint)data[position]) - 23;
        if (length > (isId ? 4 : 8) || position + length > end)
        {
            return null;
        }

        var mask = 0xFF >> length;
        ulong value = isId ? data[position] : (ulong)(data[position] & mask);
        var isUnknown = !isId && (data[position] & mask) == mask;
        for (var i = 1; i < length; i++)
        {
            value = (value << 8) | data[position + i];
            isUnknown &= data[position + i] == 0xFF;
        }

        return (isUnknown ? null : value, position + length);
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = uint.MaxValue;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ ((crc & 1) * 0xEDB88320);
            }
        }

        return ~crc;
    }

    private readonly record struct Element(uint Id, int Start, int Data, int End, bool IsWhole)
    {
        public ulong Number(byte[] data)
        {
            ulong value = 0;
            for (var i = Data; i < End; i++)
            {
                value = (value << 8) | data[i];
            }

            return value;
        }
    }
}
