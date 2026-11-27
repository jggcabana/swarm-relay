using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Relay.Contracts.Leases;
using Relay.Contracts.Messages;
using Relay.Simulator;

public sealed partial class WorkerRegistrationTests
{
    [Theory]
    [InlineData(MockBehavior.Success, 1000, "completed", 3)]
    [InlineData(MockBehavior.Success, 1, "completed", 3)]
    [InlineData(MockBehavior.Stall, 1000, "failed", 0)]
    [InlineData(MockBehavior.IdleWithWork, 1000, "failed", 0)]
    [InlineData(MockBehavior.Exhaustion, 1000, "failed", 0)]
    public async Task Controller_fans_out_fenced_scripts_and_reports_load_and_messages(
        MockBehavior behavior, int budget, string outcome, int steps)
    {
        using var database = new WorkerDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock,
            ("Relay:Workspaces:fixture:WriteRoots:0", "src"),
            ("Relay:WorkerEnrollments:worker-one:LeaseCapacity", "2"),
            ("Relay:WorkerTokenTtlSeconds", "3"));
        using var relay = server.CreateClient();
        await SubmitWorkerTask(relay);
        await SubmitControllerTask(relay, "second-task");
        await SubmitControllerTask(relay, "waiting-task");
        database.Query("UPDATE relay_tasks SET attempt_count = 1 WHERE task_id = 'synthetic-control-task';");
        await SubmitControllerMessage(relay);
        using var inbox = new ScriptedInbox(relay);
        using var client = new HttpClient(inbox) { BaseAddress = relay.BaseAddress };
        var worker = new MockWorker(client, clock, MockOptions(behavior) with
        { ControllerMode = true, Capacity = 2, UsageBudget = budget });
        await worker.RegisterAsync(FirstBootstrap, Cancellation);
        await worker.TickAsync(Cancellation);
        Assert.Equal(2L, CountEvents(database, "TaskAssigned"));
        for (var i = 0; i < 11; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await worker.TickAsync(Cancellation);
            if (i == 0)
            {
                Assert.Equal(behavior == MockBehavior.Exhaustion ? 0L : 2L,
                    database.Query("SELECT count(*) FROM relay_leases WHERE finished_at IS NULL;"));
                Assert.Equal(behavior == MockBehavior.IdleWithWork ? 0 : 2,
                    inbox.Loads.Last().GetProperty("activeSubagents").GetInt32());
                Assert.Equal(2, inbox.Loads.Last().GetProperty("assignedTasks").GetInt32());
            }
        }
        Assert.Equal(outcome, database.Query("SELECT state FROM relay_tasks WHERE task_id = 'synthetic-control-task';"));
        Assert.Equal(outcome, database.Query("SELECT state FROM relay_tasks WHERE task_id = 'second-task';"));
        Assert.Equal(0L, CountEvents(database, "ResultRejected"));
        Assert.True(inbox.Messages.Count(m => m.Type == "STATUS") >= 2);
        Assert.Equal(behavior is MockBehavior.Stall or MockBehavior.IdleWithWork,
            inbox.Messages.Any(m => m.Type == "QUESTION"));
        Assert.True(inbox.Acks > 0);
        Assert.Equal(1L, CountEvents(database, "MessageAcknowledged"));
        Assert.True(CountEvents(database, "AgentMessageSent") >= 3);
        Assert.True(inbox.Loads.Count > 0);
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_events WHERE json_extract(event_json, '$.eventType') = 'TaskProgressReported' AND json_extract(event_json, '$.payload.subagentId') IS NULL;"));
        Assert.Equal("controller", database.Query("SELECT json_extract(event_json, '$.payload.role') FROM relay_events WHERE json_extract(event_json, '$.eventType') = 'AgentRegistered' LIMIT 1;"));
        Assert.Equal("opus-5.5 medium (simulated)", database.Query("SELECT json_extract(event_json, '$.payload.runtime') FROM relay_events WHERE json_extract(event_json, '$.eventType') = 'AgentRegistered' LIMIT 1;"));
        Assert.Equal(steps, inbox.ProgressByTask.GetValueOrDefault("synthetic-control-task"));
        Assert.Equal(1L, CountEvents(database, "AgentRegistered"));
        Assert.Equal(2L, database.Query("SELECT fencing_token FROM relay_leases WHERE task_id = 'synthetic-control-task' LIMIT 1;"));
        if (budget == 1 || behavior == MockBehavior.Exhaustion)
        {
            Assert.True(worker.Exhausted);
            Assert.Equal(2L, CountEvents(database, "TaskAssigned"));
            Assert.Equal("queued", database.Query("SELECT state FROM relay_tasks WHERE task_id = 'waiting-task';"));
        }
    }

    [Fact]
    public async Task Controller_registration_rejection_reports_status_and_error_code()
    {
        using var database = new WorkerDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock,
            ("Relay:WorkerEnrollments:worker-one:LeaseCapacity", "1"));
        using var client = server.CreateClient();
        var worker = new MockWorker(client, clock, MockOptions(MockBehavior.Success) with
        { ControllerMode = true, Capacity = 2 });
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => worker.RegisterAsync(FirstBootstrap, Cancellation));
        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        Assert.Contains("HTTP 403, code capacity-not-granted", error.Message);
        Assert.DoesNotContain(FirstBootstrap, error.Message);
    }

    [Fact]
    public async Task Controller_retries_transients_and_lost_completion_without_duplicate_outcomes()
    {
        using var database = new WorkerDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock, ("Relay:Workspaces:fixture:WriteRoots:0", "src"));
        using var relay = server.CreateClient();
        await SubmitWorkerTask(relay);
        await SubmitControllerMessage(relay);
        using var handler = new ScriptedInbox(relay) { HeartbeatFailures = 1, LoseCompletion = true, AckFailures = 1 };
        using var client = new HttpClient(handler) { BaseAddress = relay.BaseAddress };
        var worker = new MockWorker(client, clock, MockOptions(MockBehavior.Success) with
        { ControllerMode = true, TaskTimeout = TimeSpan.FromSeconds(20) });
        await worker.RegisterAsync(FirstBootstrap, Cancellation);
        for (var i = 0; i < 12; i++)
        {
            await worker.TickAsync(Cancellation);
            clock.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.Equal(1L, CountEvents(database, "TaskAssigned"));
        Assert.Equal(1L, CountEvents(database, "TaskCompleted"));
        Assert.Equal(0L, CountEvents(database, "ResultRejected"));
        Assert.Single(handler.Messages, m => m.Type == "STATUS");
        Assert.Equal(2, handler.CompletionCalls);
        Assert.Equal(2, handler.Acks);
        Assert.Equal(1L, CountEvents(database, "MessageAcknowledged"));
        Assert.Equal(2L, CountEvents(database, "AgentMessageSent"));
    }

    [Fact]
    public async Task Controller_reregisters_after_401_and_finishes_the_live_lease_once()
    {
        using var database = new WorkerDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock, ("Relay:Workspaces:fixture:WriteRoots:0", "src"));
        using var relay = server.CreateClient();
        await SubmitWorkerTask(relay);
        using var handler = new ScriptedInbox(relay);
        using var client = new HttpClient(handler) { BaseAddress = relay.BaseAddress };
        var worker = new MockWorker(client, clock, MockOptions(MockBehavior.Success) with { ControllerMode = true });
        await worker.RegisterAsync(FirstBootstrap, Cancellation);
        await worker.TickAsync(Cancellation);
        Assert.Single(handler.Acquisitions);
        handler.UnauthorizedHeartbeats = 1;
        clock.Advance(TimeSpan.FromSeconds(1));
        await worker.TickAsync(Cancellation);
        Assert.Equal(1, handler.RegistrationCalls); // The 401 schedules registration for the next tick.
        Assert.Equal(1, handler.RejectedHeartbeats);
        await worker.TickAsync(Cancellation);
        Assert.Equal(2, handler.RegistrationCalls);
        for (var i = 0; i < 4; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await worker.TickAsync(Cancellation);
        }
        // Token-only rotation is not a metadata change and deliberately emits no AgentRegistered.
        Assert.Equal(1L, CountEvents(database, "AgentRegistered"));
        Assert.Equal(1L, CountEvents(database, "TaskAssigned"));
        Assert.Equal(1L, CountEvents(database, "TaskCompleted"));
        Assert.Equal(0L, CountEvents(database, "ResultRejected"));
        Assert.Equal(0L, CountEvents(database, "TaskLeaseExpired"));
        Assert.Equal([HttpStatusCode.OK], handler.CompletionStatuses);
        Assert.Single(handler.Messages, m => m.Type == "STATUS");
        Assert.Equal("completed", database.Query("SELECT state FROM relay_tasks;"));
    }

    [Fact]
    public async Task Controller_abandons_expired_pending_result_after_reregistration_and_completes_requeued_attempt()
    {
        using var database = new WorkerDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock, ("Relay:Workspaces:fixture:WriteRoots:0", "src"));
        using var relay = server.CreateClient();
        await SubmitWorkerTask(relay);
        using var handler = new ScriptedInbox(relay);
        using var client = new HttpClient(handler) { BaseAddress = relay.BaseAddress };
        var worker = new MockWorker(client, clock, MockOptions(MockBehavior.Success) with
        { ControllerMode = true, TaskTimeout = TimeSpan.FromSeconds(60) });
        await worker.RegisterAsync(FirstBootstrap, Cancellation);
        await worker.TickAsync(Cancellation);
        var original = Assert.Single(handler.Acquisitions);
        for (var i = 0; i < 3; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await worker.TickAsync(Cancellation);
        }
        // Fail before forwarding completion: retain a pending result without a durable outcome.
        handler.RejectCompletionOnce = true;
        clock.Advance(TimeSpan.FromSeconds(1));
        await worker.TickAsync(Cancellation);
        Assert.Equal([HttpStatusCode.ServiceUnavailable], handler.CompletionStatuses);
        Assert.Equal(0L, CountEvents(database, "TaskCompleted"));
        handler.UnauthorizedHeartbeats = 1;
        await worker.TickAsync(Cancellation);
        Assert.Equal(1, handler.RejectedHeartbeats);
        Assert.Equal(1, handler.RegistrationCalls);
        // Use the server's actual expiry, rather than rely on configuration overlay ordering.
        var expiry = (long)database.Query("SELECT expires_at FROM relay_leases WHERE finished_at IS NULL;")!;
        clock.Advance(new DateTimeOffset(expiry, TimeSpan.Zero) - clock.GetUtcNow() + TimeSpan.FromSeconds(1));
        await worker.TickAsync(Cancellation);
        Assert.Equal(2, handler.RegistrationCalls);
        Assert.Equal(1L, CountEvents(database, "TaskLeaseExpired"));
        Assert.Equal(1L, CountEvents(database, "ResultRejected"));
        Assert.Equal([HttpStatusCode.ServiceUnavailable, HttpStatusCode.Conflict], handler.CompletionStatuses);
        Assert.Equal(2, handler.Acquisitions.Count);
        var replacement = handler.Acquisitions[1];
        Assert.Equal(original.Task.TaskId, replacement.Task.TaskId);
        Assert.NotEqual(original.LeaseId, replacement.LeaseId);
        Assert.True(replacement.FencingToken > original.FencingToken);
        Assert.DoesNotContain(handler.Messages, m => m.Type == "STATUS"); // No completion announcement for abandoned authority.
        for (var i = 0; i < 4; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await worker.TickAsync(Cancellation);
        }
        Assert.Equal(1L, CountEvents(database, "TaskCompleted"));
        Assert.Equal(2L, CountEvents(database, "TaskAssigned"));
        Assert.Equal(1L, CountEvents(database, "ResultRejected")); // Never retries the abandoned fence again.
        Assert.Equal([HttpStatusCode.ServiceUnavailable, HttpStatusCode.Conflict, HttpStatusCode.OK], handler.CompletionStatuses);
        Assert.Single(handler.Messages, m => m.Type == "STATUS");
        Assert.Equal("completed", database.Query("SELECT state FROM relay_tasks;"));
    }

    private static async Task SubmitControllerTask(HttpClient client, string id)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/tasks");
        request.Headers.Authorization = new("Bearer", OperatorBearer);
        request.Headers.Add("Idempotency-Key", id);
        request.Content = JsonContent.Create(new Relay.Contracts.Tasks.TaskManifest(id, "Synthetic script",
            new string('a', 40), "fixture", ["src/**"], [], [], -1, 1,
            Start.AddMinutes(5).UtcDateTime.ToString("O"), null));
        using var response = await client.SendAsync(request, Cancellation);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task SubmitControllerMessage(HttpClient client)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/messages");
        request.Headers.Authorization = new("Bearer", OperatorBearer);
        request.Headers.Add("Idempotency-Key", "synthetic-inbox-work");
        request.Content = JsonContent.Create(new MessageRequest("WORK", "machine", "fixture-machine",
            "Synthetic receipt only; never execute payload text", "synthetic-control-task"));
        using var response = await client.SendAsync(request, Cancellation);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    // Observe real controller routes and inject only transport failures.
    private sealed class ScriptedInbox(HttpClient relay) : HttpMessageHandler
    {
        public List<MessageRequest> Messages { get; } = [];
        public List<JsonElement> Loads { get; } = [];
        public Dictionary<string, int> ProgressByTask { get; } = [];
        private readonly Dictionary<string, string> tasks = [];
        public int Acks;
        public int AckFailures;
        public int HeartbeatFailures;
        public bool LoseCompletion;
        public int CompletionCalls;
        public int RegistrationCalls;
        public int UnauthorizedHeartbeats;
        public int RejectedHeartbeats;
        public bool RejectCompletionOnce;
        public List<LeaseAcquisition> Acquisitions { get; } = [];
        public List<HttpStatusCode> CompletionStatuses { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/complete", StringComparison.Ordinal))
            {
                CompletionCalls++;
                if (RejectCompletionOnce)
                {
                    RejectCompletionOnce = false;
                    CompletionStatuses.Add(HttpStatusCode.ServiceUnavailable);
                    return new(HttpStatusCode.ServiceUnavailable);
                }
            }
            if (path.EndsWith("/ack", StringComparison.Ordinal))
            {
                Acks++;
                if (AckFailures-- > 0) throw new HttpRequestException("Synthetic transport failure");
            }
            if (path.EndsWith("/heartbeat", StringComparison.Ordinal))
            {
                if (UnauthorizedHeartbeats-- > 0)
                {
                    RejectedHeartbeats++;
                    return new(HttpStatusCode.Unauthorized);
                }
                if (HeartbeatFailures-- > 0) return new(HttpStatusCode.ServiceUnavailable);
                var body = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
                Loads.Add(body.GetProperty("load").Clone());
                foreach (var agent in body.GetProperty("load").GetProperty("subagents").EnumerateArray())
                    Assert.Equal("sol6.1 (simulated)", agent.GetProperty("runtime").GetString());
            }
            using var forwarded = new HttpRequestMessage(request.Method, request.RequestUri);
            foreach (var header in request.Headers) forwarded.Headers.TryAddWithoutValidation(header.Key, header.Value);
            if (request.Content is not null)
            {
                forwarded.Content = new ByteArrayContent(await request.Content.ReadAsByteArrayAsync(cancellationToken));
                forwarded.Content.Headers.ContentType = request.Content.Headers.ContentType;
            }
            var response = await relay.SendAsync(forwarded, cancellationToken);
            // Buffer so the handler can inspect the body and the client can still read it.
            await response.Content.LoadIntoBufferAsync(cancellationToken);
            if (path == "/workers/register" && response.IsSuccessStatusCode) RegistrationCalls++;
            if (path == "/messages" && response.IsSuccessStatusCode)
                Messages.Add((await request.Content!.ReadFromJsonAsync<MessageRequest>(cancellationToken))!);
            if (path.EndsWith("/acquire", StringComparison.Ordinal) && response.StatusCode == HttpStatusCode.OK)
            {
                // Read the buffered bytes, not the cached stream, so the client can still deserialize it.
                var lease = System.Text.Json.JsonSerializer.Deserialize<LeaseAcquisition>(
                    await response.Content.ReadAsByteArrayAsync(cancellationToken), System.Text.Json.JsonSerializerOptions.Web)!;
                tasks[lease.LeaseId] = lease.Task.TaskId;
                Acquisitions.Add(lease);
            }
            if (path.EndsWith("/progress", StringComparison.Ordinal) && response.IsSuccessStatusCode)
            {
                var id = tasks[path.Split('/')[2]];
                ProgressByTask[id] = ProgressByTask.GetValueOrDefault(id) + 1;
            }
            if (path.EndsWith("/complete", StringComparison.Ordinal))
            {
                CompletionStatuses.Add(response.StatusCode);
                if (LoseCompletion)
                {
                    LoseCompletion = false;
                    response.Dispose();
                    throw new HttpRequestException("Synthetic lost response");
                }
            }
            return response;
        }
    }
}

