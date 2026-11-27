using System.Text.Json;
using Relay.Contracts;
using Relay.Contracts.Events;
using Relay.Contracts.Leases;
using Relay.Contracts.Messages;
using Relay.Contracts.Tasks;
using Relay.Contracts.Workers;

public sealed class FleetContractTests
{
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    public static IEnumerable<object[]> Fixtures()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "docs", "contracts"))) root = root.Parent;
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root!.FullName, "docs", "contracts", "fixtures", "fleet.json")));
        foreach (var c in document.RootElement.EnumerateArray())
            yield return [c.GetProperty("name").GetString()!, c.GetProperty("kind").GetString()!,
                c.GetProperty("value").GetRawText(), c.GetProperty("expected").GetString()!];
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Fleet_shapes_and_events_match_frozen_cases(string name, string kind, string json, string expected)
    {
        using var document = JsonDocument.Parse(json);
        var value = document.RootElement;
        var actual = kind switch
        {
            "event" => EventValidation.Classify(value),
            "message" => FleetValidation.Message(value) ?? "accept",
            "message-body" => FleetValidation.MessageBody(value.GetString()!) ?? "accept",
            "capacity" => FleetValidation.Capacity(value) ? "accept" : "invalid-request",
            "registration-capacity" => FleetValidation.RegistrationCapacity(value.GetProperty("request"),
                value.GetProperty("ceiling").GetInt32()) ?? "accept",
            _ => throw new InvalidOperationException(kind)
        };
        Assert.True(expected == actual, $"{name}: expected {expected}, got {actual}");
        if (actual != "accept" || kind is "capacity" or "registration-capacity" or "message-body") return;
        var roundtrip = kind == "message"
            ? JsonSerializer.SerializeToElement(JsonSerializer.Deserialize<MessageRequest>(json, Wire), Wire)
            : JsonSerializer.SerializeToElement(JsonSerializer.Deserialize<EventEnvelope<JsonElement>>(json, Wire), Wire);
        Assert.Equal(actual, kind == "message" ? FleetValidation.Message(roundtrip) ?? "accept" : EventValidation.Classify(roundtrip));
    }

    [Fact]
    public void Optional_fields_preserve_existing_constructors_and_default_capacity()
    {
        var registration = new WorkerRegistrationRequest([], "controller", "synthetic");
        Assert.False(JsonSerializer.SerializeToElement(registration, Wire).TryGetProperty("leaseCapacity", out _));
        Assert.Equal(1, new WorkerEnrollment("worker-one", "machine-one", "agent-one", []).LeaseCapacity);
        Assert.Equal(1, JsonSerializer.Deserialize<WorkerRegistration>("""
            {"workerId":"worker-one","machineId":"machine-one","agentId":"agent-one",
             "capabilities":[],"state":"online","token":"synthetic-placeholder","tokenExpiresAt":"2026-11-27T00:00:00Z"}
            """, Wire)!.LeaseCapacity);
        var progress = new LeaseProgressRequest(1, "Synthetic progress", null);
        Assert.False(JsonSerializer.SerializeToElement(progress, Wire).TryGetProperty("subagentId", out _));
        Assert.False(JsonSerializer.SerializeToElement(new WorkerHeartbeat(DateTime.UnixEpoch, "online", null, []), Wire)
            .TryGetProperty("renewals", out _));
    }

    [Fact]
    public void Board_reference_survives_manifest_view_and_event_serialization()
    {
        var manifest = new TaskManifest("task-one", "Synthetic", new string('a', 40), "workspace-one",
            ["src/**"], [], [], 0, 1, "2026-11-28T00:00:00Z") { BoardRef = "item-one" };
        var copy = JsonSerializer.Deserialize<TaskManifest>(JsonSerializer.Serialize(manifest, Wire), Wire)!;
        var view = TaskView.FromManifest(copy, "queued", 0, DateTime.UnixEpoch);
        Assert.Equal("item-one", JsonSerializer.SerializeToElement(view, Wire).GetProperty("boardRef").GetString());
        var payload = new TaskCreatedPayload("Synthetic", [], []) { BoardRef = copy.BoardRef };
        Assert.Equal("item-one", JsonSerializer.SerializeToElement(payload, Wire).GetProperty("boardRef").GetString());
        Assert.False(JsonSerializer.SerializeToElement(manifest with { BoardRef = null }, Wire).TryGetProperty("boardRef", out _));
    }

    [Fact]
    public void Fleet_records_keep_wire_names_and_malformed_optional_load_for_diagnosis()
    {
        var registration = new WorkerRegistrationRequest([], "controller", "synthetic") { LeaseCapacity = 4 };
        Assert.Equal(4, JsonSerializer.SerializeToElement(registration, Wire).GetProperty("leaseCapacity").GetInt32());
        var progress = new LeaseProgressRequest(1, "Synthetic", null) { SubagentId = "sub-one" };
        Assert.Equal("sub-one", JsonSerializer.SerializeToElement(progress, Wire).GetProperty("subagentId").GetString());
        var request = JsonSerializer.Deserialize<WorkerHeartbeatRequest>("""
            {"activeLeases":[{"leaseId":"lease-one","fencingToken":1}],"load":"malformed"}
            """, Wire)!;
        Assert.Single(request.ActiveLeases!);
        Assert.False(FleetValidation.Load(request.Load!.Value));
        var load = new WorkerLoad(1, 1, [new SubagentLoad("sub-one", "synthetic", "task-one", "running")]);
        Assert.True(FleetValidation.Load(JsonSerializer.SerializeToElement(load, Wire)));
        var message = new FleetMessage("message-one", 1, "commander", DateTime.UnixEpoch,
            "STATUS", "broadcast", "broadcast", "Synthetic status");
        var inbox = new MessageInbox("synthetic-stream", [message], 1);
        Assert.Equal(inbox.Messages[0], JsonSerializer.Deserialize<MessageInbox>(JsonSerializer.Serialize(inbox, Wire), Wire)!.Messages[0]);
        var ack = new MessageAcknowledgement("message-one", "commander", DateTime.UnixEpoch);
        Assert.Equal(ack, JsonSerializer.Deserialize<MessageAcknowledgement>(JsonSerializer.Serialize(ack, Wire), Wire));
    }
}
