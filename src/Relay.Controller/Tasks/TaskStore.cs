using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Relay.Contracts.Events;
using Relay.Contracts.Tasks;
using Relay.Controller.Events;
using Relay.Controller.Persistence;

namespace Relay.Controller.Tasks;

internal sealed class TaskStore(RelayDatabase database, IConfiguration configuration, TimeProvider clock)
{
    internal static readonly JsonSerializerOptions WireJson = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    public StoredResponse Submit(string operatorId, string key, TaskManifest manifest, DateTimeOffset deadline)
    {
        using var connection = database.OpenReady();
        using var transaction = connection.BeginTransaction(deferred: false);
        var now = clock.GetUtcNow();
        manifest = manifest with { Deadline = deadline.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) };
        var requestJson = JsonSerializer.Serialize(manifest, WireJson);

        using (var storedRequest = new SqliteCommand("""
            SELECT request_json, response_status, response_json FROM relay_idempotency
            WHERE principal_id = $operatorId AND operation = 'submit' AND request_key = $key;
            """, connection, transaction))
        {
            storedRequest.Parameters.AddWithValue("$operatorId", operatorId);
            storedRequest.Parameters.AddWithValue("$key", key);
            using var reader = storedRequest.ExecuteReader();
            if (reader.Read())
            {
                return string.Equals(reader.GetString(0), requestJson, StringComparison.Ordinal)
                    ? new StoredResponse(reader.GetInt32(1), reader.GetString(2))
                    : Error(409, "idempotency-conflict", "Use the original request or a fresh idempotency key.");
            }
        }

        if (TaskExists(transaction, manifest.TaskId))
        {
            return Error(409, "task-exists", "A task with this ID already exists.");
        }

        if (deadline <= now)
        {
            return Error(400, "invalid-request", "The deadline must be later than the controller time.");
        }

        if (!TaskValidation.WorkspaceAllows(configuration, manifest))
        {
            return Error(400, "invalid-request", "The workspace or write scope is outside controller configuration.");
        }

        // Every dependency must already exist and task dependencies are immutable. The only
        // possible new cycle is a self-edge, which was rejected during structural validation.
        foreach (var dependency in manifest.DependsOn)
        {
            if (!TaskExists(transaction, dependency))
            {
                return Error(400, "invalid-request", "Every dependency must identify an existing task.");
            }
        }

        var createdAt = now.UtcDateTime;
        using (var insertTask = new SqliteCommand("""
            INSERT INTO relay_tasks (task_id, manifest_json, state, attempt_count, created_at)
            VALUES ($taskId, $manifest, 'queued', 0, $createdAt);
            """, connection, transaction))
        {
            insertTask.Parameters.AddWithValue("$taskId", manifest.TaskId);
            insertTask.Parameters.AddWithValue("$manifest", requestJson);
            insertTask.Parameters.AddWithValue("$createdAt", createdAt.ToString("O", CultureInfo.InvariantCulture));
            insertTask.ExecuteNonQuery();
        }

        using (var insertDependency = new SqliteCommand("""
            INSERT INTO relay_task_dependencies (task_id, dependency_id) VALUES ($taskId, $dependency);
            """, connection, transaction))
        {
            insertDependency.Parameters.AddWithValue("$taskId", manifest.TaskId);
            var dependencyParameter = insertDependency.Parameters.Add("$dependency", SqliteType.Text);
            foreach (var dependency in manifest.DependsOn)
            {
                dependencyParameter.Value = dependency;
                insertDependency.ExecuteNonQuery();
            }
        }

        var view = TaskView.FromManifest(manifest, "queued", 0, createdAt);
        var responseJson = JsonSerializer.Serialize(view, WireJson);
        using (var recordResponse = new SqliteCommand("""
            INSERT INTO relay_idempotency
                (principal_id, operation, request_key, request_json, response_status, response_json)
            VALUES ($operatorId, 'submit', $key, $request, 201, $response);
            """, connection, transaction))
        {
            recordResponse.Parameters.AddWithValue("$operatorId", operatorId);
            recordResponse.Parameters.AddWithValue("$key", key);
            recordResponse.Parameters.AddWithValue("$request", requestJson);
            recordResponse.Parameters.AddWithValue("$response", responseJson);
            recordResponse.ExecuteNonQuery();
        }

        EventJournal.Append(transaction, "TaskCreated", now,
            new TaskCreatedPayload(manifest.Title, manifest.DependsOn, manifest.RequiredCapabilities),
            taskId: manifest.TaskId, correlationId: manifest.CorrelationId);

        transaction.Commit();
        return new StoredResponse(201, responseJson);
    }

    public TaskView? Find(string taskId)
    {
        using var connection = database.OpenReady();
        using var command = new SqliteCommand("""
            SELECT t.manifest_json, t.state, t.attempt_count, t.created_at,
                l.attempt_id, l.lease_id, l.worker_id, l.fencing_token, l.acquired_at,
                l.expires_at, l.state, l.finished_at, l.outcome, l.reason
            FROM relay_tasks AS t LEFT JOIN relay_leases AS l ON l.task_id = t.task_id
            WHERE t.task_id = $taskId
            ORDER BY l.fencing_token;
            """, connection);
        command.Parameters.AddWithValue("$taskId", taskId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var manifest = JsonSerializer.Deserialize<TaskManifest>(reader.GetString(0), WireJson)
            ?? throw new InvalidOperationException("The stored task manifest is missing.");
        var createdAt = DateTime.ParseExact(reader.GetString(3), "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        var state = reader.GetString(1);
        var attemptCount = reader.GetInt32(2);
        var attempts = new List<TaskAttemptView>();
        do
        {
            if (!reader.IsDBNull(4))
            {
                attempts.Add(new TaskAttemptView(
                    reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetInt64(7),
                    new DateTime(reader.GetInt64(8), DateTimeKind.Utc),
                    new DateTime(reader.GetInt64(9), DateTimeKind.Utc), reader.GetString(10),
                    reader.IsDBNull(11) ? null : new DateTime(reader.GetInt64(11), DateTimeKind.Utc),
                    reader.IsDBNull(12) ? null : reader.GetString(12),
                    reader.IsDBNull(13) ? null : reader.GetString(13)));
            }
        } while (reader.Read());

        return TaskView.FromManifest(manifest, state, attemptCount, createdAt, attempts.ToArray());
    }

    private static bool TaskExists(SqliteTransaction transaction, string taskId)
    {
        using var command = new SqliteCommand(
            "SELECT 1 FROM relay_tasks WHERE task_id = $taskId;", transaction.Connection, transaction);
        command.Parameters.AddWithValue("$taskId", taskId);
        return command.ExecuteScalar() is not null;
    }

    internal static StoredResponse Error(int status, string code, string message) =>
        new(status, JsonSerializer.Serialize(new { code, message }, WireJson));
}

internal sealed record StoredResponse(int Status, string Body);
