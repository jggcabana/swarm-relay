using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Relay.Controller.Persistence;

public sealed class ProbeTests
{
    [Fact]
    public async Task Ready_database_and_live_process_return_success()
    {
        using var database = new TestDatabase();
        DatabaseReadiness.Initialize(database.ConnectionString);
        using var factory = CreateFactory(database.ConnectionString, out var clock);
        using var client = factory.CreateClient();

        Assert.Same(clock, factory.Services.GetRequiredService<TimeProvider>());
        var health = await client.GetAsync("/health", TestContext.Current.CancellationToken);
        var ready = await client.GetAsync("/ready", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal("live", (await health.Content.ReadFromJsonAsync<Status>(TestContext.Current.CancellationToken))?.status);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal("ready", (await ready.Content.ReadFromJsonAsync<Status>(TestContext.Current.CancellationToken))?.status);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Unsupported_or_incomplete_schema_is_not_ready_but_process_stays_live(int version)
    {
        using var database = new TestDatabase(schemaVersion: version);
        using var factory = CreateFactory(database.ConnectionString, out _);
        using var client = factory.CreateClient();

        var ready = await client.GetAsync("/ready", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Equal("not-ready", (await ready.Content.ReadFromJsonAsync<Error>(TestContext.Current.CancellationToken))?.code);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health", TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task Unreachable_database_is_not_ready_but_process_stays_live()
    {
        var missingPath = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"), "relay.db");
        using var factory = CreateFactory(new SqliteConnectionStringBuilder { DataSource = missingPath }.ToString(), out _);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/ready", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health", TestContext.Current.CancellationToken)).StatusCode);
        Assert.False(File.Exists(missingPath));
    }

    [Fact]
    public void Initialization_rejects_read_only_mode_and_allows_a_corrected_retry()
    {
        using var database = new TestDatabase();
        var invalid = new SqliteConnectionStringBuilder(database.ConnectionString)
        {
            Mode = SqliteOpenMode.ReadOnly
        };

        Assert.Throws<InvalidOperationException>(() => DatabaseReadiness.Initialize(invalid.ConnectionString));
        Assert.False(File.Exists(invalid.DataSource));

        DatabaseReadiness.Initialize(database.ConnectionString);
        Assert.True(File.Exists(invalid.DataSource));
    }

    [Fact]
    public void Initialization_preserves_an_existing_database()
    {
        using var database = new TestDatabase(schemaVersion: 2);

        Assert.Throws<IOException>(() => DatabaseReadiness.Initialize(database.ConnectionString));

        using var connection = new SqliteConnection(database.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        Assert.Equal(2L, command.ExecuteScalar());
    }

    private static WebApplicationFactory<Program> CreateFactory(string connectionString, out FakeTimeProvider clock)
    {
        clock = new FakeTimeProvider();
        var fakeClock = clock;
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Relay", connectionString);
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(fakeClock);
            });
        });
    }

    private sealed class TestDatabase : IDisposable
    {
        private readonly string path = Path.Combine(AppContext.BaseDirectory, $"relay-{Guid.NewGuid():N}.db");
        public string ConnectionString => new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();

        public TestDatabase() { }

        public TestDatabase(int schemaVersion)
        {
            using var connection = new SqliteConnection(ConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA user_version = {schemaVersion};";
            command.ExecuteNonQuery();
        }

        public void Dispose() => File.Delete(path);
    }

    private sealed record Status(string status);
    private sealed record Error(string code);
}
