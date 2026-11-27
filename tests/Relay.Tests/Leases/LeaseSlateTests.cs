using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Relay.Contracts.Leases;
using Relay.Contracts.Workers;

public sealed partial class LeaseLifecycleTests
{
    [Fact]
    public async Task Concurrent_slate_acquires_respect_each_capacity_and_never_share_tasks()
    {
        using var database = new LeaseDatabase();
        using var server = CreateServer(database, new FakeTimeProvider(Start), capacity: 2);
        using var client = server.CreateClient();
        var workers = new[] { await Register(client, "worker-one"), await Register(client, "worker-two") };
        foreach (var worker in workers) Assert.Equal(2, worker.LeaseCapacity);
        for (var i = 0; i < 8; i++) await Submit(client, Manifest("slate-" + i));
        var responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Task.Run(() => Acquire(client, workers[i % 2]), Cancellation)));
        foreach (var response in responses)
        {
            using (response) Assert.Contains(response.StatusCode,
                new[] { HttpStatusCode.OK, HttpStatusCode.NoContent, HttpStatusCode.ServiceUnavailable });
        }
        // Retry contention responses once writes have drained, then prove both ceilings.
        foreach (var worker in workers)
        {
            for (var i = 0; i < 2; i++)
            {
                using var response = await Acquire(client, worker);
                Assert.Contains(response.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.NoContent });
            }
            using var full = await Acquire(client, worker);
            Assert.Equal(HttpStatusCode.NoContent, full.StatusCode);
        }
        Assert.Equal(4L, database.Query("SELECT count(*) FROM relay_leases WHERE finished_at IS NULL;"));
        Assert.Equal(2L, database.Query("SELECT max(n) FROM (SELECT count(*) n FROM relay_leases WHERE finished_at IS NULL GROUP BY worker_id);"));
        Assert.Equal(4L, database.Query("SELECT count(DISTINCT task_id) FROM relay_leases WHERE finished_at IS NULL;"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Narrowing_and_acquire_serialize_without_partial_rotation(bool narrowFirst)
    {
        using var database = new LeaseDatabase();
        using var clock = new ClaimGateClock();
        using var server = CreateServer(database, clock, capacity: 2);
        using var first = server.CreateClient();
        using var second = server.CreateClient();
        var worker = await Register(first, "worker-one");
        await Submit(first, Manifest("held"));
        await Submit(first, Manifest("next"));
        await Claim(first, worker);
        var hash = database.Query("SELECT hex(token_hash) FROM relay_workers;");
        var events = database.Query("SELECT count(*) FROM relay_events;");
        var seen = database.Query("SELECT last_seen_at FROM relay_workers;");
        var expiry = database.Query("SELECT token_expires_at FROM relay_workers;");
        clock.Advance(TimeSpan.FromSeconds(1));
        Task<HttpResponseMessage> Narrow() => Send(second, HttpMethod.Post, "/workers/register", Bootstrap(worker.WorkerId),
            new WorkerRegistrationRequest(["dotnet"], "controller", "narrowed") { LeaseCapacity = 1 });
        clock.Arm();
        var pending = Task.Run(() => narrowFirst ? Narrow() : Acquire(first, worker), Cancellation);
        try
        {
            await clock.WriteAuthorityAcquired.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
            using var competing = await (narrowFirst ? Acquire(first, worker) : Narrow());
            await AssertError(competing, HttpStatusCode.ServiceUnavailable, "not-ready");
            Assert.False(pending.IsCompleted);
        }
        finally { clock.Release(); }
        using var winner = await pending;
        Assert.Equal(HttpStatusCode.OK, winner.StatusCode);
        if (narrowFirst)
        {
            var narrowed = (await winner.Content.ReadFromJsonAsync<WorkerRegistration>(Cancellation))!;
            Assert.Equal(1, narrowed.LeaseCapacity);
            using var old = await Acquire(first, worker);
            Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
            using var capped = await Acquire(first, narrowed);
            Assert.Equal(HttpStatusCode.NoContent, capped.StatusCode);
            Assert.Equal(1L, database.Query("SELECT count(*) FROM relay_leases WHERE finished_at IS NULL;"));
        }
        else
        {
            using var rejected = await Narrow();
            await AssertError(rejected, HttpStatusCode.Conflict, "capacity-below-active");
            Assert.Equal(hash, database.Query("SELECT hex(token_hash) FROM relay_workers;"));
            Assert.Equal(seen, database.Query("SELECT last_seen_at FROM relay_workers;"));
            Assert.Equal(expiry, database.Query("SELECT token_expires_at FROM relay_workers;"));
            Assert.Equal("builder", database.Query("SELECT role FROM relay_workers;"));
            Assert.Equal("fixture-runner", database.Query("SELECT runtime FROM relay_workers;"));
            Assert.Equal("[\"dotnet\"]", database.Query("SELECT capabilities_json FROM relay_workers;"));
            Assert.Equal(2L, database.Query("SELECT lease_capacity FROM relay_worker_capacity;"));
            Assert.Equal((long)events! + 1, database.Query("SELECT count(*) FROM relay_events;"));
            using var stillValid = await Acquire(first, worker);
            Assert.Equal(HttpStatusCode.NoContent, stillValid.StatusCode);
        }
    }

    [Fact]
    public async Task Capacity_only_changes_are_durable_and_journaled_once()
    {
        using var database = new LeaseDatabase();
        var clock = new FakeTimeProvider(Start);
        using (var server = CreateServer(database, clock, capacity: 3))
        using (var client = server.CreateClient())
        {
            await Register(client, "worker-one");
            for (var i = 0; i < 2; i++)
            {
                using var response = await Send(client, HttpMethod.Post, "/workers/register", Bootstrap("worker-one"),
                    new WorkerRegistrationRequest(["dotnet"], "builder", "fixture-runner") { LeaseCapacity = 2 });
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal(2, (await response.Content.ReadFromJsonAsync<WorkerRegistration>(Cancellation))!.LeaseCapacity);
            }
            Assert.Equal(2L, database.Query("SELECT count(*) FROM relay_events WHERE json_extract(event_json, '$.eventType') = 'AgentRegistered';"));
            Assert.Equal(2L, database.Query("SELECT json_extract(event_json, '$.payload.leaseCapacity') FROM relay_events WHERE json_extract(event_json, '$.eventType') = 'AgentRegistered' ORDER BY sequence DESC LIMIT 1;"));
        }
        using var restarted = CreateServer(database, clock, capacity: 3);
        using var after = restarted.CreateClient();
        Assert.Equal(2L, database.Query("SELECT lease_capacity FROM relay_worker_capacity;"));
        Assert.Equal(3, (await Register(after, "worker-one")).LeaseCapacity);
    }

    [Fact]
    public async Task Narrowing_ignores_expired_unswept_leases_and_acquire_keeps_the_live_ceiling()
    {
        using var database = new LeaseDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock, capacity: 2);
        using var client = server.CreateClient();
        var worker = await Register(client, "worker-one");
        await Submit(client, Manifest("expires-first"));
        await Submit(client, Manifest("still-live"));
        await Claim(client, worker);
        clock.Advance(TimeSpan.FromSeconds(5));
        await Claim(client, worker);
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(2L, database.Query("SELECT count(*) FROM relay_leases WHERE finished_at IS NULL;"));
        using var response = await Send(client, HttpMethod.Post, "/workers/register", Bootstrap(worker.WorkerId),
            new WorkerRegistrationRequest(["dotnet"], "builder", "fixture-runner") { LeaseCapacity = 1 });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var narrowed = (await response.Content.ReadFromJsonAsync<WorkerRegistration>(Cancellation))!;
        Assert.Equal(1, narrowed.LeaseCapacity);
        using var full = await Acquire(client, narrowed);
        Assert.Equal(HttpStatusCode.NoContent, full.StatusCode);
        Assert.Equal(1L, database.Query("SELECT count(*) FROM relay_leases WHERE finished_at IS NULL;"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(17)]
    public void Invalid_enrolled_capacity_refuses_startup(int capacity)
    {
        using var database = new LeaseDatabase();
        using var server = CreateServer(database, new FakeTimeProvider(Start), capacity: capacity);
        Assert.Throws<InvalidOperationException>(() => server.CreateClient());
    }

    [Theory]
    [InlineData("null", 400, "invalid-request")]
    [InlineData("0", 400, "invalid-request")]
    [InlineData("-1", 400, "invalid-request")]
    [InlineData("1.5", 400, "invalid-request")]
    [InlineData("\"2\"", 400, "invalid-request")]
    [InlineData("17", 400, "invalid-request")]
    [InlineData("3", 403, "capacity-not-granted")]
    public async Task Registration_rejects_invalid_or_ungranted_capacity(string capacity, int status, string code)
    {
        using var database = new LeaseDatabase();
        using var server = CreateServer(database, new FakeTimeProvider(Start), capacity: 2);
        using var client = server.CreateClient();
        using var response = await Send(client, HttpMethod.Post, "/workers/register", Bootstrap("worker-one"),
            json: "{\"capabilities\":[\"dotnet\"],\"role\":\"controller\",\"runtime\":\"synthetic\",\"leaseCapacity\":" + capacity + "}");
        await AssertError(response, (HttpStatusCode)status, code);
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_workers;"));
    }

    [Fact]
    public async Task Slate_renewal_is_independent_and_process_loss_requeues_every_entry()
    {
        using var database = new LeaseDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock, capacity: 3);
        using var client = server.CreateClient();
        var worker = await Register(client, "worker-one");
        var other = await Register(client, "worker-two");
        for (var i = 0; i < 3; i++) await Submit(client, Manifest("renew-" + i));
        var leases = new[] { await Claim(client, worker), await Claim(client, worker), await Claim(client, worker) };
        clock.Advance(TimeSpan.FromSeconds(5));
        var proofs = leases.Reverse().Select(l => new LeaseProof(l.LeaseId, l.FencingToken)).ToArray();
        using (var response = await Send(client, HttpMethod.Post, HeartbeatRoute(worker.WorkerId), worker.Token, new { activeLeases = proofs }))
        {
            var beat = (await response.Content.ReadFromJsonAsync<WorkerHeartbeat>(Cancellation))!;
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Null(beat.Renewal);
            Assert.Equal(proofs.Select(p => p.LeaseId), beat.Renewals!.Select(r => r.LeaseId));
            Assert.All(beat.Renewals!, r => Assert.Equal(Start.AddSeconds(15).UtcDateTime, r.ExpiresAt));
            Assert.Empty(beat.LeaseDiagnostics!);
        }
        using (var json = JsonDocument.Parse((string)database.Query("SELECT event_json FROM relay_events ORDER BY sequence DESC LIMIT 1;")!))
        {
            Assert.False(json.RootElement.TryGetProperty("taskId", out _));
            var renewals = json.RootElement.GetProperty("payload").GetProperty("renewals").EnumerateArray().ToArray();
            Assert.Equal(leases.Reverse().Select(l => l.AttemptId), renewals.Select(r => r.GetProperty("attemptId").GetString()));
        }
        clock.Advance(TimeSpan.FromSeconds(1));
        proofs[0] = proofs[0] with { FencingToken = proofs[0].FencingToken + 1 };
        using (var response = await Send(client, HttpMethod.Post, HeartbeatRoute(worker.WorkerId), worker.Token, new { activeLeases = proofs }))
        {
            var beat = (await response.Content.ReadFromJsonAsync<WorkerHeartbeat>(Cancellation))!;
            Assert.Equal(2, beat.Renewals!.Length);
            Assert.Equal(proofs[0].LeaseId, Assert.Single(beat.LeaseDiagnostics!).LeaseId);
        }
        using (var stale = await Send(client, HttpMethod.Post, $"/leases/{leases[0].LeaseId}/progress", worker.Token,
            new LeaseProgressRequest(999, "stale synthetic progress", 1)))
            await AssertError(stale, HttpStatusCode.Conflict, "stale-attempt");
        Assert.Equal(3L, database.Query("SELECT count(*) FROM relay_leases WHERE finished_at IS NULL;"));
        using (var accepted = await Send(client, HttpMethod.Post, $"/leases/{leases[1].LeaseId}/progress", worker.Token,
            new LeaseProgressRequest(leases[1].FencingToken, "independent synthetic progress", 25)))
            Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
        clock.Advance(TimeSpan.FromSeconds(10));
        await Beat(client, other);
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_leases WHERE finished_at IS NULL;"));
        for (var i = 0; i < 3; i++) Assert.Equal(2, (await Claim(client, other)).FencingToken);
        using var replay = await Send(client, HttpMethod.Get, "/events?after=0", Operator);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
    }

    [Theory]
    [InlineData("{\"activeLease\":{\"leaseId\":\"x\",\"fencingToken\":1},\"activeLeases\":[]}")]
    [InlineData("{\"activeLeases\":null}")]
    [InlineData("{\"activeLeases\":[null]}")]
    [InlineData("{\"activeLeases\":[{\"leaseId\":\"x\",\"fencingToken\":0}]}")]
    [InlineData("{\"activeLeases\":[{\"leaseId\":\"x\",\"fencingToken\":1},{\"leaseId\":\"x\",\"fencingToken\":2}]}")]
    public async Task Rejects_malformed_plural_proofs(string json)
    {
        using var database = new LeaseDatabase();
        using var server = CreateServer(database, new FakeTimeProvider(Start));
        using var client = server.CreateClient();
        var worker = await Register(client, "worker-one");
        using var response = await Send(client, HttpMethod.Post, HeartbeatRoute(worker.WorkerId), worker.Token, json: json);
        await AssertError(response, HttpStatusCode.BadRequest, "invalid-request");
    }

    [Fact]
    public async Task Load_and_subagent_progress_are_validated_and_journaled_without_changing_authority()
    {
        using var database = new LeaseDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock, capacity: 2, stallSeconds: 4);
        using var client = server.CreateClient();
        var worker = await Register(client, "worker-one");
        await Submit(client, Manifest("load-a"));
        await Submit(client, Manifest("load-b"));
        var first = await Claim(client, worker);
        var second = await Claim(client, worker);
        clock.Advance(TimeSpan.FromSeconds(5));
        using (var beat = await Send(client, HttpMethod.Post, HeartbeatRoute(worker.WorkerId), worker.Token,
            new { load = new WorkerLoad(0, 2, []) })) Assert.Equal(HttpStatusCode.OK, beat.StatusCode);
        foreach (var bad in new[] { "null", "{}", "{\"activeSubagents\":-1,\"assignedTasks\":2,\"subagents\":[]}" })
        {
            using var response = await Send(client, HttpMethod.Post, HeartbeatRoute(worker.WorkerId), worker.Token,
                json: "{\"load\":" + bad + ",\"activeLeases\":[{\"leaseId\":\"" + first.LeaseId + "\",\"fencingToken\":1}]}" );
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var beat = (await response.Content.ReadFromJsonAsync<WorkerHeartbeat>(Cancellation))!;
            Assert.Contains("invalid-load-telemetry", beat.Diagnostics);
            Assert.Single(beat.Renewals!);
        }
        using (var response = await Send(client, HttpMethod.Post, HeartbeatRoute(worker.WorkerId), worker.Token,
            new { activeLease = new LeaseProof(first.LeaseId, first.FencingToken),
                load = new WorkerLoad(1, 2, [new(Bootstrap(worker.WorkerId), "synthetic", "load-a", "running")]) }))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var beat = (await response.Content.ReadFromJsonAsync<WorkerHeartbeat>(Cancellation))!;
            Assert.Contains("invalid-load-telemetry", beat.Diagnostics);
            Assert.Equal(first.LeaseId, beat.Renewal?.LeaseId);
            Assert.Equal(Start.AddSeconds(15).UtcDateTime, beat.Renewal?.ExpiresAt);
        }
        Assert.Equal(1L, database.Query("SELECT count(*) FROM relay_events WHERE json_type(event_json, '$.payload.load') IS NOT NULL;"));
        foreach (var bad in new[] { "null", "\"\"", "\"../private\"", "\"fixture-enrollment-worker-one\"" })
        {
            using var response = await Send(client, HttpMethod.Post, $"/leases/{second.LeaseId}/progress", worker.Token,
                json: "{\"fencingToken\":1,\"summary\":\"synthetic\",\"subagentId\":" + bad + "}");
            await AssertError(response, HttpStatusCode.BadRequest, "invalid-request");
        }
        using (var response = await Send(client, HttpMethod.Post, $"/leases/{second.LeaseId}/progress", worker.Token,
            new LeaseProgressRequest(1, "synthetic progress", 50) { SubagentId = "subagent-one" }))
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("subagent-one", database.Query("SELECT json_extract(event_json, '$.payload.subagentId') FROM relay_events WHERE json_extract(event_json, '$.eventType') = 'TaskProgressReported';"));
        // The second attempt stays fresh even when the first attempt has stalled.
        clock.Advance(TimeSpan.FromSeconds(3));
        var beatResult = await Beat(client, worker);
        Assert.Equal("active", beatResult.ProgressState);
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal("stalled", (await Beat(client, worker)).ProgressState);
    }
}
