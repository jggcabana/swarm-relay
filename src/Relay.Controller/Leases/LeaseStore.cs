using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Relay.Contracts.Leases;
using Relay.Contracts.Tasks;
using Relay.Contracts.Workers;
using Relay.Controller.Events;
using Relay.Controller.Persistence;
using Relay.Controller.Tasks;
using Relay.Controller.Workers;

namespace Relay.Controller.Leases;

internal sealed partial class LeaseStore(RelayDatabase database, TimeProvider clock, LeaseTiming timing)
{
    public LeaseMutation<LeaseAcquisition> Acquire(string bearer, string workerId) =>
        Mutate(bearer, workerId, (transaction, worker, now) =>
        {
            if (worker.State != "online" || now.UtcTicks - worker.LastSeenTicks >= timing.WorkerFreshness.Ticks)
            {
                return null;
            }

            var candidate = SelectCandidate(transaction, worker);
            if (candidate is null)
            {
                return null;
            }

            var deadline = ReadDeadline(candidate.Manifest.Deadline);
            var expires = InitialExpiry(now, deadline, timing.Lifetime);
            var fence = candidate.AttemptCount + 1;
            var leaseId = Guid.NewGuid().ToString("N");
            var attemptId = Guid.NewGuid().ToString("N");
            using (var write = new SqliteCommand("""
                INSERT INTO relay_leases
                    (lease_id, attempt_id, task_id, worker_id, fencing_token, acquired_at, expires_at, state)
                VALUES ($lease, $attempt, $task, $worker, $fence, $now, $expires, 'leased');
                UPDATE relay_tasks SET state = 'leased', attempt_count = $fence WHERE task_id = $task;
                """, transaction.Connection, transaction))
            {
                write.Parameters.AddWithValue("$lease", leaseId);
                write.Parameters.AddWithValue("$attempt", attemptId);
                write.Parameters.AddWithValue("$task", candidate.Manifest.TaskId);
                write.Parameters.AddWithValue("$worker", worker.WorkerId);
                write.Parameters.AddWithValue("$fence", fence);
                write.Parameters.AddWithValue("$now", now.UtcTicks);
                write.Parameters.AddWithValue("$expires", expires.UtcTicks);
                write.ExecuteNonQuery();
            }

            EventJournal.Append(transaction, "TaskAssigned", now, new { leaseId, expiresAt = expires.UtcDateTime },
                taskId: candidate.Manifest.TaskId, correlationId: candidate.Manifest.CorrelationId,
                machineId: worker.MachineId, agentId: worker.AgentId, attemptId: attemptId);

            return new LeaseAcquisition(leaseId, attemptId, worker.WorkerId, fence, expires.UtcDateTime,
                TaskView.FromManifest(candidate.Manifest, "leased", fence, candidate.CreatedAt));
        });

    public LeaseMutation<WorkerHeartbeat> Heartbeat(string bearer, string workerId, LeaseProof? proof) =>
        Mutate(bearer, workerId, (transaction, worker, now) =>
        {
            using (var touch = new SqliteCommand("""
                UPDATE relay_workers SET last_seen_at = $now WHERE worker_id = $worker;
                """, transaction.Connection, transaction))
            {
                touch.Parameters.AddWithValue("$now", now.UtcTicks);
                touch.Parameters.AddWithValue("$worker", worker.WorkerId);
                touch.ExecuteNonQuery();
            }

            var renewal = proof is null ? null : TryRenew(transaction, worker.WorkerId, proof, now, timing.Lifetime);
            object payload = renewal is null
                ? new { simulated = false }
                : new { simulated = false, renewal = renewal.Response };
            EventJournal.Append(transaction, "HeartbeatReceived", now, payload,
                machineId: worker.MachineId, agentId: worker.AgentId, taskId: renewal?.TaskId,
                attemptId: renewal?.AttemptId, correlationId: renewal?.CorrelationId);

            return new WorkerHeartbeat(now.UtcDateTime, worker.State, renewal?.Response,
                proof is not null && renewal is null ? ["stale-attempt"] : []);
        });

    private LeaseMutation<T> Mutate<T>(
        string bearer, string workerId, Func<SqliteTransaction, WorkerIdentity, DateTimeOffset, T?> update)
        where T : class
    {
        using var connection = database.OpenReady();
        using var transaction = connection.BeginTransaction(deferred: false);
        var now = clock.GetUtcNow();
        var authentication = WorkerStore.Authenticate(connection, transaction, bearer, workerId, now);
        if (authentication.Identity is not { } worker)
        {
            return new LeaseMutation<T>(null, authentication.ErrorCode);
        }

        ExpireDue(transaction, now);
        var result = update(transaction, worker, now);
        transaction.Commit();
        return new LeaseMutation<T>(result, null);
    }

