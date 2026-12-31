using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AniworldBridge.Services;

/// <summary>Prüft, welche Dateien der Downloader um eine Tonspur ergänzt hat, und trägt dort die gewünschte Standardspur ein.</summary>
public class AudioFinisher(ILogger<AudioFinisher> logger)
{
    /// <summary>Bringt den Stand der übergebenen Dateien auf den neuesten Stand.</summary>
    /// <param name="entry">Der Eintrag.</param>
    /// <param name="processed">Folgen, die der Downloader schon hinter sich hat, null für alle.</param>
    /// <returns>Derselbe Eintrag, wenn nichts Neues fertig ist.</returns>
    public ForwardEntry Finish(ForwardEntry entry, IEnumerable<string>? processed = null)
    {
        if (entry.Audio is not { Files: { } files } audio)
        {
            return entry;
        }

        var codes = LibraryLookup.AudioCodes(audio.Language);
        var done = (processed ?? files.Keys)
            .Where(url => files.TryGetValue(url, out var file) && !file.IsDone && MatroskaAudio.HasLanguage(file.Path, codes))
            .Distinct()
            .ToList();
        if (done.Count == 0)
        {
            return entry;
        }

        var result = new Dictionary<string, AudioFile>(files);
        foreach (var url in done)
        {
            result[url] = files[url] with { IsDone = true, KeptDefault = Plugin.Instance!.Configuration.DefaultAudio != "Original" && !MakeDefault(files[url].Path, codes) };
        }

        return entry with { Audio = audio with { Files = result } };
    }

    private bool MakeDefault(string path, string[] codes)
    {
        try
        {
            if (MatroskaAudio.MakeDefault(path, codes))
            {
                return true;
            }

            logger.LogWarning("Could not set the default audio track of {Path}, the file is structured differently", path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not set the default audio track of {Path}", path);
        }

        return false;
    }
}
