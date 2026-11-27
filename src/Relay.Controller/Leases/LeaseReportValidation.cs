using Relay.Contracts.Leases;
using Relay.Contracts;
using System.Text.Json;
using Relay.Controller.Tasks;

namespace Relay.Controller.Leases;

internal static class LeaseReportValidation
{
    public static bool IsValid(LeaseProgressRequest request) =>
        request.FencingToken > 0 && TaskValidation.IsSafeDisplayText(request.Summary)
        && request.ProgressPercent is null or (>= 0 and <= 100)
        && (request.SubagentId is null || FleetValidation.Pointer(JsonSerializer.SerializeToElement(request.SubagentId)));

    public static bool IsValid(LeaseCompletionRequest request) =>
        request.FencingToken > 0
        && TaskValidation.IsCommitId(request.BaseCommit)
        && (request.HeadCommit is null || TaskValidation.IsCommitId(request.HeadCommit))
        && TaskValidation.IsSafeDisplayText(request.Summary)
        && (request.Reason is null || TaskValidation.IsSafeDisplayText(request.Reason))
        && (request.Outcome == "succeeded" && request.HeadCommit is not null
            || request.Outcome == "failed" && request.Reason is not null && request.Retryable.HasValue)
        && request.Verification is not null && request.Verification.All(ValidLeg);

    public static string?[] TextFields(LeaseProgressRequest request) => [request.Summary, request.SubagentId];

    public static string?[] TextFields(LeaseCompletionRequest request) =>
        [request.BaseCommit, request.HeadCommit, request.Outcome, request.Summary, request.Reason,
            .. request.Verification.SelectMany(leg => new[] { leg.Command, leg.Status, leg.Reason })];

    private static bool ValidLeg(VerificationLeg? leg) =>
        leg is not null
        && TaskValidation.IsSafeDisplayText(leg.Command)
        && leg.Status is "PASS" or "FAIL" or "NOT-RUN"
        && (leg.Reason is null ? leg.Status == "PASS" : TaskValidation.IsSafeDisplayText(leg.Reason));
}
