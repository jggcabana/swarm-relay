using System.Text.Json.Serialization;

namespace Relay.Contracts.Tasks;

public sealed record TaskManifest(
    [property: JsonRequired] string TaskId,
    [property: JsonRequired] string Title,
    [property: JsonRequired] string BaseCommit,
    [property: JsonRequired] string WorkspaceId,
    [property: JsonRequired] string[] WritePaths,
    [property: JsonRequired] string[] RequiredCapabilities,
    [property: JsonRequired] string[] DependsOn,
    [property: JsonRequired] int Priority,
    [property: JsonRequired] int MaxAttempts,
    [property: JsonRequired] string Deadline,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CorrelationId = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BoardRef { get; init; }
}
