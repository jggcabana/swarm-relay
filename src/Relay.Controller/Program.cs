using Microsoft.Data.Sqlite;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://127.0.0.1:5080");
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<DatabaseReadiness>();

var app = builder.Build();

if (args.Contains("--initialize-db", StringComparer.Ordinal))
{
    var connectionString = builder.Configuration.GetConnectionString("Relay")
        ?? "Data Source=relay.db";
    var options = new SqliteConnectionStringBuilder(connectionString);
    if (string.IsNullOrWhiteSpace(options.DataSource) || options.DataSource == ":memory:")
    {
        throw new InvalidOperationException("Initialization requires a file-backed database.");
    }

    // CreateNew protects an existing database from accidental reinitialization.
    using (File.Open(options.DataSource, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
    using var connection = new SqliteConnection(connectionString);
    connection.Open();
    using var command = connection.CreateCommand();
    command.CommandText = "PRAGMA user_version = 1;";
    command.ExecuteNonQuery();
    return;
}

app.MapGet("/health", () => Results.Ok(new { status = "live" }));
app.MapGet("/ready", async (DatabaseReadiness database, CancellationToken cancellationToken) =>
    await database.IsReadyAsync(cancellationToken)
        ? Results.Ok(new { status = "ready" })
        : Results.Json(new { code = "not-ready", message = "Database is unavailable or migrations are pending." }, statusCode: 503));

app.Run();

public partial class Program { }
