using System.Text.Json;
using System.Text.RegularExpressions;

namespace Relay.Contracts.Events;

/// <summary>The v0.1 UTC wire format: seconds, optional 1-7 fractional digits, and Z.</summary>
public static class UtcTimestamp
{
    public static bool TryRead(JsonElement field, out DateTimeOffset timestamp)
    {
        timestamp = default;
        return field.ValueKind == JsonValueKind.String
            && Regex.IsMatch(field.GetString()!, @"\A\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?Z\z", RegexOptions.CultureInvariant)
            && field.TryGetDateTimeOffset(out timestamp) && timestamp.Offset == TimeSpan.Zero;
    }
}
