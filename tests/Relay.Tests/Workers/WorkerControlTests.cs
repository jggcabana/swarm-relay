using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Relay.Contracts.Leases;
using Relay.Contracts.Tasks;
using Relay.Contracts.Workers;

public sealed partial class WorkerRegistrationTests
{
    [Fact]
    public async Task Controls_are_attributed_authenticated_and_emit_only_effective_transitions()
    {
        using var database = new WorkerDatabase();
        using var server = CreateServer(database, new FakeTimeProvider(Start));
        using var client = server.CreateClient();
        var worker = await Register(client, FirstBootstrap, []);
        foreach (var bearer in new[] { worker.Token, FirstBootstrap, null })
        {
            using var denied = await WorkerSend(client, "/workers/worker-one/control", bearer, new { action = "pause" });
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        }
        using var bad = await WorkerSend(client, "/workers/worker-one/control", OperatorBearer, new { action = "stop" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        using var missing = await WorkerSend(client, "/workers/absent/control", OperatorBearer, new { action = "pause" });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        foreach (var (action, state) in new[] { ("pause", "paused"), ("pause", "paused"), ("drain", "draining"), ("resume", "online") })
        {
            var control = await Control(client, action);
            Assert.Equal(state, control.State);
            Assert.Equal(state, (await Heartbeat(client, worker, new { })).State);
        }
        Assert.Equal(4L, CountEvents(database, "ControlIssued"));
        Assert.Equal(3L, CountEvents(database, "WorkerStateChanged"));
        Assert.Equal("fixture", database.Query("SELECT json_extract(event_json, '$.payload.operatorId') FROM relay_events WHERE json_extract(event_json, '$.eventType') = 'ControlIssued' LIMIT 1;"));
        Assert.Equal("agent-one", database.Query("SELECT json_extract(event_json, '$.agentId') FROM relay_events WHERE json_extract(event_json, '$.eventType') = 'ControlIssued' LIMIT 1;"));
    }

    [Fact]
    public async Task Exhaustion_survives_control_restart_and_rotation_and_blocks_claims()
    {
        using var database = new WorkerDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock, ("Relay:Workspaces:fixture:WriteRoots:0", "src"));
        using var client = server.CreateClient();
        var worker = await Register(client, FirstBootstrap, []);
        await SubmitWorkerTask(client);
        Assert.Equal("exhausted", (await Heartbeat(client, worker, new { exhausted = true })).State);
        using (var claim = await WorkerSend(client, "/workers/worker-one/leases/acquire", worker.Token))
            Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
        Assert.Equal("paused", (await Control(client, "pause")).State);
        Assert.Equal("paused", (await Heartbeat(client, worker, new { })).State);
        using var restarted = CreateServer(database, clock);
        using var resumedClient = restarted.CreateClient();
        var rotated = await Register(resumedClient, FirstBootstrap, []);
        Assert.Equal("paused", rotated.State);
        Assert.Equal("exhausted", (await Control(resumedClient, "resume")).State);
        Assert.Equal("exhausted", (await Heartbeat(resumedClient, rotated, new { })).State);
        Assert.Equal("online", (await Heartbeat(resumedClient, rotated, new { exhausted = false })).State);
        using var acquired = await WorkerSend(resumedClient, "/workers/worker-one/leases/acquire", rotated.Token);
        Assert.Equal(HttpStatusCode.OK, acquired.StatusCode);
    }

    [Fact]
    public async Task Offline_boundary_preserves_underlying_control_and_exhaustion()
    {
        using var database = new WorkerDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock, ("Relay:WorkerOfflineAfterSeconds", "10"));
        using var client = server.CreateClient();
        var worker = await Register(client, FirstBootstrap, []);
        await Heartbeat(client, worker, new { exhausted = true });
        clock.Advance(TimeSpan.FromSeconds(9));
        Assert.Equal("draining", (await Control(client, "drain")).State);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("offline", (await Control(client, "pause")).State);
        Assert.Equal("offline", (await Control(client, "pause")).State);
        Assert.Equal("paused", (await Heartbeat(client, worker, new { })).State);
        Assert.Equal("exhausted", (await Control(client, "resume")).State);
        Assert.Equal(5L, CountEvents(database, "WorkerStateChanged")); // exhausted, draining, offline, paused, exhausted
    }

