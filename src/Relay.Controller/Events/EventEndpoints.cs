using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Relay.Contracts.Events;
using Relay.Controller.Security;

namespace Relay.Controller.Events;

internal static class EventEndpoints
{
    internal static void MapEventEndpoints(this WebApplication app)
    {
        app.MapGet("/events", (HttpRequest request, OperatorCredentials operators, EventReader events) =>
            Authorized(request, operators, () =>
            {
                if (!Number(request, "after", 0, EventValidation.MaxSequence, out var after)
                    || !Number(request, "limit", 100, 1000, out var limit) || limit < 1)
                    return Error(400, "invalid-request", "Supply a valid cursor and page limit.");
                return Results.Json(events.Read(after, (int)limit));
            }));
        app.MapGet("/snapshot", (HttpRequest request, OperatorCredentials operators, EventReader events) =>
            Authorized(request, operators, () => Results.Json(events.Snapshot())));
        app.MapGet("/events/export", (HttpRequest request, OperatorCredentials operators, EventReader events) =>
            Authorized(request, operators, () => Results.Content(events.Export(), "application/x-ndjson", Encoding.UTF8)));
    }

    private static IResult Authorized(HttpRequest request, OperatorCredentials operators, Func<IResult> read)
    {
        if (operators.Authenticate(request) is null)
        {
            request.HttpContext.Response.Headers.WWWAuthenticate = "Bearer";
            return Error(401, "unauthorized", "Supply the configured operator credential.");
        }
        try { return read(); }
        catch (Exception error) when (error is SqliteException or InvalidOperationException or ArgumentException or JsonException or FormatException)
        {
            return Error(503, "not-ready", "Database or event schema is unavailable or unsupported.");
        }
    }

    private static bool Number(HttpRequest request, string name, long fallback, long max, out long value)
    {
        value = fallback;
        return !request.Query.TryGetValue(name, out var values)
            || values.Count == 1 && long.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out value)
                && value >= 0 && value <= max;
    }

    private static IResult Error(int status, string code, string message) => Results.Json(new { code, message }, statusCode: status);
}
