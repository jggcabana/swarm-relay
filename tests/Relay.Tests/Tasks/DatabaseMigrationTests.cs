using Microsoft.Data.Sqlite;
using Relay.Controller.Persistence;

public sealed class DatabaseMigrationTests
{
    [Fact]
    public void Upgrade_preserves_existing_data_and_initializes_one_stable_stream()
    {
        using var database = new LegacyDatabase();
        database.Execute("CREATE TABLE legacy_note (note TEXT); INSERT INTO legacy_note VALUES ('synthetic');");

        RelayDatabase.Upgrade(database.ConnectionString);

        var streamId = Assert.IsType<string>(database.Query("SELECT stream_id FROM relay_stream;"));
        Assert.NotEmpty(streamId);
        Assert.Equal(6L, database.Query("PRAGMA user_version;"));
        Assert.Equal(0L, database.Query("SELECT last_sequence FROM relay_stream;"));
        Assert.Equal("synthetic", database.Query("SELECT note FROM legacy_note;"));

        RelayDatabase.Upgrade(database.ConnectionString);
        Assert.Equal(streamId, database.Query("SELECT stream_id FROM relay_stream;"));
    }

    [Fact]
    public void Upgrade_rolls_back_schema_when_a_later_statement_fails()
    {
        using var database = new LegacyDatabase();
        database.Execute("CREATE TABLE relay_events (note TEXT); INSERT INTO relay_events VALUES ('synthetic');");

        Assert.Throws<SqliteException>(() => RelayDatabase.Upgrade(database.ConnectionString));

        Assert.Equal(1L, database.Query("PRAGMA user_version;"));
        Assert.Equal(0L, database.Query("SELECT count(*) FROM sqlite_schema WHERE name = 'relay_tasks';"));
        Assert.Equal("synthetic", database.Query("SELECT note FROM relay_events;"));
    }

    [Fact]
    public void Upgrade_refuses_a_newer_version()
    {
        using var database = new LegacyDatabase();
        database.Execute("PRAGMA user_version = 7;");

        Assert.Throws<InvalidOperationException>(() => RelayDatabase.Upgrade(database.ConnectionString));

        Assert.Equal(7L, database.Query("PRAGMA user_version;"));
    }

    [Fact]
    public void Version_two_upgrade_keeps_tasks_events_and_sequence()
    {
        using var database = new LegacyDatabase();
        RelayDatabase.Upgrade(database.ConnectionString);
        database.Execute("""
            DROP TABLE relay_message_recipients;
            DROP TABLE relay_messages;
            DROP TABLE relay_worker_capacity;
            DROP TABLE relay_leases;
            DROP TABLE relay_workers;
            DROP TABLE relay_machines;
            PRAGMA user_version = 2;
            INSERT INTO relay_tasks VALUES ('synthetic-task', '{}', 'queued', 0, '2026-11-27T00:00:00Z');
            INSERT INTO relay_events VALUES (1, 'synthetic-event', '{}');
            UPDATE relay_stream SET last_sequence = 1;
            """);
        var streamId = database.Query("SELECT stream_id FROM relay_stream;");

        RelayDatabase.Upgrade(database.ConnectionString);

        Assert.Equal(6L, database.Query("PRAGMA user_version;"));
        Assert.Equal("synthetic-task", database.Query("SELECT task_id FROM relay_tasks;"));
        Assert.Equal("synthetic-event", database.Query("SELECT event_id FROM relay_events;"));
        Assert.Equal(1L, database.Query("SELECT last_sequence FROM relay_stream;"));
        Assert.Equal(streamId, database.Query("SELECT stream_id FROM relay_stream;"));
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_workers;"));
    }

    [Fact]
    public void Version_three_upgrade_keeps_tasks_workers_events_and_sequence()
    {
        using var database = new LegacyDatabase();
        RelayDatabase.Upgrade(database.ConnectionString);
        database.Execute("""
            DROP TABLE relay_message_recipients;
            DROP TABLE relay_messages;
            DROP TABLE relay_worker_capacity;
            DROP TABLE relay_leases;
            PRAGMA user_version = 3;
            INSERT INTO relay_tasks VALUES ('synthetic-task', '{}', 'queued', 0, '2026-11-27T00:00:00Z');
            INSERT INTO relay_events VALUES (1, 'synthetic-event', '{}');
            UPDATE relay_stream SET last_sequence = 1;
            INSERT INTO relay_machines VALUES ('synthetic-machine');
            INSERT INTO relay_workers VALUES (
                'synthetic-worker', 'synthetic-machine', 'synthetic-agent', 'builder', 'fixture',
                '[]', 'online', zeroblob(32), 1, 0);
            """);
        var streamId = database.Query("SELECT stream_id FROM relay_stream;");

        RelayDatabase.Upgrade(database.ConnectionString);

        Assert.Equal(6L, database.Query("PRAGMA user_version;"));
        Assert.Equal("synthetic-task", database.Query("SELECT task_id FROM relay_tasks;"));
        Assert.Equal("synthetic-worker", database.Query("SELECT worker_id FROM relay_workers;"));
        Assert.Equal("synthetic-event", database.Query("SELECT event_id FROM relay_events;"));
        Assert.Equal(1L, database.Query("SELECT last_sequence FROM relay_stream;"));
        Assert.Equal(streamId, database.Query("SELECT stream_id FROM relay_stream;"));
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_leases;"));
    }

