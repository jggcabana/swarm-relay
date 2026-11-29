using System.Text.Json;
using System.Text.RegularExpressions;

namespace Relay.Contracts.Events;

/// <summary>Validates the frozen v0.1 envelope without interpreting additive fields.</summary>
public static class EventValidation
{
    public const long MaxSequence = 9007199254740991;

    public static string Classify(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || Duplicates(item)
            || !Integer(item, "schemaVersion", 1, MaxSequence)
            || !Text(item, "streamId") || !Text(item, "eventId") || !Text(item, "eventType")
            || !Integer(item, "sequence", 1, MaxSequence) || !Utc(item, "timestamp")
            || !item.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object
            || new[] { "machineId", "agentId", "taskId", "attemptId", "correlationId" }
                .Any(name => Present(item, name) && !Text(item, name))) return "invalid-envelope";
        if (item.GetProperty("schemaVersion").GetInt64() != 1) return "unsupported-version";
        var type = item.GetProperty("eventType").GetString()!;
        string[] ids = type switch
        {
            "MachineRegistered" or "MachineDisconnected" or "HeartbeatReceived" or "ControlIssued" => ["machineId"],
            "MessageAcknowledged" => ["machineId", "agentId"],
            "AgentRegistered" or "AgentStatusChanged" or "WorkerStateChanged" or "AgentMessageSent" or "UsageReported" => ["machineId", "agentId"],
            "TaskAssigned" or "TaskStarted" or "TaskProgressReported" or "TaskCompleted" or "TaskFailed" or "ResultRejected" or "TaskLeaseExpired" => ["machineId", "agentId", "taskId", "attemptId"],
            _ => ["taskId"]
        };
        bool? valid = type switch
        {
            "MachineRegistered" => Text(payload, "name") && Strings(payload, "capabilities"),
            "AgentRegistered" => Text(payload, "role") && Text(payload, "runtime") && Strings(payload, "capabilities")
                && (!payload.TryGetProperty("leaseCapacity", out var capacity) || FleetValidation.Capacity(capacity)),
            "HeartbeatReceived" => Boolean(payload, "simulated") && Optional(payload, "exhausted", Boolean)
                && Measurement(payload, "cpuPercent", 100) && Measurement(payload, "ramPercent", 100)
                && (!payload.TryGetProperty("load", out var load) || FleetValidation.Load(load))
                && (!payload.TryGetProperty("renewals", out var renewals) || PluralRenewals(item, payload, renewals))
                && (!payload.TryGetProperty("renewal", out var renewal)
                    || renewal.ValueKind == JsonValueKind.Object && Text(renewal, "leaseId") && Utc(renewal, "expiresAt")
                    && new[] { "agentId", "taskId", "attemptId" }.All(name => Text(item, name))),
            "MachineDisconnected" or "TaskRequeued" or "TaskCancelled" => Text(payload, "reason"),
            "AgentStatusChanged" => Text(payload, "status") && Optional(payload, "reason", Text),
            "TaskCreated" => Text(payload, "title") && Strings(payload, "dependsOn") && Strings(payload, "requiredCapabilities")
                && FleetValidation.OptionalPointer(payload, "boardRef"),
            "TaskAssigned" => Text(payload, "leaseId") && Utc(payload, "expiresAt"),
            "TaskStarted" => Text(payload, "leaseId"),
            "TaskProgressReported" => Text(payload, "summary") && Measurement(payload, "progressPercent", 100)
                && FleetValidation.OptionalPointer(payload, "subagentId"),
            "TaskCompleted" => Text(payload, "summary") && Optional(payload, "headCommit", Commit) && Verification(payload),
            "TaskFailed" => Text(payload, "reason") && Boolean(payload, "retryable"),
            "TaskPoisoned" => Integer(payload, "attempts", 1, MaxSequence) && Text(payload, "lastReason"),
            "TaskExpired" => Utc(payload, "deadline"),
            "ResultRejected" => Choice(payload, "code", "stale-attempt", "stale-base", "duplicate") && Text(payload, "summary"),
            "WorkerStateChanged" => Choice(payload, "state", "online", "paused", "draining", "exhausted", "offline") && Optional(payload, "reason", Text),
            "ControlIssued" => Choice(payload, "action", "pause", "drain", "resume") && Text(payload, "operatorId"),
            "TaskLeaseExpired" => Text(payload, "leaseId") && Boolean(payload, "willRetry"),
            "AgentMessageSent" => Text(payload, "recipientType") && Text(payload, "recipientId") && Text(payload, "summary")
                && (!new[] { "messageId", "senderId", "type", "taskId", "boardRef", "senderMachineId" }.Any(n => payload.TryGetProperty(n, out _))
                    || Text(payload, "messageId") && Text(payload, "senderId") && FleetValidation.MessagePayload(payload) is null
                    && FleetSender(item, payload)),
            "MessageAcknowledged" => Text(payload, "messageId") && Text(payload, "recipientId")
                && (payload.GetProperty("recipientId").GetString() != "commander"
                    || Text(item, "machineId") && item.GetProperty("machineId").GetString() == "commander"
                    && Text(item, "agentId") && item.GetProperty("agentId").GetString() == "commander"),
            "ApprovalRequested" => Text(payload, "approvalId") && Text(payload, "category") && Text(payload, "summary")
                && Text(payload, "impact") && Optional(payload, "simulated", Boolean),
            "ApprovalResolved" => Text(payload, "approvalId") && Text(payload, "decision") && Text(payload, "operatorId") && Optional(payload, "simulated", Boolean),
            "PolicyViolationDetected" => Text(payload, "ruleId") && Text(payload, "summary") && Text(payload, "severity"),
            "UsageReported" => Usage(payload),
            _ => null
        };
        if (valid is null) return "skip-unknown-event";
        return valid.Value && ids.All(name => Text(item, name)) ? "accept" : "invalid-payload";
    }

    private static bool Duplicates(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => value.EnumerateObject().GroupBy(p => p.Name, StringComparer.Ordinal).Any(g => g.Count() > 1)
            || value.EnumerateObject().Any(p => Duplicates(p.Value)),
        JsonValueKind.Array => value.EnumerateArray().Any(Duplicates),
        _ => false
    };
    private static bool FleetSender(JsonElement item, JsonElement payload) =>
        (!payload.TryGetProperty("senderMachineId", out var machine) || FleetValidation.Pointer(machine)
            && Text(item, "machineId") && machine.GetString() == item.GetProperty("machineId").GetString())
        && (payload.GetProperty("senderId").GetString() != "commander"
            || Text(item, "machineId") && item.GetProperty("machineId").GetString() == "commander"
            && Text(item, "agentId") && item.GetProperty("agentId").GetString() == "commander");

    private static bool PluralRenewals(JsonElement item, JsonElement payload, JsonElement renewals) =>
        !payload.TryGetProperty("renewal", out _) && Text(item, "agentId") && renewals.ValueKind == JsonValueKind.Array
        && renewals.EnumerateArray().All(r => r.ValueKind == JsonValueKind.Object
            && Text(r, "leaseId") && Text(r, "taskId") && Text(r, "attemptId") && Utc(r, "expiresAt"))
        && renewals.EnumerateArray().Select(r => r.GetProperty("leaseId").GetString()).Distinct(StringComparer.Ordinal).Count()
            == renewals.GetArrayLength();
    private static bool Present(JsonElement value, string name) => value.TryGetProperty(name, out var field) && field.ValueKind != JsonValueKind.Null;
    private static bool Text(JsonElement value, string name) => value.TryGetProperty(name, out var field)
        && field.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(field.GetString());
    private static bool Boolean(JsonElement value, string name) => value.TryGetProperty(name, out var field)
        && field.ValueKind is JsonValueKind.True or JsonValueKind.False;
    private static bool Integer(JsonElement value, string name, long min, long max) => value.TryGetProperty(name, out var field)
        && field.ValueKind == JsonValueKind.Number && field.TryGetInt64(out var number) && number >= min && number <= max;
    private static bool Utc(JsonElement value, string name) => value.TryGetProperty(name, out var field)
        && UtcTimestamp.TryRead(field, out _);
    private static bool Commit(JsonElement value, string name) => Text(value, name)
        && Regex.IsMatch(value.GetProperty(name).GetString()!, "^(?:[0-9a-f]{40}|[0-9a-f]{64})$");
    private static bool Choice(JsonElement value, string name, params string[] choices) => Text(value, name)
        && choices.Contains(value.GetProperty(name).GetString(), StringComparer.Ordinal);
    private static bool Strings(JsonElement value, string name) => value.TryGetProperty(name, out var field)
        && field.ValueKind == JsonValueKind.Array && field.EnumerateArray().All(v => v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()));
    private static bool Optional(JsonElement value, string name, Func<JsonElement, string, bool> validate) => !value.TryGetProperty(name, out _) || validate(value, name);
    private static bool Measurement(JsonElement value, string name, long max, bool integer = false) => !Present(value, name)
        || (integer ? Integer(value, name, 0, max) : value.GetProperty(name).ValueKind == JsonValueKind.Number
            && value.GetProperty(name).TryGetDouble(out var number) && number >= 0 && number <= max);
    private static bool Verification(JsonElement payload) => payload.TryGetProperty("verification", out var field)
        && field.ValueKind == JsonValueKind.Array && field.EnumerateArray().All(v => v.ValueKind == JsonValueKind.Object
            && Text(v, "command") && Choice(v, "status", "PASS", "FAIL", "NOT-RUN")
            && (v.GetProperty("status").GetString() == "PASS" ? Optional(v, "reason", Text) : Text(v, "reason")));
    private static bool Usage(JsonElement payload) => Utc(payload, "intervalStart") && Utc(payload, "intervalEnd")
        && payload.GetProperty("intervalStart").GetDateTime() < payload.GetProperty("intervalEnd").GetDateTime()
        && Choice(payload, "source", "runner", "statusline", "transcript", "simulated", "unknown")
        && OptionalMeasurementTime(payload, "resetsAt")
        && Measurement(payload, "inputTokens", MaxSequence, true) && Measurement(payload, "outputTokens", MaxSequence, true)
        && Measurement(payload, "windowPercent", 100)
        && (payload.GetProperty("source").GetString() != "unknown"
            || !new[] { "inputTokens", "outputTokens", "windowPercent" }.Any(name => Present(payload, name)));
    private static bool OptionalMeasurementTime(JsonElement value, string name) => !Present(value, name) || Utc(value, name);
}
