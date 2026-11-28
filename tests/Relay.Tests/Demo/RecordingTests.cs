using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Relay.Contracts.Events;

public sealed class RecordingTests
{
    [Fact]
    public void Saved_process_recording_has_valid_contiguous_events_and_provenance()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "demo", "run-demo.ps1")))
            root = root.Parent;
        Assert.NotNull(root);
        var directory = Path.Combine(root.FullName, "demo", "recordings");
        var eventsPath = Path.Combine(directory, "events.jsonl");
        Assert.True(File.Exists(eventsPath), "Required process recording missing: orchestrator must run pwsh ./demo/run-demo.ps1.");
        var bytes = File.ReadAllBytes(eventsPath);
        var text = new UTF8Encoding(false, true).GetString(bytes);
        var events = Validate(text);
        using var provenance = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "provenance.json")));
        var metadata = provenance.RootElement;
        Assert.True(metadata.TryGetProperty("processLoss", out var processLoss), "Re-record: renewal and process-loss evidence is required.");
        ValidateProcessLoss(events, processLoss, metadata.GetProperty("configuration").GetProperty("leaseTtlSeconds").GetInt32());
        Assert.True(metadata.GetProperty("synthetic").GetBoolean());
        Assert.Equal("REL-009", metadata.GetProperty("assignment").GetString());
        Assert.Matches("^[0-9a-f]{40}$", metadata.GetProperty("sourceCommit").GetString()!);
        Assert.True(metadata.GetProperty("sourceWorktreeDirty").ValueKind is JsonValueKind.True or JsonValueKind.False);
        Assert.True(metadata.GetProperty("recordedAt").GetDateTimeOffset().Offset == TimeSpan.Zero);
        Assert.InRange(metadata.GetProperty("elapsedSeconds").GetDouble(), 0, 180);
        Assert.Equal(events.Length, metadata.GetProperty("eventCount").GetInt32());
        Assert.Equal(events[0].GetProperty("streamId").GetString(), metadata.GetProperty("streamId").GetString());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), metadata.GetProperty("eventsSha256").GetString());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(root.FullName, "demo", "run-demo.ps1")))) ,
            metadata.GetProperty("scriptSha256").GetString());
        var commands = metadata.GetProperty("commands").EnumerateArray().Select(item => item.GetString()!).ToArray();
        Assert.Contains(commands, command => command.Contains("attic-worker-1 Stall", StringComparison.Ordinal));
        Assert.Contains(commands, command => command.Contains("attic-worker-2 Success", StringComparison.Ordinal));
        Assert.Contains(commands, command => command.Contains("attic-worker-1 Exhaustion", StringComparison.Ordinal));
        Assert.Contains(commands, command => command.Contains("attic-worker-1 Success", StringComparison.Ordinal));

        var types = events.Select(item => item.GetProperty("eventType").GetString()).ToArray();
        foreach (var type in new[] { "TaskAssigned", "TaskLeaseExpired", "TaskRequeued", "TaskCompleted", "TaskFailed",
                     "ResultRejected", "ControlIssued", "WorkerStateChanged", "UsageReported" })
            Assert.Contains(type, types);
        var assignments = events.Where(item => item.GetProperty("eventType").GetString() == "TaskAssigned"
            && item.GetProperty("taskId").GetString() == "pan-201").ToArray();
        Assert.Equal(2, assignments.Length);
        Assert.NotEqual(assignments[0].GetProperty("agentId").GetString(), assignments[1].GetProperty("agentId").GetString());
        Assert.NotEqual(assignments[0].GetProperty("payload").GetProperty("leaseId").GetString(),
            assignments[1].GetProperty("payload").GetProperty("leaseId").GetString());
        foreach (var code in new[] { "stale-attempt", "stale-base" })
            Assert.Contains(events, item => item.GetProperty("eventType").GetString() == "ResultRejected"
                && item.GetProperty("payload").GetProperty("code").GetString() == code);
        foreach (var state in new[] { "draining", "exhausted" })
            Assert.Contains(events, item => item.GetProperty("eventType").GetString() == "WorkerStateChanged"
                && item.GetProperty("payload").GetProperty("state").GetString() == state);
        Assert.Contains(events, item => item.GetProperty("eventType").GetString() == "UsageReported"
            && item.GetProperty("payload").GetProperty("source").GetString() == "simulated");
        Assert.Single(events, item => item.GetProperty("eventType").GetString() == "TaskCompleted"
            && item.GetProperty("taskId").GetString() == "pan-203");
        var queuedForExhausted = Assert.Single(events, item => item.GetProperty("eventType").GetString() == "TaskCreated"
            && item.GetProperty("taskId").GetString() == "pan-205");
        var claimedAfterClearing = Assert.Single(events, item => item.GetProperty("eventType").GetString() == "TaskAssigned"
            && item.GetProperty("taskId").GetString() == "pan-205");
        Assert.Contains(events, item => item.GetProperty("eventType").GetString() == "HeartbeatReceived"
            && item.GetProperty("agentId").GetString() == claimedAfterClearing.GetProperty("agentId").GetString()
            && item.GetProperty("payload").GetProperty("simulated").GetBoolean()
            && item.GetProperty("payload").TryGetProperty("exhausted", out var exhausted) && exhausted.GetBoolean()
            && item.GetProperty("sequence").GetInt64() < queuedForExhausted.GetProperty("sequence").GetInt64());
        Assert.Contains(events, item => item.GetProperty("eventType").GetString() == "HeartbeatReceived"
            && item.GetProperty("agentId").GetString() == claimedAfterClearing.GetProperty("agentId").GetString()
            && item.GetProperty("payload").TryGetProperty("exhausted", out var exhausted) && !exhausted.GetBoolean()
            && item.GetProperty("sequence").GetInt64() > queuedForExhausted.GetProperty("sequence").GetInt64()
            && item.GetProperty("sequence").GetInt64() < claimedAfterClearing.GetProperty("sequence").GetInt64());
        var transcript = File.ReadAllText(Path.Combine(directory, "transcript.md"));
        Assert.Contains("Restarted relay server retained stream", transcript);
        Assert.Contains("Stale base rejected", transcript);
        Assert.Contains("Drain preserved active renewal", transcript);
        Assert.Contains("Observed loss lease expiry extension", transcript);
        Assert.Contains("Late result replayed by the harness with the retired fence", transcript);
        Assert.Contains("Real Exhaustion worker left eligible work queued", transcript);
        var combined = text + transcript + metadata.GetRawText();
        Assert.DoesNotMatch("relay-worker-[0-9a-f]{64}", combined);
        foreach (var secret in new[] { "synthetic-demo-operator-only", "synthetic-enrollment-attic-worker-1", "synthetic-enrollment-attic-worker-2" })
            Assert.DoesNotContain(secret, combined);
        Assert.DoesNotMatch("(?i)\"(?:token|bootstrapBearer|authorization|tokenHash)\"\\s*:", combined);
    }

    [Fact]
    public void Recording_validation_rejects_gaps_duplicate_identity_and_invalid_payloads()
    {
        var first = OriginalEvent(1, "one");
        var second = OriginalEvent(2, "two");
        Assert.Equal(2, Validate(first + "\n" + second + "\n").Length);
        Assert.Throws<InvalidDataException>(() => Validate(first + "\n" + OriginalEvent(3, "three") + "\n"));
        Assert.Throws<InvalidDataException>(() => Validate(first + "\n" + OriginalEvent(2, "one") + "\n"));
        var malformed = JsonNode.Parse(second)!;
        malformed["payload"] = new JsonObject();
        Assert.Throws<InvalidDataException>(() => Validate(first + "\n" + malformed.ToJsonString() + "\n"));
        Assert.Throws<InvalidDataException>(() => Validate(first));
        Assert.Throws<InvalidDataException>(() => Validate(""));
    }

    private static JsonElement[] Validate(string text)
    {
        if (text.Length == 0 || !text.EndsWith('\n')) throw new InvalidDataException("JSONL framing.");
        var lines = text[..^1].Split('\n');
        var events = lines.Select(line =>
        {
            using var document = JsonDocument.Parse(line);
            return document.RootElement.Clone();
        }).ToArray();
        var cursor = new EventCursor(events[0].GetProperty("streamId").GetString()!);
        foreach (var item in events)
            if (cursor.Observe(item) != "accept") throw new InvalidDataException("Invalid or unordered recording.");
        return events;
    }

    private static void ValidateProcessLoss(JsonElement[] events, JsonElement evidence, int ttlSeconds)
    {
        void Require(bool condition)
        {
            if (!condition) throw new InvalidDataException("Missing or inconsistent renewal, kill, expiry and reassignment evidence.");
        }
        string? Text(JsonElement value, string name) => value.GetProperty(name).GetString();
        DateTimeOffset Time(JsonElement value, string name) => value.GetProperty(name).GetDateTimeOffset();
        var task = Text(evidence, "taskId");
        var attempt = Text(evidence, "attemptId");
        var lease = Text(evidence, "leaseId");
        Require(task == "pan-201" && Text(evidence, "workerId") == "attic-worker-1");
        var assigned = events.First(item => Text(item, "eventType") == "TaskAssigned" && Text(item, "taskId") == task);
        Require(Text(assigned, "attemptId") == attempt && Text(assigned.GetProperty("payload"), "leaseId") == lease);
        var initialExpiry = Time(evidence, "initialExpiresAt");
        var renewedExpiry = Time(evidence, "renewedExpiresAt");
        var finalExpiry = Time(evidence, "finalExpiresAt");
        var killRequested = Time(evidence, "killRequestedAt");
        var exited = Time(evidence, "processExitedAt");
        var observed = Time(evidence, "expiryObservedAt");
        Require(initialExpiry >= Time(assigned.GetProperty("payload"), "expiresAt") && renewedExpiry > initialExpiry);
        Require(finalExpiry >= renewedExpiry && killRequested <= exited && exited < finalExpiry);
        var renewals = events.Where(item => Text(item, "eventType") == "HeartbeatReceived"
            && item.TryGetProperty("attemptId", out var id) && id.GetString() == attempt
            && item.GetProperty("payload").TryGetProperty("renewal", out _)).ToArray();
        Require(renewals.Length > 0);
        Require(renewals.All(item => Text(item, "taskId") == task && Text(item, "agentId") == Text(assigned, "agentId")
            && Text(item.GetProperty("payload").GetProperty("renewal"), "leaseId") == lease && Time(item, "timestamp") <= exited));
        Require(renewals.Any(item => Time(item.GetProperty("payload").GetProperty("renewal"), "expiresAt") == renewedExpiry
            && Time(item, "timestamp") <= killRequested));
        Require(Time(renewals[^1].GetProperty("payload").GetProperty("renewal"), "expiresAt") == finalExpiry);
        var expired = events.Single(item => Text(item, "eventType") == "TaskLeaseExpired"
            && Text(item, "taskId") == task && Text(item, "attemptId") == attempt);
        var allowance = evidence.GetProperty("sweepAllowanceSeconds").GetInt32();
        // The expiry event is stamped by the sweep that observed it: at or after the renewed expiry, within the allowance.
        var sweptAt = Time(expired, "timestamp");
        Require(Text(expired.GetProperty("payload"), "leaseId") == lease && sweptAt >= finalExpiry && sweptAt <= finalExpiry.AddSeconds(allowance));
        Require(expired.GetProperty("sequence").GetInt64() > renewals[^1].GetProperty("sequence").GetInt64());
        Require(allowance is >= 0 and <= 3 && finalExpiry <= exited.AddSeconds(ttlSeconds));
        Require(observed >= finalExpiry && observed <= exited.AddSeconds(ttlSeconds + allowance));
        Require(events.Any(item => Text(item, "eventType") == "TaskAssigned" && Text(item, "taskId") == task
            && Text(item, "attemptId") != attempt && Text(item, "agentId") != Text(assigned, "agentId")
            && item.GetProperty("sequence").GetInt64() > expired.GetProperty("sequence").GetInt64()));
        Require(events.Any(item => Text(item, "eventType") == "ResultRejected" && Text(item, "taskId") == task
            && Text(item, "attemptId") == attempt && Text(item.GetProperty("payload"), "code") == "stale-attempt"
            && item.GetProperty("sequence").GetInt64() > expired.GetProperty("sequence").GetInt64()));
    }

    [Fact]
    public void Loss_evidence_rejects_missing_renewal_wrong_attempt_and_expiry_without_process_exit()
    {
        JsonElement Item(int sequence, string type, string attempt, string timestamp, object payload) => JsonSerializer.SerializeToElement(new
        {
            sequence, eventType = type, attemptId = attempt, taskId = "pan-201", agentId = attempt == "original" ? "one" : "two", timestamp, payload
        });
        var events = new[]
        {
            Item(1, "TaskAssigned", "original", "2026-11-27T00:00:00Z", new { leaseId = "retired", expiresAt = "2026-11-27T00:00:06Z" }),
            Item(2, "HeartbeatReceived", "original", "2026-11-27T00:00:01Z", new { renewal = new { leaseId = "retired", expiresAt = "2026-11-27T00:00:07Z" } }),
            Item(3, "TaskLeaseExpired", "original", "2026-11-27T00:00:07Z", new { leaseId = "retired" }),
            Item(4, "TaskAssigned", "replacement", "2026-11-27T00:00:07.1Z", new { leaseId = "new" }),
            Item(5, "ResultRejected", "original", "2026-11-27T00:00:08Z", new { code = "stale-attempt" })
        };
        var proof = JsonSerializer.SerializeToElement(new
        {
            taskId = "pan-201", workerId = "attic-worker-1", leaseId = "retired", attemptId = "original",
            initialExpiresAt = "2026-11-27T00:00:06Z", renewedExpiresAt = "2026-11-27T00:00:07Z", finalExpiresAt = "2026-11-27T00:00:07Z",
            killRequestedAt = "2026-11-27T00:00:01.5Z", processExitedAt = "2026-11-27T00:00:01.6Z",
            expiryObservedAt = "2026-11-27T00:00:07.2Z", sweepAllowanceSeconds = 3
        });
        ValidateProcessLoss(events, proof, 6);
        Assert.Throws<InvalidDataException>(() => ValidateProcessLoss(events.Where(item => item.GetProperty("eventType").GetString() != "HeartbeatReceived").ToArray(), proof, 6));
        var wrongAttempt = events.ToArray();
        wrongAttempt[1] = Item(2, "HeartbeatReceived", "replacement", "2026-11-27T00:00:01Z", new { renewal = new { leaseId = "retired", expiresAt = "2026-11-27T00:00:07Z" } });
        Assert.Throws<InvalidDataException>(() => ValidateProcessLoss(wrongAttempt, proof, 6));
        var lateExit = JsonNode.Parse(proof.GetRawText())!;
        lateExit["processExitedAt"] = "2026-11-27T00:00:09Z";
        Assert.Throws<InvalidDataException>(() => ValidateProcessLoss(events, JsonSerializer.SerializeToElement(lateExit), 6));
        var wrongExpiryLease = events.ToArray();
        wrongExpiryLease[2] = Item(3, "TaskLeaseExpired", "original", "2026-11-27T00:00:07Z", new { leaseId = "unrelated" });
        Assert.Throws<InvalidDataException>(() => ValidateProcessLoss(wrongExpiryLease, proof, 6));
        var unrelatedRejection = events.ToArray();
        unrelatedRejection[4] = Item(5, "ResultRejected", "replacement", "2026-11-27T00:00:08Z", new { code = "stale-attempt" });
        Assert.Throws<InvalidDataException>(() => ValidateProcessLoss(unrelatedRejection, proof, 6));
    }

    private static string OriginalEvent(int sequence, string id) => JsonSerializer.Serialize(new
    {
        schemaVersion = 1, streamId = "synthetic-recording", eventId = id, sequence,
        eventType = "TaskCreated", timestamp = "2026-11-27T00:00:00Z", taskId = "original-demo-task",
        payload = new { title = "Original synthetic demonstration", dependsOn = Array.Empty<string>(), requiredCapabilities = Array.Empty<string>() }
    });
}
