using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Relay.Contracts.Tasks;

public sealed class TaskSubmissionTests
{
    private const string OperatorA = "fixture-operator-a";
    private const string OperatorB = "fixture-operator-b";
    private static readonly DateTimeOffset Epoch = new(2026, 11, 27, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);
    private static CancellationToken TestCancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Authorization_and_unknown_task_have_distinct_errors()
    {
        using var database = new TaskDatabase();
        using var factory = CreateFactory(database.ConnectionString, new FakeTimeProvider(Epoch));
        using var client = factory.CreateClient();

        using var unauthorized = await Submit(client, Manifest(), "not-registered", "same-key");
        await AssertError(unauthorized, HttpStatusCode.Unauthorized, "unauthorized");
        Assert.Equal("Bearer", Assert.Single(unauthorized.Headers.WwwAuthenticate).Scheme);
        using var anonymous = await client.GetAsync("/tasks/REL-TASK", TestCancellation);
        await AssertError(anonymous, HttpStatusCode.Unauthorized, "unauthorized");
        using var missing = await Inspect(client, "REL-TASK");
        await AssertError(missing, HttpStatusCode.NotFound, "not-found");
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_events;"));
    }

    [Fact]
    public async Task Submission_and_exact_replay_survive_state_changes_expiry_and_restart()
    {
        const string taskId = "REL-RESTART";
        using var database = new TaskDatabase();
        var clock = new FakeTimeProvider(Epoch);
        var manifest = Manifest() with { TaskId = taskId, CorrelationId = "synthetic-run" };
        string originalResponse;
        using (var factory = CreateFactory(database.ConnectionString, clock))
        using (var client = factory.CreateClient())
        using (var created = await Submit(client, manifest, OperatorA, "original"))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            originalResponse = await created.Content.ReadAsStringAsync(TestCancellation);
            using var task = JsonDocument.Parse(originalResponse);
            Assert.Equal("queued", task.RootElement.GetProperty("state").GetString());
            Assert.Equal(0, task.RootElement.GetProperty("attemptCount").GetInt32());
            Assert.Equal(manifest.BaseCommit, task.RootElement.GetProperty("baseCommit").GetString());
            Assert.True(task.RootElement.GetProperty("createdAt").GetString()!.EndsWith('Z'));
            Assert.False(task.RootElement.TryGetProperty("attempts", out _));
        }

        database.Query("UPDATE relay_tasks SET state = 'running', attempt_count = 1;");
        clock.Advance(TimeSpan.FromDays(2));
        using var restarted = CreateFactory(database.ConnectionString, clock);
        using var restartedClient = restarted.CreateClient();

        var fields = JsonSerializer.SerializeToNode(manifest, Wire)!.AsObject();
        fields["deadline"] = "2026-11-28T00:00:00.000Z";
        var reorderedJson = new JsonObject(fields.Reverse().Select(item =>
            KeyValuePair.Create(item.Key, item.Value?.DeepClone())));
        using var replay = await SubmitJson(restartedClient, reorderedJson.ToJsonString(), OperatorA, "original");
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(originalResponse, await replay.Content.ReadAsStringAsync(TestCancellation));

        using var conflict = await Submit(restartedClient, manifest with { Priority = 3 }, OperatorA, "original");
        await AssertError(conflict, HttpStatusCode.Conflict, "idempotency-conflict");
        using var duplicateTask = await Submit(restartedClient, manifest, OperatorA, "another");
        await AssertError(duplicateTask, HttpStatusCode.Conflict, "task-exists");

        using var found = await Inspect(restartedClient, taskId);
        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        using var inspected = JsonDocument.Parse(await found.Content.ReadAsStringAsync(TestCancellation));
        Assert.Equal(taskId, inspected.RootElement.GetProperty("taskId").GetString());
        Assert.Equal("running", inspected.RootElement.GetProperty("state").GetString());
        Assert.Equal(1, inspected.RootElement.GetProperty("attemptCount").GetInt32());
        Assert.Equal(0, inspected.RootElement.GetProperty("attempts").GetArrayLength());

        using var entry = JsonDocument.Parse(Assert.IsType<string>(database.Query("SELECT event_json FROM relay_events;")));
        var item = entry.RootElement;
        Assert.Equal("TaskCreated", item.GetProperty("eventType").GetString());
        Assert.Equal(taskId, item.GetProperty("taskId").GetString());
        Assert.Equal("synthetic-run", item.GetProperty("correlationId").GetString());
        Assert.Equal(1, item.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(1L, item.GetProperty("sequence").GetInt64());
        Assert.Equal(database.Query("SELECT stream_id FROM relay_stream;"), item.GetProperty("streamId").GetString());
        Assert.Equal(database.Query("SELECT event_id FROM relay_events;"), item.GetProperty("eventId").GetString());
        Assert.True(item.GetProperty("timestamp").GetString()!.EndsWith('Z'));
        var payload = item.GetProperty("payload");
        Assert.Equal(manifest.Title, payload.GetProperty("title").GetString());
        Assert.Equal(3, payload.EnumerateObject().Count());
        Assert.Equal(1L, database.Query("SELECT count(*) FROM relay_events;"));
    }

