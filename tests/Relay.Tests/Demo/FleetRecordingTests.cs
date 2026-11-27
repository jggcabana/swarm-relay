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
        var sent = events.Where(e => Type(e) == "AgentMessageSent").ToArray();
        foreach (var type in new[] { "STATUS", "QUESTION" })
            Assert.Contains(sent, message => message.GetProperty("payload").GetProperty("type").GetString() == type
                && events.Any(ack => Type(ack) == "MessageAcknowledged"
                    && ack.GetProperty("payload").GetProperty("recipientId").GetString() == "commander"
                    && ack.GetProperty("payload").GetProperty("messageId").GetString() == message.GetProperty("payload").GetProperty("messageId").GetString()));
        Assert.Equal(6, events.Count(e => Type(e) == "TaskCompleted"));
        Assert.Equal(12, events.Count(e => Type(e) == "TaskCreated"));
        var restart = proof.GetProperty("restart");
        Assert.Equal(restart.GetProperty("before").GetProperty("lastSequence").GetInt64(), restart.GetProperty("after").GetProperty("lastSequence").GetInt64());
        Assert.Equal(restart.GetProperty("before").GetProperty("tasks").GetRawText(), restart.GetProperty("after").GetProperty("tasks").GetRawText());
        Assert.Equal(3, proof.GetProperty("idleLoad").GetProperty("load").GetProperty("assignedTasks").GetInt32());
        Assert.True(proof.GetProperty("idleLoad").GetProperty("idleWithWork").GetBoolean());
        var combined = text + proof.GetRawText() + File.ReadAllText(Path.Combine(directory, "transcript.md"));
        Assert.DoesNotMatch("relay-worker-[0-9a-f]{64}|(?i)\"(?:token|bootstrapBearer|authorization|tokenHash)\"\\s*:", combined);
        Assert.DoesNotContain("synthetic-fleet-operator-only", combined);
    }

    private static string? Type(JsonElement item) => item.GetProperty("eventType").GetString();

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
            if (expiry <= exited || original.GetProperty("payload").GetProperty("leaseId").GetString() != lease)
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
            && slate.Any(a => a.GetProperty("attemptId").GetString() == e.GetProperty("attemptId").GetString())))
            throw new InvalidDataException("Lost slate needs a fenced late result.");
    }

    [Fact]
    public void Loss_validator_rejects_partial_slate_or_no_live_ownership()
    {
        var attempts = JsonSerializer.SerializeToElement(Enumerable.Range(1, 3).Select(i => new
        {
            attemptId = "a" + i, leaseId = "l" + i, expiresAt = "2026-11-27T00:00:12Z", fencingToken = 1
        }));
        var recovered = JsonSerializer.SerializeToElement(Enumerable.Range(1, 3).Select(i => new { attemptId = "b" + i, fencingToken = 2 }));
        Assert.Throws<InvalidDataException>(() => ValidateLoss([], JsonSerializer.SerializeToElement(new object[0]), recovered, DateTimeOffset.UtcNow));
        // Complete original synthetic loss fixture, then mutate its liveness and replacement fence.
        var events = Enumerable.Range(1, 3).SelectMany(i => new[]
        {
            Event(i * 10, "TaskAssigned", i, "a" + i, "one", 1, "2026-11-27T00:00:00Z"),
            Event(i * 10 + 1, "TaskLeaseExpired", i, "a" + i, "one", 1, "2026-11-27T00:00:12Z"),
            Event(i * 10 + 2, "TaskRequeued", i, "a" + i, "one", 1, "2026-11-27T00:00:12Z"),
            Event(i * 10 + 3, "TaskAssigned", i, "b" + i, "two", 2, "2026-11-27T00:00:13Z"),
            Event(i * 10 + 4, "TaskCompleted", i, "b" + i, "two", 2, "2026-11-27T00:00:14Z")
        }).Append(Event(40, "ResultRejected", 1, "a1", "one", 1, "2026-11-27T00:00:15Z")).ToArray();
        var exit = DateTimeOffset.Parse("2026-11-27T00:00:01Z");
        ValidateLoss(events, attempts, recovered, exit);
        Assert.Throws<InvalidDataException>(() => ValidateLoss(events, attempts, recovered, exit.AddSeconds(12)));
        var changed = JsonSerializer.SerializeToElement(Enumerable.Range(1, 3).Select(i => new { attemptId = "b" + i, fencingToken = 1 }));
        Assert.Throws<InvalidDataException>(() => ValidateLoss(events, attempts, changed, exit));
    }

    private static JsonElement Event(int sequence, string type, int task, string attempt, string machine, int fence, string timestamp) =>
        JsonSerializer.SerializeToElement(new { sequence, eventType = type, taskId = "work-" + task, attemptId = attempt, machineId = machine, timestamp,
            payload = new { leaseId = "l" + task, fencingToken = fence, code = "stale-attempt" } });
}
