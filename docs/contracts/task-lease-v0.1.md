# Relay task and lease HTTP contract v0.1

Use JSON with case-sensitive camelCase fields and opaque identifiers. Route IDs are URL-encoded. Timestamps and commit IDs use the [event contract](event-v0.1.md) formats. `204` responses have no body. Other successful responses use JSON unless indicated. Errors use `{ "code": "...", "message": "..." }`, where readers act on the code and messages are sanitized. The v0.1 endpoints use localhost by default. Exposing them beyond localhost requires TLS and configured authentication.

## Identity and endpoints

Operator calls use an independently configured operator bearer credential. Registration uses an operator-configured bootstrap bearer credential bound to one immutable `workerId`, `machineId`, `agentId` and capability ceiling. Worker routes use the issued worker bearer token. The authenticated identity controls authorization. A mismatching worker route ID is rejected. Provide per-worker enrollment and token rotation so workers sharing a machine remain independent. Store only a hash of the issued opaque token, set a TTL, rotate it for that worker on re-registration, and return it only in the successful registration response. Accept a declared subset of capabilities and reject requests that exceed the ceiling. Keep tokens out of logs and event responses.

| Method and path | Caller | Success |
| --- | --- | --- |
| `POST /workers/register` | Bootstrap | `200`, worker registration and short-lived token |
| `POST /workers/{id}/heartbeat` | Matching worker | `200`, liveness and optional renewal result |
| `POST /tasks` | Operator | `201`, created task, or identical stored response on retry |
| `POST /workers/{id}/leases/acquire` | Matching worker | `200`, acquired lease and task, or `204` when none |
| `POST /leases/{id}/progress` | Owning worker | `204`, progress accepted |
| `POST /leases/{id}/complete` | Owning worker | `200`, committed outcome or identical stored response on retry |
| `GET /tasks/{id}` | Operator | `200`, task and attempt history |
| `GET /events?after={sequence}` | Operator | `200`, ascending event page |
| `GET /snapshot` | Operator | `200`, consistent state and stream watermark |
| `POST /workers/{id}/control` | Operator | `200`, worker state |
| `GET /health` | Any | `200`, `{"status":"live"}` |
| `GET /ready` | Any | `200`, `{"status":"ready"}` when the DB is reachable and required migrations are applied, otherwise `503` with `not-ready` |
| `GET /events/export` | Operator | `200`, ascending UTF-8 JSON Lines with `application/x-ndjson` |

### Submit and inspect a task

`POST /tasks` accepts `taskId`, `title`, `baseCommit`, `workspaceId`, `writePaths[]`, `requiredCapabilities[]`, `dependsOn[]`, integer `priority`, positive integer `maxAttempts`, UTC `deadline` and optional `correlationId`. The authorized operator specifies the task ID. Task states are queued, leased, running, completed, failed, expired, cancelled, blocked and awaiting-approval. This API does not provide cancellation or approval mutation endpoints. Choose a configured workspace ID and normalized relative write paths inside its scope. Reject absolute paths, traversal, malformed base IDs, expired deadlines, unknown dependency IDs, duplicate dependencies and cycles. The controller treats the approved workspace and write scope as dispatch constraints. The request carries no shell command. Return a task with the submitted fields, `state`, `attemptCount` and `createdAt`, using the pinned `baseCommit` unchanged. A new task is `queued` with `attemptCount: 0`. Include `attempts[]` in the inspection response. The history contains `attemptId`, `leaseId`, `workerId`, `fencingToken`, `acquiredAt`, `expiresAt`, `state` and optional `finishedAt`, `outcome` and `reason`.

Task IDs use one URL-escaped route suffix for inspection. Reject `.`, `..`, and control characters before writing state. Spaces, slashes, percent signs, and other URI delimiters can appear in opaque IDs when URL-escaped.

The task ID, dependency IDs, correlation ID, title, and required capabilities are event-visible display values. They must be single-line text without control characters or explicit filesystem paths. Reject leading POSIX roots, Windows drive roots and UNC roots, `file:` URI prefixes, and explicitly relative paths with `./` or `../` at a token boundary. Reject rooted POSIX path tokens embedded in titles and multi-component rooted POSIX paths embedded in opaque values. A slash inside an opaque identifier carries no filesystem meaning. The structured `writePaths` field follows the workspace scope rules above.

Reject the request with `invalid-request` when the idempotency key or a persisted manifest field contains an active configured operator bearer value. Match bearer substrings using ordinal case-sensitive comparison. The error omits input values and the controller writes no task, retry record, or event. Accepted `TaskCreated` events retain the accepted task and correlation IDs.

Require a nonblank `Idempotency-Key` HTTP header. Scope it to `(operatorId, submit, key)`. After authentication and structural validation, compare an existing key before enforcing current deadlines or dependency checks. Exact semantic replays after a committed submission return the stored status and body, including after task state changes. Reusing the key with different validated request fields returns `idempotency-conflict`. Compare recognized field values independent of JSON property order. A different key with the same task ID returns `task-exists`. Record the key, request identity, response, task and authoritative events in one transaction.

### Register and report status

