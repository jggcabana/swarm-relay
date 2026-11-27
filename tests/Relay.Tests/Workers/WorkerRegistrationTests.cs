using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Relay.Contracts.Workers;
using Relay.Controller.Workers;

public sealed partial class WorkerRegistrationTests
{
    private const string FirstBootstrap = "fixture-enrollment-first";
    private const string SecondBootstrap = "fixture-enrollment-second";
    private const string OperatorBearer = "fixture-registration-operator";
    private static readonly DateTimeOffset Start = new(2026, 11, 27, 4, 0, 0, TimeSpan.Zero);
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Independently_rotates_workers_on_one_machine_and_keeps_expiry_across_restart()
    {
        using var database = new WorkerDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock);
        using var client = server.CreateClient();

        var first = await Register(client, FirstBootstrap, ["dotnet"]);
        var second = await Register(client, SecondBootstrap, ["codex"]);

        Assert.Equal("fixture-machine", first.MachineId);
        Assert.Equal(first.MachineId, second.MachineId);
        Assert.Equal("worker-one", first.WorkerId);
        Assert.Equal("agent-one", first.AgentId);
        Assert.Equal("worker-two", second.WorkerId);
        Assert.Equal("agent-two", second.AgentId);
        Assert.Equal(["dotnet"], first.Capabilities);
        Assert.Equal(Start.AddSeconds(30).UtcDateTime, first.TokenExpiresAt);
        Assert.Equal(DateTimeKind.Utc, first.TokenExpiresAt.Kind);

