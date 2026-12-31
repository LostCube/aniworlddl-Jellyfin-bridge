using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.AniworldBridge.Web;

/// <summary>Fügt der Weboberfläche von Jellyfin das Skript hinzu, mit dem Nutzer ihre Downloads sehen und Captchas selbst lösen.</summary>
public class WebScript : IStartupFilter
{
    // Die Kennung ändert sich mit jedem Bau, so lädt der Browser nach einem Update die neue Fassung
    private static readonly string Tag =
        $"<script defer src=\"../AniworldBridge/client.js?v={typeof(WebScript).Assembly.ManifestModule.ModuleVersionId:N}\"></script>";

    /// <summary>Setzt das Skript ans Ende der Seite.</summary>
    /// <param name="html">Die Startseite der Weboberfläche.</param>
    /// <returns>Die Seite mit Skript, oder unverändert, wenn sie anders aussieht als erwartet.</returns>
    public static string Insert(string html)
    {
        var end = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        return end < 0 ? html : html.Insert(end, Tag);
    }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(AddScriptAsync);
        next(app);
    };

    private static bool IsStartPage(HttpRequest request)
    {
        var path = request.Path.Value ?? string.Empty;
        return HttpMethods.IsGet(request.Method)
            && (path.EndsWith("/web/", StringComparison.OrdinalIgnoreCase) || path.EndsWith("/web/index.html", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task AddScriptAsync(HttpContext context, RequestDelegate next)
    {
        if (!IsStartPage(context.Request) || Plugin.Instance?.Configuration is not { } config || !(config.AskUsers || config.ShowProgress))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        // Die Seite muss unkomprimiert und vollständig kommen. Mit „unverändert“ (304) bliebe im Browser eine alte ohne Skript.
        foreach (var header in new[] { "Accept-Encoding", "If-None-Match", "If-Modified-Since", "Range", "If-Range" })
        {
            context.Request.Headers.Remove(header);
        }

        var response = context.Response;
        var original = response.Body;
        using var buffer = new MemoryStream();
        response.Body = buffer;
        try
        {
            await next(context).ConfigureAwait(false);
        }
        finally
        {
            response.Body = original;
        }

        var content = buffer.ToArray();
        if (response.StatusCode == StatusCodes.Status200OK && response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true)
        {
            content = Encoding.UTF8.GetBytes(Insert(Encoding.UTF8.GetString(content)));
            response.ContentLength = content.Length;
            response.Headers.Remove("ETag");
            response.Headers.Remove("Last-Modified");
        }

        await original.WriteAsync(content, context.RequestAborted).ConfigureAwait(false);
    }
}
