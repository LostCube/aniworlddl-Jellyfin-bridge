using Jellyfin.Plugin.AniworldBridge.Configuration;
using Jellyfin.Plugin.AniworldBridge.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.AniworldBridge.Web;

/// <summary>Fügt der Weboberfläche von Jellyfin das Skript hinzu, mit dem Nutzer ihre Downloads sehen, Captchas lösen und die Qualität ihrer Filme wählen.</summary>
public class WebScript : IStartupFilter
{
    // Die Kennung ändert sich mit jedem Bau, so lädt der Browser nach einem Update die neue Fassung
    private static readonly string Version = typeof(WebScript).Assembly.ManifestModule.ModuleVersionId.ToString("N");

    /// <summary>Setzt das Skript ans Ende der Seite.</summary>
    /// <param name="html">Die Startseite der Weboberfläche.</param>
    /// <param name="language">Sprache der Hinweise.</param>
    /// <returns>Die Seite mit Skript, oder unverändert, wenn sie anders aussieht als erwartet.</returns>
    public static string Insert(string html, string language)
    {
        var end = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        return end < 0 ? html : html.Insert(end, $"<script defer src=\"../AniworldBridge/client.js?v={Version}&amp;lang={language}\"></script>");
    }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, following) =>
            IsStartPage(context.Request) && Plugin.Instance?.Configuration is { } config && (config.AskUsers || config.ShowProgress || config.Movies == MovieMode.Ask)
                ? ResponseEditor.RunAsync(context, following, "text/html", html => Insert(html, UserTexts.Language))
                : following(context));
        next(app);
    };

    private static bool IsStartPage(HttpRequest request)
    {
        var path = request.Path.Value ?? string.Empty;
        return HttpMethods.IsGet(request.Method)
            && (path.EndsWith("/web/", StringComparison.OrdinalIgnoreCase) || path.EndsWith("/web/index.html", StringComparison.OrdinalIgnoreCase));
    }
}
