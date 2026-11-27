using System.Text.Json;
using Microsoft.Data.Sqlite;
using Relay.Contracts.Events;

namespace Relay.Controller.Events;

public static class EventJournal
{
    private static readonly JsonSerializerOptions WireJson = new(JsonSerializerDefaults.Web);

    public static void Append<TPayload>(
        SqliteTransaction transaction,
        string eventType,
        DateTimeOffset timestamp,
        TPayload payload,
        string? taskId = null,
        string? correlationId = null,
        string? machineId = null,
        string? agentId = null,
        string? attemptId = null) where TPayload : class
    {
        var connection = transaction.Connection
            ?? throw new InvalidOperationException("Appending an event requires an active transaction.");

        using var next = new SqliteCommand("""
            SELECT stream_id, last_sequence + 1 FROM relay_stream WHERE singleton = 1;
            """, connection, transaction);

        string streamId;
        long sequence;
        using (var reader = next.ExecuteReader())
        {
            if (!reader.Read())
            {
                throw new InvalidOperationException("The Relay event stream is missing.");
            }

            streamId = reader.GetString(0);
            sequence = reader.GetInt64(1);
        }

        var eventId = Guid.NewGuid().ToString("N");
        var envelope = new EventEnvelope<TPayload>(
            1, streamId, eventId, sequence, eventType, timestamp.UtcDateTime, payload,
            taskId, correlationId, machineId, agentId, attemptId);
        var serialized = JsonSerializer.SerializeToElement(envelope, WireJson);
        if (EventValidation.Classify(serialized) != "accept")
            throw new InvalidOperationException("The event does not satisfy the v0.1 producer contract.");

        // Check before consuming a sequence, even if a caller catches a validation
        // failure and continues its transaction. All mutations still share its lock.
        using var allocate = new SqliteCommand("""
            UPDATE relay_stream SET last_sequence = $sequence
            WHERE singleton = 1 AND last_sequence = $sequence - 1;
            """, connection, transaction);
        allocate.Parameters.AddWithValue("$sequence", sequence);
        if (allocate.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("The Relay event sequence changed unexpectedly.");

        using var insert = new SqliteCommand("""
            INSERT INTO relay_events (sequence, event_id, event_json)
            VALUES ($sequence, $eventId, $eventJson);
            """, connection, transaction);
        insert.Parameters.AddWithValue("$sequence", sequence);
        insert.Parameters.AddWithValue("$eventId", eventId);
        insert.Parameters.AddWithValue("$eventJson", serialized.GetRawText());
        insert.ExecuteNonQuery();
    }
}
