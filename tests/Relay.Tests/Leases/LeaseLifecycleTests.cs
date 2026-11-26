using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Relay.Contracts.Leases;
using Relay.Contracts.Tasks;
using Relay.Contracts.Workers;
using Relay.Controller.Persistence;

public sealed partial class LeaseLifecycleTests
{
    private const string Operator = "fixture-lease-operator";
    private static readonly DateTimeOffset Start = new(2026, 11, 27, 4, 0, 0, TimeSpan.Zero);
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Selects_eligible_tasks_by_priority_then_creation_then_ordinal_id()
    {
        using var database = new LeaseDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock);
        using var client = server.CreateClient();
        var first = await Register(client, "worker-one");
        var second = await Register(client, "worker-two");

        await Submit(client, Manifest("lower", priority: 5));
        await Submit(client, Manifest("task-b", priority: 20));
        await Submit(client, Manifest("task-a", priority: 20));
        await Submit(client, Manifest("dependency"));
        await Submit(client, Manifest("waiting", priority: 100) with { DependsOn = ["dependency"] });
        await Submit(client, Manifest("incompatible", priority: 200) with { RequiredCapabilities = ["Dotnet"] });
        clock.Advance(TimeSpan.FromSeconds(1));
        await Submit(client, Manifest("task-0", priority: 20));

        var firstClaim = await Claim(client, first);
        Assert.Equal("task-a", firstClaim.Task.TaskId);
        Assert.Equal("leased", firstClaim.Task.State);
        Assert.Equal(1, firstClaim.Task.AttemptCount);
        Assert.Equal(Start.AddSeconds(11).UtcDateTime, firstClaim.ExpiresAt);
        using (var noSecond = await Acquire(client, first))
        {
            Assert.Equal(HttpStatusCode.NoContent, noSecond.StatusCode);
            Assert.Empty(await noSecond.Content.ReadAsByteArrayAsync(Cancellation));
        }

        var taskConstraint = Assert.Throws<SqliteException>(() => database.Query("""
            INSERT INTO relay_leases
                (lease_id, attempt_id, task_id, worker_id, fencing_token, acquired_at, expires_at, state)
            SELECT 'duplicate-task-lease', 'duplicate-task-attempt', task_id, 'worker-two', 2,
                acquired_at, expires_at, 'leased'
            FROM relay_leases WHERE task_id = 'task-a';
            """));
        Assert.Equal(2067, taskConstraint.SqliteExtendedErrorCode);

        var workerConstraint = Assert.Throws<SqliteException>(() => database.Query("""
            INSERT INTO relay_leases
                (lease_id, attempt_id, task_id, worker_id, fencing_token, acquired_at, expires_at, state)
            SELECT 'duplicate-worker-lease', 'duplicate-worker-attempt', 'task-b', worker_id, 1,
                acquired_at, expires_at, 'leased'
            FROM relay_leases WHERE task_id = 'task-a';
            """));
        Assert.Equal(2067, workerConstraint.SqliteExtendedErrorCode);

        var secondClaim = await Claim(client, second);
        Assert.Equal("task-b", secondClaim.Task.TaskId);
        Assert.Equal(2L, database.Query("SELECT count(*) FROM relay_leases WHERE finished_at IS NULL;"));
        Assert.Equal("queued", (await Inspect(client, "waiting")).State);
        Assert.Equal("queued", (await Inspect(client, "incompatible")).State);
        Assert.Equal("queued", (await Inspect(client, "task-0")).State);

