# Relay event contract v0.1

This contract is the interoperability baseline for SwarmRelay and SwarmDeck. The wire `schemaVersion` for v0.1 is the integer `1`. Review incompatible changes and assign a new schema version before emitting them.

## Envelope

```json
{
  "schemaVersion": 1,
  "streamId": "relay-demo-01",
  "eventId": "evt-000012",
  "sequence": 12,
  "eventType": "TaskStarted",
  "timestamp": "2026-11-28T09:00:12Z",
  "machineId": "desktop-01",
  "agentId": "backend-01",
  "taskId": "WEB-002",
  "attemptId": "attempt-002-01",
  "correlationId": "demo-webhook-01",
  "payload": { "leaseId": "lease-002-01" }
}
```

The first six fields and `payload` are required. `payload` must be a JSON object. The five contextual IDs may be omitted or null unless required by the event type. IDs and event types are nonblank, case-sensitive, opaque strings. Treat an event's identity as the pair `(streamId, eventId)`. The relay server persists one stream ID per database and reuses it across restarts. A stream reset assigns a new ID and starts sequence numbering at 1. Sequence is a positive, JavaScript-safe integer no greater than `9007199254740991`. A consumer's cursor may be zero before its first event.

Timestamps are ISO 8601 date-times in UTC with a `Z` suffix. The authoritative ordering key is `sequence`. Context IDs and summaries may identify synthetic tasks or sanitized workloads. Exclude credentials, unredacted prompts, raw transcripts, arbitrary filesystem paths and production data.

## Known event types

The ID names in the table are abbreviations for the corresponding envelope fields. Fields marked `?` may be omitted. An absent or null optional measurement represents an unknown value. Other optional payload fields may be omitted and use the stated type when supplied. Consumers ignore additive properties they do not recognize when the schema version is supported.

| Event type | Required IDs | Payload fields |
| --- | --- | --- |
| `MachineRegistered` | machine | `name`, `capabilities[]` |
| `AgentRegistered` | machine, agent | `role`, `runtime`, `capabilities[]` |
| `HeartbeatReceived` | machine. Renewal also requires agent, task and attempt. | `cpuPercent?`, `ramPercent?`, `simulated` (boolean), `exhausted?` (boolean), `renewal?: { leaseId, expiresAt }` |
| `MachineDisconnected` | machine | `reason` |
| `AgentStatusChanged` | machine, agent | `status`, `reason?` |
| `TaskCreated` | task | `title`, `dependsOn[]`, `requiredCapabilities[]` |
| `TaskAssigned` | machine, agent, task, attempt | `leaseId`, `expiresAt` |
| `TaskStarted` | machine, agent, task, attempt | `leaseId` |
| `TaskProgressReported` | machine, agent, task, attempt | `summary`, `progressPercent?` |
| `TaskCompleted` | machine, agent, task, attempt | `summary`, `headCommit?`, `verification[]` |
| `TaskFailed` | machine, agent, task, attempt | `reason`, `retryable` (boolean) |
| `TaskPoisoned` | task | `attempts` (positive integer), `lastReason` |
| `TaskExpired` | task | `deadline` |
| `ResultRejected` | machine, agent, task, attempt | `code` (`stale-attempt`, `stale-base`, `duplicate`), `summary` |
| `WorkerStateChanged` | machine, agent | `state` (`online`, `paused`, `draining`, `exhausted`, `offline`), `reason?` |
| `ControlIssued` | machine | `action` (`pause`, `drain`, `resume`), `operatorId`. Relay includes `agentId` when targeting a worker. |
| `TaskLeaseExpired` | machine, agent, task, attempt | `leaseId`, `willRetry` (boolean) |
| `TaskRequeued` | task | `reason` |
| `TaskCancelled` | task | `reason` |
| `AgentMessageSent` | machine, agent | `recipientType`, `recipientId`, `summary` |
| `ApprovalRequested` | task | `approvalId`, `category`, `summary`, `impact`, `simulated?` (boolean) |
| `ApprovalResolved` | task | `approvalId`, `decision`, `operatorId`, `simulated?` (boolean) |
| `PolicyViolationDetected` | task | `ruleId`, `summary`, `severity` |
| `UsageReported` | machine, agent | `intervalStart`, `intervalEnd`, `source` (`runner`, `statusline`, `transcript`, `simulated`, `unknown`), `inputTokens?`, `outputTokens?`, `windowPercent?`, `resetsAt?` |

Fields without an explicit type are nonblank strings. `expiresAt`, `deadline`, `intervalStart`, `intervalEnd` and `resetsAt` are UTC timestamps. Percentage fields are JSON numbers from 0 to 100 inclusive. Arrays contain nonblank strings except `verification`, which holds objects with nonblank `command`, `status` (`PASS`, `FAIL`, `NOT-RUN`) and `reason?`. A `FAIL` or `NOT-RUN` leg requires a nonblank `reason`. Commit IDs are full lowercase Git object IDs, either 40 (SHA-1) or 64 (SHA-256) hexadecimal characters.

A usage interval has `intervalStart < intervalEnd`. Intervals are half-open and do not overlap for a given agent in one stream. Token counts are nonnegative, JavaScript-safe integers for the interval, expressed as deltas. For `source: "unknown"`, token counts and window percentage must be null or absent. Consumers keep unknown and stale readings distinct from zero. For simulated usage set `source: "simulated"`. For simulated resource samples set `simulated: true`; a heartbeat combines only samples of the same provenance. Label these values as simulated in displays. Fixture-only approval interactions use `simulated: true` and have no external side effects. Match approval requests and resolutions by the stable `approvalId`; derive approvals from these events.

