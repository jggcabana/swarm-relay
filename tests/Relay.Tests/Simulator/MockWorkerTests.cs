using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Time.Testing;
using Relay.Contracts.Tasks;
using Relay.Simulator;

public sealed partial class WorkerRegistrationTests
{
    private static WorkerOptions MockOptions(MockBehavior behavior) => new()
    {
        WorkerId = "worker-one", Capabilities = ["dotnet"], Behavior = behavior,
        TaskTimeout = TimeSpan.FromSeconds(8), RunTimeout = TimeSpan.FromSeconds(12)
    };

    [Theory]
    [InlineData(MockBehavior.Success, "completed")]
    [InlineData(MockBehavior.Failure, "failed")]
    [InlineData(MockBehavior.Stall, "failed")]
    [InlineData(MockBehavior.Hang, "failed")]
    [InlineData(MockBehavior.Exhaustion, "failed")]
    public async Task Mock_worker_executes_bounded_scenarios_with_flagged_telemetry(MockBehavior behavior, string expected)
    {
        using var database = new WorkerDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock,
            ("Relay:Workspaces:fixture:WriteRoots:0", "src"),
            ("Relay:LeaseTtlSeconds", "4"), ("Relay:WorkerStallAfterSeconds", "2"));
        using var client = server.CreateClient();
        await SubmitWorkerTask(client);
        // Exercise actual seeded selection for each behavior, independently of enum overrides.
        var options = MockOptions(behavior) with { Behavior = null };
        var seed = Enumerable.Range(0, 1000).First(candidate =>
            new MockWorker(client, clock, options with { Seed = candidate }).Sample("synthetic-control-task") % 5 == (uint)behavior);
        var worker = new MockWorker(client, clock, options with { Seed = seed });
        await worker.RegisterAsync(FirstBootstrap, Cancellation);
        await worker.TickAsync(Cancellation);
        Assert.Equal("leased", database.Query("SELECT state FROM relay_tasks;"));
        for (var tick = 1; tick <= (behavior == MockBehavior.Hang ? 17 : 9); tick++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await worker.TickAsync(Cancellation);
            if (tick == 3 && behavior == MockBehavior.Stall)
            {
                Assert.Equal("leased", database.Query("SELECT state FROM relay_tasks;"));
                Assert.Equal(0L, CountEvents(database, "TaskProgressReported"));
                Assert.True(CountEvents(database, "HeartbeatReceived") >= 4);
            }
            if (tick == 3 && behavior == MockBehavior.Hang)
                Assert.Equal(1L, CountEvents(database, "HeartbeatReceived"));
        }
        Assert.Equal(expected, database.Query("SELECT state FROM relay_tasks;"));
        Assert.Equal(behavior == MockBehavior.Hang ? 2L : 1L, database.Query("SELECT attempt_count FROM relay_tasks;"));
        Assert.Equal(0L, CountEvents(database, "ResultRejected"));
        Assert.True(CountEvents(database, "UsageReported") > 0);
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_events WHERE json_extract(event_json, '$.eventType') = 'UsageReported' AND json_extract(event_json, '$.payload.source') != 'simulated';"));
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_events WHERE json_extract(event_json, '$.eventType') = 'HeartbeatReceived' AND json_extract(event_json, '$.payload.simulated') != 1;"));
        if (behavior == MockBehavior.Success)
        {
            Assert.Equal(3L, CountEvents(database, "TaskProgressReported"));
            Assert.Equal(1L, CountEvents(database, "TaskCompleted"));
        }
        if (behavior == MockBehavior.Hang) Assert.Equal(2L, CountEvents(database, "TaskLeaseExpired"));
        if (behavior == MockBehavior.Exhaustion) Assert.True(worker.Exhausted);
    }

    [Fact]
    public async Task Mock_budget_exhaustion_blocks_more_claims_and_seed_is_repeatable()
    {
        using var database = new WorkerDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock, ("Relay:Workspaces:fixture:WriteRoots:0", "src"));
        using var client = server.CreateClient();
        await SubmitWorkerTask(client);
        var options = MockOptions(MockBehavior.Success) with { UsageBudget = 1 };
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/tasks"))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", OperatorBearer);
            request.Headers.Add("Idempotency-Key", "second-synthetic-mock-task");
            request.Content = JsonContent.Create(new TaskManifest("second-synthetic-mock-task", "Synthetic waiting task",
                new string('a', 40), "fixture", ["src/**"], [], [], -1, 1,
                Start.AddMinutes(5).UtcDateTime.ToString("O"), null));
            using var response = await client.SendAsync(request, Cancellation);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }
        var worker = new MockWorker(client, clock, options);
        var replica = new MockWorker(client, clock, options);
        Assert.Equal(worker.Sample("original-synthetic-task"), replica.Sample("original-synthetic-task"));
        Assert.NotEqual(worker.Sample("original-synthetic-task"),
            new MockWorker(client, clock, options with { Seed = 8 }).Sample("original-synthetic-task"));
        await worker.RegisterAsync(FirstBootstrap, Cancellation);
        await worker.TickAsync(Cancellation);
        for (var i = 0; i < 6; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await worker.TickAsync(Cancellation);
        }
        Assert.True(worker.Exhausted);
        Assert.Equal(1L, worker.Spent);
        Assert.Equal("completed", database.Query("SELECT state FROM relay_tasks WHERE task_id = 'synthetic-control-task';"));
        Assert.Equal("queued", database.Query("SELECT state FROM relay_tasks WHERE task_id = 'second-synthetic-mock-task';"));
        Assert.Equal(1L, CountEvents(database, "TaskAssigned"));
        Assert.Equal("exhausted", database.Query("SELECT state FROM relay_workers WHERE worker_id = 'worker-one';"));
    }

    [Fact]
    public async Task Mock_honors_pause_and_drain_but_finishes_current_work()
    {
        using var database = new WorkerDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock, ("Relay:Workspaces:fixture:WriteRoots:0", "src"));
        using var client = server.CreateClient();
        await SubmitWorkerTask(client);
        var worker = new MockWorker(client, clock, MockOptions(MockBehavior.Success));
        await worker.RegisterAsync(FirstBootstrap, Cancellation);
        await Control(client, "pause");
        await worker.TickAsync(Cancellation);
        Assert.Equal(0L, CountEvents(database, "TaskAssigned"));
        await Control(client, "resume");
        await worker.TickAsync(Cancellation);
        await Control(client, "drain");
        for (var i = 0; i < 5; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await worker.TickAsync(Cancellation);
        }
        Assert.Equal("completed", database.Query("SELECT state FROM relay_tasks;"));
        Assert.Equal(1L, CountEvents(database, "TaskAssigned"));
    }
}