        var historicTask = await Inspect(client, "task-a");
        var attempt = Assert.Single(historicTask.Attempts!);
        Assert.Equal(firstClaim.AttemptId, attempt.AttemptId);
        Assert.Equal(firstClaim.LeaseId, attempt.LeaseId);
        Assert.Equal(first.WorkerId, attempt.WorkerId);
        Assert.Equal(Start.AddSeconds(1).UtcDateTime, attempt.AcquiredAt);
        Assert.Equal(1L, attempt.FencingToken);
        Assert.Null(attempt.FinishedAt);
    }

    [Fact]
    public async Task Allows_dependencies_only_after_completion_and_requires_all_capabilities()
    {
        using var database = new LeaseDatabase();
        using var server = CreateServer(database, new FakeTimeProvider(Start));
        using var client = server.CreateClient();
        var first = await Register(client, "worker-one", ["dotnet"]);
        var second = await Register(client, "worker-two", ["dotnet", "git"]);
        await Submit(client, Manifest("prerequisite") with { RequiredCapabilities = ["other"] });
        await Submit(client, Manifest("target") with { DependsOn = ["prerequisite"], RequiredCapabilities = ["dotnet", "git"] });

        using (var blocked = await Acquire(client, second))
        {
            Assert.Equal(HttpStatusCode.NoContent, blocked.StatusCode);
        }

        // The completion endpoint is a later slice. Seed its durable state for the claim test.
        database.Query("UPDATE relay_tasks SET state = 'completed' WHERE task_id = 'prerequisite';");
        using (var incompatible = await Acquire(client, first))
        {
            Assert.Equal(HttpStatusCode.NoContent, incompatible.StatusCode);
        }

        Assert.Equal("target", (await Claim(client, second)).Task.TaskId);
    }

    [Fact]
    public async Task Concurrent_requests_contend_for_write_authority_then_claim_distinct_tasks()
    {
        using var database = new LeaseDatabase();
        using var clock = new ClaimGateClock();
        using var server = CreateServer(database, clock);
        using var firstClient = server.CreateClient();
        using var secondClient = server.CreateClient();
        var first = await Register(firstClient, "worker-one");
        var second = await Register(secondClient, "worker-two");
        await Submit(firstClient, Manifest("task-one", priority: 5));
        await Submit(firstClient, Manifest("task-two", priority: 1));

        clock.Arm();
        var pending = Task.Run(() => Acquire(firstClient, first), Cancellation);
        try
        {
            await clock.WriteAuthorityAcquired.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
            using var competing = await Acquire(secondClient, second);
            await AssertError(competing, HttpStatusCode.ServiceUnavailable, "not-ready");
            Assert.False(pending.IsCompleted);
            Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_leases;"));
        }
        finally
        {
            clock.Release();
        }

        using var granted = await pending;
        var firstClaim = await ReadClaim(granted);
        var secondClaim = await Claim(secondClient, second);
        Assert.Equal("task-one", firstClaim.Task.TaskId);
        Assert.Equal("task-two", secondClaim.Task.TaskId);
        Assert.Equal(2L, database.Query("SELECT count(DISTINCT worker_id) FROM relay_leases WHERE finished_at IS NULL;"));
        Assert.Equal(2L, database.Query("SELECT count(DISTINCT task_id) FROM relay_leases WHERE finished_at IS NULL;"));
        Assert.Equal(2L, database.Query("SELECT count(*) FROM relay_events WHERE json_extract(event_json, '$.eventType') = 'TaskAssigned';"));
        using var repeated = await Acquire(firstClient, first);
        Assert.Equal(HttpStatusCode.NoContent, repeated.StatusCode);
    }

    [Fact]
    public async Task Renews_only_the_live_owner_fence_and_reassigns_at_exact_expiry()
    {
        using var database = new LeaseDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock);
        using var client = server.CreateClient();
        var first = await Register(client, "worker-one");
        var second = await Register(client, "worker-two");
        await Submit(client, Manifest("handoff"));
        var lease = await Claim(client, first);
        var proof = new LeaseProof(lease.LeaseId, lease.FencingToken);

        clock.Advance(TimeSpan.FromSeconds(6));
        Assert.Null((await Beat(client, second, proof)).Renewal);
        using (var wrongWorker = await Send(client, HttpMethod.Post, HeartbeatRoute(second.WorkerId), first.Token, new { activeLease = proof }))
        {
            await AssertError(wrongWorker, HttpStatusCode.Forbidden, "worker-mismatch");
        }

        var wrongFence = await Beat(client, first, proof with { FencingToken = lease.FencingToken + 1 });
        Assert.Equal(["stale-attempt"], wrongFence.Diagnostics);
        Assert.Null(wrongFence.Renewal);
        Assert.Equal(Start.AddSeconds(10).UtcDateTime, Assert.Single((await Inspect(client, "handoff")).Attempts!).ExpiresAt);

        var renewed = await Beat(client, first, proof);
        Assert.Empty(renewed.Diagnostics);
        Assert.Equal(lease.LeaseId, renewed.Renewal?.LeaseId);
        Assert.Equal(Start.AddSeconds(16).UtcDateTime, renewed.Renewal?.ExpiresAt);
        var history = Assert.Single((await Inspect(client, "handoff")).Attempts!);
        Assert.Equal(lease.FencingToken, history.FencingToken);
        Assert.Equal(renewed.Renewal?.ExpiresAt, history.ExpiresAt);

        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal("leased", (await Inspect(client, "handoff")).State);
        var staleAtBoundary = await Beat(client, first, proof);
        Assert.Equal(["stale-attempt"], staleAtBoundary.Diagnostics);
        Assert.Null(staleAtBoundary.Renewal);
        Assert.Equal("queued", (await Inspect(client, "handoff")).State);
        var replacement = await Claim(client, second);
        Assert.Equal(lease.FencingToken + 1, replacement.FencingToken);
        Assert.NotEqual(lease.LeaseId, replacement.LeaseId);
        Assert.NotEqual(lease.AttemptId, replacement.AttemptId);
        var staleAfterReplacement = await Beat(client, first, proof);
        Assert.Equal(["stale-attempt"], staleAfterReplacement.Diagnostics);
        Assert.Null(staleAfterReplacement.Renewal);

        var attempts = (await Inspect(client, "handoff")).Attempts!;
        Assert.Collection(attempts,
            retired =>
            {
                Assert.Equal(lease.LeaseId, retired.LeaseId);
                Assert.Equal("expired", retired.State);
                Assert.Equal(Start.AddSeconds(16).UtcDateTime, retired.FinishedAt);
                Assert.Equal("lease-expired", retired.Reason);
            },
            active =>
            {
                Assert.Equal(replacement.LeaseId, active.LeaseId);
                Assert.Equal("leased", active.State);
                Assert.Null(active.FinishedAt);
            });

        var events = database.Events().Where(item => item.GetProperty("taskId").GetString() == "handoff").ToArray();
        Assert.Equal(["TaskCreated", "TaskAssigned", "HeartbeatReceived", "TaskLeaseExpired", "TaskRequeued", "TaskAssigned"],
            events.Select(item => item.GetProperty("eventType").GetString()));
        var recordedRenewal = events[2].GetProperty("payload").GetProperty("renewal");
        Assert.Equal(lease.LeaseId, recordedRenewal.GetProperty("leaseId").GetString());
        Assert.Equal(renewed.Renewal?.ExpiresAt, recordedRenewal.GetProperty("expiresAt").GetDateTime());
        Assert.Equal(lease.AttemptId, events[2].GetProperty("attemptId").GetString());
        Assert.Single(database.Events(), item => item.GetProperty("eventType").GetString() == "HeartbeatReceived"
            && item.GetProperty("payload").TryGetProperty("renewal", out _));
        Assert.Equal(lease.AttemptId, events[3].GetProperty("attemptId").GetString());
        Assert.True(events[3].GetProperty("payload").GetProperty("willRetry").GetBoolean());
        Assert.Equal(Start.AddSeconds(16).UtcDateTime, events[3].GetProperty("timestamp").GetDateTime());
    }

    [Fact]
    public async Task Deadline_beats_poison_and_queued_tasks_also_expire()
    {
        using var database = new LeaseDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock);
        using var client = server.CreateClient();
        var first = await Register(client, "worker-one");
        var second = await Register(client, "worker-two");
        await Submit(client, Manifest("deadline", priority: 10, maxAttempts: 1, deadlineSeconds: 5));
        await Submit(client, Manifest("poison", maxAttempts: 1));
        await Submit(client, Manifest("unclaimed", deadlineSeconds: 5) with { RequiredCapabilities = ["different"] });

        var capped = await Claim(client, first);
        Assert.Equal("deadline", capped.Task.TaskId);
        Assert.Equal(Start.AddSeconds(5).UtcDateTime, capped.ExpiresAt);
        Assert.Equal("poison", (await Claim(client, second)).Task.TaskId);
        clock.Advance(TimeSpan.FromSeconds(2));
        var renewal = await Beat(client, first, new LeaseProof(capped.LeaseId, capped.FencingToken));
        Assert.Equal(capped.ExpiresAt, renewal.Renewal?.ExpiresAt);
        clock.Advance(TimeSpan.FromSeconds(3));
        var deadlineBeat = await Beat(client, first, new LeaseProof(capped.LeaseId, capped.FencingToken));
        Assert.Equal(["stale-attempt"], deadlineBeat.Diagnostics);
        Assert.Equal("expired", (await Inspect(client, "deadline")).State);
        Assert.Equal("expired", (await Inspect(client, "unclaimed")).State);
        Assert.Empty((await Inspect(client, "unclaimed")).Attempts!);
        clock.Advance(TimeSpan.FromSeconds(5));
        using (var exhausted = await Acquire(client, second))
        {
            Assert.Equal(HttpStatusCode.NoContent, exhausted.StatusCode);
        }

        Assert.Equal("failed", (await Inspect(client, "poison")).State);
        using (var repeat = await Acquire(client, second))
        {
            Assert.Equal(HttpStatusCode.NoContent, repeat.StatusCode);
        }

        var events = database.Events();
        var completed = events.Where(item => item.GetProperty("taskId").GetString() == "deadline").ToArray();
        Assert.Equal(["TaskCreated", "TaskAssigned", "HeartbeatReceived", "TaskLeaseExpired", "TaskExpired"],
            completed.Select(item => item.GetProperty("eventType").GetString()));
        Assert.False(completed[3].GetProperty("payload").GetProperty("willRetry").GetBoolean());
        Assert.Single(events, item => item.GetProperty("eventType").GetString() == "TaskPoisoned");
        Assert.Single(events, item => item.GetProperty("eventType").GetString() == "TaskExpired"
            && item.GetProperty("taskId").GetString() == "unclaimed");
    }

    [Fact]
    public async Task Restart_preserves_current_fence_and_shorter_ttl_does_not_shorten_a_live_lease()
    {
        using var database = new LeaseDatabase();
        var clock = new FakeTimeProvider(Start);
        WorkerRegistration worker;
        LeaseAcquisition lease;
        string stream;
        using (var original = CreateServer(database, clock))
        using (var client = original.CreateClient())
        {
            worker = await Register(client, "worker-one");
            await Submit(client, Manifest("restart"));
            lease = await Claim(client, worker);
            stream = Assert.IsType<string>(database.Query("SELECT stream_id FROM relay_stream;"));
        }

        clock.Advance(TimeSpan.FromSeconds(1));
        using var restarted = CreateServer(database, clock, leaseSeconds: 2);
        using var resumed = restarted.CreateClient();
        var unchanged = await Beat(resumed, worker, new LeaseProof(lease.LeaseId, lease.FencingToken));
        Assert.Equal(lease.ExpiresAt, unchanged.Renewal?.ExpiresAt);
        Assert.Equal(lease.FencingToken, Assert.Single((await Inspect(resumed, "restart")).Attempts!).FencingToken);
        Assert.Equal(stream, database.Query("SELECT stream_id FROM relay_stream;"));
        Assert.Equal(5L, database.Query("SELECT last_sequence FROM relay_stream;"));
        using var acquire = await Acquire(resumed, worker);
        Assert.Equal(HttpStatusCode.NoContent, acquire.StatusCode);
    }

    [Fact]
    public async Task Journal_failure_rolls_back_sweep_assignment_attempt_and_sequence()
    {
        using var database = new LeaseDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock);
        using var client = server.CreateClient();
        var first = await Register(client, "worker-one");
        var second = await Register(client, "worker-two");
        await Submit(client, Manifest("rollback"));
        var prior = await Claim(client, first);
        var sequence = Assert.IsType<long>(database.Query("SELECT last_sequence FROM relay_stream;"));
        database.Query("""
            CREATE TRIGGER reject_assignment BEFORE INSERT ON relay_events
            WHEN json_extract(NEW.event_json, '$.eventType') = 'TaskAssigned'
            BEGIN SELECT RAISE(ABORT, 'synthetic journal failure'); END;
            """);

        clock.Advance(TimeSpan.FromSeconds(10));
        using (var failed = await Acquire(client, second))
        {
            await AssertError(failed, HttpStatusCode.ServiceUnavailable, "not-ready");
        }

        var preserved = await Inspect(client, "rollback");
        Assert.Equal("leased", preserved.State);
        Assert.Equal(1, preserved.AttemptCount);
        Assert.Null(Assert.Single(preserved.Attempts!).FinishedAt);
        Assert.Equal(sequence, database.Query("SELECT last_sequence FROM relay_stream;"));
        Assert.Equal(sequence, database.Query("SELECT count(*) FROM relay_events;"));

        database.Query("DROP TRIGGER reject_assignment;");
        var replacement = await Claim(client, second);
        Assert.Equal(prior.FencingToken + 1, replacement.FencingToken);
        Assert.Equal(sequence + 3, database.Query("SELECT last_sequence FROM relay_stream;"));
        Assert.Equal(sequence + 3, database.Query("SELECT count(*) FROM relay_events;"));
    }

    [Fact]
    public async Task Rejected_requests_do_not_sweep_and_an_offline_worker_must_heartbeat_before_claiming()
    {
        using var database = new LeaseDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock);
        using var client = server.CreateClient();
        var first = await Register(client, "worker-one");
        var second = await Register(client, "worker-two");
        await Submit(client, Manifest("due", deadlineSeconds: 30));
        await Submit(client, Manifest("next"));
        var sequence = database.Query("SELECT last_sequence FROM relay_stream;");
        clock.Advance(TimeSpan.FromSeconds(60));

        using (var unauthorized = await Send(client, HttpMethod.Post, HeartbeatRoute(first.WorkerId), null, new { }))
        {
            await AssertError(unauthorized, HttpStatusCode.Unauthorized, "unauthorized");
        }

        using (var mismatched = await Send(client, HttpMethod.Post, HeartbeatRoute(second.WorkerId), first.Token, new { }))
        {
            await AssertError(mismatched, HttpStatusCode.Forbidden, "worker-mismatch");
        }

        foreach (var body in new[] { "{", "null", """{"activeLease":null}""",
                     """{"activeLease":{"leaseId":"x"}}""", """{"activeLease":{"leaseId":"x","fencingToken":"1"}}""" })
        {
            using var malformed = await Send(client, HttpMethod.Post, HeartbeatRoute(first.WorkerId), first.Token,
                json: body);
            await AssertError(malformed, HttpStatusCode.BadRequest, "invalid-request");
        }

        Assert.Equal(sequence, database.Query("SELECT last_sequence FROM relay_stream;"));
        Assert.Equal("queued", (await Inspect(client, "due")).State);
        using (var offline = await Acquire(client, first))
        {
            Assert.Equal(HttpStatusCode.NoContent, offline.StatusCode);
        }

        Assert.Equal("expired", (await Inspect(client, "due")).State);
        var beat = await Beat(client, first);
        Assert.Equal("online", beat.State);
        Assert.Empty(beat.Diagnostics);
        Assert.Null(beat.Renewal);
        Assert.Equal("next", (await Claim(client, first)).Task.TaskId);
    }

    private static TaskManifest Manifest(
        string id, int priority = 0, int maxAttempts = 3, int deadlineSeconds = 120) =>
        new(id, "Synthetic lease test", new string('a', 40), "fixture", ["src/**"], ["dotnet"], [],
            priority, maxAttempts, Start.AddSeconds(deadlineSeconds).UtcDateTime.ToString("O"), "fixture-correlation");

    private static async Task Submit(HttpClient client, TaskManifest manifest)
    {
        using var response = await Send(client, HttpMethod.Post, "/tasks", Operator, manifest, idempotencyKey: manifest.TaskId);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<WorkerRegistration> Register(HttpClient client, string workerId, string[]? capabilities = null)
    {
        using var response = await Send(client, HttpMethod.Post, "/workers/register", Bootstrap(workerId),
            new WorkerRegistrationRequest(capabilities ?? ["dotnet"], "builder", "fixture-runner"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Assert.IsType<WorkerRegistration>(await response.Content.ReadFromJsonAsync<WorkerRegistration>(Cancellation));
    }

    private static string Bootstrap(string id) => "fixture-enrollment-" + id;
    private static string HeartbeatRoute(string id) => $"/workers/{id}/heartbeat";

    private static Task<HttpResponseMessage> Acquire(HttpClient client, WorkerRegistration worker) =>
        Send(client, HttpMethod.Post, $"/workers/{worker.WorkerId}/leases/acquire", worker.Token);

    private static async Task<LeaseAcquisition> Claim(HttpClient client, WorkerRegistration worker)
    {
        using var response = await Acquire(client, worker);
        return await ReadClaim(response);
    }

    private static async Task<LeaseAcquisition> ReadClaim(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Assert.IsType<LeaseAcquisition>(await response.Content.ReadFromJsonAsync<LeaseAcquisition>(Cancellation));
    }

    private static async Task<WorkerHeartbeat> Beat(HttpClient client, WorkerRegistration worker, LeaseProof? proof = null)
    {
        using var response = await Send(client, HttpMethod.Post, HeartbeatRoute(worker.WorkerId), worker.Token,
            proof is null ? new { } : new { activeLease = proof });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Assert.IsType<WorkerHeartbeat>(await response.Content.ReadFromJsonAsync<WorkerHeartbeat>(Cancellation));
    }

    private static async Task<TaskView> Inspect(HttpClient client, string task)
    {
        using var response = await Send(client, HttpMethod.Get, "/tasks/" + Uri.EscapeDataString(task), Operator);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Assert.IsType<TaskView>(await response.Content.ReadFromJsonAsync<TaskView>(Cancellation));
    }

    private static async Task AssertError(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancellation));
        Assert.Equal(code, body.RootElement.GetProperty("code").GetString());
    }

    private static async Task<HttpResponseMessage> Send(
        HttpClient client, HttpMethod method, string route, string? bearer, object? body = null,
        string? json = null, string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, route);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }
        return await client.SendAsync(request, Cancellation);
    }

    private static WebApplicationFactory<Program> CreateServer(
        LeaseDatabase database, TimeProvider clock, int leaseSeconds = 10)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Relay"] = database.ConnectionString,
            ["Relay:LeaseTtlSeconds"] = leaseSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Relay:WorkerOfflineAfterSeconds"] = "60",
            ["Relay:Operators:fixture:Bearer"] = Operator,
            ["Relay:Workspaces:fixture:WriteRoots:0"] = "src"
        };
        foreach (var worker in new[] { "worker-one", "worker-two" })
        {
            var prefix = "Relay:WorkerEnrollments:" + worker;
            settings[prefix + ":BootstrapBearer"] = Bootstrap(worker);
            settings[prefix + ":MachineId"] = "fixture-machine";
            settings[prefix + ":AgentId"] = worker + "-agent";
            settings[prefix + ":Capabilities:0"] = "dotnet";
            settings[prefix + ":Capabilities:1"] = "git";
        }

        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(settings));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(clock);
            });
        });
    }

    private sealed class LeaseDatabase : IDisposable
    {
        private readonly string path = Path.Combine(AppContext.BaseDirectory, $"relay-leases-{Guid.NewGuid():N}.db");
        public string ConnectionString => new SqliteConnectionStringBuilder
        {
            DataSource = path, Pooling = false, DefaultTimeout = 1
        }.ToString();

        public LeaseDatabase() => DatabaseReadiness.Initialize(ConnectionString);

        public object? Query(string sql)
        {
            using var connection = RelayDatabase.OpenExisting(ConnectionString);
            using var command = new SqliteCommand(sql, connection);
            return command.ExecuteScalar();
        }

        public JsonElement[] Events()
        {
            using var connection = RelayDatabase.OpenExisting(ConnectionString);
            using var command = new SqliteCommand("SELECT event_json FROM relay_events ORDER BY sequence;", connection);
            using var reader = command.ExecuteReader();
            var events = new List<JsonElement>();
            while (reader.Read())
            {
                using var json = JsonDocument.Parse(reader.GetString(0));
                if (json.RootElement.TryGetProperty("taskId", out _))
                {
                    events.Add(json.RootElement.Clone());
                }
            }

            return events.ToArray();
        }

        public void Dispose() => File.Delete(path);
    }

    private sealed class ClaimGateClock : TimeProvider, IDisposable
    {
        private readonly FakeTimeProvider clock = new(Start);
        private readonly TaskCompletionSource first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim released = new();
        private int armed;
        public Task WriteAuthorityAcquired => first.Task;

        public void Arm() => Interlocked.Exchange(ref armed, 1);

        public override DateTimeOffset GetUtcNow()
        {
            if (Interlocked.Exchange(ref armed, 0) == 1)
            {
                first.TrySetResult();
                if (!released.Wait(TimeSpan.FromSeconds(15)))
                {
                    throw new TimeoutException("The test did not release the first claimant.");
                }
            }

            return clock.GetUtcNow();
        }

        public void Advance(TimeSpan elapsed) => clock.Advance(elapsed);
        public void Release() => released.Set();
        public void Dispose() => released.Dispose();
    }
}
