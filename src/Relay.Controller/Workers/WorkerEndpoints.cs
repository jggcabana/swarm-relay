using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Relay.Contracts.Workers;
using Relay.Controller.Security;

namespace Relay.Controller.Workers;

internal static partial class WorkerEndpoints
{
    private static readonly JsonSerializerOptions WireJson = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    public static void MapWorkerEndpoints(this WebApplication app)
    {
        WorkerEnrollments.ValidateCapacities(app.Configuration);
        app.MapPost("/workers/register", RegisterAsync);
        app.MapPost("/workers/{id}/control", ControlAsync);
        // Prefer the telemetry-aware heartbeat over the earlier lease-only route.
        app.MapPost("/workers/{id}/heartbeat", TelemetryHeartbeatAsync).WithOrder(-1);
    }

    private static async Task<IResult> RegisterAsync(HttpRequest request, WorkerEnrollments enrollments, WorkerStore workers)
    {
        var bearer = BearerCredentials.Read(request);
        var enrollment = bearer is null ? null : enrollments.Resolve(bearer);
        if (enrollment is null)
        {
            request.HttpContext.Response.Headers.WWWAuthenticate = "Bearer";
            return Error(401, "unauthorized", "Supply the configured worker bootstrap credential.");
        }

        if (!request.HasJsonContentType())
        {
            return Error(400, "invalid-request", "Supply a JSON worker registration.");
        }

        WorkerRegistrationRequest? registration;
        try
        {
            using var document = await JsonDocument.ParseAsync(request.Body, cancellationToken: request.HttpContext.RequestAborted);
            var capacityError = Relay.Contracts.FleetValidation.RegistrationCapacity(document.RootElement, enrollment.LeaseCapacity);
            if (capacityError is not null)
                return Error(capacityError == "capacity-not-granted" ? 403 : 400, capacityError, "Correct the requested lease capacity.");
            registration = document.RootElement.Deserialize<WorkerRegistrationRequest>(WireJson);
        }
        catch (JsonException)
        {
            return Error(400, "invalid-request", "Supply a valid worker registration.");
        }

        if (registration is null
            || !WorkerEnrollments.IsLabel(registration.Role)
            || !WorkerEnrollments.IsLabel(registration.Runtime)
            || registration.Capabilities is null
            || !registration.Capabilities.All(WorkerEnrollments.IsLabel)
            || registration.Capabilities.Distinct(StringComparer.Ordinal).Count() != registration.Capabilities.Length
            || enrollments.ContainsCredential(bearer!, [registration.Role, registration.Runtime, .. registration.Capabilities]))
        {
            return Error(400, "invalid-request", "Correct the worker registration fields.");
        }

        if (!registration.Capabilities.All(enrollment.Grants.Contains))
        {
            return Error(403, "capability-not-granted", "Request a subset of the configured worker capabilities.");
        }

        var lifetime = enrollments.TokenLifetimeSeconds();
        if (lifetime is null)
        {
            return NotReady();
        }

        try
        {
            var response = workers.Register(enrollment, registration, lifetime.Value);
            if (response is null)
            {
                return Error(403, "worker-mismatch", "Use the enrollment for the persisted worker identity.");
            }

            request.HttpContext.Response.Headers.CacheControl = "no-store";
            return Results.Json(response, WireJson);
        }
        catch (CapacityBelowActiveException)
        {
            return Error(409, "capacity-below-active", "Finish or expire active leases before narrowing capacity.");
        }
        catch (Exception error) when (error is SqliteException or ArgumentException or InvalidOperationException)
        {
            return NotReady();
        }
    }

    private static IResult Error(int status, string code, string message) =>
        Results.Json(new { code, message }, WireJson, statusCode: status);

    private static IResult NotReady() =>
        Error(503, "not-ready", "Worker registration is unavailable.");
}
