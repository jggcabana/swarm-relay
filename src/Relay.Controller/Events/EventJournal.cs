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

        using var allocate = new SqliteCommand("""
            UPDATE relay_stream
            SET last_sequence = last_sequence + 1
            WHERE singleton = 1
            RETURNING stream_id, last_sequence;
            """, connection, transaction);

        string streamId;
        long sequence;
        using (var reader = allocate.ExecuteReader())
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

        using var insert = new SqliteCommand("""
            INSERT INTO relay_events (sequence, event_id, event_json)
            VALUES ($sequence, $eventId, $eventJson);
            """, connection, transaction);
        insert.Parameters.AddWithValue("$sequence", sequence);
        insert.Parameters.AddWithValue("$eventId", eventId);
        insert.Parameters.AddWithValue("$eventJson", JsonSerializer.Serialize(envelope, WireJson));
        insert.ExecuteNonQuery();
    }
}
