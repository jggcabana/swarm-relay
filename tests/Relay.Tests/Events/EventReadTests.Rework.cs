using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Relay.Contracts.Events;
using Relay.Contracts.Leases;
using Relay.Contracts.Tasks;
using Relay.Contracts.Workers;
using Relay.Controller.Events;

public sealed partial class EventReadTests
{
    [Theory]
    [InlineData("intervalStart", "2026-11-27T03:59Z")]
    [InlineData("intervalEnd", "2026-11-27T04:00Z")]
    [InlineData("resetsAt", "2026-11-27T05:00Z")]
    [InlineData("intervalStart", "2026-11-27T03:59:00.12345678Z")]
    [InlineData("intervalEnd", "2026-11-27T03:59:59.12345678Z")]
    [InlineData("resetsAt", "2026-11-27T05:00:00.12345678Z")]
    public async Task Noncanonical_heartbeat_timestamps_are_diagnosed_without_poisoning_replay(string field, string badTimestamp)
    {
        using var database = new EventDatabase();
        using var factory = Factory(database, new FakeTimeProvider(Epoch.AddHours(4)));
        using var client = factory.CreateClient();
        var worker = await RegisterEventsWorker(client);
        var usage = new Dictionary<string, object>
        {
            ["intervalStart"] = "2026-11-27T03:59:00Z", ["intervalEnd"] = "2026-11-27T04:00:00Z",
            ["resetsAt"] = "2026-11-27T05:00:00Z", ["source"] = "simulated", ["inputTokens"] = 10
        };
        usage[field] = badTimestamp;
        using var heartbeat = await Post(client, "/workers/synthetic-worker/heartbeat", worker.Token, new { usage });
        Assert.Equal(HttpStatusCode.OK, heartbeat.StatusCode);
        var body = (await heartbeat.Content.ReadFromJsonAsync<WorkerHeartbeat>(Cancellation))!;
        Assert.Contains("invalid-usage-telemetry", body.Diagnostics);
        Assert.Equal("missing", body.Usage!.Status);
        client.DefaultRequestHeaders.Authorization = new("Bearer", "synthetic-events-operator");
        using var replay = await client.GetAsync("/events", Cancellation);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var page = (await replay.Content.ReadFromJsonAsync<EventPage>(Cancellation))!;
        Assert.Contains(page.Events, item => item.GetProperty("eventType").GetString() == "HeartbeatReceived");
        Assert.DoesNotContain(page.Events, item => item.GetProperty("eventType").GetString() == "UsageReported");
        Assert.All(page.Events, item => Assert.Equal("accept", EventValidation.Classify(item)));
        using var export = await client.GetAsync("/events/export", Cancellation);
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        Assert.DoesNotContain(badTimestamp, await export.Content.ReadAsStringAsync(Cancellation));
    }

    [Fact]
    public void Producer_validation_rejects_malformed_and_unknown_events_without_allocating_sequences()
    {
        using var database = new EventDatabase();
        using (var connection = new SqliteConnection(database.ConnectionString))
        {
            connection.Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            Assert.Throws<InvalidOperationException>(() => EventJournal.Append(transaction, "UsageReported", Epoch,
                new { intervalStart = "2026-11-26T23:59Z", intervalEnd = "2026-11-27T00:00:00Z", source = "simulated" },
                machineId: "machine", agentId: "agent"));
            Assert.Throws<InvalidOperationException>(() => EventJournal.Append(transaction, "FutureProducerEvent", Epoch, new { }));
            // A caught validation error must not consume a sequence even if the
            // caller continues and commits this transaction.
            transaction.Commit();
        }
        Assert.Equal(0, database.Reader().Snapshot().LastSequence);
        database.AppendTask("after-rejection");
        Assert.Equal(1, Assert.Single(database.Reader().Read(0, 100).Events).GetProperty("sequence").GetInt64());
    }

