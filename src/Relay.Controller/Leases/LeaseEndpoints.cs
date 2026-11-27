using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Data.Sqlite;
using Relay.Contracts.Leases;
using Relay.Controller.Security;
using Relay.Controller.Tasks;

namespace Relay.Controller.Leases;

internal static class LeaseEndpoints
{
    public static void MapLeaseEndpoints(this WebApplication app)
    {
        app.MapPost("/workers/{id}/leases/acquire", Acquire);
        app.MapPost("/workers/{id}/heartbeat", HeartbeatAsync);
        app.MapPost("/leases/{id}/progress", ProgressAsync);
        app.MapPost("/leases/{id}/complete", CompleteAsync);
    }

    private static IResult Acquire(string id, HttpRequest request, LeaseStore leases)
    {
        var bearer = BearerCredentials.Read(request);
        if (bearer is null || !BearerCredentials.IsWorkerToken(bearer))
        {
            return Unauthorized(request);
        }

        if (request.HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
        {
            return Error(400, "invalid-request", "Send the acquisition request without a body.");
        }

        return Execute(request, () => leases.Acquire(bearer, id));
    }

    private static async Task<IResult> HeartbeatAsync(string id, HttpRequest request, LeaseStore leases)
    {
        var bearer = BearerCredentials.Read(request);
        if (bearer is null || !BearerCredentials.IsWorkerToken(bearer))
        {
            return Unauthorized(request);
        }

        if (!request.HasJsonContentType())
        {
            return Error(400, "invalid-request", "Supply a JSON heartbeat object.");
        }

        LeaseProof? proof = null;
        try
        {
            var input = await JsonSerializer.DeserializeAsync<HeartbeatRequest>(
                request.Body, TaskStore.WireJson, request.HttpContext.RequestAborted);
            if (input is null)
            {
                return Error(400, "invalid-request", "Supply a JSON heartbeat object.");
            }

            if (input.ActiveLease.ValueKind != JsonValueKind.Undefined)
            {
                proof = input.ActiveLease.Deserialize<LeaseProof>(TaskStore.WireJson);
                if (proof is null || string.IsNullOrWhiteSpace(proof.LeaseId)
                    || proof.LeaseId.Any(char.IsControl) || proof.FencingToken <= 0)
                {
                    return InvalidProof();
                }
            }
        }
        catch (JsonException)
        {
            return Error(400, "invalid-request", "Supply a valid heartbeat object and lease proof.");
        }

        return Execute(request, () => leases.Heartbeat(bearer, id, proof));
    }

    private static Task<IResult> ProgressAsync(
        string id, HttpRequest request, LeaseStore leases, IConfiguration configuration) =>
        ReportAsync<LeaseProgressRequest>(id, request, configuration, requireKey: false,
            LeaseReportValidation.IsValid, LeaseReportValidation.TextFields,
            (bearer, _, input) => leases.Progress(bearer, id, input));

    private static Task<IResult> CompleteAsync(
        string id, HttpRequest request, LeaseStore leases, IConfiguration configuration) =>
        ReportAsync<LeaseCompletionRequest>(id, request, configuration, requireKey: true,
            LeaseReportValidation.IsValid, LeaseReportValidation.TextFields,
            (bearer, key, input) => leases.Complete(bearer, id, key!, input));

    private static async Task<IResult> ReportAsync<T>(
        string id, HttpRequest request, IConfiguration configuration, bool requireKey,
        Func<T, bool> isValid, Func<T, string?[]> textFields, Func<string, string?, T, StoredResponse> report)
        where T : class
    {
        var bearer = BearerCredentials.Read(request);
        if (bearer is null || !BearerCredentials.IsWorkerToken(bearer))
        {
            return Unauthorized(request);
        }

        string? key = null;
        if (requireKey)
        {
            var keys = request.Headers["Idempotency-Key"];
            if (keys.Count != 1 || string.IsNullOrWhiteSpace(keys[0]) || keys[0]!.Any(char.IsControl))
            {
                return Error(400, "invalid-request", "Supply one nonblank idempotency key.");
            }

            key = keys[0];
        }

        if (!request.HasJsonContentType())
        {
            return Error(400, "invalid-request", "Supply a JSON lease report.");
        }

        T? input;
        try
        {
            using var document = await JsonDocument.ParseAsync(request.Body, cancellationToken: request.HttpContext.RequestAborted);
            if (typeof(T) == typeof(LeaseProgressRequest) && document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("subagentId", out var subagent)
                && !Relay.Contracts.FleetValidation.Pointer(subagent))
                return Error(400, "invalid-request", "Supply a valid sub-agent identifier.");
            input = document.RootElement.Deserialize<T>(TaskStore.WireJson);
        }
        catch (JsonException)
        {
            return Error(400, "invalid-request", "Supply a valid JSON lease report.");
        }

        if (input is null || !isValid(input)
            || BearerCredentials.ContainsCredential(configuration, bearer, [id, key, .. textFields(input)]))
        {
            return Error(400, "invalid-request", "Supply valid lease report fields without sensitive values.");
        }

        try
        {
            var response = report(bearer, key, input);
            if (response.Status == 401)
            {
                return Unauthorized(request);
            }

            return response.Status == 204
                ? Results.NoContent()
                : Results.Content(response.Body, "application/json", System.Text.Encoding.UTF8, response.Status);
        }
        catch (Exception error) when (error is SqliteException or ArgumentException or InvalidOperationException)
        {
            return Error(503, "not-ready", "Lease state is unavailable.");
        }
    }

    private static IResult Execute<T>(HttpRequest request, Func<LeaseMutation<T>> mutation) where T : class
    {
        try
        {
            var result = mutation();
            return result.ErrorCode switch
            {
                "unauthorized" => Unauthorized(request),
                "worker-mismatch" => Error(403, "worker-mismatch", "Use the route for the authenticated worker."),
                _ => result.Body is null ? Results.NoContent() : Results.Json(result.Body, TaskStore.WireJson)
            };
        }
        catch (Exception error) when (error is SqliteException or ArgumentException or InvalidOperationException)
        {
            return Error(503, "not-ready", "Lease state is unavailable.");
        }
    }

    private static IResult InvalidProof() =>
        Error(400, "invalid-request", "Supply a nonblank lease ID and positive fencing token.");

    private static IResult Unauthorized(HttpRequest request)
    {
        request.HttpContext.Response.Headers.WWWAuthenticate = "Bearer";
        return Error(401, "unauthorized", "Supply a current worker bearer credential.");
    }

    private static IResult Error(int status, string code, string message) =>
        Results.Json(new { code, message }, TaskStore.WireJson, statusCode: status);

    private sealed record HeartbeatRequest(
        JsonElement ActiveLease, JsonElement Resources, JsonElement Usage, JsonElement Exhausted);
}
