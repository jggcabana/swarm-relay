using Microsoft.Data.Sqlite;

namespace Relay.Controller.Persistence;

public sealed class RelayDatabase(IConfiguration configuration)
{
    public const string DefaultConnectionString = "Data Source=relay.db";
    private const long CurrentVersion = 6;
    private string ConnectionString => configuration.GetConnectionString("Relay") ?? DefaultConnectionString;

    public static SqliteConnection OpenExisting(string connectionString)
    {
        var options = new SqliteConnectionStringBuilder(connectionString)
        {
            Mode = SqliteOpenMode.ReadWrite,
            ForeignKeys = true
        };
        if (string.IsNullOrWhiteSpace(options.DataSource)
            || options.DataSource == ":memory:"
            || options.DataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Relay requires a file-backed database.");
        }

        var connection = new SqliteConnection(options.ConnectionString);
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public SqliteConnection OpenReady()
    {
        var connection = OpenExisting(ConnectionString);
        try
        {
            EnsureCurrentSchema(connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public static void Upgrade(string connectionString)
    {
        var options = new SqliteConnectionStringBuilder(connectionString);
        if (options.Mode is not (SqliteOpenMode.ReadWrite or SqliteOpenMode.ReadWriteCreate))
        {
            throw new InvalidOperationException("Migration requires a writable database.");
        }

        using var connection = OpenExisting(connectionString);
        using var transaction = connection.BeginTransaction(deferred: false);
        var version = ReadVersion(connection, transaction);
        if (version == 1)
        {
            ApplyVersion2(connection, transaction);
            version = 2;
        }

        if (version == 2)
        {
            ApplyVersion3(connection, transaction);
            version = 3;
        }

        if (version == 3)
        {
            ApplyVersion4(connection, transaction);
            version = 4;
        }

        if (version == 4)
        {
            ApplyVersion5(connection, transaction);
            version = 5;
        }
        if (version == 5) ApplyVersion6(connection, transaction);

        EnsureCurrentSchema(connection, transaction);
        EnsureEventIndexes(connection, transaction);
        transaction.Commit();
    }

    public static void CreateSchema(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction(deferred: false);
        ApplyVersion2(connection, transaction);
        ApplyVersion3(connection, transaction);
        ApplyVersion4(connection, transaction);
        ApplyVersion5(connection, transaction);
        ApplyVersion6(connection, transaction);
        EnsureCurrentSchema(connection, transaction);
        EnsureEventIndexes(connection, transaction);
        transaction.Commit();
    }

    // Optional derived indexes preserve schema-v4 compatibility. Existing databases
    // acquire them through the explicit --migrate-db operation, never on reads.
    private static void EnsureEventIndexes(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = new SqliteCommand("""
            CREATE INDEX IF NOT EXISTS relay_events_worker_type ON relay_events (
                json_extract(event_json, '$.eventType'),
                json_extract(event_json, '$.machineId'),
                json_extract(event_json, '$.agentId'), sequence DESC);
            CREATE INDEX IF NOT EXISTS relay_events_attempt_type ON relay_events (
                json_extract(event_json, '$.eventType'),
                json_extract(event_json, '$.attemptId'), sequence DESC);
            """, connection, transaction);
        command.ExecuteNonQuery();
    }

    private static long ReadVersion(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = new SqliteCommand("PRAGMA user_version;", connection, transaction);
        return (long)command.ExecuteScalar()!;
    }

    private static void ApplyVersion2(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = new SqliteCommand("""
            CREATE TABLE relay_tasks (
                task_id TEXT PRIMARY KEY NOT NULL,
                manifest_json TEXT NOT NULL CHECK (json_valid(manifest_json)),
                state TEXT NOT NULL,
                attempt_count INTEGER NOT NULL CHECK (attempt_count >= 0),
                created_at TEXT NOT NULL
            );

            CREATE TABLE relay_task_dependencies (
                task_id TEXT NOT NULL REFERENCES relay_tasks(task_id),
                dependency_id TEXT NOT NULL REFERENCES relay_tasks(task_id),
                PRIMARY KEY (task_id, dependency_id),
                CHECK (task_id <> dependency_id)
            );

            CREATE TABLE relay_idempotency (
                principal_id TEXT NOT NULL,
                operation TEXT NOT NULL,
                request_key TEXT NOT NULL,
                request_json TEXT NOT NULL CHECK (json_valid(request_json)),
                response_status INTEGER NOT NULL,
                response_json TEXT NOT NULL CHECK (json_valid(response_json)),
                PRIMARY KEY (principal_id, operation, request_key)
            );

            CREATE TABLE relay_stream (
                singleton INTEGER PRIMARY KEY CHECK (singleton = 1),
                stream_id TEXT NOT NULL UNIQUE,
                last_sequence INTEGER NOT NULL CHECK (last_sequence BETWEEN 0 AND 9007199254740991)
            );

            CREATE TABLE relay_events (
                sequence INTEGER PRIMARY KEY CHECK (sequence BETWEEN 1 AND 9007199254740991),
                event_id TEXT NOT NULL UNIQUE,
                event_json TEXT NOT NULL CHECK (json_valid(event_json))
            );

            INSERT INTO relay_stream (singleton, stream_id, last_sequence)
            VALUES (1, $streamId, 0);

            PRAGMA user_version = 2;
            """, connection, transaction);
        command.Parameters.AddWithValue("$streamId", Guid.NewGuid().ToString("N"));
        command.ExecuteNonQuery();
    }

    private static void ApplyVersion3(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = new SqliteCommand("""
            CREATE TABLE relay_machines (
                machine_id TEXT PRIMARY KEY NOT NULL
            );

            CREATE TABLE relay_workers (
                worker_id TEXT PRIMARY KEY NOT NULL,
                machine_id TEXT NOT NULL REFERENCES relay_machines(machine_id),
                agent_id TEXT NOT NULL,
                role TEXT NOT NULL,
                runtime TEXT NOT NULL,
                capabilities_json TEXT NOT NULL CHECK (json_valid(capabilities_json)),
                state TEXT NOT NULL,
                token_hash BLOB NOT NULL UNIQUE CHECK (length(token_hash) = 32),
                token_expires_at INTEGER NOT NULL,
                last_seen_at INTEGER NOT NULL,
                UNIQUE (machine_id, agent_id)
            );

            PRAGMA user_version = 3;
            """, connection, transaction);
        command.ExecuteNonQuery();
    }

    private static void ApplyVersion4(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = new SqliteCommand("""
            CREATE TABLE relay_leases (
                lease_id TEXT PRIMARY KEY NOT NULL,
                attempt_id TEXT NOT NULL UNIQUE,
                task_id TEXT NOT NULL REFERENCES relay_tasks(task_id),
                worker_id TEXT NOT NULL REFERENCES relay_workers(worker_id),
                fencing_token INTEGER NOT NULL CHECK (fencing_token > 0),
                acquired_at INTEGER NOT NULL,
                expires_at INTEGER NOT NULL CHECK (expires_at > acquired_at),
                state TEXT NOT NULL,
                finished_at INTEGER,
                outcome TEXT,
                reason TEXT,
                UNIQUE (task_id, fencing_token)
            );

            CREATE UNIQUE INDEX relay_live_task_lease
                ON relay_leases (task_id) WHERE finished_at IS NULL;
            CREATE UNIQUE INDEX relay_live_worker_lease
                ON relay_leases (worker_id) WHERE finished_at IS NULL;
            CREATE INDEX relay_live_lease_expiry
                ON relay_leases (expires_at) WHERE finished_at IS NULL;

            PRAGMA user_version = 4;
            """, connection, transaction);
        command.ExecuteNonQuery();
    }

    private static void ApplyVersion5(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = new SqliteCommand("""
            CREATE TABLE relay_worker_capacity (
                worker_id TEXT PRIMARY KEY NOT NULL REFERENCES relay_workers(worker_id),
                lease_capacity INTEGER NOT NULL CHECK (lease_capacity BETWEEN 1 AND 16)
            );
            INSERT INTO relay_worker_capacity SELECT worker_id, 1 FROM relay_workers;
            DROP INDEX relay_live_worker_lease;
            CREATE INDEX relay_live_worker_leases ON relay_leases (worker_id) WHERE finished_at IS NULL;
            PRAGMA user_version = 5;
            """, connection, transaction);
        command.ExecuteNonQuery();
    }

    private static void ApplyVersion6(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = new SqliteCommand("""
            CREATE TABLE relay_messages (
                message_id TEXT PRIMARY KEY NOT NULL,
                sequence INTEGER NOT NULL UNIQUE REFERENCES relay_events(sequence),
                message_json TEXT NOT NULL CHECK (json_valid(message_json))
            );
            CREATE TABLE relay_message_recipients (
                message_id TEXT NOT NULL REFERENCES relay_messages(message_id),
                recipient_id TEXT NOT NULL,
                ack_json TEXT CHECK (ack_json IS NULL OR json_valid(ack_json)),
                PRIMARY KEY (message_id, recipient_id)
            );
            CREATE INDEX relay_recipient_messages ON relay_message_recipients (recipient_id, message_id);
            PRAGMA user_version = 6;
            """, connection, transaction);
        command.ExecuteNonQuery();
    }

    private static void EnsureCurrentSchema(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        if (ReadVersion(connection, transaction) != CurrentVersion)
        {
            throw new InvalidOperationException("The Relay database schema version is unsupported.");
        }

        using var checkTables = new SqliteCommand("""
            SELECT task_id, manifest_json, state, attempt_count, created_at FROM relay_tasks LIMIT 0;
            SELECT task_id, dependency_id FROM relay_task_dependencies LIMIT 0;
            SELECT principal_id, operation, request_key, request_json, response_status, response_json
                FROM relay_idempotency LIMIT 0;
            SELECT sequence, event_id, event_json FROM relay_events LIMIT 0;
            SELECT machine_id FROM relay_machines LIMIT 0;
            SELECT worker_id, machine_id, agent_id, role, runtime, capabilities_json,
                state, token_hash, token_expires_at, last_seen_at FROM relay_workers LIMIT 0;
            SELECT lease_id, attempt_id, task_id, worker_id, fencing_token, acquired_at, expires_at, state,
                finished_at, outcome, reason FROM relay_leases LIMIT 0;
            SELECT worker_id, lease_capacity FROM relay_worker_capacity LIMIT 0;
            SELECT message_id, sequence, message_json FROM relay_messages LIMIT 0;
            SELECT message_id, recipient_id, ack_json FROM relay_message_recipients LIMIT 0;
            """, connection, transaction);
        checkTables.ExecuteNonQuery();

        using var checkStream = new SqliteCommand("""
            SELECT stream_id FROM relay_stream
            WHERE singleton = 1 AND length(trim(stream_id)) > 0
                AND last_sequence = coalesce((SELECT max(sequence) FROM relay_events), 0);
            """, connection, transaction);
        if (checkStream.ExecuteScalar() is not string)
        {
            throw new InvalidOperationException("The Relay event stream is missing or inconsistent.");
        }
    }
}
