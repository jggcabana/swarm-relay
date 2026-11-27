using System.Text.Json.Serialization;

namespace Relay.Contracts.Tasks;

public sealed record TaskView(
    string TaskId,
    string Title,
    string BaseCommit,
    string WorkspaceId,
    string[] WritePaths,
    string[] RequiredCapabilities,
    string[] DependsOn,
    int Priority,
    int MaxAttempts,
    string Deadline,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CorrelationId,
    string State,
    int AttemptCount,
    DateTime CreatedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TaskAttemptView[]? Attempts)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BoardRef { get; init; }

    public static TaskView FromManifest(
        TaskManifest manifest,
        string state,
        int attemptCount,
        DateTime createdAt,
        TaskAttemptView[]? attempts = null) =>
        new(manifest.TaskId, manifest.Title, manifest.BaseCommit, manifest.WorkspaceId,
            manifest.WritePaths, manifest.RequiredCapabilities, manifest.DependsOn, manifest.Priority,
            manifest.MaxAttempts, manifest.Deadline, manifest.CorrelationId, state, attemptCount,
            createdAt, attempts) { BoardRef = manifest.BoardRef };
}

public sealed record TaskAttemptView(
    string AttemptId,
    string LeaseId,
    string WorkerId,
    long FencingToken,
    DateTime AcquiredAt,
    DateTime ExpiresAt,
    string State,
    DateTime? FinishedAt,
    string? Outcome,
    string? Reason);
