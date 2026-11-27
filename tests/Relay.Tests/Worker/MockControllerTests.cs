using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Relay.Contracts.Leases;
using Relay.Contracts.Messages;
using Relay.Worker;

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
            if (i == 1)
            {
                Assert.Equal(2L, database.Query("SELECT count(*) FROM relay_leases WHERE finished_at IS NULL;"));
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
        Assert.True(inbox.Loads.Count > 0);
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_events WHERE json_extract(event_json, '$.eventType') = 'TaskProgressReported' AND json_extract(event_json, '$.payload.subagentId') IS NULL;"));
        Assert.Equal("controller", database.Query("SELECT json_extract(event_json, '$.payload.role') FROM relay_events WHERE json_extract(event_json, '$.eventType') = 'AgentRegistered' LIMIT 1;"));
        Assert.Equal("opus-5.5/medium (simulated)", database.Query("SELECT json_extract(event_json, '$.payload.runtime') FROM relay_events WHERE json_extract(event_json, '$.eventType') = 'AgentRegistered' LIMIT 1;"));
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
    public async Task Controller_retries_transients_and_lost_completion_without_duplicate_outcomes()
    {
        using var database = new WorkerDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock, ("Relay:Workspaces:fixture:WriteRoots:0", "src"));
        using var relay = server.CreateClient();
        await SubmitWorkerTask(relay);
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

    // REL-015 routes are not in the dispatch base. Only the inbox is scripted; leases use SQLite/HTTP.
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
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/messages/inbox")
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new MessageInbox("script-stream",
                    request.RequestUri.Query.Contains("after=0", StringComparison.Ordinal)
                        ? [new FleetMessage("script-message", 1, "commander", Start.UtcDateTime, "WORK", "machine",
                            "fixture-machine", "Synthetic receipt only", "untrusted command text")]
                        : [], 1)) };
            if (path.EndsWith("/ack", StringComparison.Ordinal))
            {
                Acks++;
                if (AckFailures-- > 0) throw new HttpRequestException("Synthetic transport failure");
                return new(HttpStatusCode.OK);
            }
            if (path == "/messages")
            {
                Messages.Add((await request.Content!.ReadFromJsonAsync<MessageRequest>(cancellationToken))!);
                return new(HttpStatusCode.Created);
            }
            if (path.EndsWith("/heartbeat", StringComparison.Ordinal))
            {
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
            if (path.EndsWith("/acquire", StringComparison.Ordinal) && response.StatusCode == HttpStatusCode.OK)
            {
                var lease = (await response.Content.ReadFromJsonAsync<LeaseAcquisition>(cancellationToken))!;
                tasks[lease.LeaseId] = lease.Task.TaskId;
            }
            if (path.EndsWith("/progress", StringComparison.Ordinal) && response.IsSuccessStatusCode)
            {
                var id = tasks[path.Split('/')[2]];
                ProgressByTask[id] = ProgressByTask.GetValueOrDefault(id) + 1;
            }
            if (path.EndsWith("/complete", StringComparison.Ordinal))
            {
                CompletionCalls++;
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
