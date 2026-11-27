using Relay.Contracts.Leases;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Relay.Contracts.Workers;

public sealed record WorkerHeartbeat(
    DateTime ServerTime,
    string State,
    LeaseRenewal? Renewal,
    string[] Diagnostics)
{
    public string ProgressState { get; init; } = "idle";
    public WorkerUsage Usage { get; init; } = new("missing", "unknown", null, null, null, null);
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LeaseRenewal[]? Renewals { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LeaseDiagnostic[]? LeaseDiagnostics { get; init; }
}

public sealed record LeaseDiagnostic(string Code, string LeaseId);

// Raw optional telemetry lets a host diagnose bad input without rejecting liveness.
public sealed record WorkerHeartbeatRequest(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LeaseProof? ActiveLease = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LeaseProof[]? ActiveLeases = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Resources = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Usage = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Exhausted = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Load = null);

public sealed record WorkerUsage(string Status, string Source, DateTime? AsOf,
    long? InputTokens, long? OutputTokens, double? WindowPercent);

public sealed record WorkerLoad(int ActiveSubagents, int AssignedTasks, SubagentLoad[] Subagents);
public sealed record SubagentLoad(string SubagentId, string Runtime, string TaskId, string State);
