using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Relay.Contracts;
using Relay.Contracts.Events;
using Relay.Contracts.Messages;
using Relay.Controller.Events;
using Relay.Controller.Persistence;
using Relay.Controller.Security;
using Relay.Controller.Tasks;
using Relay.Controller.Workers;

namespace Relay.Controller.Messages;

internal static class MessageEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        AllowDuplicateProperties = false
    };

    internal static void MapMessageEndpoints(this WebApplication app)
    {
        app.MapPost("/messages", async (HttpRequest request, MessageStore store) =>
        {
            // Bound the complete raw body before parsing, including JSON syntax and whitespace.
            var bytes = new byte[2049];
            var length = 0;
            while (length < bytes.Length)
            {
                var read = await request.Body.ReadAsync(bytes.AsMemory(length), request.HttpContext.RequestAborted);
                if (read == 0) break;
                length += read;
            }
            return store.Run(request, false, (transaction, actor) =>
            {
                if (length > 2048) return Error(413, "message-too-large");
                if (!request.HasJsonContentType()) return Error(400, "invalid-request");
                MessageRequest? message;
                try
                {
                    using var document = JsonDocument.Parse(bytes.AsMemory(0, length));
                    var error = FleetValidation.Message(document.RootElement);
                    if (error is not null) return Error(400, error);
                    message = document.RootElement.Deserialize<MessageRequest>(Json);
                }
                catch (JsonException) { return Error(400, "invalid-request"); }
                if (message is null || request.Headers["Idempotency-Key"].Count != 1
                    || string.IsNullOrWhiteSpace(request.Headers["Idempotency-Key"])) return Error(400, "invalid-request");
                return store.Send(transaction, actor, request, message);
            });
        });
        app.MapGet("/messages/inbox", (HttpRequest request, MessageStore store) =>
            store.Run(request, true, (transaction, actor) =>
            {
                if (!Number(request, "after", 0, EventValidation.MaxSequence, out var after)
                    || !Number(request, "limit", 100, 1000, out var limit) || limit < 1) return Error(400, "invalid-request");
                return store.Inbox(transaction, actor, after, (int)limit);
            }));
        app.MapPost("/messages/{id}/ack", (string id, HttpRequest request, MessageStore store) =>
            store.Run(request, true, (transaction, actor) => store.Acknowledge(transaction, actor, id)));
    }

    private static bool Number(HttpRequest request, string name, long fallback, long max, out long value)
    {
        value = fallback;
        return !request.Query.TryGetValue(name, out var values)
            || values.Count == 1 && long.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out value)
                && value >= 0 && value <= max;
    }

    internal static IResult Error(int status, string code) => Results.Json(new { code, message = "Check message credentials, fields and recipient." }, statusCode: status);
}

internal sealed record MessageActor(string SenderId, string MachineId, string AgentId);

