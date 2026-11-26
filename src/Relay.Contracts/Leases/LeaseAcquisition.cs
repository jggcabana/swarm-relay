using Relay.Contracts.Tasks;

namespace Relay.Contracts.Leases;

public sealed record LeaseAcquisition(
    string LeaseId,
    string AttemptId,
    string WorkerId,
    long FencingToken,
    DateTime ExpiresAt,
    TaskView Task);

public sealed record LeaseProof(string LeaseId, long FencingToken);

public sealed record LeaseRenewal(string LeaseId, DateTime ExpiresAt);
