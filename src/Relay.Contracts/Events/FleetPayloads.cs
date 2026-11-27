using System.Text.Json.Serialization;

namespace Relay.Contracts.Events;

public sealed record AgentRegisteredPayload(string Role, string Runtime, string[] Capabilities,
    int LeaseCapacity = 1);
public sealed record TaskProgressPayload(string Summary,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? ProgressPercent = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SubagentId = null);
public sealed record AgentMessagePayload(string RecipientType, string RecipientId, string Summary,
    string MessageId, string SenderId, string Type,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TaskId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BoardRef = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SenderMachineId = null);
public sealed record MessageAcknowledgedPayload(string MessageId, string RecipientId);
