using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Relay.Contracts.Events;
using Relay.Contracts.Tasks;
using Relay.Controller.Persistence;
using Relay.Controller.Workers;
using Relay.Contracts.Workers;

namespace Relay.Controller.Events;

public sealed class EventReader(RelayDatabase database, TimeProvider clock, IConfiguration configuration)
{
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    public EventPage Read(long after, int limit)
    {
        if (after is < 0 or > EventValidation.MaxSequence || limit is < 1 or > 1000)
            throw new ArgumentOutOfRangeException(nameof(after));
        using var connection = database.OpenReady();
        using var transaction = connection.BeginTransaction(deferred: true);
        var (stream, watermark) = Watermark(transaction);
        var events = ReadEvents(transaction, stream, after, watermark, limit);
        transaction.Commit();
        return new(stream, events, events.Length == 0 ? after : events[^1].GetProperty("sequence").GetInt64());
    }

    // Materialize under one read watermark before HTTP writes begin. Failure cannot
    // leave a successful partial export, and credentials never enter this query.
    public string Export()
    {
        using var connection = database.OpenReady();
        using var transaction = connection.BeginTransaction(deferred: true);
        var (stream, watermark) = Watermark(transaction);
        var events = ReadEvents(transaction, stream, 0, watermark, long.MaxValue);
        transaction.Commit();
        return string.Concat(events.Select(item => JsonSerializer.Serialize(item, Wire) + "\n"));
    }

    public RelaySnapshot Snapshot()
    {
        using var connection = database.OpenReady();
        using var transaction = connection.BeginTransaction(deferred: true);
        var (stream, watermark) = Watermark(transaction);
        var now = clock.GetUtcNow();
        var tasks = new List<TaskView>();
        using (var command = new SqliteCommand("""
            SELECT manifest_json, state, attempt_count, created_at FROM relay_tasks ORDER BY task_id;
            """, connection, transaction))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
            {
                var manifest = JsonSerializer.Deserialize<TaskManifest>(reader.GetString(0), Wire)
                    ?? throw new InvalidOperationException("Missing task manifest.");
                tasks.Add(TaskView.FromManifest(manifest, reader.GetString(1), reader.GetInt32(2),
                    DateTime.Parse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
            }
        var workers = new List<SnapshotWorker>();
        var configuredOffline = configuration["Relay:WorkerOfflineAfterSeconds"];
        var offlineSeconds = 120;
        if (configuredOffline is not null
            && (!int.TryParse(configuredOffline, NumberStyles.None, CultureInfo.InvariantCulture, out offlineSeconds) || offlineSeconds <= 0))
            throw new InvalidOperationException("Invalid worker freshness configuration.");
        var offlineAfter = TimeSpan.FromSeconds(offlineSeconds);
        var configuredStall = configuration["Relay:WorkerStallAfterSeconds"];
        var stallSeconds = 120;
        if (configuredStall is not null
            && (!int.TryParse(configuredStall, NumberStyles.None, CultureInfo.InvariantCulture, out stallSeconds) || stallSeconds <= 0))
            throw new InvalidOperationException("Invalid worker stall configuration.");
        using (var command = new SqliteCommand("""
            SELECT worker_id, machine_id, agent_id, role, runtime, capabilities_json, state, last_seen_at,
                coalesce((SELECT lease_capacity FROM relay_worker_capacity c WHERE c.worker_id = w.worker_id), 1),
                (SELECT json_extract(event_json, '$.payload.load') FROM relay_events
                 WHERE json_extract(event_json, '$.eventType') = 'HeartbeatReceived'
                   AND json_extract(event_json, '$.machineId') = w.machine_id
                   AND json_extract(event_json, '$.agentId') = w.agent_id
                   AND json_type(event_json, '$.payload.load') = 'object' ORDER BY sequence DESC LIMIT 1),
                EXISTS (SELECT 1 FROM relay_leases l WHERE l.worker_id = w.worker_id
                    AND l.finished_at IS NULL AND l.expires_at > $now)
            FROM relay_workers w ORDER BY worker_id;
            """, connection, transaction))
        {
            command.Parameters.AddWithValue("$now", now.UtcTicks);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var seen = new DateTime(reader.GetInt64(7), DateTimeKind.Utc);
                var state = now.UtcDateTime - seen >= offlineAfter ? "offline" : reader.GetString(6);
                var worker = new WorkerIdentity(reader.GetString(0), reader.GetString(1), reader.GetString(2), [], state);
                var load = reader.IsDBNull(9) ? null : JsonSerializer.Deserialize<WorkerLoad>(reader.GetString(9), Wire);
                var hasLiveLease = reader.GetBoolean(10);
                workers.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    reader.GetString(4), JsonSerializer.Deserialize<string[]>(reader.GetString(5), Wire)!,
                    state, seen)
                {
                    LeaseCapacity = reader.GetInt32(8), Load = load,
                    // Observational heuristics only; neither value grants dispatch authority.
                    Active = state == "online" && hasLiveLease
                        && WorkerState.Progress(transaction, worker, now, TimeSpan.FromSeconds(stallSeconds)) == "active",
                    IdleWithWork = hasLiveLease && load?.ActiveSubagents == 0
                });
            }
        }
        transaction.Commit();
        return new(stream, watermark, now.UtcDateTime, tasks.ToArray(), workers.ToArray());
    }

    private static (string Stream, long Watermark) Watermark(SqliteTransaction transaction)
    {
        using var command = new SqliteCommand("SELECT stream_id, last_sequence FROM relay_stream WHERE singleton = 1;",
            transaction.Connection, transaction);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new InvalidOperationException("Missing event stream.");
        return (reader.GetString(0), reader.GetInt64(1));
    }

    private static JsonElement[] ReadEvents(SqliteTransaction transaction, string stream, long after, long watermark, long limit)
    {
        using var command = new SqliteCommand("""
            SELECT sequence, event_id, event_json FROM relay_events
            WHERE sequence > $after AND sequence <= $watermark ORDER BY sequence LIMIT $limit;
            """, transaction.Connection, transaction);
        command.Parameters.AddWithValue("$after", after);
        command.Parameters.AddWithValue("$watermark", watermark);
        command.Parameters.AddWithValue("$limit", limit);
        using var reader = command.ExecuteReader();
        var events = new List<JsonElement>();
        var expected = after;
        while (reader.Read())
        {
            using var document = JsonDocument.Parse(reader.GetString(2));
            var item = document.RootElement;
            var outcome = EventValidation.Classify(item);
            if (outcome is not ("accept" or "skip-unknown-event")
                || reader.GetInt64(0) != ++expected
                || item.GetProperty("sequence").GetInt64() != expected
                || item.GetProperty("streamId").GetString() != stream
                || item.GetProperty("eventId").GetString() != reader.GetString(1))
                throw new InvalidOperationException("Unreadable event stream; a compatible reader is required.");
            events.Add(item.Clone());
        }
        if (expected < watermark && events.Count < limit)
            throw new InvalidOperationException("The event stream has a gap.");
        return events.ToArray();
    }
}
