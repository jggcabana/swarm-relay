using System.Text.Json;
using Microsoft.Data.Sqlite;
using Relay.Contracts.Leases;
using Relay.Contracts.Tasks;
using Relay.Controller.Events;
using Relay.Controller.Persistence;
using Relay.Controller.Tasks;
using Relay.Controller.Workers;

namespace Relay.Controller.Leases;

internal sealed partial class LeaseStore
{
    public StoredResponse Progress(string bearer, string leaseId, LeaseProgressRequest request) =>
        Report(bearer, (transaction, worker, now) =>
        {
            var attempt = FindAttempt(transaction, leaseId);
            if (attempt is null || attempt.WorkerId != worker.WorkerId)
            {
                return OwnershipError(attempt);
            }

            if (!attempt.IsLive(request.FencingToken, now))
            {
                return StaleAttempt();
            }

            if (attempt.TaskState == "leased")
            {
                using var start = new SqliteCommand("""
                    UPDATE relay_leases SET state = 'running' WHERE lease_id = $lease;
                    UPDATE relay_tasks SET state = 'running' WHERE task_id = $task;
                    """, transaction.Connection, transaction);
                start.Parameters.AddWithValue("$lease", leaseId);
                start.Parameters.AddWithValue("$task", attempt.Manifest.TaskId);
                start.ExecuteNonQuery();
                AppendAttemptEvent(transaction, worker, attempt, now, "TaskStarted", new { leaseId });
            }

            var payload = new Dictionary<string, object?> { ["summary"] = request.Summary };
            if (request.ProgressPercent is { } percent) payload["progressPercent"] = percent;
            if (request.SubagentId is { } subagent) payload["subagentId"] = subagent;
            AppendAttemptEvent(transaction, worker, attempt, now, "TaskProgressReported", payload);
            return new StoredResponse(204, "");
        });

    public StoredResponse Complete(string bearer, string leaseId, string key, LeaseCompletionRequest request)
    {
        var requestJson = JsonSerializer.Serialize(new { leaseId, request }, TaskStore.WireJson);
        return Report(bearer, (transaction, worker, now) =>
        {
            var retry = new IdempotentRequest(worker.WorkerId, "complete", key, requestJson);
            if (retry.Replay(transaction) is { } recorded)
            {
                return recorded;
            }

            var attempt = FindAttempt(transaction, leaseId);
            if (attempt is null || attempt.WorkerId != worker.WorkerId)
            {
                return OwnershipError(attempt);
            }

            if (attempt.Fence == request.FencingToken && attempt.Outcome is not null)
            {
                return Reject(transaction, worker, attempt, now, "duplicate",
                    TaskStore.Error(409, "already-completed", "An outcome is already recorded for this attempt."));
            }

            if (!attempt.IsLive(request.FencingToken, now))
            {
                return Reject(transaction, worker, attempt, now, "stale-attempt", StaleAttempt());
            }

            if (request.BaseCommit != attempt.Manifest.BaseCommit)
            {
                return Reject(transaction, worker, attempt, now, "stale-base",
                    TaskStore.Error(409, "stale-base", "The result does not match the pinned base commit."));
            }

            return Finish(transaction, worker, attempt, now, leaseId, request, retry);
        });
    }

    private StoredResponse Report(
        string bearer, Func<SqliteTransaction, WorkerIdentity, DateTimeOffset, StoredResponse> report)
    {
        using var connection = database.OpenReady();
        using var transaction = connection.BeginTransaction(deferred: false);
        var now = clock.GetUtcNow();
        var authentication = WorkerStore.Authenticate(connection, transaction, bearer, routeWorkerId: null, now);
        if (authentication.Identity is not { } worker)
        {
            return TaskStore.Error(401, "unauthorized", "Supply a current worker bearer credential.");
        }

        var response = report(transaction, worker, now);
        transaction.Commit();
        return response;
    }

