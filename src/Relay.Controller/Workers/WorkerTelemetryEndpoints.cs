using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Relay.Contracts.Leases;
using Relay.Contracts.Workers;
using Relay.Controller.Leases;
using Relay.Controller.Security;

namespace Relay.Controller.Workers;

internal static partial class WorkerEndpoints
{
    private static async Task<IResult> ControlAsync(string id, HttpRequest request, OperatorCredentials operators,
        WorkerStore workers, IConfiguration configuration)
    {
        var operatorId = operators.Authenticate(request);
        if (operatorId is null) return Unauthorized(request);
        if (!request.HasJsonContentType()) return Error(400, "invalid-request", "Supply a JSON control object.");
        try
        {
            var input = await JsonSerializer.DeserializeAsync<WorkerControlRequest>(request.Body, WireJson, request.HttpContext.RequestAborted);
            if (input?.Action is not ("pause" or "drain" or "resume"))
                return Error(400, "invalid-request", "Supply pause, drain or resume.");
            if (!WorkerEnrollments.IsLabel(operatorId) || operators.ContainsCredential(request, operatorId))
                return Error(503, "not-ready", "Operator attribution is unavailable.");
            var result = workers.Control(id, input.Action, operatorId, Duration(configuration, "WorkerOfflineAfterSeconds", 120));
            return result is null ? Error(404, "not-found", "Worker was not found.") : Results.Json(result, WireJson);
        }
        catch (JsonException) { return Error(400, "invalid-request", "Supply a valid control object."); }
        catch (Exception error) when (error is SqliteException or ArgumentException or InvalidOperationException)
        { return Error(503, "not-ready", "Worker control is unavailable."); }
    }

    private static async Task<IResult> TelemetryHeartbeatAsync(string id, HttpRequest request, LeaseStore leases, IConfiguration configuration)
    {
        var bearer = BearerCredentials.Read(request);
        if (bearer is null || !BearerCredentials.IsWorkerToken(bearer)) return Unauthorized(request);
        if (!request.HasJsonContentType()) return Error(400, "invalid-request", "Supply a JSON heartbeat object.");
        try
        {
            var input = await JsonSerializer.DeserializeAsync<TelemetryHeartbeatRequest>(request.Body, WireJson, request.HttpContext.RequestAborted);
            if (input is null) return Error(400, "invalid-request", "Supply a heartbeat object.");
            var plural = input.ActiveLeases.ValueKind != JsonValueKind.Undefined;
            if (plural && input.ActiveLease.ValueKind != JsonValueKind.Undefined)
                return Error(400, "invalid-request", "Use one lease proof form.");
            LeaseProof[] proofs = [];
            if (plural)
            {
                proofs = input.ActiveLeases.Deserialize<LeaseProof[]>(WireJson)!;
                if (proofs is null || proofs.Any(p => !ValidProof(p))
                    || proofs.Select(p => p.LeaseId).Distinct(StringComparer.Ordinal).Count() != proofs.Length)
                    return Error(400, "invalid-request", "Supply unique valid lease proofs.");
            }
            else if (input.ActiveLease.ValueKind != JsonValueKind.Undefined)
            {
                var proof = input.ActiveLease.Deserialize<LeaseProof>(WireJson);
                if (!ValidProof(proof)) return Error(400, "invalid-request", "Supply a valid lease proof.");
                proofs = [proof!];
            }
            var telemetry = WorkerTelemetry.Parse(input.Resources, input.Usage, input.Exhausted, input.Load);
            if (telemetry.Load is { } load && BearerCredentials.ContainsCredential(configuration, bearer,
                load.GetProperty("subagents").EnumerateArray().SelectMany(a => a.EnumerateObject()
                    .Where(p => p.Value.ValueKind == JsonValueKind.String).Select(p => p.Value.GetString())).ToArray()))
                telemetry = telemetry with { Load = null, Diagnostics = [.. telemetry.Diagnostics, "invalid-load-telemetry"] };
            if (input.AdditionalFields is { Count: > 0 })
                telemetry.Diagnostics.Add("unknown-heartbeat-field");
            var result = leases.Heartbeat(bearer, id, proofs, plural, telemetry,
                Duration(configuration, "WorkerUsageFreshnessSeconds", 120), Duration(configuration, "WorkerStallAfterSeconds", 120));
            return result.ErrorCode switch
            {
                "unauthorized" => Unauthorized(request),
                "worker-mismatch" => Error(403, "worker-mismatch", "Use the authenticated worker route."),
                _ => Results.Json(result.Body, WireJson)
            };
        }
        catch (JsonException) { return Error(400, "invalid-request", "Supply valid JSON and lease proof."); }
        catch (Exception error) when (error is SqliteException or ArgumentException or InvalidOperationException)
        { return Error(503, "not-ready", "Worker heartbeat is unavailable."); }
    }

    private static bool ValidProof(LeaseProof? proof) => proof is not null
        && !string.IsNullOrWhiteSpace(proof.LeaseId) && !proof.LeaseId.Any(char.IsControl) && proof.FencingToken > 0;

    private static TimeSpan Duration(IConfiguration configuration, string name, int fallback)
    {
        var value = configuration["Relay:" + name];
        if (value is null) return TimeSpan.FromSeconds(fallback);
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds <= 0)
            throw new InvalidOperationException("Worker timing configuration is invalid.");
        return TimeSpan.FromSeconds(seconds);
    }

    private static IResult Unauthorized(HttpRequest request)
    {
        request.HttpContext.Response.Headers.WWWAuthenticate = "Bearer";
        return Error(401, "unauthorized", "Supply the required current bearer credential.");
    }

    private sealed record TelemetryHeartbeatRequest(JsonElement ActiveLease, JsonElement Resources, JsonElement Usage, JsonElement Exhausted,
        JsonElement ActiveLeases, JsonElement Load)
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? AdditionalFields { get; init; }
    }
}