    [Fact]
    public async Task Submission_keys_are_isolated_by_operator_identity()
    {
        using var database = new TaskDatabase();
        using var factory = CreateFactory(database.ConnectionString, new FakeTimeProvider(Epoch));
        using var client = factory.CreateClient();
        using var first = await Submit(client, Manifest(), OperatorA, "fixture-key");
        using var second = await Submit(client, Manifest() with { TaskId = "REL-OTHER", DependsOn = ["REL-TASK"] },
            OperatorB, "fixture-key");

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(2L, database.Query("SELECT count(*) FROM relay_idempotency;"));
        Assert.Equal("REL-TASK", database.Query("SELECT dependency_id FROM relay_task_dependencies;"));
        Assert.Equal(2L, database.Query("SELECT last_sequence FROM relay_stream;"));
    }

    [Fact]
    public async Task Invalid_JSON_manifests_do_not_write_state()
    {
        using var database = new TaskDatabase();
        using var factory = CreateFactory(database.ConnectionString, new FakeTimeProvider(Epoch));
        using var client = factory.CreateClient();
        var json = JsonSerializer.Serialize(Manifest(), Wire);
        var malformed = new[]
        {
            json.Replace("\"taskId\"", "\"TaskId\"", StringComparison.Ordinal),
            json.Replace("\"priority\":0", "\"priority\":\"0\"", StringComparison.Ordinal),
            json.Replace("\"priority\":0,", "", StringComparison.Ordinal),
            json.Replace("\"priority\":0", "\"priority\":0,\"priority\":1", StringComparison.Ordinal),
            json.Replace("\"priority\":0", "\"priority\":0,\"command\":\"unexpected\"", StringComparison.Ordinal),
            json[..^1]
        };

        foreach (var candidate in malformed)
        {
            using var response = await SubmitJson(client, candidate, OperatorA, "structural");
            await AssertError(response, HttpStatusCode.BadRequest, "invalid-request");
        }

        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_tasks;"));
    }

    [Fact]
    public async Task Invalid_scope_dependencies_and_deadlines_do_not_consume_the_key_or_sequence()
    {
        using var database = new TaskDatabase();
        using var factory = CreateFactory(database.ConnectionString, new FakeTimeProvider(Epoch));
        using var client = factory.CreateClient();
        var valid = Manifest();
        TaskManifest[] invalid =
        [
            valid with { BaseCommit = new string('A', 40) },
            valid with { MaxAttempts = 0 },
            valid with { Deadline = "2026-11-27T00:00:00Z" },
            valid with { Deadline = "2026-11-28T00:00:00+00:00" },
            valid with { WorkspaceId = "unknown" },
            valid with { WritePaths = ["/src/file.cs"] },
            valid with { WritePaths = ["C:\\src\\file.cs"] },
            valid with { WritePaths = ["src/../file.cs"] },
            valid with { WritePaths = ["src-other/file.cs"] },
            valid with { WritePaths = ["src//file.cs"] },
            valid with { WritePaths = ["src/CON.md"] },
            valid with { DependsOn = ["missing"] },
            valid with { DependsOn = [valid.TaskId] },
            valid with { DependsOn = ["missing", "missing"] }
        ];

        foreach (var candidate in invalid)
        {
            using var response = await Submit(client, candidate, OperatorA, "single-key");
            await AssertError(response, HttpStatusCode.BadRequest, "invalid-request");
        }

        using var noKey = await Submit(client, valid, OperatorA, null);
        await AssertError(noKey, HttpStatusCode.BadRequest, "invalid-request");

        using var created = await Submit(client, valid, OperatorA, "single-key");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(1L, database.Query("SELECT last_sequence FROM relay_stream;"));
        Assert.Equal(1L, database.Query("SELECT count(*) FROM relay_idempotency;"));
    }