    private static StoredResponse Finish(
        SqliteTransaction transaction, WorkerIdentity worker, Attempt attempt, DateTimeOffset now,
        string leaseId, LeaseCompletionRequest request, IdempotentRequest retry)
    {
        var success = request.Outcome == "succeeded";
        var attemptState = success ? "completed" : "failed";
        var retryable = !success && request.Retryable is true;
        var willRetry = retryable && attempt.AttemptCount < attempt.Manifest.MaxAttempts;
        var taskState = willRetry ? "queued" : attemptState;
        using (var finish = new SqliteCommand("""
            UPDATE relay_leases
            SET state = $attemptState, finished_at = $now, outcome = $outcome, reason = $reason
            WHERE lease_id = $lease;
            UPDATE relay_tasks SET state = $taskState WHERE task_id = $task;
            """, transaction.Connection, transaction))
        {
            finish.Parameters.AddWithValue("$attemptState", attemptState);
            finish.Parameters.AddWithValue("$now", now.UtcTicks);
            finish.Parameters.AddWithValue("$outcome", request.Outcome);
            finish.Parameters.AddWithValue("$reason", !success && request.Reason is { } reason ? reason : DBNull.Value);
            finish.Parameters.AddWithValue("$lease", leaseId);
            finish.Parameters.AddWithValue("$taskState", taskState);
            finish.Parameters.AddWithValue("$task", attempt.Manifest.TaskId);
            finish.ExecuteNonQuery();
        }

        var response = new LeaseCompletion(attempt.Manifest.TaskId, attempt.AttemptId, request.Outcome, taskState);
        var stored = new StoredResponse(200, JsonSerializer.Serialize(response, TaskStore.WireJson));
        retry.Record(transaction, stored);

        if (success)
        {
            AppendAttemptEvent(transaction, worker, attempt, now, "TaskCompleted",
                new { request.Summary, request.HeadCommit, request.Verification });
        }
        else
        {
            AppendAttemptEvent(transaction, worker, attempt, now, "TaskFailed", new { request.Reason, retryable });
            if (willRetry)
            {
                EventJournal.Append(transaction, "TaskRequeued", now, new { reason = "retryable-failure" },
                    taskId: attempt.Manifest.TaskId, correlationId: attempt.Manifest.CorrelationId);
            }
            else if (retryable)
            {
                EventJournal.Append(transaction, "TaskPoisoned", now,
                    new { attempts = attempt.AttemptCount, lastReason = request.Reason },
                    taskId: attempt.Manifest.TaskId, correlationId: attempt.Manifest.CorrelationId);
            }
        }

        return stored;
    }

    private static Attempt? FindAttempt(SqliteTransaction transaction, string leaseId)
    {
        using var command = new SqliteCommand("""
            SELECT l.worker_id, l.attempt_id, l.fencing_token, l.expires_at, l.finished_at, l.outcome,
                   t.manifest_json, t.state, t.attempt_count
            FROM relay_leases AS l JOIN relay_tasks AS t ON t.task_id = l.task_id
            WHERE l.lease_id = $lease;
            """, transaction.Connection, transaction);
        command.Parameters.AddWithValue("$lease", leaseId);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new Attempt(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3),
                !reader.IsDBNull(4), reader.IsDBNull(5) ? null : reader.GetString(5),
                ReadManifest(reader.GetString(6)), reader.GetString(7), reader.GetInt32(8))
            : null;
    }

    private static void AppendAttemptEvent<T>(
        SqliteTransaction transaction, WorkerIdentity worker, Attempt attempt, DateTimeOffset now,
        string eventType, T payload) where T : class =>
        EventJournal.Append(transaction, eventType, now, payload,
            taskId: attempt.Manifest.TaskId, correlationId: attempt.Manifest.CorrelationId,
            machineId: worker.MachineId, agentId: worker.AgentId, attemptId: attempt.AttemptId);

    private static StoredResponse Reject(
        SqliteTransaction transaction, WorkerIdentity worker, Attempt attempt, DateTimeOffset now,
        string code, StoredResponse response)
    {
        AppendAttemptEvent(transaction, worker, attempt, now, "ResultRejected",
            new { code, summary = "Completion rejected by the controller." });
        return response;
    }

    private static StoredResponse OwnershipError(Attempt? attempt) => attempt is null
        ? TaskStore.Error(404, "not-found", "The lease does not exist.")
        : TaskStore.Error(403, "worker-mismatch", "Use the lease owned by the authenticated worker.");

    private static StoredResponse StaleAttempt() =>
        TaskStore.Error(409, "stale-attempt", "The lease and fence do not identify a live attempt.");

    private sealed record Attempt(
        string WorkerId, string AttemptId, long Fence, long ExpiresAt, bool Finished, string? Outcome,
        TaskManifest Manifest, string TaskState, int AttemptCount)
    {
        public bool IsLive(long fence, DateTimeOffset now) =>
            !Finished && Fence == fence && Fence == AttemptCount && TaskState is ("leased" or "running")
            && now.UtcTicks < ExpiresAt && now < ReadDeadline(Manifest.Deadline);
    }
}
