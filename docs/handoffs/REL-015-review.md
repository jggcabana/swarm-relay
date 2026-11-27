# REL-015 review

Verdict: accept

- Base: 04236dbd04bbc3284f032926dc4bb02d9de9079f
- Head: 40e61d113dcb4978dbccf2931c0fec2424ef3faf (branch feat/rel-015-fleet-inbox)
- Main tip at review: 8af6a4eeba64af08004fd86d7554286e36b1e900 (in C:\src\swarm-relay). `git merge-tree --write-tree main HEAD` exit 0, tree c301a50706f06cff7d4c74453a795bc12ce31dd3, no conflicts.

## Changed lines at head
6 paths (git diff --name-status -M, no renames or deletes): A handoff, A Messages/MessageEndpoints.cs (194), M RelayDatabase.cs, M Program.cs (+3), A MessageTests.cs (247), M DatabaseMigrationTests.cs. 577 insertions, 8 deletions in total; about 518 non-handoff lines against expected_diff 550 (under 1.5x). Matches the handoff's claim. The handoff's Head field is stale (it names the base); the real head is the checkpoint above (P3).

## Scope and creep
- check-scope.ps1: PASS (6 paths). Every path is inside write_paths.
- out_of_scope: nothing built. There is no CONTROL handling beyond refusal, no broker or push, no lease or worker edits, and no contract doc edits. Payloads are pointer-only (taskId/boardRef/summary).
- Trace is two-way. Pagination, the broadcast snapshot and the role check come from the contract's inbox paragraph, so they are not creep. No speculative abstraction. MessageStore is a thin internal class.

## Verification re-run
- dotnet build: PASS, 0 warnings and 0 errors.
- dotnet test: PASS, Relay.Tests 365/365 and Board 4/4. This includes the Kestrel test that the handoff reported as a sandbox failure.
- git diff --check 04236db HEAD: PASS (exit 0).
- merge-tree: PASS (see above).

## Checklist
- Sender is taken from the token (the operator becomes the `commander` actor, a worker uses its WorkerId). The body is validated by FleetValidation.Message, which rejects unknown fields. A `senderId` spoof and a null pointer are tested. PASS.
- Types are closed and WORK needs a reference. CONTROL gives `control-not-allowed`, unknown gives `unsupported-message-type`, WORK without a reference gives `message-reference-required`. Tested as a Theory. PASS.
- Targets are a machine, commander or broadcast. An unknown machine gives `invalid-message-target`. The machine list comes from the enrollment config. PASS.
- The 2048-byte cap is enforced on the raw body before parsing, and the boundary is tested (exact size gives 201, one byte over gives 413). Credential and path rejection uses operators.ContainsCredential plus the shared FleetValidation. No new regex. PASS.
- Idempotency is per sender through IdempotentRequest(senderId, "message-send", key). Tested: same key from another sender gives a new message, a changed body gives 409, a reordered body replays the original. PASS.
- Each recipient acks once. The ack is stored per machine in relay_message_recipients and the original response is replayed. Acking another recipient's message gives 403. Missing id gives 404. PASS.
- Atomicity: the whole action runs in one BEGIN IMMEDIATE transaction (Run). The journal event, message row, audience rows and retry record roll back together. Tested with triggers on relay_events and relay_idempotency, and with an ack failure. Commander context is reserved on send and ack. PASS.
- Events and export: AgentMessageSent and MessageAcknowledged appear in /events and the export, and each export line classifies as "accept". Restart survival is tested with a new host. PASS.
- Migration: v6 is additive (2 tables plus an index), and the v5-to-v6 upgrade is applied once and keeps the stream, tasks and events. Existing fixtures were updated for v6, and a newer-version refusal still works. PASS.
- Concurrency uses real concurrent clients: 8 parallel sends with one key give exactly one relay_messages row and a single distinct body. Two controllers of machine-a acking in parallel give exactly one MessageAcknowledged and a single distinct body. PASS.
- Inbox and ack are restricted to the controller role (builder gets 403), and bootstrap credentials get 401. PASS.

## Findings
No P0 or P1.
- P2: none.
- P3-1 docs/handoffs/REL-015.md:8: Head is recorded as the base hash. It should be 40e61d1.
- P3-2 tests: bootstrap credentials are tested only on POST /messages. Inbox and ack with a bootstrap credential are not tested, although the code path is shared (Run).
- P3-3 MessageEndpoints.cs: Run opens the write transaction before authentication, so unauthenticated requests take the writer lock briefly. The body is capped at 2 KB, so exposure is small, and the same pattern exists elsewhere. Worth a later look if load matters.
- P3-4 tests: no test for a sender sending to commander (worker to commander) or for a worker-role (builder) sender. Both are simple paths through the same code.

## Coverage judgement
Eight net new tests is adequate. Five test methods cover seven cases and one migration test. They are dense, and the concurrency requirement from review REL-013 P2-6 is met directly with real concurrent HTTP clients. The gaps are P3 only.

## Verdict
accept. Every acceptance bullet and the review checklist are met, there is no scope creep, and the gates are green.
