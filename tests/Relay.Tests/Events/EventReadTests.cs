using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Relay.Contracts.Events;
using Relay.Contracts.Tasks;
using Relay.Controller.Events;
using Relay.Controller.Persistence;

public sealed partial class EventReadTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 11, 27, 0, 0, 0, TimeSpan.Zero);
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public void Empty_stream_rollback_and_restart_keep_watermark_and_committed_state_together()
    {
        using var database = new EventDatabase();
        var reader = database.Reader();
        var empty = reader.Snapshot();
        Assert.Equal(0, empty.LastSequence);
        Assert.Empty(empty.Tasks);
        Assert.Empty(reader.Read(0, 100).Events);
        Assert.Equal("", reader.Export());
        database.AppendTask("rolled-back", commit: false);
        Assert.Empty(reader.Snapshot().Tasks);
        Assert.Empty(reader.Read(0, 100).Events);
        database.AppendTask("committed");
        var restarted = database.Reader();
        var snapshot = restarted.Snapshot();
        Assert.Equal(empty.StreamId, snapshot.StreamId);
        Assert.Equal(1, snapshot.LastSequence);
        Assert.Equal("committed", Assert.Single(snapshot.Tasks).TaskId);
        Assert.Null(snapshot.Tasks[0].Attempts);
        Assert.Equal("committed", Assert.Single(restarted.Read(0, 1).Events).GetProperty("taskId").GetString());
        Assert.Equal(1, restarted.Read(1, 100).NextAfter);
        Assert.Equal(50, restarted.Read(50, 100).NextAfter);
    }

    [Fact]
    public void Event_insert_failure_rolls_back_task_and_allocated_sequence()
    {
        using var database = new EventDatabase();
        database.Execute("""
            CREATE TRIGGER synthetic_event_failure BEFORE INSERT ON relay_events
            BEGIN SELECT RAISE(ABORT, 'synthetic event failure'); END;
            """);
        Assert.Throws<SqliteException>(() => database.AppendTask("failed"));
        var snapshot = database.Reader().Snapshot();
        Assert.Equal(0, snapshot.LastSequence);
        Assert.Empty(snapshot.Tasks);
        Assert.Empty(database.Reader().Read(0, 100).Events);
        database.Execute("DROP TRIGGER synthetic_event_failure;");
        database.AppendTask("retry");
        Assert.Equal(1, Assert.Single(database.Reader().Read(0, 100).Events).GetProperty("sequence").GetInt64());
    }

    [Fact]
    public void Jsonl_export_compacts_pretty_journal_json_and_preserves_unknown_events()
    {
        using var database = new EventDatabase();
        database.AppendTask("one");
        database.Execute("""
            UPDATE relay_events SET event_json = json_set(event_json, '$.eventType', 'FutureEvent');
            UPDATE relay_events SET event_json = replace(event_json, ',', ',' || char(10));
            """);
        var text = database.Reader().Export();
        var line = Assert.Single(text.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        using var document = JsonDocument.Parse(line);
        Assert.Equal("skip-unknown-event", EventValidation.Classify(document.RootElement));
        Assert.Equal(1, database.Reader().Read(0, 100).NextAfter);
    }

    [Fact]
    public void Snapshot_and_watermark_remain_consistent_when_a_writer_commits_between_reads()
    {
        using var database = new EventDatabase();
        database.Execute("PRAGMA journal_mode = WAL;");
        database.AppendTask("before");
        var snapshot = database.Reader(new CallbackClock(() => database.AppendTask("during"))).Snapshot();
        Assert.Equal(1, snapshot.LastSequence);
        Assert.Equal("before", Assert.Single(snapshot.Tasks).TaskId);
        var page = database.Reader().Read(snapshot.LastSequence, 100);
        Assert.Equal(snapshot.StreamId, page.StreamId);
        Assert.Equal("during", Assert.Single(page.Events).GetProperty("taskId").GetString());
        Assert.Equal(2, page.NextAfter);
        Assert.Equal(2, database.Reader().Snapshot().Tasks.Length);
    }

    [Fact]
    public void Index_upgrade_is_idempotent_and_heartbeat_queries_use_it()
    {
        using var database = new EventDatabase();
        database.AppendTask("retained");
        var before = database.Reader().Read(0, 100);
        database.Execute("DROP INDEX relay_events_worker_type; DROP INDEX relay_events_attempt_type;");
        RelayDatabase.Upgrade(database.ConnectionString);
        RelayDatabase.Upgrade(database.ConnectionString);
        Assert.Equal(before.StreamId, database.Reader().Snapshot().StreamId);
        Assert.Equal(before.Events[0].GetRawText(), database.Reader().Read(0, 100).Events[0].GetRawText());
        Assert.Contains("relay_events_worker_type", database.Plan(WorkerQuery("Latest"),
            ("$type", "UsageReported"), ("$machine", "machine"), ("$agent", "agent")));
        var progressPlan = database.Plan(WorkerQuery("Progress"), ("$worker", "worker"));
        Assert.Contains("CORRELATED SCALAR SUBQUERY", progressPlan);
        Assert.Contains("relay_events_attempt_type", progressPlan);
    }

    [Theory]
    [InlineData("UPDATE relay_events SET event_json = json_set(event_json, '$.schemaVersion', 2) WHERE sequence = 1;")]
    [InlineData("UPDATE relay_events SET event_json = json_set(event_json, '$.payload', json('{}')) WHERE sequence = 1;")]
    [InlineData("UPDATE relay_events SET event_json = json_set(event_json, '$.sequence', 8) WHERE sequence = 1;")]
    [InlineData("DELETE FROM relay_events WHERE sequence = 1;")]
    public async Task Unreadable_events_fail_closed_without_partial_export(string corruption)
    {
        using var database = new EventDatabase();
        database.AppendTask("one");
        database.AppendTask("two");
        database.Execute(corruption);
        using var factory = Factory(database);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", "synthetic-events-operator");
        foreach (var route in new[] { "/events", "/events/export" })
        {
            using var response = await client.GetAsync(route, Cancellation);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.DoesNotContain("synthetic title", await response.Content.ReadAsStringAsync(Cancellation));
        }
    }

    [Fact]
    public async Task Http_replay_snapshot_export_authentication_validation_and_exact_retry()
    {
        using var database = new EventDatabase();
        using var factory = Factory(database);
        using var client = factory.CreateClient();
        foreach (var route in new[] { "/events", "/snapshot", "/events/export" })
        {
            using var response = await client.GetAsync(route, Cancellation);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        }
        client.DefaultRequestHeaders.Authorization = new("Bearer", "synthetic-events-operator");
        using var ready = await client.GetAsync("/ready", Cancellation);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal(0, (await client.GetFromJsonAsync<RelaySnapshot>("/snapshot", Cancellation))!.LastSequence);
        foreach (var query in new[] { "after=-1", "after=1.5", "after=9007199254740992", "after=", "after=0&after=1", "limit=0", "limit=1001", "limit=2&limit=3", "limit=+1" })
        {
            using var invalid = await client.GetAsync("/events?" + query, Cancellation);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        var manifest = new TaskManifest("http-task", "Synthetic title", new string('a', 40), "fixture", ["src/**"], [], [], 0, 2, "2026-11-28T00:00:00Z");
        for (var retry = 0; retry < 2; retry++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/tasks") { Content = JsonContent.Create(manifest) };
            request.Headers.Add("Idempotency-Key", "synthetic-retry");
            using var created = await client.SendAsync(request, Cancellation);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }
        database.AppendTask("second");
        var first = (await client.GetFromJsonAsync<EventPage>("/events?limit=1", Cancellation))!;
        Assert.Single(first.Events);
        Assert.Equal(1, first.NextAfter);
        var second = (await client.GetFromJsonAsync<EventPage>("/events?after=1", Cancellation))!;
        Assert.Single(second.Events);
        Assert.Equal(2, second.NextAfter);
        var snapshot = (await client.GetFromJsonAsync<RelaySnapshot>("/snapshot", Cancellation))!;
        Assert.Equal(first.StreamId, snapshot.StreamId);
        Assert.Equal(2, snapshot.LastSequence);
        Assert.Equal(2, snapshot.Tasks.Length);
        Assert.All(snapshot.Tasks, task => Assert.Null(task.Attempts));
        using var export = await client.GetAsync("/events/export", Cancellation);
        Assert.Equal("application/x-ndjson", export.Content.Headers.ContentType!.MediaType);
        var text = await export.Content.ReadAsStringAsync(Cancellation);
        Assert.EndsWith("\n", text);
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        for (var index = 0; index < lines.Length; index++)
        {
            using var item = JsonDocument.Parse(lines[index]);
            Assert.Equal(index + 1, item.RootElement.GetProperty("sequence").GetInt64());
            Assert.Equal("accept", EventValidation.Classify(item.RootElement));
        }
        Assert.DoesNotContain("synthetic-events-operator", text);
        Assert.DoesNotContain("writePaths", text);
        Assert.DoesNotContain("relay-worker-", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Snapshot_workers_omit_credential_storage_and_derive_offline_at_equality()
    {
        using var database = new EventDatabase();
        using (var connection = new SqliteConnection(database.ConnectionString))
        {
            connection.Open();
            using var command = new SqliteCommand("""
                INSERT INTO relay_machines VALUES ('synthetic-machine');
                INSERT INTO relay_workers VALUES ('synthetic-worker', 'synthetic-machine', 'synthetic-agent',
                    'builder', 'mock', '["dotnet"]', 'paused', zeroblob(32), $expires, $seen);
                """, connection);
            command.Parameters.AddWithValue("$expires", Epoch.AddHours(1).Ticks);
            command.Parameters.AddWithValue("$seen", Epoch.AddSeconds(-120).Ticks);
            command.ExecuteNonQuery();
        }
        var snapshot = database.Reader().Snapshot();
        var worker = Assert.Single(snapshot.Workers);
        Assert.Equal("offline", worker.State);
        Assert.Equal("dotnet", Assert.Single(worker.Capabilities));
        var json = JsonSerializer.Serialize(snapshot);
        Assert.DoesNotContain("TokenHash", json, StringComparison.Ordinal);
        Assert.DoesNotContain("TokenExpiresAt", json, StringComparison.Ordinal);
        Assert.DoesNotContain("BootstrapBearer", json, StringComparison.Ordinal);
    }

    private static WebApplicationFactory<Program> Factory(EventDatabase database, TimeProvider? clock = null) => new WebApplicationFactory<Program>()
        .WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Relay", database.ConnectionString);
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Relay:Operators:synthetic:Bearer"] = "synthetic-events-operator",
                ["Relay:Workspaces:fixture:WriteRoots:0"] = "src",
                ["Relay:WorkerEnrollments:synthetic-worker:BootstrapBearer"] = "synthetic-events-bootstrap",
                ["Relay:WorkerEnrollments:synthetic-worker:MachineId"] = "synthetic-machine",
                ["Relay:WorkerEnrollments:synthetic-worker:AgentId"] = "synthetic-agent",
                ["Relay:WorkerEnrollments:synthetic-worker:Capabilities:0"] = "dotnet"
            }));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock ?? new FakeTimeProvider(Epoch));
            });
        });

    // Read the actual raw SQL literal used by each production method, including
    // Progress's correlated lease subquery; don't maintain a simplified SQL copy.
    private static string WorkerQuery(string method)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "src", "Relay.Controller", "Workers", "WorkerState.cs")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        var source = File.ReadAllText(Path.Combine(directory.FullName, "src", "Relay.Controller", "Workers", "WorkerState.cs"));
        var methodStart = source.IndexOf(" " + method + "(SqliteTransaction", StringComparison.Ordinal);
        Assert.True(methodStart >= 0);
        var start = source.IndexOf("\"\"\"", methodStart, StringComparison.Ordinal) + 3;
        var end = source.IndexOf("\"\"\"", start, StringComparison.Ordinal);
        Assert.True(start >= 3 && end > start);
        return source[start..end];
    }

    private sealed class CallbackClock(Action callback) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() { callback(); return Epoch; }
    }

    private sealed class EventDatabase : IDisposable
    {
        private readonly string path = Path.Combine(AppContext.BaseDirectory, $"events-{Guid.NewGuid():N}.db");
        public string ConnectionString => new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        public EventDatabase() => DatabaseReadiness.Initialize(ConnectionString);
        public EventReader Reader(TimeProvider? clock = null)
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["ConnectionStrings:Relay"] = ConnectionString }).Build();
            return new(new RelayDatabase(config), clock ?? new FakeTimeProvider(Epoch), config);
        }
        public void AppendTask(string id, bool commit = true)
        {
            using var connection = new SqliteConnection(ConnectionString);
            connection.Open();
            using var transaction = connection.BeginTransaction();
            var manifest = new TaskManifest(id, "synthetic title", new string('a', 40), "fixture", ["src/**"], [], [], 0, 2, "2026-11-28T00:00:00Z");
            using var insert = new SqliteCommand("INSERT INTO relay_tasks VALUES ($id, $manifest, 'queued', 0, $created);", connection, transaction);
            insert.Parameters.AddWithValue("$id", id);
            insert.Parameters.AddWithValue("$manifest", JsonSerializer.Serialize(manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            insert.Parameters.AddWithValue("$created", Epoch.UtcDateTime.ToString("O"));
            insert.ExecuteNonQuery();
            EventJournal.Append(transaction, "TaskCreated", Epoch, new TaskCreatedPayload("synthetic title", [], []), taskId: id);
            if (commit) transaction.Commit();
        }
        public void Execute(string sql)
        {
            using var connection = new SqliteConnection(ConnectionString);
            connection.Open();
            using var command = new SqliteCommand(sql, connection);
            command.ExecuteNonQuery();
        }
        public string Plan(string sql, params (string Name, object Value)[] parameters)
        {
            using var connection = new SqliteConnection(ConnectionString);
            connection.Open();
            using var command = new SqliteCommand("EXPLAIN QUERY PLAN " + sql, connection);
            foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Name, parameter.Value);
            using var reader = command.ExecuteReader();
            var details = new List<string>();
            while (reader.Read()) details.Add(reader.GetString(3));
            return string.Join("\n", details);
        }
        public void Dispose() => File.Delete(path);
    }
}
