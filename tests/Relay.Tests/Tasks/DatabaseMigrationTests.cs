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
        Assert.Equal(2L, database.Query("PRAGMA user_version;"));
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
        database.Execute("PRAGMA user_version = 3;");

        Assert.Throws<InvalidOperationException>(() => RelayDatabase.Upgrade(database.ConnectionString));

        Assert.Equal(3L, database.Query("PRAGMA user_version;"));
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
