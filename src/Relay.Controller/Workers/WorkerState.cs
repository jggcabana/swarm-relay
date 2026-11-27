using System.Text.Json;
using Microsoft.Data.Sqlite;
using Relay.Contracts.Workers;
using Relay.Controller.Events;

namespace Relay.Controller.Workers;

// Control and exhaustion are independent durable facts in the journal. The worker
// row retains the acquisition gate; offline is derived without losing those facts.
internal static class WorkerState
{
    internal static string Effective(WorkerIdentity worker, DateTimeOffset now, TimeSpan freshness) =>
        now.UtcTicks - worker.LastSeenTicks >= freshness.Ticks ? "offline" : worker.State;

    internal static JsonElement? Latest(SqliteTransaction transaction, WorkerIdentity worker, string type)
    {
        using var command = new SqliteCommand("""
            SELECT event_json FROM relay_events
            WHERE json_extract(event_json, '$.eventType') = $type
              AND json_extract(event_json, '$.machineId') = $machine
              AND json_extract(event_json, '$.agentId') = $agent
            ORDER BY sequence DESC LIMIT 1;
            """, transaction.Connection, transaction);
        command.Parameters.AddWithValue("$type", type);
        command.Parameters.AddWithValue("$machine", worker.MachineId);
        command.Parameters.AddWithValue("$agent", worker.AgentId);
        if (command.ExecuteScalar() is not string json) return null;
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    internal static string Gate(SqliteTransaction transaction, WorkerIdentity worker, bool? exhausted = null, string? action = null)
    {
        var control = action ?? Latest(transaction, worker, "ControlIssued")?.GetProperty("payload").GetProperty("action").GetString();
        // Retain pre-REL-006 operator state when no attributed control exists yet.
        if (control == "pause" || control is null && worker.State == "paused") return "paused";
        if (control == "drain" || control is null && worker.State == "draining") return "draining";
        var unavailable = exhausted ?? Exhausted(transaction, worker);
        return unavailable ? "exhausted" : "online";
    }

    internal static bool Exhausted(SqliteTransaction transaction, WorkerIdentity worker)
    {
        var beat = Latest(transaction, worker, "HeartbeatReceived");
        return beat is { } value && value.GetProperty("payload").TryGetProperty("exhausted", out var exhausted)
            ? exhausted.GetBoolean() : worker.State == "exhausted";
    }

    internal static void SaveGate(SqliteTransaction transaction, WorkerIdentity worker, string state)
    {
        using var update = new SqliteCommand("UPDATE relay_workers SET state = $state WHERE worker_id = $worker;",
            transaction.Connection, transaction);
        update.Parameters.AddWithValue("$state", state);
        update.Parameters.AddWithValue("$worker", worker.WorkerId);
        update.ExecuteNonQuery();
    }

    internal static void JournalChange(SqliteTransaction transaction, WorkerIdentity worker, string state, DateTimeOffset now)
    {
        var previous = Latest(transaction, worker, "WorkerStateChanged")?.GetProperty("payload").GetProperty("state").GetString()
            ?? worker.State;
        if (previous != state)
            EventJournal.Append(transaction, "WorkerStateChanged", now, new { state },
                machineId: worker.MachineId, agentId: worker.AgentId);
    }

    internal static WorkerUsage Usage(SqliteTransaction transaction, WorkerIdentity worker, DateTimeOffset now, TimeSpan freshness)
    {
        var latest = Latest(transaction, worker, "UsageReported");
        if (latest is null) return new("missing", "unknown", null, null, null, null);
        var payload = latest.Value.GetProperty("payload");
        var end = payload.GetProperty("intervalEnd").GetDateTime();
        var source = payload.GetProperty("source").GetString()!;
        if (now.UtcDateTime - end >= freshness) return new("stale", "unknown", end, null, null, null);
        return new(source == "unknown" ? "unknown" : "fresh", source, end,
            Number("inputTokens"), Number("outputTokens"),
            payload.TryGetProperty("windowPercent", out var percent) && percent.ValueKind == JsonValueKind.Number ? percent.GetDouble() : null);

        long? Number(string name) => payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt64() : null;
    }

    internal static string Progress(SqliteTransaction transaction, WorkerIdentity worker, DateTimeOffset now, TimeSpan freshness)
    {
        using var command = new SqliteCommand("""
            SELECT l.acquired_at, (
              SELECT json_extract(e.event_json, '$.timestamp') FROM relay_events e
              WHERE json_extract(e.event_json, '$.eventType') = 'TaskProgressReported'
                AND json_extract(e.event_json, '$.attemptId') = l.attempt_id
              ORDER BY sequence DESC LIMIT 1)
            FROM relay_leases l WHERE l.worker_id = $worker AND l.finished_at IS NULL AND l.expires_at > $now;
            """, transaction.Connection, transaction);
        command.Parameters.AddWithValue("$worker", worker.WorkerId);
        command.Parameters.AddWithValue("$now", now.UtcTicks);
        using var reader = command.ExecuteReader();
        var any = false;
        while (reader.Read())
        {
            any = true;
            var last = reader.IsDBNull(1) ? new DateTimeOffset(reader.GetInt64(0), TimeSpan.Zero)
                : DateTimeOffset.Parse(reader.GetString(1), System.Globalization.CultureInfo.InvariantCulture);
            if (now - last < freshness) return "active";
        }
        return any ? "stalled" : "idle";
    }
}
