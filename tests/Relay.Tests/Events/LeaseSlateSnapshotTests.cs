using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Time.Testing;
using Relay.Contracts.Events;
using Relay.Contracts.Leases;
using Relay.Contracts.Workers;

public sealed partial class LeaseLifecycleTests
{
    [Fact]
    public async Task Snapshot_reports_capacity_last_valid_load_and_observational_activity()
    {
        using var database = new LeaseDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock, leaseSeconds: 300, capacity: 2);
        using var client = server.CreateClient();
        var worker = await Register(client, "worker-one");
        await Register(client, "worker-two");
        database.Query("DELETE FROM relay_worker_capacity WHERE worker_id = 'worker-two';");
        async Task<SnapshotWorker> View(string id = "worker-one")
        {
            using var response = await Send(client, HttpMethod.Get, "/snapshot", Operator);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var snapshot = (await response.Content.ReadFromJsonAsync<RelaySnapshot>(Cancellation))!;
            return Assert.Single(snapshot.Workers, w => w.WorkerId == id);
        }
        var initial = await View();
        Assert.Equal(2, initial.LeaseCapacity);
        Assert.Null(initial.Load);
        Assert.False(initial.Active);
        Assert.False(initial.IdleWithWork);
        Assert.Equal(1, (await View("worker-two")).LeaseCapacity);
        await Submit(client, Manifest("snapshot-one", deadlineSeconds: 600));
        await Submit(client, Manifest("snapshot-two", deadlineSeconds: 600));
        await Claim(client, worker);
        var second = await Claim(client, worker);
        Assert.True((await View()).Active); // Acquisition is the contract's progress fallback.
        Assert.False((await View()).IdleWithWork); // Unknown load is never idle.
        clock.Advance(TimeSpan.FromSeconds(2));
        using (var progress = await Send(client, HttpMethod.Post, $"/leases/{second.LeaseId}/progress", worker.Token,
            new LeaseProgressRequest(second.FencingToken, "synthetic snapshot progress", 25)))
            Assert.Equal(HttpStatusCode.NoContent, progress.StatusCode);
        using (var beat = await Send(client, HttpMethod.Post, HeartbeatRoute(worker.WorkerId), worker.Token,
            new { load = new WorkerLoad(0, 2, []) })) Assert.Equal(HttpStatusCode.OK, beat.StatusCode);
        using (var invalid = await Send(client, HttpMethod.Post, HeartbeatRoute(worker.WorkerId), worker.Token,
            json: "{\"load\":null}")) Assert.Equal(HttpStatusCode.OK, invalid.StatusCode);
        await Beat(client, worker); // Omission also preserves the last accepted sample.
        var loaded = await View();
        Assert.Equal(0, loaded.Load!.ActiveSubagents);
        Assert.Equal(2, loaded.Load.AssignedTasks);
        Assert.True(loaded.Active);
        Assert.True(loaded.IdleWithWork);
        Assert.Null((await View("worker-two")).Load); // Samples are scoped to the controller.
        clock.Advance(TimeSpan.FromSeconds(60)); // Offline at equality, progress still fresh, leases live.
        var offline = await View();
        Assert.Equal("offline", offline.State);
        Assert.False(offline.Active);
        Assert.True(offline.IdleWithWork);
        clock.Advance(TimeSpan.FromSeconds(238)); // Unswept expired rows confer neither heuristic.
        Assert.False((await View()).Active);
        Assert.False((await View()).IdleWithWork);
    }
}
