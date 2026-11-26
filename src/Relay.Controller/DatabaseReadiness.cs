using Microsoft.Data.Sqlite;

public sealed class DatabaseReadiness(IConfiguration configuration)
{
    // Later migrations raise this version together with their schema changes.
    private const long RequiredSchemaVersion = 1;

    public static void Initialize(string connectionString)
    {
        var options = new SqliteConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(options.DataSource)
            || options.DataSource == ":memory:"
            || options.DataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            || options.Mode != SqliteOpenMode.ReadWriteCreate)
        {
            throw new InvalidOperationException(
                "Initialization requires a file path and ReadWriteCreate mode.");
        }

        var databasePath = Path.GetFullPath(options.DataSource);
        var stagingPath = Path.Combine(Path.GetDirectoryName(databasePath)!, $".relay-init-{Guid.NewGuid():N}.db");

        // Reserve the staging file beside the destination to allow atomic publication.
        using (File.Open(stagingPath, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        try
        {
            options.DataSource = stagingPath;
            options.Pooling = false;
            using (var connection = new SqliteConnection(options.ConnectionString))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = $"PRAGMA user_version = {RequiredSchemaVersion};";
                command.ExecuteNonQuery();
            }

            File.Move(stagingPath, databasePath, overwrite: false);
        }
        finally
        {
            if (File.Exists(stagingPath))
            {
                File.Delete(stagingPath);
            }
        }
    }

    public async Task<bool> IsReadyAsync(CancellationToken cancellationToken)
    {
        var connectionString = configuration.GetConnectionString("Relay") ?? "Data Source=relay.db";
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return false;
        }

        try
        {
            var options = new SqliteConnectionStringBuilder(connectionString)
            {
                Mode = SqliteOpenMode.ReadWrite
            };
            await using var connection = new SqliteConnection(options.ConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version;";
            var version = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
            return version == RequiredSchemaVersion;
        }
        catch (SqliteException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
