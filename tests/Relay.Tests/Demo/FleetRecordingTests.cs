using System.Security.Cryptography;
using System.Text.Json;
using Relay.Contracts.Events;

public sealed class FleetRecordingTests
{
    [Fact]
    public void Saved_fleet_recording_proves_full_slate_loss_and_commander_acknowledgements()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "demo", "run-fleet-demo.ps1"))) root = root.Parent;
        Assert.NotNull(root);
        var directory = Path.Combine(root.FullName, "demo", "recordings", "fleet");
        Assert.True(File.Exists(Path.Combine(directory, "events.jsonl")), "Orchestrator-run: record fleet demo from a clean worktree.");
        var bytes = File.ReadAllBytes(Path.Combine(directory, "events.jsonl"));
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.EndsWith("\n", text);
        var events = text.TrimEnd('\n').Split('\n').Select(line => JsonDocument.Parse(line).RootElement.Clone()).ToArray();
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "provenance.json")));
        var proof = document.RootElement;
        Assert.Equal("REL-018", proof.GetProperty("assignment").GetString());
        Assert.Equal("simulated machines on one host", proof.GetProperty("label").GetString());
        Assert.False(proof.GetProperty("sourceWorktreeDirty").GetBoolean());
        Assert.True(proof.GetProperty("synthetic").GetBoolean());
        Assert.Matches("^[0-9a-f]{40}$", proof.GetProperty("sourceCommit").GetString()!);
        Assert.Equal(events.Length, proof.GetProperty("eventCount").GetInt32());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), proof.GetProperty("eventsSha256").GetString());
        foreach (var (file, property) in new[] { ("run-fleet-demo.ps1", "scriptSha256"), ("fleet-commander.ps1", "commanderSha256") })
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(root.FullName, "demo", file)))), proof.GetProperty(property).GetString());
        var cursor = new EventCursor(proof.GetProperty("streamId").GetString()!);
        foreach (var item in events) Assert.Equal("accept", cursor.Observe(item));
        ValidateLoss(events, proof.GetProperty("lostAttempts"), proof.GetProperty("recoveredAttempts"), proof.GetProperty("processExitedAt").GetDateTimeOffset());
        var restart = proof.GetProperty("restart");
        var reader = proof.GetProperty("reader");
        Assert.Equal("fleetReader", reader.GetProperty("principal").GetString());
        Assert.Equal(proof.GetProperty("readerProcessId").GetInt32(), reader.GetProperty("processId").GetInt32());
        var sent = events.Where(e => Type(e) == "AgentMessageSent").ToArray();
        foreach (var type in new[] { "STATUS", "QUESTION" })
            Assert.Contains(sent, message => message.GetProperty("payload").GetProperty("type").GetString() == type
                && message.GetProperty("payload").GetProperty("senderId").GetString() is "den-tower" or "shelf-mini"
                && message.GetProperty("payload").GetProperty("messageId").GetString() != restart.GetProperty("pendingMessageId").GetString()
                && events.Any(ack => Type(ack) == "MessageAcknowledged"
                    && ack.GetProperty("payload").GetProperty("recipientId").GetString() == "commander"
                    && ack.GetProperty("payload").GetProperty("messageId").GetString() == message.GetProperty("payload").GetProperty("messageId").GetString()
                    && reader.GetProperty("acknowledgements").EnumerateArray().Any(r =>
                        r.GetProperty("messageId").GetString() == message.GetProperty("payload").GetProperty("messageId").GetString()
                        && r.GetProperty("senderId").GetString() == message.GetProperty("payload").GetProperty("senderId").GetString()
                        && r.GetProperty("acknowledgement").GetProperty("acknowledgedAt").GetDateTimeOffset() == ack.GetProperty("timestamp").GetDateTimeOffset())));
        Assert.Equal(6, events.Count(e => Type(e) == "TaskCompleted"));
        Assert.Equal(12, events.Count(e => Type(e) == "TaskCreated"));
        Assert.All(events.Where(e => Type(e) == "TaskCreated"), e => Assert.Matches("^pan-1(0[1-9]|1[0-2])$", e.GetProperty("taskId").GetString()!));
        Assert.All(events.Where(e => Type(e) == "TaskFailed"), e => Assert.Equal("usage window exhausted", e.GetProperty("payload").GetProperty("reason").GetString()));
        Assert.All(sent.Where(e => e.GetProperty("payload").GetProperty("messageId").GetString() != restart.GetProperty("pendingMessageId").GetString()),
            e => Assert.Matches("^PAN-1[0-9]{2} .+: ", e.GetProperty("payload").GetProperty("summary").GetString()!));
        Assert.Equal(new[] { 6, 0 }, proof.GetProperty("importCounts").EnumerateArray().Take(2).Select(x => x.GetInt32()));
        foreach (var worker in proof.GetProperty("fullLoads").EnumerateArray())
        {
            Assert.Equal(3, worker.GetProperty("leaseCapacity").GetInt32());
            Assert.Contains(events, e => Type(e) == "HeartbeatReceived" && e.GetProperty("machineId").GetString() == worker.GetProperty("machineId").GetString()
                && e.GetProperty("payload").TryGetProperty("load", out var load) && Full(load));
            Assert.True(Full(worker.GetProperty("load")));
        }
        Assert.Equal(new[] { "den-tower", "shelf-mini" }, proof.GetProperty("fullLoads").EnumerateArray().Select(w => w.GetProperty("workerId").GetString()).Order());
        foreach (var n in Enumerable.Range(1, 6))
        {
            var item = proof.GetProperty("boardItems").EnumerateArray().Single(b => b.GetProperty("id").GetString() == "PAN-" + (100 + n));
            Assert.Equal("Done", item.GetProperty("state").GetString());
            Assert.Equal(new string('a', 40), item.GetProperty("headCommit").GetString());
            Assert.Equal("PASS", Assert.Single(item.GetProperty("verification").EnumerateArray()).GetProperty("status").GetString());
        }
        var exhausted = Assert.Single(events, e => Type(e) == "WorkerStateChanged" && e.GetProperty("machineId").GetString() == "den-tower"
            && e.GetProperty("payload").GetProperty("state").GetString() == "exhausted");
        foreach (var n in Enumerable.Range(1, 3))
            Assert.Contains(events, e => Type(e) == "TaskFailed" && e.GetProperty("taskId").GetString() == "pan-" + (106 + n) && Seq(e) > Seq(exhausted) && e.GetProperty("machineId").GetString() == "den-tower");
        Assert.Equal(3, events.Count(e => Type(e) == "TaskFailed"));
        var queued = events.Where(e => Type(e) == "TaskCreated" && (e.GetProperty("taskId").GetString() is "pan-110" or "pan-111" or "pan-112")).ToArray();
        Assert.Equal(3, queued.Length);
        Assert.True(queued.Min(Seq) > Seq(exhausted));
        Assert.Contains(events, e => Type(e) == "HeartbeatReceived" && e.GetProperty("machineId").GetString() == "den-tower"
            && Seq(e) > queued.Max(Seq) && e.GetProperty("payload").GetProperty("exhausted").GetBoolean());
        Assert.DoesNotContain(events, e => Type(e) == "TaskAssigned" && Seq(e) > Seq(exhausted) && e.GetProperty("machineId").GetString() == "den-tower");
        Assert.Equal(restart.GetProperty("before").GetProperty("lastSequence").GetInt64(), restart.GetProperty("after").GetProperty("lastSequence").GetInt64());
        Assert.Equal(restart.GetProperty("before").GetProperty("streamId").GetString(), restart.GetProperty("after").GetProperty("streamId").GetString());
        Assert.Equal(restart.GetProperty("before").GetProperty("tasks").GetRawText(), restart.GetProperty("after").GetProperty("tasks").GetRawText());
        var watermark = restart.GetProperty("before").GetProperty("lastSequence").GetInt64();
        Assert.Equal(3, restart.GetProperty("leases").GetArrayLength());
        Assert.Equal(3, restart.GetProperty("leasesAfter").GetArrayLength());
        foreach (var lease in restart.GetProperty("leases").EnumerateArray())
        {
            var after = restart.GetProperty("leasesAfter").EnumerateArray().Single(l => l.GetProperty("leaseId").GetString() == lease.GetProperty("leaseId").GetString());
            foreach (var field in new[] { "attemptId", "workerId", "fencingToken", "expiresAt", "state" }) Assert.Equal(lease.GetProperty(field).GetRawText(), after.GetProperty(field).GetRawText());
            Assert.Equal("leased", after.GetProperty("state").GetString());
            Assert.True(after.GetProperty("expiresAt").GetDateTimeOffset() > restart.GetProperty("after").GetProperty("asOf").GetDateTimeOffset());
        }
        var pending = restart.GetProperty("pendingMessageId").GetString();
        Assert.Contains(sent, e => e.GetProperty("payload").GetProperty("messageId").GetString() == pending && Seq(e) <= watermark);
        Assert.Contains(events, e => Type(e) == "MessageAcknowledged" && e.GetProperty("payload").GetProperty("messageId").GetString() == pending && Seq(e) > watermark);
        Assert.DoesNotContain(events, e => Type(e) == "MessageAcknowledged" && e.GetProperty("payload").GetProperty("messageId").GetString() == pending && Seq(e) <= watermark);
        Assert.Equal(3, proof.GetProperty("idleLoad").GetProperty("load").GetProperty("assignedTasks").GetInt32());
        Assert.Equal(0, proof.GetProperty("idleLoad").GetProperty("load").GetProperty("activeSubagents").GetInt32());
        Assert.Empty(proof.GetProperty("idleLoad").GetProperty("load").GetProperty("subagents").EnumerateArray());
        Assert.True(proof.GetProperty("idleLoad").GetProperty("idleWithWork").GetBoolean());
        var combined = text + proof.GetRawText() + File.ReadAllText(Path.Combine(directory, "transcript.md"));
        Assert.DoesNotMatch("relay-worker-[0-9a-f]{64}|(?i)\"(?:token|bootstrapBearer|authorization|tokenHash)\"\\s*:", combined);
        Assert.DoesNotContain("synthetic-fleet-operator-only", combined);
        Assert.DoesNotContain("synthetic-fleet-reader-only", combined);
    }

    private static string? Type(JsonElement item) => item.GetProperty("eventType").GetString();
    private static long Seq(JsonElement item) => item.GetProperty("sequence").GetInt64();
    private static bool Full(JsonElement load) => load.GetProperty("assignedTasks").GetInt32() == 3 && load.GetProperty("activeSubagents").GetInt32() == 3 && load.GetProperty("subagents").GetArrayLength() == 3;

    private static void ValidateLoss(JsonElement[] events, JsonElement lost, JsonElement recovered, DateTimeOffset exited)
    {
        var slate = lost.EnumerateArray().ToArray();
        if (slate.Length != 3 || slate.Select(a => a.GetProperty("leaseId").GetString()).Distinct().Count() != 3)
            throw new InvalidDataException("Expected three distinct lost leases.");
        foreach (var attempt in slate)
        {
            var id = attempt.GetProperty("attemptId").GetString();
            var lease = attempt.GetProperty("leaseId").GetString();
            var expiry = attempt.GetProperty("expiresAt").GetDateTimeOffset();
            var original = events.Single(e => Type(e) == "TaskAssigned" && e.GetProperty("attemptId").GetString() == id);
            var task = original.GetProperty("taskId").GetString();
            bool Match(JsonElement e, string type) => Type(e) == type && e.GetProperty("taskId").GetString() == task;
            if (expiry <= exited || expiry <= original.GetProperty("payload").GetProperty("expiresAt").GetDateTimeOffset()
                || !events.Any(e => Type(e) == "HeartbeatReceived" && e.GetProperty("machineId").GetString() == original.GetProperty("machineId").GetString()
                    && e.GetProperty("timestamp").GetDateTimeOffset() <= exited && e.GetProperty("payload").TryGetProperty("renewals", out var renewals)
                    && renewals.EnumerateArray().Any(r => r.GetProperty("leaseId").GetString() == lease && r.GetProperty("expiresAt").GetDateTimeOffset() == expiry))
                || original.GetProperty("payload").GetProperty("leaseId").GetString() != lease)
                throw new InvalidDataException("Loss must happen during the original live lease.");
            var expired = events.Single(e => Match(e, "TaskLeaseExpired") && e.GetProperty("attemptId").GetString() == id);
            var replacement = events.Single(e => Match(e, "TaskAssigned") && e.GetProperty("attemptId").GetString() != id);
            var recoveredAttempt = recovered.EnumerateArray().Single(a => a.GetProperty("attemptId").GetString() == replacement.GetProperty("attemptId").GetString());
            if (expired.GetProperty("timestamp").GetDateTimeOffset() < expiry
                || replacement.GetProperty("sequence").GetInt64() <= expired.GetProperty("sequence").GetInt64()
                || replacement.GetProperty("machineId").GetString() == original.GetProperty("machineId").GetString()
                || recoveredAttempt.GetProperty("fencingToken").GetInt64() <= attempt.GetProperty("fencingToken").GetInt64()
                || !events.Any(e => Match(e, "TaskRequeued")) || !events.Any(e => Match(e, "TaskCompleted")))
                throw new InvalidDataException("Whole slate must expire, requeue and complete elsewhere with higher fences.");
        }
        if (!events.Any(e => Type(e) == "ResultRejected" && e.GetProperty("payload").GetProperty("code").GetString() == "stale-attempt"
            && slate.Any(a => a.GetProperty("attemptId").GetString() == e.GetProperty("attemptId").GetString())
            && events.Any(a => Type(a) == "TaskAssigned" && a.GetProperty("taskId").GetString() == e.GetProperty("taskId").GetString()
                && a.GetProperty("attemptId").GetString() != e.GetProperty("attemptId").GetString() && Seq(a) < Seq(e)
                && recovered.EnumerateArray().Any(r => r.GetProperty("attemptId").GetString() == a.GetProperty("attemptId").GetString()
                    && r.GetProperty("expiresAt").GetDateTimeOffset() > e.GetProperty("timestamp").GetDateTimeOffset())
                && events.Any(c => Type(c) == "TaskCompleted" && c.GetProperty("attemptId").GetString() == a.GetProperty("attemptId").GetString() && Seq(c) > Seq(e)))))
            throw new InvalidDataException("Lost slate needs a fenced late result.");
    }

    [Fact]
    public void Loss_validator_rejects_partial_slate_or_no_live_ownership()
    {
        var attempts = JsonSerializer.SerializeToElement(Enumerable.Range(1, 3).Select(i => new
        {
            attemptId = "a" + i, leaseId = "l" + i, expiresAt = "2026-11-27T00:00:12Z", fencingToken = 1
        }));
        var recovered = JsonSerializer.SerializeToElement(Enumerable.Range(1, 3).Select(i => new { attemptId = "b" + i, fencingToken = 2, expiresAt = "2026-11-27T00:00:25Z" }));
        Assert.Throws<InvalidDataException>(() => ValidateLoss([], JsonSerializer.SerializeToElement(new object[0]), recovered, DateTimeOffset.UtcNow));
        // Complete original synthetic loss fixture, then mutate its liveness and replacement fence.
        var events = Enumerable.Range(1, 3).SelectMany(i => new[]
        {
            Event(i * 10, "TaskAssigned", i, "a" + i, "one", 1, "2026-11-27T00:00:00Z"),
            Event(i * 10 + 1, "TaskLeaseExpired", i, "a" + i, "one", 1, "2026-11-27T00:00:12Z"),
            Event(i * 10 + 2, "TaskRequeued", i, "a" + i, "one", 1, "2026-11-27T00:00:12Z"),
            Event(i * 10 + 3, "TaskAssigned", i, "b" + i, "two", 2, "2026-11-27T00:00:13Z"),
            Event(i * 10 + 5, "TaskCompleted", i, "b" + i, "two", 2, "2026-11-27T00:00:14Z")
        }).Append(Event(14, "ResultRejected", 1, "a1", "one", 1, "2026-11-27T00:00:13Z")).Concat(Enumerable.Range(1, 3).Select(i =>
            JsonSerializer.SerializeToElement(new { eventType = "HeartbeatReceived", machineId = "one", timestamp = "2026-11-27T00:00:00.5Z",
                payload = new { renewals = new[] { new { leaseId = "l" + i, expiresAt = "2026-11-27T00:00:12Z" } } } }))).ToArray();
        var exit = DateTimeOffset.Parse("2026-11-27T00:00:01Z");
        ValidateLoss(events, attempts, recovered, exit);
        Assert.Throws<InvalidDataException>(() => ValidateLoss(events, attempts, recovered, exit.AddSeconds(12)));
        var changed = JsonSerializer.SerializeToElement(Enumerable.Range(1, 3).Select(i => new { attemptId = "b" + i, fencingToken = 1 }));
        Assert.Throws<InvalidDataException>(() => ValidateLoss(events, attempts, changed, exit));
        Assert.Throws<InvalidDataException>(() => ValidateLoss(events.Where(e => Type(e) != "HeartbeatReceived").ToArray(), attempts, recovered, exit));
        var noExtension = JsonSerializer.SerializeToElement(Enumerable.Range(1, 3).Select(i => new { attemptId = "a" + i, leaseId = "l" + i, expiresAt = "2026-11-27T00:00:06Z", fencingToken = 1 }));
        Assert.Throws<InvalidDataException>(() => ValidateLoss(events, noExtension, recovered, exit));
        Assert.Throws<InvalidDataException>(() => ValidateLoss(events.Where(e => Type(e) != "ResultRejected").Append(Event(99, "ResultRejected", 1, "a1", "one", 1, "2026-11-27T00:00:15Z")).ToArray(), attempts, recovered, exit));
    }

    private static JsonElement Event(int sequence, string type, int task, string attempt, string machine, int fence, string timestamp) =>
        JsonSerializer.SerializeToElement(new { sequence, eventType = type, taskId = "pan-" + (100 + task), attemptId = attempt, machineId = machine, timestamp,
            payload = new { leaseId = "l" + task, fencingToken = fence, code = "stale-attempt", expiresAt = "2026-11-27T00:00:06Z" } });
}
