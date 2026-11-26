using System.Text.Json.Serialization;

namespace Relay.Contracts.Leases;

public sealed record LeaseProgressRequest(long FencingToken, string Summary, decimal? ProgressPercent);

public sealed record LeaseCompletionRequest(
    long FencingToken,
    string BaseCommit,
    string? HeadCommit,
    string Outcome,
    string Summary,
    VerificationLeg[] Verification,
    string? Reason,
    bool? Retryable);

public sealed record VerificationLeg(
    string Command,
    string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason);

public sealed record LeaseCompletion(string TaskId, string AttemptId, string Outcome, string State);