    [Fact]
    public async Task Failed_event_write_rolls_back_the_task_key_and_sequence_before_retry()
    {
        using var database = new TaskDatabase();
        database.Query("""
            CREATE TRIGGER synthetic_fail_event BEFORE INSERT ON relay_events
            BEGIN
                SELECT RAISE(ABORT, 'synthetic event write failure');
            END;
            """);
        using var factory = CreateFactory(database.ConnectionString, new FakeTimeProvider(Epoch));
        using var client = factory.CreateClient();

        using var failed = await Submit(client, Manifest(), OperatorA, "rollback");
        await AssertError(failed, HttpStatusCode.ServiceUnavailable, "not-ready");
        Assert.Equal(0L, database.Query("SELECT last_sequence FROM relay_stream;"));
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_tasks;"));
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_idempotency;"));

        database.Query("DROP TRIGGER synthetic_fail_event;");
        using var succeeded = await Submit(client, Manifest(), OperatorA, "rollback");
        Assert.Equal(HttpStatusCode.Created, succeeded.StatusCode);
        Assert.Equal(1L, database.Query("SELECT sequence FROM relay_events;"));
    }

    [Fact]
    public async Task Kestrel_rejects_untransportable_IDs_and_retrieves_escaped_opaque_IDs()
    {
        using var database = new TaskDatabase();
        // Relay owns listener configuration; request an OS-selected loopback port through its validated setting.
        using var factory = CreateFactory(database.ConnectionString, new FakeTimeProvider(Epoch))
            .WithWebHostBuilder(builder => builder.UseSetting("Relay:ListenUrls", "http://127.0.0.1:0"));
        factory.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        using var client = factory.CreateClient();
        Assert.True(client.BaseAddress!.IsLoopback);
        Assert.NotEqual(5080, client.BaseAddress.Port);

        foreach (var id in new[] { ".", "..", "contains\0nul", "contains\nnewline" })
        {
            using var rejected = await Submit(client, Manifest() with { TaskId = id }, OperatorA, "route");
            await AssertError(rejected, HttpStatusCode.BadRequest, "invalid-request");
        }

        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_tasks;"));
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_idempotency;"));
        Assert.Equal(0L, database.Query("SELECT last_sequence FROM relay_stream;"));

        var acceptedIds = new[] { "REL-PLAIN", "REL /task%2F", "REL/a?b#c", "%2E%2E" };
        for (var index = 0; index < acceptedIds.Length; index++)
        {
            var id = acceptedIds[index];
            using var created = await Submit(client, Manifest() with { TaskId = id }, OperatorA, $"route-{index}");
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var found = await Inspect(client, id);
            Assert.Equal(HttpStatusCode.OK, found.StatusCode);
            using var json = JsonDocument.Parse(await found.Content.ReadAsStringAsync(TestCancellation));
            Assert.Equal(id, json.RootElement.GetProperty("taskId").GetString());
        }
    }

    [Fact]
    public async Task Credentials_and_explicit_path_shapes_are_rejected_without_writes_or_echo()
    {
        using var database = new TaskDatabase();
        using var factory = CreateFactory(database.ConnectionString, new FakeTimeProvider(Epoch));
        using var client = factory.CreateClient();
        var manifest = Manifest();
        TaskManifest[] unsafeManifests =
        [
            manifest with { Title = $"Pasted the other operator value {OperatorB} during review" },
            manifest with { TaskId = OperatorA },
            manifest with { RequiredCapabilities = [$"fixture-{OperatorB}-value"] },
            manifest with { CorrelationId = OperatorB },
            manifest with { WritePaths = [$"src/{OperatorB}.cs"] },
            manifest with { Title = "Inspect (/synthetic/work/item.txt)" },
            manifest with { Title = "Inspect /synthetic" },
            manifest with { Title = @"Inspect C:\synthetic\work\item.txt" },
            manifest with { CorrelationId = @"\\synthetic\share" },
            manifest with { TaskId = "file:///synthetic/item" },
            manifest with { RequiredCapabilities = ["../synthetic"] }
        ];

        foreach (var candidate in unsafeManifests)
        {
            using var rejected = await Submit(client, candidate, OperatorA, "privacy");
            await AssertError(rejected, HttpStatusCode.BadRequest, "invalid-request");
            var body = await rejected.Content.ReadAsStringAsync(TestCancellation);
            Assert.DoesNotContain(OperatorA, body, StringComparison.Ordinal);
            Assert.DoesNotContain(OperatorB, body, StringComparison.Ordinal);
        }

        using var rejectedKey = await Submit(client, manifest, OperatorA, OperatorB);
        await AssertError(rejectedKey, HttpStatusCode.BadRequest, "invalid-request");
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_tasks;"));
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_idempotency;"));
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_events;"));
        Assert.Equal(0L, database.Query("SELECT last_sequence FROM relay_stream;"));

        var safe = manifest with { Title = OperatorB.ToUpperInvariant(), CorrelationId = "safe-run" };
        using var created = await Submit(client, safe, OperatorA, "privacy");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var journal = JsonDocument.Parse(Assert.IsType<string>(database.Query("SELECT event_json FROM relay_events;")));
        Assert.Equal(safe.TaskId, journal.RootElement.GetProperty("taskId").GetString());
        Assert.Equal("safe-run", journal.RootElement.GetProperty("correlationId").GetString());
        Assert.Equal(1L, journal.RootElement.GetProperty("sequence").GetInt64());
    }

