using System.Text.Json.Serialization;

namespace Relay.Contracts.Messages;

public sealed record MessageRequest(string Type, string RecipientType, string RecipientId, string Summary,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TaskId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BoardRef = null);

public sealed record FleetMessage(string MessageId, long Sequence, string SenderId, DateTime CreatedAt,
    string Type, string RecipientType, string RecipientId, string Summary,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TaskId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BoardRef = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SenderMachineId = null);

public sealed record MessageInbox(string StreamId, FleetMessage[] Messages, long NextAfter);
public sealed record MessageAcknowledgement(string MessageId, string RecipientId, DateTime AcknowledgedAt);