public sealed class MockWorkerOwnershipTests
{
    [Fact]
    public async Task Live_ownership_prevents_registration_and_timeout_releases_owner_during_hung_http()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "ownership-" + Guid.NewGuid().ToString("N"));
        var clock = new FakeTimeProvider();
        using var handler = new WaitingHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5050") };
        var options = new WorkerOptions { WorkerId = "synthetic-worker", RunTimeout = TimeSpan.FromSeconds(5) };
        try
        {
            using (WorkerOwnership.Acquire(directory, client.BaseAddress, options.WorkerId))
            {
                var duplicate = new MockWorker(client, clock, options);
                await Assert.ThrowsAsync<IOException>(() => duplicate.RunAsync("synthetic", directory, TestContext.Current.CancellationToken));
                Assert.Equal(0, handler.Calls);
                Assert.Throws<IOException>(() => WorkerOwnership.Acquire(directory, new Uri("http://127.0.0.1:5050"), options.WorkerId));
                using var independent = WorkerOwnership.Acquire(directory, client.BaseAddress, "other-worker");
            }
            var run = new MockWorker(client, clock, options).RunAsync("synthetic", directory, TestContext.Current.CancellationToken);
            await handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            clock.Advance(TimeSpan.FromSeconds(5));
            await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            using var released = WorkerOwnership.Acquire(directory, client.BaseAddress, options.WorkerId);
            Assert.Equal(1, handler.Calls);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private sealed class WaitingHandler : HttpMessageHandler
    {
        public int Calls;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