    [Fact]
    public async Task Full_lifecycle_export_matches_replay_and_contains_no_credential_values()
    {
        using var database = new EventDatabase();
        var clock = new FakeTimeProvider(Epoch);
        using var factory = Factory(database, clock);
        using var client = factory.CreateClient();
        var worker = await RegisterEventsWorker(client);
        var manifest = SyntheticManifest("export-lifecycle");
        using (var submit = await Post(client, "/tasks", "synthetic-events-operator", manifest, "synthetic-task-key"))
            Assert.Equal(HttpStatusCode.Created, submit.StatusCode);
        using var claim = await Post(client, "/workers/synthetic-worker/leases/acquire", worker.Token);
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var lease = (await claim.Content.ReadFromJsonAsync<LeaseAcquisition>(Cancellation))!;
        clock.Advance(TimeSpan.FromSeconds(1));
        using (var heartbeat = await Post(client, "/workers/synthetic-worker/heartbeat", worker.Token, new
        {
            activeLease = new { lease.LeaseId, lease.FencingToken },
            resources = new { cpuPercent = 20, ramPercent = 40, simulated = true },
            usage = new { intervalStart = Epoch.UtcDateTime, intervalEnd = clock.GetUtcNow().UtcDateTime,
                source = "simulated", inputTokens = 80, outputTokens = 10, windowPercent = 12.5 }
        }))
        {
            Assert.Equal(HttpStatusCode.OK, heartbeat.StatusCode);
            var body = (await heartbeat.Content.ReadFromJsonAsync<WorkerHeartbeat>(Cancellation))!;
            Assert.Empty(body.Diagnostics);
            Assert.NotNull(body.Renewal);
        }
        using (var progress = await Post(client, $"/leases/{lease.LeaseId}/progress", worker.Token,
            new LeaseProgressRequest(lease.FencingToken, "Synthetic local verification", 100)))
            Assert.Equal(HttpStatusCode.NoContent, progress.StatusCode);
        var completion = new LeaseCompletionRequest(lease.FencingToken, manifest.BaseCommit, new string('b', 40),
            "succeeded", "Synthetic completed work", [new("dotnet test", "PASS", null)], null, null);
        using (var complete = await Post(client, $"/leases/{lease.LeaseId}/complete", worker.Token, completion, "synthetic-complete-key"))
            Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
        using (var duplicate = await Post(client, $"/leases/{lease.LeaseId}/complete", worker.Token, completion, "synthetic-another-key"))
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        client.DefaultRequestHeaders.Authorization = new("Bearer", "synthetic-events-operator");
        var page = (await client.GetFromJsonAsync<EventPage>("/events?limit=1000", Cancellation))!;
        using var exported = await client.GetAsync("/events/export", Cancellation);
        Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
        Assert.Equal("application/x-ndjson", exported.Content.Headers.ContentType!.MediaType);
        var text = await exported.Content.ReadAsStringAsync(Cancellation);
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(page.Events.Length, lines.Length);
        Assert.EndsWith("\n", text);
        var types = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < lines.Length; index++)
        {
            using var document = JsonDocument.Parse(lines[index]);
            Assert.Equal("accept", EventValidation.Classify(document.RootElement));
            Assert.Equal(index + 1, document.RootElement.GetProperty("sequence").GetInt64());
            Assert.Equal(page.Events[index].GetRawText(), lines[index]);
            types.Add(document.RootElement.GetProperty("eventType").GetString()!);
        }
        foreach (var type in new[] { "MachineRegistered", "AgentRegistered", "TaskCreated", "TaskAssigned",
            "HeartbeatReceived", "UsageReported", "TaskStarted", "TaskProgressReported", "TaskCompleted", "ResultRejected" })
            Assert.Contains(type, types);
        var usageEvent = Assert.Single(page.Events, item => item.GetProperty("eventType").GetString() == "UsageReported");
        Assert.Equal(80, usageEvent.GetProperty("payload").GetProperty("inputTokens").GetInt32());
        foreach (var credential in new[] { worker.Token, "synthetic-events-bootstrap", "synthetic-events-operator" })
            Assert.DoesNotContain(credential, text, StringComparison.Ordinal);
        Assert.DoesNotContain("relay-worker-", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"fencingToken\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"tokenHash\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Concurrent_http_writers_and_cursor_pagers_have_no_gaps_duplicates_or_watermark_regressions()
    {
        const int writers = 4, pagers = 3, rounds = 8, total = writers * rounds * 2;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var cancellation = timeout.Token;
        using var database = new EventDatabase();
        using (var connection = new SqliteConnection(database.ConnectionString))
        {
            connection.Open();
            using var mode = new SqliteCommand("PRAGMA journal_mode;", connection);
            Assert.Equal("delete", mode.ExecuteScalar()); // Production default; never switch to WAL.
        }
        using var factory = Factory(database);
        using var initialClient = factory.CreateClient();
        initialClient.DefaultRequestHeaders.Authorization = new("Bearer", "synthetic-events-operator");
        var initial = (await initialClient.GetFromJsonAsync<RelaySnapshot>("/snapshot", cancellation))!;
        Assert.Equal(0, initial.LastSequence);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var halfway = Enumerable.Range(0, rounds).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var observed = Enumerable.Range(0, rounds).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var writerCounts = new int[rounds];
        var pagerCounts = new int[rounds];
        var writing = Enumerable.Range(0, writers).Select(writer => Task.Run(async () =>
        {
            using var client = factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new("Bearer", "synthetic-events-operator");
            await start.Task.WaitAsync(cancellation);
            for (var round = 0; round < rounds; round++)
            {
                for (var half = 0; half < 2; half++)
                {
                    var id = $"synthetic-w{writer}-r{round}-h{half}";
                    using var request = new HttpRequestMessage(HttpMethod.Post, "/tasks") { Content = JsonContent.Create(SyntheticManifest(id)) };
                    request.Headers.Add("Idempotency-Key", id);
                    using var response = await client.SendAsync(request, cancellation);
                    Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                    if (half == 0)
                    {
                        if (Interlocked.Increment(ref writerCounts[round]) == writers) halfway[round].SetResult();
                        // Every round waits for every pager between two batches,
                        // guaranteeing reads during the bounded writing workload.
                        await observed[round].Task.WaitAsync(cancellation);
                    }
                }
            }
        }, cancellation)).ToArray();
        var reading = Enumerable.Range(0, pagers).Select(_ => Task.Run(async () =>
        {
            using var client = factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new("Bearer", "synthetic-events-operator");
            var cursor = new EventCursor(initial.StreamId);
            var identities = new HashSet<string>(StringComparer.Ordinal);
            long lastWatermark = 0;
            await start.Task.WaitAsync(cancellation);
            for (var round = 0; round < rounds; round++)
            {
                await ReadAndCheck();
                await halfway[round].Task.WaitAsync(cancellation);
                await ReadAndCheck();
                if (Interlocked.Increment(ref pagerCounts[round]) == pagers) observed[round].SetResult();
            }
            await Task.WhenAll(writing).WaitAsync(cancellation);
            // One event per page would still finish within this fixed bound.
            for (var page = 0; page < total && cursor.LastSequence < total; page++) await ReadAndCheck();
            Assert.Equal(total, cursor.LastSequence);
            Assert.Equal(total, identities.Count);
            await ReadAndCheck(); // Empty terminal page preserves the cursor.

            async Task ReadAndCheck()
            {
                var page = (await client.GetFromJsonAsync<EventPage>($"/events?after={cursor.LastSequence}&limit=7", cancellation))!;
                Assert.Equal(initial.StreamId, page.StreamId);
                foreach (var item in page.Events)
                {
                    Assert.Equal("accept", cursor.Observe(item));
                    Assert.True(identities.Add(item.GetProperty("eventId").GetString()!));
                }
                Assert.Equal(cursor.LastSequence, page.NextAfter);
                var snapshot = (await client.GetFromJsonAsync<RelaySnapshot>("/snapshot", cancellation))!;
                Assert.Equal(initial.StreamId, snapshot.StreamId);
                Assert.True(snapshot.LastSequence >= lastWatermark);
                Assert.True(snapshot.LastSequence >= cursor.LastSequence);
                Assert.Equal(snapshot.LastSequence, snapshot.Tasks.LongLength);
                lastWatermark = snapshot.LastSequence;
            }
        }, cancellation)).ToArray();
        start.SetResult();
        await Task.WhenAll(writing.Concat(reading)).WaitAsync(cancellation);
        var final = (await initialClient.GetFromJsonAsync<RelaySnapshot>("/snapshot", cancellation))!;
        Assert.Equal(total, final.LastSequence);
        Assert.Equal(total, final.Tasks.Length);
    }

    private static TaskManifest SyntheticManifest(string id) => new(id, "Synthetic event lifecycle", new string('a', 40),
        "fixture", ["src/**"], ["dotnet"], [], 0, 2, "2026-11-28T00:00:00Z");

    private static async Task<WorkerRegistration> RegisterEventsWorker(HttpClient client)
    {
        using var response = await Post(client, "/workers/register", "synthetic-events-bootstrap",
            new WorkerRegistrationRequest(["dotnet"], "builder", "synthetic-runner"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<WorkerRegistration>(Cancellation))!;
    }

    private static async Task<HttpResponseMessage> Post(HttpClient client, string route, string bearer, object? body = null, string? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request, Cancellation);
    }
}
