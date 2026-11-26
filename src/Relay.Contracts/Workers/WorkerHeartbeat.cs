using Relay.Contracts.Leases;

namespace Relay.Contracts.Workers;

public sealed record WorkerHeartbeat(
    DateTime ServerTime,
    string State,
    LeaseRenewal? Renewal,
    string[] Diagnostics);
