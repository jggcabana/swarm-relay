# REL-013 review (reviewer-deep), round 2

Verdict: **accept**

The branch resolves every round-1 finding assigned to it. One gap remains in the downstream brief amendments on `main` (P2-A). It does not block merging REL-013, but it blocks dispatch of REL-014 until fixed.

## Revisions

- Base: `c07af81ed3869ece54a70d9ec8b5932115255b9c`
- Round-1 head: `abd82f5`. Rework: `c0601a2`. Head: `7a9f5ca`, which adds only `docs/handoffs/REL-013-review.md`, the reviewer artifact saved by the orchestrator.
- `main` is now `a404de7`, not `6247dca`. The commits since base are not docs-only: they include the REL-019 merge (`scripts/check-scope.ps1`, `scripts/scope-hook.ps1`, `scripts/tests/**`, `.github/workflows/ci.yml`, `.claude/settings.json`), then `6247dca` (brief amendments) and `a404de7` (NOW.md). None of these touch REL-013 paths.
- `git merge-tree --write-tree main HEAD`: clean, tree `3ccead91a6b6f3c7b4832d5d1a0d8d9d5c7dcbb6`, exit 0.

## Creep check (plan 12)

- I read the brief, including `out_of_scope` and `expected_diff: 450`, and the round-1 review before the diff.
- `check-scope.ps1 -Brief docs/assignments/REL-013.md -Base c07af81` at HEAD gave `scope: OUT A docs/handoffs/REL-013-review.md` with exit 1. That path is the orchestrator-saved reviewer artifact, not worker output.
- Worker output at `c0601a2`, checked with `& check-scope.ps1 -Brief ... -Paths (git diff --name-only c07af81 c0601a2)`, gave `scope: PASS (16 paths)` with exit 0. This review file is a second reviewer artifact and will show as OUT the same way.
- Diff size: the orchestrator measured 480 non-fixture lines against 450 expected, which is 1.07x. The handoff reports it, so there is no P2. The overrun comes from responding to review findings, not new features.
- Existing `valid.json`, `invalid.json` and every pre-existing test file are unchanged from base. `git diff --name-status c07af81 HEAD` on those paths lists only the new `tests/Relay.Tests/Contracts/FleetContractTests.cs`.
- Out of scope: there is still no controller, worker or board code change in this branch. No new event type beyond `MessageAcknowledged`. No renames or removals. The removed `WorkerEnrollment` and `HeartbeatLoadPayload` were introduced in this branch and never existed on base. No v0.2 bump, and no org identity, capability classes, usage bands or TLS.
- Trace, forward: acceptance 1 maps to both contract docs. Acceptance 2 maps to the 123 fleet fixture cases, three facts and five typed payload round-trip cases. Acceptance 3 maps to the unchanged fixtures and tests, with 313/313 green.
- Trace, reverse: each new item maps to a round-1 finding.
  - `PrincipalId` and the reserved-identity fixtures map to P2-3.
  - `senderMachineId` maps to P3-3. It is an additive optional field, and it is the minimal way to remove the sender lookup. Accepted as a review-driven contract decision; it is flagged under public-contract-change in the handoff decisions.
  - `LeaseDiagnostic` and `leaseDiagnostics` map to P3-2.
  - The plural `renewals` event payload validation maps to P3-2.
  - Nothing is unmapped.

## Verification (re-run by reviewer)

| Command | Exit | Result | Notes |
| --- | --- | --- | --- |
| check-scope.ps1 -Brief docs/assignments/REL-013.md -Base c07af81 (HEAD) | 1 | FAIL (expected) | only `docs/handoffs/REL-013-review.md`, the reviewer artifact |
| check-scope.ps1 -Brief docs/assignments/REL-013.md -Paths (c07af81..c0601a2) | 0 | PASS | 16 paths |
| dotnet build | 0 | PASS | 0 warnings, 0 errors |
| dotnet test | 0 | PASS | 313/313, including the Kestrel test the worker's sandbox could not run |
| git diff --check c07af81 HEAD | 0 | PASS | |
| git merge-tree --write-tree main HEAD | 0 | PASS | clean |

## Round-1 findings

- **P1-1 disclosure: resolved.** The handoff has an "Interim controller behaviour" section that states boardRef, leaseCapacity and subagentId are now bound without enforcement and names REL-014 and REL-020 as owners.
  - REL-020 owns boardRef: validation, TaskCreated, idempotency, with `src/Relay.Controller/Tasks/**` in write_paths. REL-016 now depends on REL-020.
  - REL-014 owns capacity narrowing (403 `capacity-not-granted`, invalid values, omission) and subagentId validation and journaling. Progress lives in `Leases/**`, which is in REL-014's write_paths.
  - Together these cover P1-1, apart from the read_paths gap in P3-C.
- **P2-1: resolved.** `FleetValidation.SafeText` reproduces `TaskValidation.IsDisplayValue`: TrimStart `/`, plus the identical `ExplicitPathPattern` literal and options. Message summary also applies the `PosixTitlePathPattern` literal, matching the title rule at TaskValidation.cs:53.
  - Fixtures cover all four cases on three surfaces each (`existing-path-rule-0..3`, `existing-pointer-rule-0..3`, `existing-event-path-rule-0..3`): "Done 3 / 4 legs" is accepted, and the drive path in parentheses, the leading-backslash value and the dot-slash value are rejected, including as `invalid-payload` on events.
  - The duplicated literal carries a drift risk; see P3-B.