    [Fact]
    public async Task Competing_submission_retries_after_write_authority_is_released()
    {
        using var database = new TaskDatabase();
        using var clock = new WriteGateClock();
        var options = new SqliteConnectionStringBuilder(database.ConnectionString) { DefaultTimeout = 1 };
        using var factory = CreateFactory(options.ConnectionString, clock);
        using var client = factory.CreateClient();
        var manifest = Manifest();
        var initial = Task.Run(() => Submit(client, manifest, OperatorA, "concurrent"), TestCancellation);

        try
        {
            // The first request enters this clock only after SQLite grants write authority.
            await clock.WriteAuthorityAcquired.WaitAsync(TimeSpan.FromSeconds(10), TestCancellation);
            using var ready = await client.GetAsync("/ready", TestCancellation);
            Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
            using var competing = await Submit(client, manifest, OperatorA, "concurrent");
            await AssertError(competing, HttpStatusCode.ServiceUnavailable, "not-ready");
            Assert.False(initial.IsCompleted);
            Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_tasks;"));
        }
        finally
        {
            clock.Release();
        }

        using var committed = await initial;
        using var replay = await Submit(client, manifest, OperatorA, "concurrent");
        Assert.Equal(HttpStatusCode.Created, committed.StatusCode);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(await committed.Content.ReadAsStringAsync(TestCancellation),
            await replay.Content.ReadAsStringAsync(TestCancellation));
        Assert.Equal(1L, database.Query("SELECT count(*) FROM relay_tasks;"));
        Assert.Equal(1L, database.Query("SELECT count(*) FROM relay_idempotency;"));
        Assert.Equal(1L, database.Query("SELECT count(*) FROM relay_events;"));
        Assert.Equal(1L, database.Query("SELECT sequence FROM relay_events;"));
        Assert.Equal(1L, database.Query("SELECT last_sequence FROM relay_stream;"));
    }

    private static TaskManifest Manifest() => new("REL-TASK", "Synthetic assignment", new string('a', 40),
        "fixture-workspace", ["src/**"], ["dotnet"], [], 0, 3, "2026-11-28T00:00:00Z");

    private static Task<HttpResponseMessage> Submit(HttpClient client, TaskManifest manifest, string credential, string? key) =>
        SubmitJson(client, JsonSerializer.Serialize(manifest, Wire), credential, key);

    private static async Task<HttpResponseMessage> SubmitJson(HttpClient client, string json, string credential, string? key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/tasks")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }
        return await client.SendAsync(request, TestCancellation);
    }

    private static async Task<HttpResponseMessage> Inspect(HttpClient client, string id)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/tasks/" + Uri.EscapeDataString(id));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", OperatorA);
        return await client.SendAsync(request, TestCancellation);
    }

    private static async Task AssertError(HttpResponseMessage response, HttpStatusCode expectedStatus, string expectedCode)
    {
        Assert.Equal(expectedStatus, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestCancellation));
        Assert.Equal(expectedCode, body.RootElement.GetProperty("code").GetString());
    }

    private static WebApplicationFactory<Program> CreateFactory(string connectionString, TimeProvider clock) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Relay", connectionString);
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Relay:Operators:operator-a:Bearer"] = OperatorA,
                    ["Relay:Operators:operator-b:Bearer"] = OperatorB,
                    ["Relay:Workspaces:fixture-workspace:WriteRoots:0"] = "src"
                });
            });
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
            });
        });

    private sealed class WriteGateClock : TimeProvider, IDisposable
    {
        private readonly FakeTimeProvider clock = new(Epoch);
        private readonly TaskCompletionSource acquired = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim released = new();
        public Task WriteAuthorityAcquired => acquired.Task;

        public override DateTimeOffset GetUtcNow()
        {
            if (acquired.TrySetResult() && !released.Wait(TimeSpan.FromSeconds(15)))
            {
                throw new TimeoutException("Test did not release the first writer.");
            }

            return clock.GetUtcNow();
        }

        public void Release() => released.Set();
        public void Dispose() => released.Dispose();
    }

    private sealed class TaskDatabase : IDisposable
    {
        private readonly string path = Path.Combine(AppContext.BaseDirectory, $"task-test-{Guid.NewGuid():N}.db");
        public string ConnectionString => new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();

        public TaskDatabase() => DatabaseReadiness.Initialize(ConnectionString);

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
