using System.Text.Json;
using Relay.Contracts.Events;

namespace Relay.Controller.Workers;

internal sealed record WorkerTelemetry(JsonElement? Resources, JsonElement? Usage, bool? Exhausted, List<string> Diagnostics, JsonElement? Load = null)
{
    private const long MaxInteger = 9007199254740991;

    internal static WorkerTelemetry Parse(JsonElement resources, JsonElement usage, JsonElement exhausted, JsonElement load = default)
    {
        var diagnostics = new List<string>();
        JsonElement? acceptedResources = null, acceptedUsage = null;
        if (resources.ValueKind != JsonValueKind.Undefined)
        {
            if (ResourcesValid(resources)) acceptedResources = resources;
            else diagnostics.Add("invalid-resource-telemetry");
        }
        if (usage.ValueKind != JsonValueKind.Undefined)
        {
            if (UsageValid(usage)) acceptedUsage = usage;
            else diagnostics.Add("invalid-usage-telemetry");
        }
        if (exhausted.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.True or JsonValueKind.False))
            diagnostics.Add("invalid-exhaustion-telemetry");
        JsonElement? acceptedLoad = null;
        if (load.ValueKind != JsonValueKind.Undefined)
        {
            if (Relay.Contracts.FleetValidation.Load(load))
                acceptedLoad = JsonSerializer.SerializeToElement(
                    load.Deserialize<Relay.Contracts.Workers.WorkerLoad>(new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                    new JsonSerializerOptions(JsonSerializerDefaults.Web));
            else diagnostics.Add("invalid-load-telemetry");
        }
        return new(acceptedResources, acceptedUsage,
            exhausted.ValueKind is JsonValueKind.True or JsonValueKind.False ? exhausted.GetBoolean() : null, diagnostics, acceptedLoad);
    }

    private static bool ResourcesValid(JsonElement value) =>
        Fields(value, ["cpuPercent", "ramPercent", "simulated"])
        && value.TryGetProperty("simulated", out var simulated) && simulated.ValueKind is JsonValueKind.True or JsonValueKind.False
        && Percent(value, "cpuPercent") && Percent(value, "ramPercent");

    private static bool UsageValid(JsonElement value)
    {
        if (!Fields(value, ["intervalStart", "intervalEnd", "source", "inputTokens", "outputTokens", "windowPercent", "resetsAt"])
            || !Timestamp(value, "intervalStart", out var start) || !Timestamp(value, "intervalEnd", out var end) || start >= end
            || !value.TryGetProperty("source", out var sourceValue) || sourceValue.ValueKind != JsonValueKind.String
            || !Tokens(value, "inputTokens") || !Tokens(value, "outputTokens") || !Percent(value, "windowPercent")) return false;
        var source = sourceValue.GetString();
        if (source is not ("runner" or "statusline" or "transcript" or "simulated" or "unknown")) return false;
        if (source == "unknown" && new[] { "inputTokens", "outputTokens", "windowPercent" }
                .Any(name => value.TryGetProperty(name, out var metric) && metric.ValueKind != JsonValueKind.Null)) return false;
        return !value.TryGetProperty("resetsAt", out var reset) || reset.ValueKind == JsonValueKind.Null || Timestamp(value, "resetsAt", out _);
    }

    private static bool Fields(JsonElement value, string[] allowed) => value.ValueKind == JsonValueKind.Object
        && value.EnumerateObject().All(property => allowed.Contains(property.Name, StringComparer.Ordinal));

    private static bool Percent(JsonElement value, string name) => !value.TryGetProperty(name, out var metric)
        || metric.ValueKind == JsonValueKind.Null
        || metric.ValueKind == JsonValueKind.Number && metric.TryGetDouble(out var number) && double.IsFinite(number) && number is >= 0 and <= 100;

    private static bool Tokens(JsonElement value, string name) => !value.TryGetProperty(name, out var metric)
        || metric.ValueKind == JsonValueKind.Null
        || metric.ValueKind == JsonValueKind.Number && metric.TryGetInt64(out var number) && number is >= 0 and <= MaxInteger;

    private static bool Timestamp(JsonElement value, string name, out DateTimeOffset timestamp)
    {
        timestamp = default;
        return value.TryGetProperty(name, out var field) && UtcTimestamp.TryRead(field, out timestamp);
    }
}