- **P2-2: resolved.** Commander AgentMessageSent now requires envelope `machineId` and `agentId` equal to `commander` (`FleetSender`). The special case that allowed empty context has been removed. Fixtures `commander-send-missing-context` and `commander-send-wrong-context` expect invalid-payload.
- **P2-3: resolved.** `PrincipalId` rejects the ordinal values `commander` and `broadcast`. The contract reserves them for enrollment (startup fails) and registration (400). Machine-target recipientId uses `PrincipalId`. Five `principal-identities` fixtures cover it.
- **P2-4: resolved.** `Message` rejects properties outside the allowlist (fixture `unknown-message-field`), and a forged `senderId` is rejected (`spoofed-sender`). The event payload path deliberately allows additive fields, consistent with the event reader rule. The round-1 "commander omits context" sub-point is superseded by P2-2.
- **P2-5: resolved.**
  - `WorkerEnrollment` is removed from Contracts.
  - `Relay:WorkerEnrollments:{workerId}:LeaseCapacity` is documented: 1..16, default 1, and malformed, fractional or out-of-range values fail startup.
  - `HeartbeatLoadPayload` is removed.
  - A five-case theory covers the remaining payload records: AgentRegistered, TaskProgress, AgentMessage, MessageAcknowledged and TaskCreated with boardRef. Each case round-trips byte-identically and classifies as accept inside an envelope.
- **P2-6 contract text: resolved.** task-lease-v0.1.md says the narrowing check runs inside the same serialized SQLite write transaction as acquire. The REL-015 amendment adds both concurrency tests. The REL-014 amendment is incomplete; see P2-A.
- **P3-1: resolved.** Load counts use `TryGetInt32`, with fixtures at the 2147483647 and 2147483648 boundaries.
- **P3-2: resolved.**
  - One HeartbeatReceived per heartbeat, carrying load once.
  - Plural `renewals[{leaseId, taskId, attemptId, expiresAt}]`, validated for duplicates and missing attempts. Mixing the singular and plural forms is rejected.
  - `leaseDiagnostics[{code, leaseId}]` is additive beside the string diagnostics.
- **P3-3: resolved.** `senderMachineId` exists and must match the envelope machineId (fixture `reply-sender-machine-mismatch`). Inbox reads and acks are limited to role `controller` on the target machine, with `403 message-not-addressed` otherwise.
- **P3-4: partially resolved.** The base is corrected and the facts count is right. The Head line is stale again (P3-A).

## Findings

P2-A (brief REL-014 on `main`, blocks REL-014 dispatch, not this merge): the capacity-narrowing atomicity is asserted but no test is required.
- The amended REL-014 acceptance says the narrowing check "runs inside the same serialized write transaction as acquire". The existing concurrency bullet only covers concurrent acquires against a fixed capacity.
- Nothing requires a test where a re-registration narrowing races in-flight acquires by the same worker. That test must show that the result never leaves live leases above effective capacity, and that a rejected narrowing leaves token and metadata unchanged.
- Under the review rules, an asserted but untested concurrency property is a rework-level gap. Add this bullet to REL-014 before dispatch: "concurrent re-registration narrowing and acquires never leave live leases above effective capacity; a rejected narrowing returns `capacity-below-active` with token and metadata unchanged".
- REL-015's amendment is adequate: same-key concurrent sends create exactly one message, and concurrent co-located acks produce exactly one `MessageAcknowledged`.

P3-A: the handoff's Base/Head section still names `abd82f5` as the tip and says "Head: to be set by the orchestrator". Set the head to `c0601a2`, the worker head, when merging.

P3-B: the path regex is a copied literal in `FleetValidation.SafeText`, and TaskValidation has its own generated copy. They match today, but nothing enforces that they stay equal. Recommended: REL-020 makes TaskValidation call the shared Contracts rule, or adds a test asserting both reject and accept the same corpus. Optional; the fixtures pin current behaviour.

P3-C: REL-014's `read_paths` omit `src/Relay.Contracts/**`, yet its new subagentId bullet requires "the shared contract rule", which lives in `FleetValidation`. REL-020 lists it. Add it to REL-014's read_paths.

P3-D: commander identity is now asymmetric. Commander AgentMessageSent requires the envelope `machineId`/`agentId` to be `commander`, while commander `MessageAcknowledged` must omit both (event-v0.1.md table; `EventValidation` `MessageAcknowledged when recipientId == commander => []`).
- This is not a compatibility break: MessageAcknowledged is a new type, and old readers treat it as unknown.
- It is still an inconsistency REL-015 implementers can trip on. Either align ack to the reserved context or state the asymmetry explicitly. Contract text only; this can be fixed when convenient.

P3-E: plural-renewal HeartbeatReceived validation does not forbid envelope `taskId`/`attemptId`, although the contract says per-entry identity carries the attempt. This is harmless but loose. Optional tightening.

## Reasons

The rework addresses P2-1 through P2-5 and P3-1 through P3-3 in this branch, each with fixtures that test the property rather than merely exercise it. The interim controller behaviour is disclosed, and REL-014 and REL-020 own the runtime fixes. Scope is clean for worker output, the diff is within budget and reported, existing fixtures and tests are untouched, and the full gate passes at 313/313 with a clean merge into the current `main`. The remaining gap is in REL-014's brief, not this branch: fix P2-A and P3-C on `main` before dispatching REL-014.
