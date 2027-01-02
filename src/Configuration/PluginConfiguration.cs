using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.AniworldBridge.Configuration;

public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Sprache der Einstellungsseite, des Verlaufs und aller Hinweise: "en" oder "de".</summary>
    public string DisplayLanguage { get; set; } = "en";

    public bool Enabled { get; set; } = true;

    public string SeerrUrl { get; set; } = string.Empty;

    public string SeerrApiKey { get; set; } = string.Empty;

    public string AniworldUrl { get; set; } = string.Empty;

    public string AniworldApiKey { get; set; } = string.Empty;

    /// <summary>Nur genehmigte Anfragen weitergeben statt jede sofort.</summary>
    public bool WaitForApproval { get; set; }

    /// <summary>Ausstehende Anfragen mit mehr Folgen brauchen erst eine Genehmigung. 0 heißt keine Grenze.</summary>
    public int ApprovalLimit { get; set; } = 50;

    /// <summary>Weitergegebene Anfragen in Seerr auf genehmigt setzen.</summary>
    public bool ApproveInSeerr { get; set; } = true;

    /// <summary>In der Weboberfläche nachfragen, wenn eine Seite wissen will, ob ein Mensch davor sitzt.</summary>
    public bool AskUsers { get; set; } = true;

    /// <summary>In der Weboberfläche zeigen, wie weit die eigenen Downloads sind.</summary>
    public bool ShowProgress { get; set; } = true;

    /// <summary>Fertig geladene Serien auf der Anfragen-Seite von Jellyfin Enhanced als verfügbar zeigen statt als „Demnächst“.</summary>
    public bool FinishedIsAvailable { get; set; } = true;

    /// <summary>Alle Nutzer dürfen jede Abfrage beantworten, nicht nur wer angefragt hat.</summary>
    public bool CaptchaForEveryone { get; set; }

    /// <summary>Bevorzugte Sprache, so wie der Downloader sie nennt.</summary>
    public string Language { get; set; } = "German Dub";

    /// <summary>Ersatz für Staffeln, die es in der bevorzugten Sprache nicht gibt. Leer heißt kein Ersatz.</summary>
    public string FallbackLanguage { get; set; } = "German Sub";

    /// <summary>Welche Tonspur Standard ist, nachdem eine fehlende ergänzt wurde: "New" oder "Original".</summary>
    public string DefaultAudio { get; set; } = "New";

    public string Provider { get; set; } = "VOE";

    /// <summary>Was mit Filmanfragen passiert, siehe <see cref="MovieMode"/>.</summary>
    public string Movies { get; set; } = MovieMode.Off;

    /// <summary>Was fertig geladen und in Jellyfin ist, in Seerr auf „verfügbar“ setzen.</summary>
    public bool MarkInSeerr { get; set; } = true;

    public int PollSeconds { get; set; } = 30;

    public bool IsComplete =>
        SeerrUrl.Length > 0 && SeerrApiKey.Length > 0 && AniworldUrl.Length > 0 && AniworldApiKey.Length > 0;
}

/// <summary>Was mit Filmanfragen passiert.</summary>
public static class MovieMode
{
    /// <summary>Nicht weitergeben.</summary>
    public const string Off = "Off";

    /// <summary>Jedes Mal fragen, ob der Downloader ihn laden soll oder ob er in guter Qualität kommen soll.</summary>
    public const string Ask = "Ask";

    /// <summary>Immer über den Downloader laden.</summary>
    public const string Always = "Always";
}
