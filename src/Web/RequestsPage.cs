using System.Text.Json;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.AniworldBridge.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.AniworldBridge.Web;

/// <summary>
/// Zeigt fertig geladene Serien auf der Anfragen-Seite von Jellyfin Enhanced als verfügbar. Dort heißt jede Serie
/// „Demnächst“, von der noch etwas aussteht, auch wenn erst in einem Jahr eine neue Staffel kommt.
/// </summary>
/// <param name="store">Stand der Anfragen.</param>
public class RequestsPage(RequestStore store) : IStartupFilter
{
    private const string ComingSoon = "comingsoon";

    /// <summary>Ändert die Liste der Anfragen.</summary>
    /// <param name="json">Die Antwort von Jellyfin Enhanced.</param>
    /// <param name="onlyComingSoon">Ob die Liste nur Serien enthalten soll, die demnächst kommen.</param>
    /// <param name="isFinished">Ob zu einer Anfrage alles geladen ist, was es gibt.</param>
    /// <returns>Die geänderte Liste, oder dieselbe, wenn sie anders aussieht als erwartet.</returns>
    public static string Adjust(string json, bool onlyComingSoon, Func<int, bool> isFinished)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject page || page["requests"] is not JsonArray requests)
            {
                return json;
            }

            var finished = requests.OfType<JsonObject>()
                .Where(r => Read<string>(r, "type") == "tv" && Read<bool>(r, "isComingSoon") && isFinished(Read<int>(r, "id")))
                .ToList();
            if (finished.Count == 0)
            {
                return json;
            }

            foreach (var request in finished)
            {
                if (onlyComingSoon)
                {
                    requests.Remove(request);
                    continue;
                }

                request["mediaStatus"] = "Available";
                request["isComingSoon"] = false;
                request["nextAirDate"] = null;
            }

            if (onlyComingSoon)
            {
                page["totalResults"] = Math.Max(0, Read<int>(page, "totalResults") - finished.Count);
            }

            return page.ToJsonString();
        }
        catch (JsonException)
        {
            return json;
        }
    }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, following) =>
        {
            if (!IsRequestList(context.Request) || Plugin.Instance?.Configuration.FinishedIsAvailable != true)
            {
                return following(context);
            }

            var onlyComingSoon = ComingSoon.Equals(context.Request.Query["filter"], StringComparison.OrdinalIgnoreCase);
            return ResponseEditor.RunAsync(
                context, following, "application/json", json => Adjust(json, onlyComingSoon, id => store.Get(id)?.State == ForwardState.Done));
        });
        next(app);
    };

    private static bool IsRequestList(HttpRequest request) =>
        HttpMethods.IsGet(request.Method)
        && request.Path.Value?.EndsWith("/JellyfinEnhanced/arr/requests", StringComparison.OrdinalIgnoreCase) == true;

    private static T? Read<T>(JsonObject item, string name) =>
        item[name] is JsonValue value && value.TryGetValue<T>(out var result) ? result : default;
}
