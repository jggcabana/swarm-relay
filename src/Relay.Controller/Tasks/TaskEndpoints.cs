using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Data.Sqlite;
using Relay.Contracts;
using Relay.Contracts.Tasks;
using Relay.Controller.Security;

namespace Relay.Controller.Tasks;

internal static class TaskEndpoints
{
    public static void MapTaskEndpoints(this WebApplication app)
    {
        app.MapPost("/tasks", SubmitAsync);
        app.MapGet("/tasks/{**id}", Get);
    }

    private static async Task<IResult> SubmitAsync(HttpRequest request, OperatorCredentials operators, TaskStore tasks)
    {
        var operatorId = operators.Authenticate(request);
        if (operatorId is null)
        {
            return Unauthorized(request.HttpContext);
        }

        if (!request.Headers.TryGetValue("Idempotency-Key", out var keys)
            || keys.Count != 1 || string.IsNullOrWhiteSpace(keys[0]))
        {
            return Error(400, "invalid-request", "Supply one nonblank Idempotency-Key header.");
        }

        if (!request.HasJsonContentType())
        {
            return Error(400, "invalid-request", "Supply a JSON task manifest.");
        }

        TaskManifest? manifest;
        try
        {
            using var document = await JsonDocument.ParseAsync(request.Body,
                cancellationToken: request.HttpContext.RequestAborted);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !FleetValidation.OptionalPointer(document.RootElement, "boardRef")
                || (document.RootElement.TryGetProperty("boardRef", out var boardRef)
                    && Encoding.UTF8.GetByteCount(boardRef.GetString()!) > 2048))
            {
                return Error(400, "invalid-request", "Correct the task manifest fields.");
            }
            manifest = document.RootElement.Deserialize<TaskManifest>(TaskStore.WireJson);
        }
        catch (JsonException)
        {
            return Error(400, "invalid-request", "Supply a valid JSON task manifest.");
        }

        if (manifest is null || !TaskValidation.TryValidate(manifest, out var deadline))
        {
            return Error(400, "invalid-request", "Correct the task manifest fields.");
        }

        if (operators.ContainsCredential(request, [
            operatorId, keys[0], manifest.TaskId, manifest.Title, manifest.BaseCommit,
            manifest.WorkspaceId, manifest.Deadline, manifest.CorrelationId, manifest.BoardRef,
            .. manifest.WritePaths, .. manifest.RequiredCapabilities, .. manifest.DependsOn
        ]))
        {
            return Error(400, "invalid-request", "Correct the task manifest fields or idempotency key.");
        }

        try
        {
            return ToResult(tasks.Submit(operatorId, keys[0]!, manifest, deadline));
        }
        catch (Exception error) when (IsDatabaseUnavailable(error))
        {
            return NotReady();
        }
    }

    private static IResult Get(string? id, HttpRequest request, OperatorCredentials operators, TaskStore tasks)
    {
        if (operators.Authenticate(request) is null)
        {
            return Unauthorized(request.HttpContext);
        }

        // ASP.NET keeps an encoded slash in routing values and decodes some other octets.
        // Decode the untouched route suffix once so opaque IDs round-trip consistently.
        var rawTarget = request.HttpContext.Features.Get<IHttpRequestFeature>()?.RawTarget;
        if (rawTarget is not null)
        {
            const string taskPrefix = "/tasks/";
            var path = rawTarget.Split('?', 2)[0];
            if (path.StartsWith(taskPrefix, StringComparison.OrdinalIgnoreCase))
            {
                id = Uri.UnescapeDataString(path[taskPrefix.Length..]);
            }
        }

        try
        {
            var task = string.IsNullOrEmpty(id) ? null : tasks.Find(id);
            return task is null
                ? Error(404, "not-found", "The task ID does not exist.")
                : Results.Json(task, TaskStore.WireJson);
        }
        catch (Exception error) when (IsDatabaseUnavailable(error))
        {
            return NotReady();
        }
    }

    private static bool IsDatabaseUnavailable(Exception error) =>
        error is SqliteException or ArgumentException or InvalidOperationException or JsonException or FormatException;

    private static IResult ToResult(StoredResponse response) =>
        Results.Content(response.Body, "application/json", Encoding.UTF8, response.Status);

    private static IResult Error(int status, string code, string message) =>
        ToResult(TaskStore.Error(status, code, message));

    private static IResult Unauthorized(HttpContext context)
    {
        context.Response.Headers.WWWAuthenticate = "Bearer";
        return Error(401, "unauthorized", "Supply the configured operator credential.");
    }

    private static IResult NotReady() =>
        Error(503, "not-ready", "Database is unavailable or migrations are pending.");
}
