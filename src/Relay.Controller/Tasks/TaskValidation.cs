using System.Globalization;
using System.Text.RegularExpressions;
using Relay.Contracts.Tasks;

namespace Relay.Controller.Tasks;

internal static partial class TaskValidation
{
    private static readonly string[] ReservedNames =
        ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
         "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];

    public static bool TryValidate(TaskManifest manifest, out DateTimeOffset deadline)
    {
        deadline = default;
        return !string.IsNullOrWhiteSpace(manifest.TaskId)
            && !string.IsNullOrWhiteSpace(manifest.Title)
            && !string.IsNullOrWhiteSpace(manifest.WorkspaceId)
            && (manifest.CorrelationId is null || !string.IsNullOrWhiteSpace(manifest.CorrelationId))
            && manifest.BaseCommit is not null && CommitIdPattern().IsMatch(manifest.BaseCommit)
            && manifest.WritePaths is not null && manifest.WritePaths.All(IsWritePath)
            && HasNonblankValues(manifest.RequiredCapabilities)
            && HasNonblankValues(manifest.DependsOn)
            && manifest.DependsOn.Distinct(StringComparer.Ordinal).Count() == manifest.DependsOn.Length
            && !manifest.DependsOn.Contains(manifest.TaskId, StringComparer.Ordinal)
            && manifest.MaxAttempts > 0
            && manifest.Deadline is not null && UtcTimestampPattern().IsMatch(manifest.Deadline)
            && DateTimeOffset.TryParse(manifest.Deadline, CultureInfo.InvariantCulture, DateTimeStyles.None, out deadline);
    }

    public static bool WorkspaceAllows(IConfiguration configuration, TaskManifest manifest)
    {
        var workspace = configuration.GetSection("Relay:Workspaces").GetChildren()
            .FirstOrDefault(entry => string.Equals(entry.Key, manifest.WorkspaceId, StringComparison.Ordinal));
        if (workspace is null)
        {
            return false;
        }

        var writeRoots = workspace.GetSection("WriteRoots").GetChildren()
            .Select(entry => entry.Value).OfType<string>().Where(IsRelativePath).ToArray();

        return manifest.WritePaths.All(writePath =>
        {
            var path = TrimRecursiveSuffix(writePath);
            return writeRoots.Any(root =>
                string.Equals(path, root, StringComparison.Ordinal)
                || path.StartsWith(root + "/", StringComparison.Ordinal));
        });
    }

    private static bool HasNonblankValues(string[]? values) =>
        values is not null && values.All(value => !string.IsNullOrWhiteSpace(value));

    private static bool IsWritePath(string? value) =>
        value is not null && IsRelativePath(TrimRecursiveSuffix(value));

    private static string TrimRecursiveSuffix(string path) =>
        path.EndsWith("/**", StringComparison.Ordinal) ? path[..^3] : path;

    private static bool IsRelativePath(string value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Split('/').All(segment =>
            segment.Length > 0 && segment is not ("." or "..")
            && !char.IsWhiteSpace(segment[0]) && !char.IsWhiteSpace(segment[^1])
            && !segment.EndsWith('.') && !segment.Any(char.IsControl)
            && segment.IndexOfAny(['\\', ':', '*', '?', '"', '<', '>', '|']) < 0
            && !ReservedNames.Contains(segment.Split('.')[0], StringComparer.OrdinalIgnoreCase));

    [GeneratedRegex(@"\A(?:[a-f0-9]{40}|[a-f0-9]{64})\z", RegexOptions.CultureInvariant)]
    private static partial Regex CommitIdPattern();

    [GeneratedRegex(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,7})?Z\z", RegexOptions.CultureInvariant)]
    private static partial Regex UtcTimestampPattern();
}