        var persistedHash = Assert.IsType<byte[]>(database.Query("SELECT token_hash FROM relay_workers WHERE worker_id = 'worker-one';"));
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(first.Token)), persistedHash);
        Assert.Equal("worker-one", Check(server, first.Token, "worker-one").Identity?.WorkerId);
        Assert.Equal("worker-mismatch", Check(server, first.Token, "worker-two").ErrorCode);
        Assert.Equal("worker-mismatch", Check(server, first.Token, "Worker-One").ErrorCode);
        Assert.Equal("unauthorized", Check(server, FirstBootstrap, "worker-one").ErrorCode);
        Assert.Equal("unauthorized", Check(server, OperatorBearer, "worker-one").ErrorCode);

        clock.Advance(TimeSpan.FromSeconds(20));
        database.Query("UPDATE relay_workers SET state = 'paused' WHERE worker_id = 'worker-one';");
        var renewed = await Register(client, FirstBootstrap, ["git"]);

        Assert.Equal("paused", renewed.State);
        Assert.False(string.Equals(first.Token, renewed.Token, StringComparison.Ordinal), "Rotation reused a runtime token.");
        Assert.Equal("unauthorized", Check(server, first.Token, "worker-one").ErrorCode);
        Assert.NotNull(Check(server, second.Token, "worker-two").Identity);
        Assert.Equal(1L, database.Query("SELECT count(*) FROM relay_machines;"));
        Assert.Equal(2L, database.Query("SELECT count(*) FROM relay_workers;"));
        Assert.Equal(4L, database.Query("SELECT last_sequence FROM relay_stream;"));
        Assert.Equal(Start.AddSeconds(20).UtcTicks, database.Query("SELECT last_seen_at FROM relay_workers WHERE worker_id = 'worker-one';"));

        var rotatedOnly = await Register(client, FirstBootstrap, ["git"]);
        Assert.Equal("unauthorized", Check(server, renewed.Token, "worker-one").ErrorCode);
        Assert.Equal(4L, database.Query("SELECT last_sequence FROM relay_stream;"));

        var restartedClock = new FakeTimeProvider(Start.AddSeconds(30));
        using var restarted = CreateServer(database, restartedClock);
        var active = Assert.IsType<WorkerIdentity>(Check(restarted, rotatedOnly.Token, "worker-one").Identity);
        Assert.Equal(["git"], active.Capabilities);
        Assert.Equal("paused", active.State);
        Assert.Equal("unauthorized", Check(restarted, second.Token, "worker-two").ErrorCode);
        restartedClock.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal("unauthorized", Check(restarted, rotatedOnly.Token, "worker-one").ErrorCode);

        using var firstEvent = ParseEvent(database, 1);
        Assert.Equal("MachineRegistered", firstEvent.RootElement.GetProperty("eventType").GetString());
        Assert.Equal("fixture-machine", firstEvent.RootElement.GetProperty("machineId").GetString());
        Assert.Equal("fixture-machine", firstEvent.RootElement.GetProperty("payload").GetProperty("name").GetString());
        using var lastEvent = ParseEvent(database, 3);
        Assert.Equal("AgentRegistered", lastEvent.RootElement.GetProperty("eventType").GetString());
        Assert.Equal("agent-two", lastEvent.RootElement.GetProperty("agentId").GetString());
        Assert.Equal("builder", lastEvent.RootElement.GetProperty("payload").GetProperty("role").GetString());
        using var metadataUpdate = ParseEvent(database, 4);
        var updated = metadataUpdate.RootElement;
        Assert.Equal("AgentRegistered", updated.GetProperty("eventType").GetString());
        Assert.Equal("agent-one", updated.GetProperty("agentId").GetString());
        Assert.Equal("git", updated.GetProperty("payload").GetProperty("capabilities")[0].GetString());
        var journal = Assert.IsType<string>(database.Query("SELECT group_concat(event_json) FROM relay_events;"));
        foreach (var credential in new[] { FirstBootstrap, SecondBootstrap, OperatorBearer, first.Token, second.Token, renewed.Token, rotatedOnly.Token })
        {
            Assert.False(journal.Contains(credential, StringComparison.Ordinal), "Credential material appeared in the journal.");
        }
    }

    [Fact]
    public async Task Rejects_unauthorized_overbroad_and_sensitive_registrations_before_persistence()
    {
        using var database = new WorkerDatabase();
        using var server = CreateServer(database, new FakeTimeProvider(Start));
        using var client = server.CreateClient();

        await AssertError(client, null, new WorkerRegistrationRequest([], "builder", "fixture-runner"), 401, "unauthorized");
        await AssertError(client, OperatorBearer, new WorkerRegistrationRequest([], "builder", "fixture-runner"), 401, "unauthorized");
        await AssertError(client, FirstBootstrap, new WorkerRegistrationRequest(["codex"], "builder", "fixture-runner"), 403, "capability-not-granted");
        await AssertError(client, FirstBootstrap, new WorkerRegistrationRequest(["Dotnet"], "builder", "fixture-runner"), 403, "capability-not-granted");
        await AssertError(client, FirstBootstrap, new WorkerRegistrationRequest(["dotnet", "dotnet"], "builder", "fixture-runner"), 400, "invalid-request");
        await AssertError(client, FirstBootstrap, new WorkerRegistrationRequest([], $"builder {SecondBootstrap}", "fixture-runner"), 400, "invalid-request");
        await AssertError(client, FirstBootstrap, new WorkerRegistrationRequest([], "builder", @"C:\demo\runner.exe"), 400, "invalid-request");

        await AssertError(client, FirstBootstrap,
            new { capabilities = Array.Empty<string>(), role = "builder", runtime = "fixture-runner", workerId = "worker-two" },
            400, "invalid-request");
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_workers;"));
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_machines;"));
        Assert.Equal(0L, database.Query("SELECT last_sequence FROM relay_stream;"));

        var first = await Register(client, FirstBootstrap, []);
        await AssertError(client, SecondBootstrap, new WorkerRegistrationRequest([], "builder", first.Token), 400, "invalid-request");
        Assert.Equal(1L, database.Query("SELECT count(*) FROM relay_workers;"));
        Assert.Equal(2L, database.Query("SELECT last_sequence FROM relay_stream;"));
    }

    [Fact]
    public async Task Invalid_ttl_configuration_issues_no_token()
    {
        using var database = new WorkerDatabase();
        using var server = CreateServer(database, new FakeTimeProvider(Start), ("Relay:WorkerTokenTtlSeconds", "0"));
        using var client = server.CreateClient();

        await AssertError(client, FirstBootstrap, new WorkerRegistrationRequest([], "builder", "fixture-runner"), 503, "not-ready");
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_workers;"));
        Assert.Equal(0L, database.Query("SELECT last_sequence FROM relay_stream;"));
    }

    [Theory]
    [InlineData("Relay:WorkerEnrollments:worker-two:BootstrapBearer", FirstBootstrap)]
    [InlineData("Relay:WorkerEnrollments:worker-two:AgentId", "agent-one")]
    [InlineData("Relay:Operators:fixture:Bearer", FirstBootstrap)]
    public async Task Ambiguous_enrollment_is_denied(string key, string value)
    {
        using var database = new WorkerDatabase();
        using var server = CreateServer(database, new FakeTimeProvider(Start), (key, value));
        using var client = server.CreateClient();

        await AssertError(client, FirstBootstrap, new WorkerRegistrationRequest([], "builder", "fixture-runner"), 401, "unauthorized");
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_workers;"));
    }

    [Fact]
    public async Task An_established_worker_cannot_change_its_persisted_machine()
    {
        using var database = new WorkerDatabase();
        var clock = new FakeTimeProvider(Start);
        using var originalServer = CreateServer(database, clock);
        using var originalClient = originalServer.CreateClient();
        var worker = await Register(originalClient, FirstBootstrap, ["dotnet"]);

        using var changedServer = CreateServer(database, clock,
            ("Relay:WorkerEnrollments:worker-one:MachineId", "other-fixture-machine"));
        using var changedClient = changedServer.CreateClient();
        await AssertError(changedClient, FirstBootstrap, new WorkerRegistrationRequest([], "builder", "fixture-runner"), 403, "worker-mismatch");
        Assert.Equal(1L, database.Query("SELECT count(*) FROM relay_machines;"));
        Assert.Equal(2L, database.Query("SELECT last_sequence FROM relay_stream;"));
        Assert.Equal("fixture-machine", Check(changedServer, worker.Token, "worker-one").Identity?.MachineId);
    }

    [Fact]
    public async Task Journal_failure_rolls_back_machine_worker_and_sequence()
    {
        using var database = new WorkerDatabase();
        database.Query("""
            CREATE TRIGGER reject_agent_event BEFORE INSERT ON relay_events
            WHEN json_extract(NEW.event_json, '$.eventType') = 'AgentRegistered'
            BEGIN
                SELECT raise(ABORT, 'synthetic event rejection');
            END;
            """);
        using var server = CreateServer(database, new FakeTimeProvider(Start));
        using var client = server.CreateClient();

        await AssertError(client, FirstBootstrap, new WorkerRegistrationRequest([], "builder", "fixture-runner"), 503, "not-ready");
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_machines;"));
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_workers;"));
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_events;"));
        Assert.Equal(0L, database.Query("SELECT last_sequence FROM relay_stream;"));

        database.Query("DROP TRIGGER reject_agent_event;");
        await Register(client, FirstBootstrap, ["dotnet"]);
        Assert.Equal(2L, database.Query("SELECT last_sequence FROM relay_stream;"));
    }

    private static JsonDocument ParseEvent(WorkerDatabase database, int sequence) =>
        JsonDocument.Parse(Assert.IsType<string>(database.Query("SELECT event_json FROM relay_events WHERE sequence = $sequence;", sequence)));

    private static WorkerAuthentication Check(WebApplicationFactory<Program> server, string token, string routeWorkerId)
    {
        var request = new DefaultHttpContext().Request;
        request.Headers.Authorization = $"Bearer {token}";
        return server.Services.GetRequiredService<WorkerStore>().Authenticate(request, routeWorkerId);
    }

    private static async Task<WorkerRegistration> Register(HttpClient client, string bearer, string[] capabilities)
    {
        using var response = await Send(client, bearer, new WorkerRegistrationRequest(capabilities, "builder", "fixture-runner"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return Assert.IsType<WorkerRegistration>(await response.Content.ReadFromJsonAsync<WorkerRegistration>(Cancellation));
    }

    private static async Task AssertError(HttpClient client, string? bearer, object body, int status, string code)
    {
        using var response = await Send(client, bearer, body);
        Assert.Equal(status, (int)response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancellation));
        Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
        Assert.False(json.RootElement.TryGetProperty("token", out _));
    }

    private static async Task<HttpResponseMessage> Send(HttpClient client, string? bearer, object body)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "/workers/register") { Content = JsonContent.Create(body) };
        if (bearer is not null)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }
        return await client.SendAsync(message, Cancellation);
    }

    private static WebApplicationFactory<Program> CreateServer(
        WorkerDatabase database, FakeTimeProvider clock, params (string Key, string Value)[] overrides)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Relay"] = database.ConnectionString,
            ["Relay:WorkerTokenTtlSeconds"] = "30",
            ["Relay:Operators:fixture:Bearer"] = OperatorBearer,
            ["Relay:WorkerEnrollments:worker-one:BootstrapBearer"] = FirstBootstrap,
            ["Relay:WorkerEnrollments:worker-one:MachineId"] = "fixture-machine",
            ["Relay:WorkerEnrollments:worker-one:AgentId"] = "agent-one",
            ["Relay:WorkerEnrollments:worker-one:Capabilities:0"] = "dotnet",
            ["Relay:WorkerEnrollments:worker-one:Capabilities:1"] = "git",
            ["Relay:WorkerEnrollments:worker-two:BootstrapBearer"] = SecondBootstrap,
            ["Relay:WorkerEnrollments:worker-two:MachineId"] = "fixture-machine",
            ["Relay:WorkerEnrollments:worker-two:AgentId"] = "agent-two",
            ["Relay:WorkerEnrollments:worker-two:Capabilities:0"] = "codex"
        };
        foreach (var (key, value) in overrides)
        {
            settings[key] = value;
        }

        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(settings));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
            });
        });
    }

    private sealed class WorkerDatabase : IDisposable
    {
        private readonly string path = Path.Combine(AppContext.BaseDirectory, $"relay-workers-{Guid.NewGuid():N}.db");
        public string ConnectionString => new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();

        public WorkerDatabase() => DatabaseReadiness.Initialize(ConnectionString);

        public object? Query(string sql, int? sequence = null)
        {
            using var connection = new SqliteConnection(ConnectionString);
            connection.Open();
            using var command = new SqliteCommand(sql, connection);
            if (sequence is not null)
            {
                command.Parameters.AddWithValue("$sequence", sequence);
            }

            return command.ExecuteScalar();
        }

        public void Dispose() => File.Delete(path);
    }
}