`POST /workers/register` accepts `capabilities[]`, `role` and `runtime`. Return `workerId`, `machineId`, `agentId`, effective `capabilities[]`, `state`, `token` and `tokenExpiresAt`. The bootstrap enrollment supplies all identity fields. Re-registration changes the token and refreshes liveness. It leaves operator control and any active lease in place. Emit `AgentRegistered` on first registration and when role, runtime, or the effective capability set changes. A token-only rotation emits no registration metadata event.

`POST /workers/{id}/heartbeat` accepts an object with optional `activeLease: { leaseId, fencingToken }`, `resources: { cpuPercent?, ramPercent?, simulated }` and `usage: { intervalStart, intervalEnd, source, inputTokens?, outputTokens?, windowPercent?, resetsAt? }`. A worker may also send optional boolean `exhausted` to update its usage availability. Omitted or invalid exhaustion preserves its prior value; a valid `false` clears exhaustion. Use event contract measurement formats, honoring null and simulation provenance. Malformed optional resources, usage or exhaustion are diagnosed and omitted without failing authentication, liveness or a valid renewal. Unknown top-level heartbeat properties are ignored with `unknown-heartbeat-field`, once per response; their names and values are not echoed or journaled. Bad JSON, invalid authorization and invalid required members of a supplied lease proof remain request errors. Return `serverTime`, effective worker `state`, `renewal` (null when absent, otherwise `{ leaseId, expiresAt }` on success), `diagnostics[]` of stable codes, `progressState` and `usage`. A well-formed, expired or stale renewal claim refreshes liveness and reports `stale-attempt`; it never renews that lease. An accepted renewal journals the new authoritative expiry in the same transaction with attempt identity for replay.

`progressState` is `idle` without an active lease, `active` while external progress is fresh, or `stalled` at or beyond the stall threshold. Use the last accepted progress report for the current attempt, falling back to acquisition time when none exists. Heartbeats and renewals do not reset the progress clock. This heuristic has no effect on lease authority or effective worker state. `Relay:WorkerStallAfterSeconds` configures a positive threshold, default 120 seconds.

The heartbeat response `usage` object contains `status`, `source`, `asOf`, `inputTokens`, `outputTokens` and `windowPercent`. `asOf` is the last valid usage interval's UTC end timestamp, or null when missing. The numeric fields are nullable and use the event contract's measurement ranges. `source` uses the event contract usage source vocabulary. `status` is:

| Status | Meaning |
| --- | --- |
| `missing` | No valid sample; source is `unknown`, timestamp and metrics are null. |
| `fresh` | A fresh sample from a known source; zero is retained as numeric zero and absent measurements remain null. |
| `unknown` | A fresh sample whose source is `unknown`; metrics are null. |
| `stale` | The last sample is at or beyond its freshness threshold; source is `unknown`, its timestamp is retained and metrics are null. |

`Relay:WorkerUsageFreshnessSeconds` configures a positive freshness threshold, default 120 seconds. Overlapping intervals or an interval ending in the future yield `invalid-usage-telemetry`; the last valid sample is preserved. The response projection does not create a usage measurement when none was reported.

`POST /workers/{id}/control` requires an operator bearer and accepts `{ action }` where `action` is `pause`, `drain` or `resume`. Respond with `200` and `{ workerId, state }`, where `state` is `online`, `paused`, `draining`, `exhausted` or `offline`. Pause and drain both block acquisitions and allow current work to renew and finish; they select `paused` and `draining` respectively while connected. Resume clears operator control and exposes any retained exhaustion. Effective state uses this precedence: offline from heartbeat age, operator control, reported exhaustion, online. A disconnected worker keeps its stored operator and exhaustion state while offline. Offline begins at threshold equality, configured by positive `Relay:WorkerOfflineAfterSeconds` (default 120 seconds). Emit an attributed `ControlIssued` using the authenticated operator ID and emit `WorkerStateChanged` only when the effective state changes. Repeated controls are attributed without duplicate state-change events. Unknown workers return `404 not-found`; unsupported actions return `400 invalid-request`. Worker and bootstrap credentials cannot issue controls.

### Acquire, renew and finish a lease

The acquisition request has no body. Acquisition, renewal, progress, completion and expiry acquire SQLite write authority before sampling server time or checking mutable preconditions. Compare against current persisted state in that transaction. Commit resulting state changes, idempotency records and events together. Runtime verification must exercise concurrent mutations, the equality boundary at expiry and deadline with FakeTimeProvider, and stale fences after reassignment.

The controller processes due leases and task deadlines on authenticated acquisition and heartbeat requests. Passive inspections report the persisted state and expiry timestamps without running a sweep. Heartbeat telemetry, liveness, exhaustion and any valid renewal are processed in the same write transaction.

