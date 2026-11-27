using System.Text.Json;

namespace Relay.Contracts.Events;

/// <summary>Stream-scoped ordering guard. Call Reset only after installing a snapshot.
/// The caller projects only "accept" results; diagnostics leave its projection unchanged.</summary>
public sealed class EventCursor
{
    private readonly Dictionary<long, string> sequences = [];
    private readonly Dictionary<string, long> ids = new(StringComparer.Ordinal);
    public string StreamId { get; private set; }
    public long LastSequence { get; private set; }

    public EventCursor(string streamId, long lastSequence = 0)
    {
        StreamId = "";
        Reset(streamId, lastSequence);
    }

    public void Reset(string streamId, long lastSequence)
    {
        if (string.IsNullOrWhiteSpace(streamId) || lastSequence is < 0 or > EventValidation.MaxSequence)
            throw new ArgumentException("Invalid snapshot watermark.");
        StreamId = streamId;
        LastSequence = lastSequence;
        sequences.Clear();
        ids.Clear();
    }

    public string Observe(JsonElement item)
    {
        var classification = EventValidation.Classify(item);
        if (classification is not ("accept" or "skip-unknown-event")) return classification;
        if (item.GetProperty("streamId").GetString() != StreamId) return "stream-changed";
        var sequence = item.GetProperty("sequence").GetInt64();
        var id = item.GetProperty("eventId").GetString()!;
        if (sequences.TryGetValue(sequence, out var previous))
            return previous == id ? "duplicate" : "conflicting-identity";
        if (ids.ContainsKey(id)) return "conflicting-identity";
        // Snapshot-covered events have no retained identity evidence. Require the
        // caller to request events strictly after its snapshot, rather than guess.
        if (sequence <= LastSequence) return "snapshot-covered";
        if (sequence != LastSequence + 1) return "sequence-gap";
        sequences.Add(sequence, id);
        ids.Add(id, sequence);
        LastSequence = sequence;
        return classification;
    }
}
