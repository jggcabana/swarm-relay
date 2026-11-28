# REL-009 synthetic process demonstration

Source: ad00f1870b2dbd885fb7d833b3d352133ba9d1b4 (worktree dirty: False).

- PASS 2026-11-28T11:16:41.8510201Z Authenticated smoke: readiness, snapshot, and anonymous read rejection.
- PASS 2026-11-28T11:16:42.8392298Z Two simulated Pantry worker processes acquired PAN-201 and PAN-202 as distinct tasks and leases with independent identities.
- PASS 2026-11-28T11:16:43.2712769Z Observed loss lease expiry extension from a renewing Stall worker before the kill.
- PASS 2026-11-28T11:16:43.3088146Z Killed renewing attic-worker-1 while it owned the live loss lease; attic-worker-2 remains running.
- PASS 2026-11-28T11:16:54.2002571Z Lease expired and was reassigned with a higher fence; surviving worker completed both tasks.
- PASS 2026-11-28T11:16:54.2608207Z Late result replayed by the harness with the retired fence rejected as stale-attempt after reassignment.
- PASS 2026-11-28T11:16:54.3202459Z Stale base rejected; valid completion replayed byte-for-byte without new events; conflicting key rejected.
- PASS 2026-11-28T11:16:57.9342756Z Real Exhaustion worker left eligible work queued; harness acquisition as that exhausted identity returned 204.
- PASS 2026-11-28T11:16:57.9975969Z Drain preserved active renewal and completion while blocking acquisition of queued work.
- PASS 2026-11-28T11:16:58.0190993Z Exhaustion retained across resume and blocked acquisition of an eligible queued task.
- PASS 2026-11-28T11:17:03.3872467Z Restarted relay server retained stream, tasks, and idempotency; restarted worker completed queued work.
- PASS 2026-11-28T11:17:03.4633085Z Export is contiguous, ordered, single-stream v0.1 JSONL with all failure and recovery beats.

Only assertion summaries are recorded. Child output and authenticated HTTP bodies are never copied.
