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
        if (!File.Exists(eventsPath))
            Assert.Skip("orchestrator-run: pwsh ./demo/run-demo.ps1 has not produced a process recording.");
        var bytes = File.ReadAllBytes(eventsPath);
        var text = new UTF8Encoding(false, true).GetString(bytes);
        var events = Validate(text);
        using var provenance = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "provenance.json")));
        var metadata = provenance.RootElement;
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
        Assert.Contains(commands, command => command.Contains("mock-one Hang", StringComparison.Ordinal));
        Assert.Contains(commands, command => command.Contains("mock-two Success", StringComparison.Ordinal));
        Assert.Contains(commands, command => command.Contains("mock-one Exhaustion", StringComparison.Ordinal));
        Assert.Contains(commands, command => command.Contains("mock-one Success", StringComparison.Ordinal));

        var types = events.Select(item => item.GetProperty("eventType").GetString()).ToArray();
        foreach (var type in new[] { "TaskAssigned", "TaskLeaseExpired", "TaskRequeued", "TaskCompleted", "TaskFailed",
                     "ResultRejected", "ControlIssued", "WorkerStateChanged", "UsageReported" })
            Assert.Contains(type, types);
        var assignments = events.Where(item => item.GetProperty("eventType").GetString() == "TaskAssigned"
            && item.GetProperty("taskId").GetString() == "loss").ToArray();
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
            && item.GetProperty("taskId").GetString() == "protocol");
        var transcript = File.ReadAllText(Path.Combine(directory, "transcript.md"));
        Assert.Contains("Restarted controller retained stream", transcript);
        Assert.Contains("Stale base rejected", transcript);
        Assert.Contains("Drain preserved active renewal", transcript);
        var combined = text + transcript + metadata.GetRawText();
        Assert.DoesNotMatch("relay-worker-[0-9a-f]{64}", combined);
        foreach (var secret in new[] { "synthetic-demo-operator-only", "synthetic-enrollment-mock-one", "synthetic-enrollment-mock-two" })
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

    private static string OriginalEvent(int sequence, string id) => JsonSerializer.Serialize(new
    {
        schemaVersion = 1, streamId = "synthetic-recording", eventId = id, sequence,
        eventType = "TaskCreated", timestamp = "2026-11-27T00:00:00Z", taskId = "original-demo-task",
        payload = new { title = "Original synthetic demonstration", dependsOn = Array.Empty<string>(), requiredCapabilities = Array.Empty<string>() }
    });
}
