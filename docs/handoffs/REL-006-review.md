# REL-006 independent review

Reviewer: independent (did not author). Verdict: **ACCEPT** (with P2/P3 follow-ups, none blocking).

## Refs

- Base (main tip, also merge-base): `e1952423e4345523c6bcce331bf19dceebacadb2`
- Head: `689323a9430c4be5ff09f579368c1d3ccc86fc89` (branch `feat/rel-006-worker-control`, one commit, `wip(REL-006): worker control, offline derivation and telemetry`)
- `git merge-tree --write-tree main HEAD`: exit 0, clean, tree `85eadc94926a51623f99fc9eba4bd16d160c9085`. main tip equals base, so no divergence.

## Diff scope

12 files, +782/-5. Changed at head as claimed: 8 new/modified files under `src/Relay.Controller/Workers/`, 2 under `src/Relay.Contracts/Workers/`, 2 under `tests/Relay.Tests/Workers/`, plus `docs/handoffs/REL-006.md`. All paths are inside `write_paths`. There were no renames or deletes (all A or M). `docs/contracts/**` and `docs/adr/**` are untouched. `Program.cs` is untouched.

## Verification (own re-runs, PATH reloaded)

| Leg | Result |
| --- | --- |
| `dotnet build` | PASS (0 warnings, 0 errors) |
| `dotnet test` | PASS (72/72, including the Kestrel test the worker could not run) |
| `git diff --check main...HEAD` | PASS (exit 0) |
| `git diff --name-only main...HEAD` | PASS (all inside write_paths) |
| `git merge-tree --write-tree main HEAD` | PASS (clean) |
| `pwsh ./scripts/sync-skills.ps1 -Check` | PASS ("Skill copies match.") |
| `gitleaks git --redact --no-banner --ignore-gitleaks-allow --log-opts=--all .` | PASS (58 commits, no leaks) |

The handback's sandbox FAIL legs are superseded by these runs.

## Acceptance check

- Attributed pause, drain and resume: PASS. `WorkerControlStore.cs:9-33` runs in one IMMEDIATE transaction. `ControlIssued` carries `{action, operatorId}` plus machine and agent IDs, and is journaled in the same transaction as the gate update and the `WorkerStateChanged`. `WorkerStateChanged` is emitted only when the effective state changes (test at `WorkerControlTests.cs:14-39`).
- Auth: PASS. `WorkerTelemetryEndpoints.cs:15-17` uses `OperatorCredentials.Authenticate`. That method rejects worker tokens, bootstrap bearers and ambiguous credentials. The test asserts that the worker token, a bootstrap bearer and no credential all get 401. The operator ID is also checked against credential leakage at line 23. Every operator may control every worker; there is no per-worker scoping, which matches the brief.
- Offline derived from time, not stored: PASS. `WorkerState.Effective` (WorkerState.cs:12) computes it from `last_seen_at`, and the row stores only the acquisition gate. The offline-boundary test checks that control and exhaustion survive.
- Exhausted workers stop claiming, through the real claim path: PASS. `LeaseStore.Acquire` (LeaseStore.cs:17) rejects any state other than online. The test at `WorkerControlTests.cs:42-64` heartbeats `exhausted=true` and then calls the real `/leases/acquire` endpoint, which returns 204. After `exhausted=false` it returns 200.
- Malformed optional telemetry returns a stable diagnostic and keeps liveness and renewal: PASS for resources and usage. Diagnostics are `invalid-resource-telemetry` and `invalid-usage-telemetry`. See P2-1 for the exceptions.
- Stall is heuristic and uses external progress: PASS. `WorkerState.Progress` uses the last `TaskProgressReported` event, or the acquisition time if there is none. Heartbeats and renewals do not reset the clock (test at line 162).
- Stale or missing usage reads as unknown, distinct from zero: PASS. The statuses `missing`, `stale` and `unknown` carry null metrics. Fresh zero stays numeric zero (test at line 130).
- Atomicity: PASS. Heartbeat, usage, the gate and the state change all run inside `LeaseStore.Mutate`'s IMMEDIATE transaction. The journal-failure rollback test (line 187) covers this.

## Contract / shared-schema-change

- `docs/contracts/event-v0.1.md` and the fixtures are unchanged. The events used are all listed in the contract: `ControlIssued` (contract line 49, agentId included), `WorkerStateChanged` (line 48), `UsageReported` (line 57, fields match) and `HeartbeatReceived` (line 36).
- **Flag, shared-schema-change (additive, delegated to the commander):**
  1. `HeartbeatReceived.payload.exhausted` (boolean) is a new payload field, written at WorkerHeartbeatStore.cs:44. It is not documented in the contract. It is additive and consumers ignore unknown properties, so this is compatible, but the contract text should be updated in a follow-up.
  2. The `WorkerHeartbeat` HTTP response gains `progressState` and `usage` (WorkerHeartbeat.cs:9-15). The change is additive.
  3. There are new routes `POST /workers/{id}/control` and a telemetry heartbeat at order -1 that shadows the earlier heartbeat route. No database schema change was made.

## Findings

### P1
None.

### P2
1. Non-boolean `exhausted` returns 400 (WorkerTelemetryEndpoints.cs:42-43). An unknown top-level heartbeat property also returns 400, because `WireJson` sets `UnmappedMemberHandling.Disallow` and the resulting `JsonException` is caught at line 61. Both cases drop the whole heartbeat, including liveness, even though they are optional telemetry. Downgrading them to the same stable diagnostic (for example `invalid-exhaustion-telemetry`) would match the brief more closely. No test covers this.
2. `HeartbeatReceived.exhausted` is not in the contract doc (see the shared-schema flag above). Document it in a follow-up covering `docs/contracts`.
3. Every heartbeat scans the unindexed `relay_events` table with `json_extract` at least 5 times: `Latest` is called for control, heartbeat, usage and state change, and `Progress` adds another scan (WorkerState.cs:15-27, 65-78). This is O(events) work per heartbeat inside a write transaction. The handoff acknowledges it. Plan a materialised projection or an index before large journals.

### P3
1. The exhaustion, control and usage state is not exposed on any passive read. Offline is only surfaced in the control response and in `Acquire` rejection. The handoff acknowledges it.
2. `docs/handoffs/REL-006.md` is stale. It says Head equals base and the work is uncommitted, and it lists the sandbox FAIL legs. Refresh it with head `689323a` and the real verification.
3. Registration (WorkerStore.cs:86) can emit an `offline` to `online` `WorkerStateChanged` that relies on `previous` coming from the journal. That is fine, and test line 113 covers it.
4. Usage at the stale boundary uses `>=`, which is consistent with the offline boundary.

## Verdict

**ACCEPT.** All acceptance items are implemented and tested through real endpoints, the full suite and all gates pass independently, and the diff stays within write_paths. P2-1 and P2-2 are follow-ups and do not block merge.
