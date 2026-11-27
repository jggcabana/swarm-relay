using System.Text.Json;
using System.Text.Json.Nodes;
using Relay.Contracts.Events;

public sealed class EventContractTests
{
    public static IEnumerable<object[]> Fixtures()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "docs", "contracts")))
            directory = directory.Parent;
        if (directory is null) throw new InvalidOperationException("Cannot find frozen fixtures.");
        foreach (var file in new[] { "valid.json", "invalid.json" })
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "docs", "contracts", "fixtures", file)));
            foreach (var fixture in document.RootElement.EnumerateArray())
                yield return [fixture.GetProperty("name").GetString()!, fixture.GetProperty("expected").GetString()!, fixture.GetProperty("event").GetRawText()];
        }
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Frozen_fixture_classification_and_wire_roundtrip(string name, string expected, string json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.True(expected == EventValidation.Classify(document.RootElement), name);
        if (expected == "accept")
        {
            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var envelope = JsonSerializer.Deserialize<EventEnvelope<JsonElement>>(json, options)!;
            using var roundtrip = JsonDocument.Parse(JsonSerializer.Serialize(envelope, options));
            Assert.Equal("accept", EventValidation.Classify(roundtrip.RootElement));
        }
    }

    [Fact]
    public void Cursor_requires_contiguity_scoped_identity_and_supported_schema()
    {
        var cursor = new EventCursor("synthetic-stream");
        Assert.Equal("accept", cursor.Observe(Event(1, "one")));
        Assert.Equal("duplicate", cursor.Observe(Event(1, "one")));
        Assert.Equal("conflicting-identity", cursor.Observe(Event(1, "other")));
        Assert.Equal("conflicting-identity", cursor.Observe(Event(2, "one")));
        Assert.Equal("sequence-gap", cursor.Observe(Event(3, "three")));
        Assert.Equal("unsupported-version", cursor.Observe(Event(2, "two", version: 2)));
        Assert.Equal("invalid-payload", cursor.Observe(Event(2, "two", payload: new { title = "missing arrays" })));
        Assert.Equal(1, cursor.LastSequence);
        Assert.Equal("skip-unknown-event", cursor.Observe(Event(2, "two", type: "FutureEvent")));
        Assert.Equal(2, cursor.LastSequence);
        Assert.Equal("accept", cursor.Observe(Event(3, "three")));
        Assert.Equal("stream-changed", cursor.Observe(Event(4, "four", stream: "replacement")));
        cursor.Reset("replacement", 10);
        Assert.Equal("snapshot-covered", cursor.Observe(Event(10, "ten", stream: "replacement")));
        Assert.Equal("accept", cursor.Observe(Event(11, "one", stream: "replacement")));
        Assert.Equal(11, cursor.LastSequence);
    }

    [Fact]
    public void Duplicate_json_properties_and_wrong_optional_types_are_invalid()
    {
        var json = Event(1, "one").GetRawText().Replace("\"schemaVersion\":1", "\"schemaVersion\":1,\"schemaVersion\":1");
        using var document = JsonDocument.Parse(json);
        Assert.Equal("invalid-envelope", EventValidation.Classify(document.RootElement));
        var item = JsonNode.Parse(Event(1, "one").GetRawText())!;
        item["machineId"] = 42;
        Assert.Equal("invalid-envelope", EventValidation.Classify(JsonSerializer.SerializeToElement(item)));
    }

    [Theory]
    [InlineData("2026-11-27T03:59:00Z", true)]
    [InlineData("2026-11-27T03:59:00.1234567Z", true)]
    [InlineData("2026-11-27T03:59Z", false)]
    [InlineData("2026-11-27T03:59:00.12345678Z", false)]
    [InlineData("2026-11-27T03:59:00Z\n", false)]
    [InlineData("2026-11-27T03:59:00+00:00", false)]
    [InlineData("2026-02-30T03:59:00Z", false)]
    public void Shared_timestamp_validator_enforces_the_wire_format(string timestamp, bool valid)
    {
        Assert.Equal(valid, UtcTimestamp.TryRead(JsonSerializer.SerializeToElement(timestamp), out _));
        var item = JsonNode.Parse(Event(1, "one").GetRawText())!;
        item["timestamp"] = timestamp;
        Assert.Equal(valid ? "accept" : "invalid-envelope", EventValidation.Classify(JsonSerializer.SerializeToElement(item)));
    }

    private static JsonElement Event(long sequence, string id, string stream = "synthetic-stream", int version = 1,
        string type = "TaskCreated", object? payload = null) => JsonSerializer.SerializeToElement(new
        {
            schemaVersion = version, streamId = stream, eventId = id, sequence, eventType = type,
            timestamp = "2026-11-27T00:00:00Z", taskId = "synthetic-task",
            payload = payload ?? new { title = "Synthetic", dependsOn = Array.Empty<string>(), requiredCapabilities = Array.Empty<string>() }
        });
}
