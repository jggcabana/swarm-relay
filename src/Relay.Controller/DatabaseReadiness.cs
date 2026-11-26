using Microsoft.Data.Sqlite;

public sealed class DatabaseReadiness(IConfiguration configuration)
{
    // Later migrations raise this version together with their schema changes.
    private const long RequiredSchemaVersion = 1;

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