    private static Candidate? SelectCandidate(SqliteTransaction transaction, WorkerIdentity worker)
    {
        var connection = transaction.Connection!;
        connection.CreateCollation("relay_ordinal", StringComparer.Ordinal.Compare);
        using var command = new SqliteCommand("""
            SELECT t.manifest_json, t.attempt_count, t.created_at
            FROM relay_tasks AS t
            WHERE t.state = 'queued'
                AND (SELECT count(*) FROM relay_leases WHERE worker_id = $worker AND finished_at IS NULL) < $capacity
                AND t.attempt_count < json_extract(t.manifest_json, '$.maxAttempts')
                AND NOT EXISTS (
                    SELECT 1 FROM relay_leases AS l
                    WHERE l.finished_at IS NULL AND l.task_id = t.task_id
                )
                AND NOT EXISTS (
                    SELECT 1 FROM relay_task_dependencies AS dep
                    JOIN relay_tasks AS parent ON parent.task_id = dep.dependency_id
                    WHERE dep.task_id = t.task_id AND parent.state <> 'completed'
                )
                AND NOT EXISTS (
                    SELECT 1 FROM json_each(t.manifest_json, '$.requiredCapabilities') AS required
                    WHERE NOT EXISTS (
                        SELECT 1 FROM json_each($capabilities) AS granted WHERE granted.value = required.value
                    )
                )
            ORDER BY json_extract(t.manifest_json, '$.priority') DESC, t.created_at, t.task_id COLLATE relay_ordinal
            LIMIT 1;
            """, connection, transaction);
        command.Parameters.AddWithValue("$worker", worker.WorkerId);
        command.Parameters.AddWithValue("$capacity", worker.LeaseCapacity);
        command.Parameters.AddWithValue("$capabilities", JsonSerializer.Serialize(worker.Capabilities));
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new Candidate(ReadManifest(reader.GetString(0)), reader.GetInt32(1),
                DateTime.ParseExact(reader.GetString(2), "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind))
            : null;
    }

    private static RenewedLease? TryRenew(
        SqliteTransaction transaction, string workerId, LeaseProof proof, DateTimeOffset now, TimeSpan lifetime)
    {
        DateTimeOffset deadline;
        long currentExpiry;
        string taskId;
        string attemptId;
        string? correlationId;
        using (var find = new SqliteCommand("""
            SELECT l.expires_at, json_extract(t.manifest_json, '$.deadline'), l.task_id, l.attempt_id,
                   json_extract(t.manifest_json, '$.correlationId')
            FROM relay_leases AS l JOIN relay_tasks AS t ON t.task_id = l.task_id
            WHERE l.lease_id = $lease AND l.worker_id = $worker AND l.fencing_token = $fence
                AND l.fencing_token = t.attempt_count AND l.finished_at IS NULL AND l.expires_at > $now
                AND t.state IN ('leased', 'running');
            """, transaction.Connection, transaction))
        {
            find.Parameters.AddWithValue("$lease", proof.LeaseId);
            find.Parameters.AddWithValue("$worker", workerId);
            find.Parameters.AddWithValue("$fence", proof.FencingToken);
            find.Parameters.AddWithValue("$now", now.UtcTicks);
            using var reader = find.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            currentExpiry = reader.GetInt64(0);
            deadline = ReadDeadline(reader.GetString(1));
            taskId = reader.GetString(2);
            attemptId = reader.GetString(3);
            correlationId = reader.IsDBNull(4) ? null : reader.GetString(4);
        }

        if (now >= deadline)
        {
            return null;
        }

        var expires = Math.Min(deadline.UtcTicks, Math.Max(currentExpiry, InitialExpiry(now, deadline, lifetime).UtcTicks));
        using var renew = new SqliteCommand("""
            UPDATE relay_leases SET expires_at = $expires WHERE lease_id = $lease;
            """, transaction.Connection, transaction);
        renew.Parameters.AddWithValue("$expires", expires);
        renew.Parameters.AddWithValue("$lease", proof.LeaseId);
        renew.ExecuteNonQuery();
        return new RenewedLease(taskId, attemptId, correlationId,
            new LeaseRenewal(proof.LeaseId, new DateTime(expires, DateTimeKind.Utc)));
    }

    private static void ExpireDue(SqliteTransaction transaction, DateTimeOffset now)
    {
        var due = FindDue(transaction, now);
        foreach (var task in due)
        {
            var deadline = ReadDeadline(task.Manifest.Deadline);
            var deadlineReached = now >= deadline;
            var state = deadlineReached ? "expired" : task.AttemptCount >= task.Manifest.MaxAttempts ? "failed" : "queued";
            if (task.Lease is { } lease)
            {
                using var retire = new SqliteCommand("""
                    UPDATE relay_leases SET state = 'expired', finished_at = $now, reason = $reason WHERE lease_id = $lease;
                    """, transaction.Connection, transaction);
                retire.Parameters.AddWithValue("$now", now.UtcTicks);
                retire.Parameters.AddWithValue("$reason", deadlineReached ? "deadline" : "lease-expired");
                retire.Parameters.AddWithValue("$lease", lease.LeaseId);
                retire.ExecuteNonQuery();
                EventJournal.Append(transaction, "TaskLeaseExpired", now, new { lease.LeaseId, willRetry = state == "queued" },
                    taskId: task.Manifest.TaskId, correlationId: task.Manifest.CorrelationId,
                    machineId: lease.MachineId, agentId: lease.AgentId, attemptId: lease.AttemptId);
            }

            using (var transition = new SqliteCommand("""
                UPDATE relay_tasks SET state = $state WHERE task_id = $task;
                """, transaction.Connection, transaction))
            {
                transition.Parameters.AddWithValue("$state", state);
                transition.Parameters.AddWithValue("$task", task.Manifest.TaskId);
                transition.ExecuteNonQuery();
            }

            const string reason = "lease-expired";
            if (deadlineReached)
            {
                EventJournal.Append(transaction, "TaskExpired", now, new { deadline = deadline.UtcDateTime },
                    taskId: task.Manifest.TaskId, correlationId: task.Manifest.CorrelationId);
            }
            else if (state == "failed")
            {
                EventJournal.Append(transaction, "TaskPoisoned", now, new { attempts = task.AttemptCount, lastReason = reason },
                    taskId: task.Manifest.TaskId, correlationId: task.Manifest.CorrelationId);
            }
            else
            {
                EventJournal.Append(transaction, "TaskRequeued", now, new { reason },
                    taskId: task.Manifest.TaskId, correlationId: task.Manifest.CorrelationId);
            }
        }
    }

    private static List<DueTask> FindDue(SqliteTransaction transaction, DateTimeOffset now)
    {
        using var command = new SqliteCommand("""
            SELECT t.manifest_json, t.attempt_count, l.lease_id, l.attempt_id, w.machine_id, w.agent_id
            FROM relay_tasks AS t
            LEFT JOIN relay_leases AS l ON l.task_id = t.task_id AND l.finished_at IS NULL
            LEFT JOIN relay_workers AS w ON w.worker_id = l.worker_id
            WHERE t.state IN ('queued', 'leased', 'running', 'blocked', 'awaiting-approval')
                AND (json_extract(t.manifest_json, '$.deadline') <= $timestamp OR l.expires_at <= $ticks)
            ORDER BY t.created_at, t.task_id;
            """, transaction.Connection, transaction);
        command.Parameters.AddWithValue("$timestamp", now.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$ticks", now.UtcTicks);
        using var reader = command.ExecuteReader();
        var tasks = new List<DueTask>();
        while (reader.Read())
        {
            var lease = reader.IsDBNull(2)
                ? null
                : new DueLease(reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5));
            tasks.Add(new DueTask(ReadManifest(reader.GetString(0)), reader.GetInt32(1), lease));
        }

        return tasks;
    }

    private static DateTimeOffset InitialExpiry(DateTimeOffset now, DateTimeOffset deadline, TimeSpan lifetime) =>
        now.AddTicks(Math.Min(deadline.UtcTicks - now.UtcTicks, lifetime.Ticks));

    private static DateTimeOffset ReadDeadline(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    private static TaskManifest ReadManifest(string json) =>
        JsonSerializer.Deserialize<TaskManifest>(json, TaskStore.WireJson)
        ?? throw new InvalidOperationException("The stored task manifest is missing.");

    private sealed record Candidate(TaskManifest Manifest, int AttemptCount, DateTime CreatedAt);
    private sealed record DueTask(TaskManifest Manifest, int AttemptCount, DueLease? Lease);
    private sealed record RenewedLease(string TaskId, string AttemptId, string? CorrelationId, LeaseRenewal Response);
    private sealed record DueLease(string LeaseId, string AttemptId, string MachineId, string AgentId);
}

internal sealed record LeaseMutation<T>(T? Body, string? ErrorCode) where T : class;