    [Theory]
    [InlineData("[]", "{}")]
    [InlineData("{\"simulated\":false,\"cpuPercent\":101}", "{\"source\":\"runner\"}")]
    [InlineData("{\"cpuPercent\":0}", "null")]
    [InlineData("{\"simulated\":\"yes\"}", "7")]
    [InlineData("{\"simulated\":true,\"ramPercent\":\"bad\"}", "[]")]
    public async Task Malformed_optional_samples_diagnose_and_keep_liveness_and_renewal(string resources, string usage)
    {
        using var database = new WorkerDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock, ("Relay:Workspaces:fixture:WriteRoots:0", "src"));
        using var client = server.CreateClient();
        var worker = await Register(client, FirstBootstrap, []);
        await SubmitWorkerTask(client);
        using var claimResponse = await WorkerSend(client, "/workers/worker-one/leases/acquire", worker.Token);
        var claim = (await claimResponse.Content.ReadFromJsonAsync<LeaseAcquisition>(Cancellation))!;
        clock.Advance(TimeSpan.FromSeconds(5));
        var json = $$"""{"activeLease":{"leaseId":"{{claim.LeaseId}}","fencingToken":{{claim.FencingToken}}},"resources":{{resources}},"usage":{{usage}}} """;
        using var response = await WorkerSend(client, "/workers/worker-one/heartbeat", worker.Token, json: json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var heartbeat = (await response.Content.ReadFromJsonAsync<WorkerHeartbeat>(Cancellation))!;
        Assert.Equal(["invalid-resource-telemetry", "invalid-usage-telemetry"], heartbeat.Diagnostics);
        Assert.NotNull(heartbeat.Renewal);
        Assert.Equal(Start.AddSeconds(5).UtcTicks, database.Query("SELECT last_seen_at FROM relay_workers;"));
        Assert.Equal(0L, CountEvents(database, "UsageReported"));
    }

