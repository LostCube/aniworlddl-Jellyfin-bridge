using System.Text;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.AniworldBridge.Web;

/// <summary>Ändert eine fertige Antwort von Jellyfin, bevor sie beim Browser ankommt.</summary>
internal static class ResponseEditor
{
    /// <summary>Lässt die Anfrage normal beantworten und ändert danach den Text der Antwort.</summary>
    /// <param name="context">Die Anfrage.</param>
    /// <param name="next">Der weitere Weg durch Jellyfin.</param>
    /// <param name="contentType">Nur Antworten dieser Art werden geändert, alle anderen gehen unberührt durch.</param>
    /// <param name="edit">Die Änderung.</param>
    /// <returns>Die laufende Anfrage.</returns>
    public static async Task RunAsync(HttpContext context, RequestDelegate next, string contentType, Func<string, string> edit)
    {
        // Die Antwort muss unkomprimiert und vollständig kommen. Mit „unverändert“ (304) bliebe im Browser eine alte Fassung.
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
        if (response.StatusCode == StatusCodes.Status200OK && response.ContentType?.StartsWith(contentType, StringComparison.OrdinalIgnoreCase) == true)
        {
            content = Encoding.UTF8.GetBytes(edit(Encoding.UTF8.GetString(content)));
            response.ContentLength = content.Length;
            response.Headers.Remove("ETag");
            response.Headers.Remove("Last-Modified");
        }

        await original.WriteAsync(content, context.RequestAborted).ConfigureAwait(false);
    }
}
