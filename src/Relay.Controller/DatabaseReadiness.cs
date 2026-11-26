using Microsoft.Data.Sqlite;
using Relay.Controller.Persistence;

public sealed class DatabaseReadiness(RelayDatabase database)
{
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
            using (var connection = RelayDatabase.OpenExisting(options.ConnectionString))
            {
                RelayDatabase.CreateSchema(connection);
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

    public bool IsReady()
    {
        try
        {
            using var connection = database.OpenReady();
            return true;
        }
        catch (Exception error) when (error is SqliteException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }
}
