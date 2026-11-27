using System.Text.Json.Serialization;

namespace Relay.Contracts.Events;

public sealed record EventEnvelope<TPayload>(
    int SchemaVersion,
    string StreamId,
    string EventId,
    long Sequence,
    string EventType,
    DateTime Timestamp,
    TPayload Payload,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TaskId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CorrelationId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MachineId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AgentId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AttemptId);

public sealed record TaskCreatedPayload(string Title, string[] DependsOn, string[] RequiredCapabilities)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BoardRef { get; init; }
}