    [Fact]
    public async Task Reregistration_refreshes_offline_state_and_preserves_control()
    {
        using var database = new WorkerDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock, ("Relay:WorkerOfflineAfterSeconds", "10"));
        using var client = server.CreateClient();
        await Register(client, FirstBootstrap, []);
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal("offline", (await Control(client, "drain")).State);
        var rotated = await Register(client, FirstBootstrap, []);
        Assert.Equal("draining", rotated.State);
        Assert.Equal(2L, CountEvents(database, "WorkerStateChanged"));
        Assert.Equal("draining", (await Heartbeat(client, rotated, new { })).State);
        Assert.Equal(2L, CountEvents(database, "WorkerStateChanged"));
    }

    [Fact]
    public async Task Usage_keeps_missing_unknown_stale_and_zero_distinct_and_rejects_overlap()
    {
        using var database = new WorkerDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock, ("Relay:WorkerUsageFreshnessSeconds", "10"));
        using var client = server.CreateClient();
        var worker = await Register(client, FirstBootstrap, []);
        Assert.Equal("missing", (await Heartbeat(client, worker, new { })).Usage.Status);
        var zero = await Heartbeat(client, worker, new
        {
            resources = new { cpuPercent = 0, ramPercent = (double?)null, simulated = true },
            usage = UsageSample(Start.AddSeconds(-5), Start, "simulated", 0)
        });
        Assert.Equal("fresh", zero.Usage.Status);
        Assert.Equal(0, zero.Usage.InputTokens);
        Assert.Equal("simulated", zero.Usage.Source);
        clock.Advance(TimeSpan.FromSeconds(10));
        var stale = await Heartbeat(client, worker, new { });
        Assert.Equal("stale", stale.Usage.Status);
        Assert.Null(stale.Usage.InputTokens);
        var overlap = await Heartbeat(client, worker, new { usage = UsageSample(Start.AddSeconds(-1), Start.AddSeconds(2), "runner", 2) });
        Assert.Equal(["invalid-usage-telemetry"], overlap.Diagnostics);
        var future = await Heartbeat(client, worker, new { usage = UsageSample(Start.AddSeconds(10), Start.AddSeconds(11), "runner", 1) });
        Assert.Equal(["invalid-usage-telemetry"], future.Diagnostics);
        var unknown = await Heartbeat(client, worker, new { usage = UsageSample(Start, Start.AddSeconds(10), "unknown", null) });
        Assert.Equal("unknown", unknown.Usage.Status);
        Assert.Null(unknown.Usage.InputTokens);
        Assert.Equal(2L, CountEvents(database, "UsageReported"));
        Assert.Equal(0L, database.Query("SELECT json_extract(event_json, '$.payload.cpuPercent') FROM relay_events WHERE json_extract(event_json, '$.eventType') = 'HeartbeatReceived' AND json_extract(event_json, '$.payload.simulated') = 1;"));
    }

    [Fact]
    public async Task Heartbeats_and_renewals_do_not_mask_stall_but_external_progress_does()
    {
        using var database = new WorkerDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock, ("Relay:Workspaces:fixture:WriteRoots:0", "src"), ("Relay:WorkerStallAfterSeconds", "5"));
        using var client = server.CreateClient();
        var worker = await Register(client, FirstBootstrap, []);
        await SubmitWorkerTask(client);
        using var response = await WorkerSend(client, "/workers/worker-one/leases/acquire", worker.Token);
        var claim = (await response.Content.ReadFromJsonAsync<LeaseAcquisition>(Cancellation))!;
        var proof = new LeaseProof(claim.LeaseId, claim.FencingToken);
        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal("active", (await Heartbeat(client, worker, new { activeLease = proof })).ProgressState);
        clock.Advance(TimeSpan.FromSeconds(1));
        var stalled = await Heartbeat(client, worker, new { activeLease = proof });
        Assert.Equal("stalled", stalled.ProgressState);
        Assert.NotNull(stalled.Renewal);
        Assert.Equal("online", stalled.State);
        using var progress = await WorkerSend(client, $"/leases/{claim.LeaseId}/progress", worker.Token,
            new { fencingToken = claim.FencingToken, summary = "Synthetic checkpoint", progressPercent = 0 });
        Assert.Equal(HttpStatusCode.NoContent, progress.StatusCode);
        Assert.Equal("active", (await Heartbeat(client, worker, new { activeLease = proof })).ProgressState);
    }

    [Fact]
    public async Task Journal_failure_rolls_back_control_and_telemetry_with_liveness()
    {
        using var database = new WorkerDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock);
        using var client = server.CreateClient();
        var worker = await Register(client, FirstBootstrap, []);
        database.Query("""
            CREATE TRIGGER reject_control BEFORE INSERT ON relay_events
            WHEN json_extract(NEW.event_json, '$.eventType') IN ('ControlIssued', 'UsageReported')
            BEGIN SELECT raise(ABORT, 'synthetic rejection'); END;
            """);
        using var failedControl = await WorkerSend(client, "/workers/worker-one/control", OperatorBearer, new { action = "pause" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failedControl.StatusCode);
        clock.Advance(TimeSpan.FromSeconds(5));
        using var failedBeat = await WorkerSend(client, "/workers/worker-one/heartbeat", worker.Token,
            new { exhausted = true, usage = UsageSample(Start, Start.AddSeconds(5), "runner", 2) });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failedBeat.StatusCode);
        Assert.Equal("online", database.Query("SELECT state FROM relay_workers;"));
        Assert.Equal(Start.UtcTicks, database.Query("SELECT last_seen_at FROM relay_workers;"));
        Assert.Equal(2L, database.Query("SELECT last_sequence FROM relay_stream;"));
    }

    [Theory]
    [InlineData("\"exhausted\":\"false\"", "invalid-exhaustion-telemetry")]
    [InlineData("\"exhausted\":null", "invalid-exhaustion-telemetry")]
    [InlineData("\"exhausted\":0", "invalid-exhaustion-telemetry")]
    [InlineData("\"exhausted\":{}", "invalid-exhaustion-telemetry")]
    [InlineData("\"exhausted\":[]", "invalid-exhaustion-telemetry")]
    [InlineData("\"futureMetric\":{\"value\":7}", "unknown-heartbeat-field")]
    [InlineData("\"futureMetric\":null,\"anotherMetric\":true", "unknown-heartbeat-field")]
    public async Task Invalid_exhaustion_and_unknown_fields_preserve_liveness_renewal_and_availability(string fields, string diagnostic)
    {
        using var database = new WorkerDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock, ("Relay:Workspaces:fixture:WriteRoots:0", "src"));
        using var client = server.CreateClient();
        var worker = await Register(client, FirstBootstrap, []);
        await SubmitWorkerTask(client);
        using var claimResponse = await WorkerSend(client, "/workers/worker-one/leases/acquire", worker.Token);
        Assert.Equal(HttpStatusCode.OK, claimResponse.StatusCode);
        var claim = (await claimResponse.Content.ReadFromJsonAsync<LeaseAcquisition>(Cancellation))!;
        await Heartbeat(client, worker, new { exhausted = true });
        clock.Advance(TimeSpan.FromSeconds(5));
        var json = $$"""{"activeLease":{"leaseId":"{{claim.LeaseId}}","fencingToken":{{claim.FencingToken}}},{{fields}}} """;
        using var response = await WorkerSend(client, "/workers/worker-one/heartbeat", worker.Token, json: json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var heartbeat = (await response.Content.ReadFromJsonAsync<WorkerHeartbeat>(Cancellation))!;
        Assert.Equal([diagnostic], heartbeat.Diagnostics);
        Assert.Equal("exhausted", heartbeat.State);
        Assert.NotNull(heartbeat.Renewal);
        Assert.Equal(Start.AddSeconds(35).UtcDateTime, heartbeat.Renewal.ExpiresAt);
        Assert.Equal(Start.AddSeconds(5).UtcTicks, database.Query("SELECT last_seen_at FROM relay_workers;"));
        Assert.Equal(2L, CountEvents(database, "HeartbeatReceived"));
        Assert.Equal(1L, database.Query("SELECT json_extract(event_json, '$.payload.exhausted') FROM relay_events WHERE json_extract(event_json, '$.eventType') = 'HeartbeatReceived' ORDER BY sequence DESC LIMIT 1;"));
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_events WHERE json_extract(event_json, '$.payload.futureMetric') IS NOT NULL;"));
    }

    private static object UsageSample(DateTimeOffset start, DateTimeOffset end, string source, long? count) =>
        new { intervalStart = start.UtcDateTime, intervalEnd = end.UtcDateTime, source, inputTokens = count };

    [Theory]
    [InlineData("pause", "paused")]
    [InlineData("drain", "draining")]
    public async Task Controlled_worker_can_renew_and_finish_current_work(string action, string state)
    {
        using var database = new WorkerDatabase();
        using var server = CreateServer(database, new FakeTimeProvider(Start), ("Relay:Workspaces:fixture:WriteRoots:0", "src"));
        using var client = server.CreateClient();
        var worker = await Register(client, FirstBootstrap, []);
        await SubmitWorkerTask(client);
        using var response = await WorkerSend(client, "/workers/worker-one/leases/acquire", worker.Token);
        var claim = (await response.Content.ReadFromJsonAsync<LeaseAcquisition>(Cancellation))!;
        Assert.Equal(state, (await Control(client, action)).State);
        var beat = await Heartbeat(client, worker, new { activeLease = new LeaseProof(claim.LeaseId, claim.FencingToken) });
        Assert.NotNull(beat.Renewal);
        Assert.Equal(state, beat.State);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/leases/{claim.LeaseId}/complete")
        {
            Content = JsonContent.Create(new
            {
                fencingToken = claim.FencingToken, baseCommit = new string('a', 40), headCommit = new string('b', 40),
                outcome = "succeeded", summary = "Synthetic completion", verification = Array.Empty<object>()
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", worker.Token);
        request.Headers.Add("Idempotency-Key", "synthetic-controlled-completion");
        using var completed = await client.SendAsync(request, Cancellation);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        Assert.Equal("completed", database.Query("SELECT state FROM relay_tasks;"));
        using var next = await WorkerSend(client, "/workers/worker-one/leases/acquire", worker.Token);
        Assert.Equal(HttpStatusCode.NoContent, next.StatusCode);
    }

    [Theory]
    [InlineData("\"source\":\"unknown\",\"inputTokens\":0")]
    [InlineData("\"source\":\"runner\",\"inputTokens\":-1")]
    [InlineData("\"source\":\"runner\",\"outputTokens\":9007199254740992")]
    [InlineData("\"source\":\"runner\",\"inputTokens\":1.5")]
    [InlineData("\"source\":\"runner\",\"windowPercent\":101")]
    [InlineData("\"source\":\"runner\",\"windowPercent\":\"0\"")]
    [InlineData("\"source\":\"unrecognized\"")]
    [InlineData("\"source\":\"runner\",\"resetsAt\":\"tomorrow\"")]
    public async Task Invalid_usage_values_are_omitted_with_a_stable_diagnostic(string fields)
    {
        using var database = new WorkerDatabase();
        using var server = CreateServer(database, new FakeTimeProvider(Start));
        using var client = server.CreateClient();
        var worker = await Register(client, FirstBootstrap, []);
        var json = "{\"usage\":{\"intervalStart\":\"2026-11-27T03:59:55Z\",\"intervalEnd\":\"2026-11-27T04:00:00Z\"," + fields + "}}";
        using var response = await WorkerSend(client, "/workers/worker-one/heartbeat", worker.Token, json: json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var beat = (await response.Content.ReadFromJsonAsync<WorkerHeartbeat>(Cancellation))!;
        Assert.Equal(["invalid-usage-telemetry"], beat.Diagnostics);
        Assert.Equal("missing", beat.Usage.Status);
        Assert.Equal(0L, CountEvents(database, "UsageReported"));
    }

    private static long CountEvents(WorkerDatabase database, string type) => (long)database.Query(
        $"SELECT count(*) FROM relay_events WHERE json_extract(event_json, '$.eventType') = '{type}';")!;

    private static async Task SubmitWorkerTask(HttpClient client)
    {
        var manifest = new TaskManifest("synthetic-control-task", "Synthetic worker control", new string('a', 40), "fixture",
            ["src/**"], [], [], 0, 2, Start.AddMinutes(5).UtcDateTime.ToString("O"), null);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/tasks") { Content = JsonContent.Create(manifest) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", OperatorBearer);
        request.Headers.Add("Idempotency-Key", "synthetic-worker-task");
        using var response = await client.SendAsync(request, Cancellation);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<WorkerControl> Control(HttpClient client, string action)
    {
        using var response = await WorkerSend(client, "/workers/worker-one/control", OperatorBearer, new { action });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<WorkerControl>(Cancellation))!;
    }

    private static async Task<WorkerHeartbeat> Heartbeat(HttpClient client, WorkerRegistration worker, object body)
    {
        using var response = await WorkerSend(client, $"/workers/{worker.WorkerId}/heartbeat", worker.Token, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<WorkerHeartbeat>(Cancellation))!;
    }

    private static async Task<HttpResponseMessage> WorkerSend(HttpClient client, string route, string? bearer,
        object? body = null, string? json = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await client.SendAsync(request, Cancellation);
    }
}
