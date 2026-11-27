using System.Text.Json;
using Relay.Contracts.Tasks;

namespace Relay.Contracts.Events;

public sealed record EventPage(string StreamId, JsonElement[] Events, long NextAfter);

public sealed record RelaySnapshot(string StreamId, long LastSequence, DateTime AsOf,
    TaskView[] Tasks, SnapshotWorker[] Workers);

public sealed record SnapshotWorker(string WorkerId, string MachineId, string AgentId,
    string Role, string Runtime, string[] Capabilities, string State, DateTime LastSeenAt);
