# REL-009 synthetic process demonstration

Source: 4d1b55cc29084d196ada95a8cbfe791f577d3871 (worktree dirty: False).

- PASS 2026-11-27T16:02:50.0664444Z Authenticated smoke: readiness, snapshot, and anonymous read rejection.
- PASS 2026-11-27T16:02:50.9076096Z Two real worker processes acquired distinct tasks and leases with independent identities.
- PASS 2026-11-27T16:02:51.7687282Z Observed loss lease expiry extension from a renewing Stall worker before the kill.
- PASS 2026-11-27T16:02:51.8023922Z Killed renewing mock-one while it owned the live loss lease; mock-two remains running.
- PASS 2026-11-27T16:03:02.3376135Z Lease expired and was reassigned with a higher fence; surviving worker completed both tasks.
- PASS 2026-11-27T16:03:02.3999257Z Late result replayed by the harness with the retired fence rejected as stale-attempt after reassignment.
- PASS 2026-11-27T16:03:02.4610716Z Stale base rejected; valid completion replayed byte-for-byte without new events; conflicting key rejected.
- PASS 2026-11-27T16:03:06.2263915Z Real Exhaustion worker left eligible work queued; harness acquisition as that exhausted identity returned 204.
- PASS 2026-11-27T16:03:06.2836833Z Drain preserved active renewal and completion while blocking acquisition of queued work.
- PASS 2026-11-27T16:03:06.3007444Z Exhaustion retained across resume and blocked acquisition of an eligible queued task.
- PASS 2026-11-27T16:03:11.6569942Z Restarted relay server retained stream, tasks, and idempotency; restarted worker completed queued work.
- PASS 2026-11-27T16:03:11.7673508Z Export is contiguous, ordered, single-stream v0.1 JSONL with all failure and recovery beats.

Only assertion summaries are recorded. Child output and authenticated HTTP bodies are never copied.