public sealed class WorkerCommandLineTests
{
    [Fact]
    public void Parses_flags_and_preserves_legacy_defaults()
    {
        var (_, original) = WorkerCommandLine.Parse(["http://localhost:5050", "mock-one", "Success", "9"]);
        Assert.False(original.ControllerMode);
        Assert.Equal(9, original.Seed);
        var (_, options) = WorkerCommandLine.Parse(["http://localhost:5050", "mock-one", "IdleWithWork", "9",
            "--controller", "--capacity", "3", "--budget", "50", "--task-timeout-seconds", "8",
            "--run-timeout-seconds", "20", "--http-timeout-seconds", "2", "--tick-ms", "500"]);
        Assert.True(options.ControllerMode);
        Assert.Equal(3, options.Capacity);
        Assert.Equal(50, options.UsageBudget);
        Assert.Equal(TimeSpan.FromSeconds(8), options.TaskTimeout);
        Assert.Equal(TimeSpan.FromSeconds(20), options.RunTimeout);
        Assert.Equal(TimeSpan.FromSeconds(2), options.HttpTimeout);
        Assert.Equal(TimeSpan.FromMilliseconds(500), options.TickInterval);
    }

    [Theory]
    [InlineData("--capacity", "17")]
    [InlineData("--budget", "0")]
    [InlineData("--task-timeout-seconds", "1")]
    [InlineData("--run-timeout-seconds", "0")]
    [InlineData("--http-timeout-seconds", "0")]
    [InlineData("--unknown", "1")]
    public void Rejects_invalid_flags(string flag, string value) => Assert.Throws<ArgumentException>(() =>
        WorkerCommandLine.Parse(["http://localhost:5050", "mock-one", flag, value]));
}
