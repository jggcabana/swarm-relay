using Relay.Contracts.Leases;

namespace Relay.Contracts.Workers;

public sealed record WorkerHeartbeat(
    DateTime ServerTime,
    string State,
    LeaseRenewal? Renewal,
    string[] Diagnostics)
{
    public string ProgressState { get; init; } = "idle";
    public WorkerUsage Usage { get; init; } = new("missing", "unknown", null, null, null, null);
}

public sealed record WorkerUsage(string Status, string Source, DateTime? AsOf,
    long? InputTokens, long? OutputTokens, double? WindowPercent);