`AgentRegistered` upserts role, runtime and capability metadata for the same machine and agent. Preserve existing worker state and active lease when applying an update. Relay emits it on first registration and when that metadata changes.

A successful fenced renewal includes `renewal` with the authoritative expiry. Apply it to the matching live attempt and lease. A heartbeat with an absent or rejected proof omits renewal and leaves projected lease state unchanged.

`HeartbeatReceived.payload.exhausted` is an optional boolean reporting worker availability; Relay includes `agentId` for this worker-specific fact. `true` reports exhaustion and `false` clears it. Omission preserves the prior availability and is compatible with earlier producers. Relay journals the retained availability when the heartbeat request omits or supplies an invalid exhaustion value. Operator control takes precedence over exhaustion, and offline state is derived from heartbeat age; neither clears the stored exhaustion fact. This additive field keeps `schemaVersion: 1`.

## Producer consistency and consumer replay

- Write authoritative state and its events in the same durable SQLite transaction. Committed events use consecutive sequence numbers starting at 1 per stream. Assign the sequence and event ID in the same transaction so a rollback or rejected write without an audit event leaves the next number available. An identical accepted retry returns the original result without emitting an event or consuming a sequence.
- A snapshot contains `streamId` and `lastSequence` from the same consistent read as its state. Scope cursors and deduplication by stream. Replay ascending events after the watermark. On a gap, catch up before projecting later events. On a changed stream or unrecoverable gap, discard stream-local state and reload the snapshot.
- Ignore duplicate events for the same stream, ID and sequence. Conflicting IDs or sequences indicate an inconsistent stream and require a snapshot refresh. A valid envelope containing an unknown event type advances the cursor when contiguous and emits a diagnostic without updating projected state. An unsupported schema version requires a compatible reader before that event can be applied or its cursor advanced.
- Validate each envelope and known payload before projection. Malformed events emit a diagnostic without advancing the projection watermark. Once an attempt is superseded, its subsequent telemetry is historical and must not change current task state.
- A replay from the beginning starts with an empty projection and cursor zero. Use a deterministic replay clock for stale metrics, and display the metrics' as-of time. Keep connectivity separate from progress.

## Fixtures

[Valid cases](fixtures/valid.json) and [invalid cases](fixtures/invalid.json) contain standalone envelopes and expected outcomes for C# serialization and TypeScript runtime validation. Entries have `name`, `expected` and `event`. These are independent cases and may reuse a sequence or an event ID. The expected outcomes `accept`, `skip-unknown-event`, `invalid-envelope`, `invalid-payload` and `unsupported-version` classify parsing and validation; they are not HTTP error codes. Replay tests must additionally exercise duplication, a sequence gap, a stream replacement, stale attempts and projection reset across an ordered series.

## Additive fleet payloads (ADR 0003)

The HTTP [fleet surface](task-lease-v0.1.md#additive-fleet-surface-adr-0003) defines capacity, load, pointers and messaging validation. schemaVersion remains 1. Optional fleet fields are omitted for legacy producers; when present they must validate (explicit null is invalid).

| Event | Additive payload fields and identity |
| --- | --- |
| `AgentRegistered` | `leaseCapacity?`: integer 1..16, effective capacity; omission means 1. Role may be `controller`; existing role strings remain valid. Capacity changes are metadata updates. |
| `HeartbeatReceived` | `load?`: accepted load object. Existing `simulated` remains required. Invalid load is diagnosed before journaling. Exactly one event per heartbeat carries load once; plural proofs use `renewals?: [{ leaseId, taskId, attemptId, expiresAt }]` (possibly empty) with machine/agent context. Never combine renewal and renewals; singular renewal retains its existing identity rules. |
| `TaskProgressReported` | `subagentId?`: sanitized opaque identifier; controller retains the envelope agent identity. |
| `TaskCreated` | `boardRef?`: sanitized opaque board item identifier. |
| `AgentMessageSent` | Fleet producers retain `recipientType`, `recipientId`, `summary` and add required-together `messageId`, `senderId`, `type`, optional `taskId`, `boardRef`, `senderMachineId`. Targets and types use the closed HTTP vocabularies. Worker sends require machine and agent context; commander sends require reserved machineId `commander` and agentId `commander`. senderMachineId, when present, matches envelope machineId and gives the reply target without a worker lookup. The pointers belong in payload even if taskId is also in the envelope. |
| `MessageAcknowledged` | `messageId`, `recipientId` (machine ID or commander). Machine recipients include machine and agent context from the acknowledging token; commander acknowledgements carry the reserved machineId and agentId `commander`. No task or attempt context required. |

REL-025 clarifies commander acknowledgements to require the same reserved context pair as commander sends; schemaVersion remains 1.

Legacy `AgentMessageSent` events containing only the original three payload fields remain accepted unchanged, including historical recipient types such as `agent`. Presence of any new fleet field selects the full fleet shape; do not mix an incomplete fleet shape into legacy traffic. Fleet sends never emit CONTROL. Message body byte limits apply to HTTP input, not to the larger journal envelope. Only `MessageAcknowledged` is a new event type. Consumers derive per-recipient receipt state from message and acknowledgement IDs; receipt never advances a task state.

[Fleet cases](fixtures/fleet.json) cover additive event payloads and HTTP field shapes, independently of existing fixture files. HTTP classification cases test wire shape only; later relay server assignments verify authentication, redaction, persistence and size enforcement against raw request bytes.
