using Microsoft.Data.Sqlite;
using Relay.Controller.Tasks;

namespace Relay.Controller.Persistence;

internal sealed record IdempotentRequest(string PrincipalId, string Operation, string Key, string Json)
{
    public StoredResponse? Replay(SqliteTransaction transaction)
    {
        using var command = CreateCommand(transaction, """
            SELECT request_json, response_status, response_json FROM relay_idempotency
            WHERE principal_id = $principal AND operation = $operation AND request_key = $key;
            """);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return string.Equals(reader.GetString(0), Json, StringComparison.Ordinal)
            ? new StoredResponse(reader.GetInt32(1), reader.GetString(2))
            : TaskStore.Error(409, "idempotency-conflict", "Use the original request or a fresh idempotency key.");
    }

    public void Record(SqliteTransaction transaction, StoredResponse response)
    {
        using var command = CreateCommand(transaction, """
            INSERT INTO relay_idempotency
                (principal_id, operation, request_key, request_json, response_status, response_json)
            VALUES ($principal, $operation, $key, $request, $status, $response);
            """);
        command.Parameters.AddWithValue("$request", Json);
        command.Parameters.AddWithValue("$status", response.Status);
        command.Parameters.AddWithValue("$response", response.Body);
        command.ExecuteNonQuery();
    }

    private SqliteCommand CreateCommand(SqliteTransaction transaction, string sql)
    {
        var command = new SqliteCommand(sql, transaction.Connection, transaction);
        command.Parameters.AddWithValue("$principal", PrincipalId);
        command.Parameters.AddWithValue("$operation", Operation);
        command.Parameters.AddWithValue("$key", Key);
        return command;
    }
}
