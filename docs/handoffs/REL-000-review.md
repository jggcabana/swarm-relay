# REL-000 independent review

**Verdict** Rework. The event inventory, fixtures and ADRs meet the brief's scope. Resolve the state transition ambiguity and align the validity rules before integrating the frozen contract.

## Revisions reviewed

- Base and current `main` tip `af8d74af8c7d99f154a8f9b6d20389fc53796863`
- Assignment setup `77aa9e0d0ee57d9d1140366abbb0c52022182125`
- Implementation head `99806eb08f291df3c470a3cdd44fbfe4b69abca4`
- Reviewed branch head `68fda758ba6e45af646bf5ba8ea6dfb84a099940`

## Findings

1. **P1** `docs/contracts/task-lease-v0.1.md:45` — Specify that renewal, progress, completion and expiry check mutable preconditions and write state, idempotency records and events under the same SQLite write authority. Acquisition already names the write transaction. The renewal formula can shorten a lease if two writers each read the original expiry before serializing their updates. An expiry check outside the completion transaction can also accept a result after the attempt expires. Sample server time after acquiring write authority and evaluate against current persisted state. Require the implementation to prove concurrent mutation, FakeTimeProvider boundary expiry and stale-fence rejection before claiming those guarantees.
2. **P2** `docs/contracts/task-lease-v0.1.md:47` — An accepted retryable outcome can be followed by reassignment. A new completion key for that superseded attempt then matches both `already-completed` and `stale-attempt`. State the precedence explicitly. Check exact idempotent replay first. After identifying the owner, return `already-completed` for an existing accepted outcome with the same fence before checking whether the attempt remains live. Then apply stale-attempt and stale-base checks.
3. **P2** `docs/contracts/event-v0.1.md:65` — The consumer stops projection on a gap, so require consecutive committed sequence numbers per stream, starting at 1. Merely assigning a number once would permit a producer to consume a number on a failed mutation and leave a permanent gap. Rollback, rejected writes that emit no audit event and accepted idempotent replays must leave the next committed sequence available.
4. **P3** `docs/contracts/fixtures/valid.json:310` — The valid `TaskExpired` fixture timestamps expiration one minute before its deadline. Match the lifecycle rule at `docs/contracts/task-lease-v0.1.md:48` by making the event timestamp equal to or later than the deadline.

## Verification

- **PASS** — `git merge-tree --write-tree main 68fda758ba6e45af646bf5ba8ea6dfb84a099940` exited 0 and produced tree `7a0008ad314d32b7927cf59bafcded16dc5ea3b6`.
- **PASS** — `git diff --check` over both the scoped implementation and full assignment passed. Six changed files are within the implementation's write scope. The handoff commit preserves the reviewed contract and ADR content.
- **PASS** — Parsed fixture JSON read directly from the implementation revision. An independent JavaScript pass checked the envelope, event-specific fields and fixture classifications. All 61 classifications matched, with 28 accepted cases, one skipped unknown type, 14 invalid envelopes, 17 invalid payloads and one unsupported version. Accepted cases cover all 24 documented event types. The temporal fixture finding above is separate from structural validation.
- **NOT-RUN** — HTTP race, expiry, fencing and replay runtime checks require the later controller and consumer implementations. The standalone fixtures do not establish those behaviors.
