using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Relay.Contracts;

/// <summary>Wire shape checks only; authentication, redaction and durable state belong to the host.</summary>
public static class FleetValidation
{
    public static string? MessageBody(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > 2048) return "message-too-large";
        try
        {
            using var document = JsonDocument.Parse(json);
            return Message(document.RootElement);
        }
        catch (JsonException) { return "invalid-request"; }
    }

    public static bool Capacity(JsonElement value) => value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var n) && n is >= 1 and <= 16;

    public static string? RegistrationCapacity(JsonElement request, int enrolledCapacity)
    {
        if (request.ValueKind != JsonValueKind.Object || enrolledCapacity is < 1 or > 16) return "invalid-request";
        if (!request.TryGetProperty("leaseCapacity", out var capacity)) return null;
        if (!Capacity(capacity)) return "invalid-request";
        return capacity.GetInt32() > enrolledCapacity ? "capacity-not-granted" : null;
    }

    public static bool Pointer(JsonElement value) => value.ValueKind == JsonValueKind.String
        && SafeText(value.GetString()!);

    public static bool PrincipalId(JsonElement value) => Pointer(value)
        && value.GetString() is not ("commander" or "broadcast");

    public static bool OptionalPointer(JsonElement value, string name) => !value.TryGetProperty(name, out var p)
        || Pointer(p);

    public static bool Load(JsonElement value) => value.ValueKind == JsonValueKind.Object
        && Count(value, "activeSubagents") && Count(value, "assignedTasks")
        && value.TryGetProperty("subagents", out var agents) && agents.ValueKind == JsonValueKind.Array
        && agents.EnumerateArray().All(a => a.ValueKind == JsonValueKind.Object
            && new[] { "subagentId", "runtime", "taskId", "state" }.All(n => a.TryGetProperty(n, out var p) && Pointer(p)))
        && agents.EnumerateArray().Select(a => a.GetProperty("subagentId").GetString()).Distinct(StringComparer.Ordinal).Count()
            == agents.GetArrayLength();

    // Returns the stable HTTP error code, or null for a structurally valid message.
    // The host additionally enforces the raw request byte cap and configured credential rejection.
    public static string? Message(JsonElement value) => MessageCore(value, false);
    internal static string? MessagePayload(JsonElement value) => MessageCore(value, true);

    private static string? MessageCore(JsonElement value, bool eventPayload)
    {
        if (value.ValueKind != JsonValueKind.Object) return "invalid-request";
        string[] allowed = ["type", "recipientType", "recipientId", "summary", "taskId", "boardRef"];
        if (!eventPayload && value.EnumerateObject().Any(p => !allowed.Contains(p.Name, StringComparer.Ordinal))) return "invalid-request";
        if (!value.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String) return "invalid-request";
        if (type.GetString() == "CONTROL") return "control-not-allowed";
        if (type.GetString() is not ("WORK" or "QUESTION" or "STATUS")) return "unsupported-message-type";
        if (!value.TryGetProperty("recipientType", out var target) || target.ValueKind != JsonValueKind.String
            || target.GetString() is not ("machine" or "commander" or "broadcast")) return "invalid-message-target";
        if (!value.TryGetProperty("recipientId", out var id) || !Pointer(id)
            || target.GetString() == "machine" && !PrincipalId(id)
            || (target.GetString() is "commander" or "broadcast") && id.GetString() != target.GetString())
            return "invalid-message-target";
        if (!value.TryGetProperty("summary", out var summary) || !Pointer(summary)
            || Regex.IsMatch(summary.GetString()!, @"(?:\A|[\s""'(<\[{=])/[^\s/]", RegexOptions.CultureInvariant)
            || !OptionalPointer(value, "taskId") || !OptionalPointer(value, "boardRef")) return "invalid-request";
        if (Encoding.UTF8.GetByteCount(summary.GetString()!) > 2048) return "message-too-large";
        if (type.GetString() == "WORK" && !value.TryGetProperty("taskId", out _) && !value.TryGetProperty("boardRef", out _))
            return "message-reference-required";
        return null;
    }

    private static bool Count(JsonElement value, string name) => value.TryGetProperty(name, out var n)
        && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var count) && count >= 0;

    private static bool SafeText(string text) => !string.IsNullOrWhiteSpace(text) && !text.Any(char.IsControl)
        && !text.TrimStart().StartsWith('/')
        // Keep TaskValidation.IsDisplayValue / ExplicitPathPattern semantics exactly.
        && !Regex.IsMatch(text, @"(?:\A|[\s""'(<\[{=])(?:[A-Z]:[\\/]|file:|[\\/]{2}|\.{1,2}[\\/]|\\[^\s]|/(?:[^/\s]+/)+[^/\s]+)",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
}