    [Fact]
    public void Version_four_upgrade_preserves_live_leases_and_defaults_existing_capacity()
    {
        using var database = new LegacyDatabase();
        RelayDatabase.Upgrade(database.ConnectionString);
        database.Execute("""
            DROP TABLE relay_message_recipients;
            DROP TABLE relay_messages;
            DROP TABLE relay_worker_capacity;
            DROP INDEX relay_live_worker_leases;
            CREATE UNIQUE INDEX relay_live_worker_lease ON relay_leases (worker_id) WHERE finished_at IS NULL;
            PRAGMA user_version = 4;
            INSERT INTO relay_machines VALUES ('synthetic-machine');
            INSERT INTO relay_workers VALUES ('synthetic-worker', 'synthetic-machine', 'synthetic-agent',
                'builder', 'synthetic', '[]', 'online', zeroblob(32), 100, 0);
            INSERT INTO relay_tasks VALUES ('synthetic-task', '{}', 'leased', 1, '2026-11-27T00:00:00Z');
            INSERT INTO relay_leases (lease_id, attempt_id, task_id, worker_id, fencing_token, acquired_at, expires_at, state)
                VALUES ('synthetic-lease', 'synthetic-attempt', 'synthetic-task', 'synthetic-worker', 1, 0, 10, 'leased');
            """);
        var stream = database.Query("SELECT stream_id FROM relay_stream;");
        RelayDatabase.Upgrade(database.ConnectionString);
        RelayDatabase.Upgrade(database.ConnectionString);
        Assert.Equal(6L, database.Query("PRAGMA user_version;"));
        Assert.Equal(stream, database.Query("SELECT stream_id FROM relay_stream;"));
        Assert.Equal(1L, database.Query("SELECT lease_capacity FROM relay_worker_capacity;"));
        Assert.Equal("synthetic-lease", database.Query("SELECT lease_id FROM relay_leases WHERE finished_at IS NULL;"));
        Assert.Equal(1L, database.Query("SELECT fencing_token FROM relay_leases;"));
        Assert.Equal(0L, database.Query("SELECT count(*) FROM sqlite_schema WHERE name = 'relay_live_worker_lease';"));
        Assert.Equal(1L, database.Query("SELECT count(*) FROM sqlite_schema WHERE name = 'relay_live_task_lease';"));
    }

    [Fact]
    public void Version_five_upgrade_keeps_stream_and_tasks_and_adds_empty_inbox_once()
    {
        using var database = new LegacyDatabase();
        RelayDatabase.Upgrade(database.ConnectionString);
        database.Execute("""
            DROP TABLE relay_message_recipients;
            DROP TABLE relay_messages;
            PRAGMA user_version = 5;
            INSERT INTO relay_tasks VALUES ('synthetic-task', '{}', 'queued', 0, '2026-11-27T00:00:00Z');
            INSERT INTO relay_events VALUES (1, 'synthetic-event', '{}');
            UPDATE relay_stream SET last_sequence = 1;
            """);
        var stream = database.Query("SELECT stream_id FROM relay_stream;");
        RelayDatabase.Upgrade(database.ConnectionString);
        RelayDatabase.Upgrade(database.ConnectionString);
        Assert.Equal(6L, database.Query("PRAGMA user_version;"));
        Assert.Equal(stream, database.Query("SELECT stream_id FROM relay_stream;"));
        Assert.Equal(1L, database.Query("SELECT last_sequence FROM relay_stream;"));
        Assert.Equal("synthetic-task", database.Query("SELECT task_id FROM relay_tasks;"));
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_messages;"));
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_message_recipients;"));
    }

    private sealed class LegacyDatabase : IDisposable
    {
        private readonly string path = Path.Combine(AppContext.BaseDirectory, $"relay-v1-{Guid.NewGuid():N}.db");
        public string ConnectionString => new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();

        public LegacyDatabase() => Execute("PRAGMA user_version = 1;");

        public void Execute(string sql) => Query(sql);

        public object? Query(string sql)
        {
            using var connection = new SqliteConnection(ConnectionString);
            connection.Open();
            using var command = new SqliteCommand(sql, connection);
            return command.ExecuteScalar();
        }

        public void Dispose() => File.Delete(path);
    }
}