internal sealed class MessageStore(RelayDatabase database, OperatorCredentials operators, IConfiguration configuration, TimeProvider clock)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal IResult Run(HttpRequest request, bool recipientOnly, Func<SqliteTransaction, MessageActor, IResult> action)
    {
        try
        {
            using var connection = database.OpenReady();
            using var transaction = connection.BeginTransaction(deferred: false);
            MessageActor actor;
            if (operators.Authenticate(request) is not null) actor = new("commander", "commander", "commander");
            else
            {
                var identity = WorkerStore.Authenticate(connection, transaction, BearerCredentials.Read(request) ?? "", null, clock.GetUtcNow()).Identity;
                if (identity is null)
                {
                    request.HttpContext.Response.Headers.WWWAuthenticate = "Bearer";
                    return MessageEndpoints.Error(401, "unauthorized");
                }
                if (recipientOnly)
                {
                    using var role = new SqliteCommand("SELECT role FROM relay_workers WHERE worker_id = $id;", connection, transaction);
                    role.Parameters.AddWithValue("$id", identity.WorkerId);
                    if (role.ExecuteScalar() as string != "controller") return MessageEndpoints.Error(403, "message-not-addressed");
                }
                actor = new(identity.WorkerId, identity.MachineId, identity.AgentId);
            }
            var result = action(transaction, actor);
            transaction.Commit();
            return result;
        }
        catch (Exception error) when (error is SqliteException or InvalidOperationException or ArgumentException)
        {
            return MessageEndpoints.Error(503, "not-ready");
        }
    }

    internal IResult Send(SqliteTransaction transaction, MessageActor actor, HttpRequest request, MessageRequest message)
    {
        string?[] fields = [message.Type, message.RecipientType, message.RecipientId, message.Summary, message.TaskId, message.BoardRef];
        if (operators.ContainsCredential(request, fields)) return MessageEndpoints.Error(400, "invalid-request");
        var retry = new IdempotentRequest(actor.SenderId, "message-send", request.Headers["Idempotency-Key"].ToString(), JsonSerializer.Serialize(message, Json));
        var replay = retry.Replay(transaction);
        if (replay is not null) return Results.Content(replay.Body, "application/json", statusCode: replay.Status);
        var machines = configuration.GetSection(BearerCredentials.WorkerEnrollmentsPath).GetChildren()
            .Select(entry => entry["MachineId"]).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        if (message.RecipientType == "machine" && !machines.Contains(message.RecipientId, StringComparer.Ordinal))
            return MessageEndpoints.Error(400, "invalid-message-target");
        var now = clock.GetUtcNow();
        var id = Guid.NewGuid().ToString("N");
        EventJournal.Append(transaction, "AgentMessageSent", now,
            new AgentMessagePayload(message.RecipientType, message.RecipientId, message.Summary, id, actor.SenderId,
                message.Type, message.TaskId, message.BoardRef, actor.MachineId), machineId: actor.MachineId, agentId: actor.AgentId);
        using var sequence = new SqliteCommand("SELECT last_sequence FROM relay_stream;", transaction.Connection, transaction);
        var record = new FleetMessage(id, (long)sequence.ExecuteScalar()!, actor.SenderId, now.UtcDateTime,
            message.Type, message.RecipientType, message.RecipientId, message.Summary, message.TaskId, message.BoardRef, actor.MachineId);
        var json = JsonSerializer.Serialize(record, Json);
        using var insert = new SqliteCommand("INSERT INTO relay_messages VALUES ($id, $sequence, $json);", transaction.Connection, transaction);
        insert.Parameters.AddWithValue("$id", id);
        insert.Parameters.AddWithValue("$sequence", record.Sequence);
        insert.Parameters.AddWithValue("$json", json);
        insert.ExecuteNonQuery();
        var audience = message.RecipientType == "broadcast" ? machines.Append("commander") : [message.RecipientId];
        foreach (var recipient in audience)
        {
            using var target = new SqliteCommand("INSERT INTO relay_message_recipients (message_id, recipient_id) VALUES ($id, $recipient);", transaction.Connection, transaction);
            target.Parameters.AddWithValue("$id", id);
            target.Parameters.AddWithValue("$recipient", recipient);
            target.ExecuteNonQuery();
        }
        retry.Record(transaction, new StoredResponse(201, json));
        return Results.Content(json, "application/json", statusCode: 201);
    }

    internal IResult Inbox(SqliteTransaction transaction, MessageActor actor, long after, int limit)
    {
        using var stream = new SqliteCommand("SELECT stream_id FROM relay_stream;", transaction.Connection, transaction);
        var streamId = (string)stream.ExecuteScalar()!;
        using var query = new SqliteCommand("""
            SELECT m.message_json FROM relay_messages m JOIN relay_message_recipients r ON r.message_id = m.message_id
            WHERE r.recipient_id = $recipient AND m.sequence > $after ORDER BY m.sequence LIMIT $limit;
            """, transaction.Connection, transaction);
        query.Parameters.AddWithValue("$recipient", actor.MachineId);
        query.Parameters.AddWithValue("$after", after);
        query.Parameters.AddWithValue("$limit", limit);
        using var reader = query.ExecuteReader();
        var messages = new List<FleetMessage>();
        while (reader.Read()) messages.Add(JsonSerializer.Deserialize<FleetMessage>(reader.GetString(0), Json)!);
        return Results.Json(new MessageInbox(streamId, messages.ToArray(), messages.Count == 0 ? after : messages[^1].Sequence));
    }

    internal IResult Acknowledge(SqliteTransaction transaction, MessageActor actor, string id)
    {
        using var exists = new SqliteCommand("SELECT 1 FROM relay_messages WHERE message_id = $id;", transaction.Connection, transaction);
        exists.Parameters.AddWithValue("$id", id);
        if (exists.ExecuteScalar() is null) return MessageEndpoints.Error(404, "not-found");
        using var query = new SqliteCommand("SELECT ack_json FROM relay_message_recipients WHERE message_id = $id AND recipient_id = $recipient;", transaction.Connection, transaction);
        query.Parameters.AddWithValue("$id", id);
        query.Parameters.AddWithValue("$recipient", actor.MachineId);
        using (var reader = query.ExecuteReader())
        {
            if (!reader.Read()) return MessageEndpoints.Error(403, "message-not-addressed");
            if (!reader.IsDBNull(0)) return Results.Content(reader.GetString(0), "application/json");
        }
        var now = clock.GetUtcNow();
        var ack = JsonSerializer.Serialize(new MessageAcknowledgement(id, actor.MachineId, now.UtcDateTime), Json);
        using var update = new SqliteCommand("UPDATE relay_message_recipients SET ack_json = $json WHERE message_id = $id AND recipient_id = $recipient;", transaction.Connection, transaction);
        update.Parameters.AddWithValue("$id", id);
        update.Parameters.AddWithValue("$recipient", actor.MachineId);
        update.Parameters.AddWithValue("$json", ack);
        update.ExecuteNonQuery();
        EventJournal.Append(transaction, "MessageAcknowledged", now, new MessageAcknowledgedPayload(id, actor.MachineId),
            machineId: actor.MachineId, agentId: actor.AgentId);
        return Results.Content(ack, "application/json");
    }
}