1. Take an atomic claim under the controller's SQLite write transaction. Use a fresh server UTC time for the transaction. A worker in the effective `online` state and without a live lease can acquire an eligible `queued` task. Match all required capabilities and ensure directly listed dependencies are completed. This version has direct eligibility checks and no graph scheduling service. Choose highest `priority`, then earliest `createdAt`, then ordinal `taskId` ascending. Return `204` when the worker or task is ineligible.
2. Persist a new `leaseId` and `attemptId`, increment `attemptCount`, and use the new attempt count as a positive, task-local monotonic `fencingToken`. The opaque lease ID is independent of the fence. Store owner and expiry, then transition the task to `leased` and append `TaskAssigned` in the same transaction. Return `{ leaseId, attemptId, workerId, fencingToken, expiresAt, task }`, with the same task shape as submission.
3. An attempt is live only when it is current, owned by the authenticated worker, matches the fence, and `serverTime < expiresAt` and `serverTime < deadline`. Initial and renewed expiry are capped by the deadline. Renew only a live claim, using the larger of the existing expiry and the current time plus configured TTL, capped by the deadline. A superseded or expired lease never becomes live again.
4. `POST /leases/{id}/progress` accepts `{ fencingToken, summary, progressPercent? }` for a live claim. The first accepted report moves the task to `running` and appends `TaskStarted`. Persist `TaskProgressReported` for accepted updates. Success or failure can also follow directly from `leased`.
5. `POST /leases/{id}/complete` accepts `{ fencingToken, baseCommit, headCommit?, outcome, summary, verification[], reason?, retryable? }`. Use `outcome: "succeeded"` or `"failed"`. Success requires `headCommit`; failure requires `reason` and boolean `retryable`. Verification uses event contract evidence legs. Require `Idempotency-Key` and scope it to `(workerId, complete, key)`, including lease ID in the compared request identity. After authentication and structural validation, exact replays of accepted completions return the original `{ taskId, attemptId, outcome, state }` even after expiry, reassignment or controller restart. A conflicting reuse of that key returns `idempotency-conflict`. For new results, resolve the lease and owner before applying state changes. After resolving the owner, check for a previous accepted outcome for the same attempt and fence. That outcome returns `already-completed` even after reassignment. Then check whether the attempt is live. An expired or superseded attempt, or mismatching fence, returns `stale-attempt`. Only after the live-attempt check, compare the reported `baseCommit` to the pinned base and return `stale-base` on mismatch. The controller checks reported base equality; executors are responsible for checking out the pinned revision and reporting honest evidence.
6. Completion atomically retires the claim with the resulting state, idempotency record and outcome events. Success becomes `completed` and emits `TaskCompleted`. A reported failure emits `TaskFailed`. A nonretryable failure becomes `failed`. A retryable failure within budget becomes `queued` and emits `TaskRequeued`. An expired lease retires the claim and requeues when the budget allows, emitting `TaskLeaseExpired` and, if eligible for retry, `TaskRequeued`. A retryable failure or expired lease with no remaining attempts becomes `failed` with a `TaskPoisoned` event. At or after the deadline, any unfinished task becomes `expired` and emits `TaskExpired`, which takes precedence over retry and poison. Terminal state and its events are written once. For a resolved and owned attempt, append a sanitized `ResultRejected` audit event for stale attempts, stale bases and duplicate finalizations (under the `duplicate` event code). Identical accepted replays never append a new completion event.

### Read and replay

`GET /events` accepts a nonnegative safe integer `after` (default zero) and optional positive integer `limit` (default 100, maximum 1000). Return `{ streamId, events, nextAfter }`. The cursor is exclusive, advances to the last returned sequence and stays unchanged on an empty page. The caller starts over on a stream mismatch. Export the events in ascending order as of one read watermark. The snapshot shape is `{ streamId, lastSequence, asOf, tasks, workers }`. Include current task records and sanitized worker identity, capability and state fields. Omit tokens, enrollment details and attempt history from the snapshot. `lastSequence` is zero for an empty stream. An authenticated smoke check should inspect `GET /snapshot` after the readiness probe.

## Error vocabulary

| HTTP | Code | Cause and operator action |
| --- | --- | --- |
| 400 | `invalid-request` | Correct invalid or missing request fields, unsupported operators/actions, or malformed JSON. |
| 401 | `unauthorized` | Supply the correct credential or re-register an expired worker token. |
| 403 | `worker-mismatch` | Use the route or lease associated with the authenticated worker. |
| 403 | `capability-not-granted` | Request a narrower capability set or change the operator enrollment. |
| 404 | `not-found` | Verify the task, lease or worker ID. |
| 409 | `idempotency-conflict` | Use the original request or a fresh key for a new operation. |
| 409 | `task-exists` | Inspect the existing task or submit a different task ID. |
| 409 | `already-completed` | A result is already committed for this attempt. Reuse the original key and request to fetch its response. |
| 409 | `stale-attempt` | Stop finalizing the retired or mismatched claim. Acquire only new eligible work. |
| 409 | `stale-base` | Verify the pinned base before resubmitting the current attempt. |
| 503 | `not-ready` | Check controller persistence and migrations. |

Heartbeat diagnostics include `invalid-resource-telemetry`, `invalid-usage-telemetry`, `invalid-exhaustion-telemetry`, `unknown-heartbeat-field` and `stale-attempt`. A successful heartbeat may carry any of these without changing the HTTP status. A non-boolean exhaustion value yields `invalid-exhaustion-telemetry` and leaves availability unchanged.
