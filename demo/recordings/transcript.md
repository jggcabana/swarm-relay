# REL-009 synthetic process demonstration

Source: 326b354b35b32ad0307af67a1727cdce576f7c38 (worktree dirty: False).

- PASS 2026-11-27T03:58:29.7796591Z Authenticated smoke: readiness, snapshot, and anonymous read rejection.
- PASS 2026-11-27T03:58:30.5698954Z Two real worker processes acquired distinct tasks and leases with independent identities.
- PASS 2026-11-27T03:58:31.2312797Z Observed loss lease expiry extension from a renewing Stall worker before the kill.
- PASS 2026-11-27T03:58:31.2588979Z Killed renewing mock-one while it owned the live loss lease; mock-two remains running.
- PASS 2026-11-27T03:58:42.0587508Z Lease expired and was reassigned with a higher fence; surviving worker completed both tasks.
- PASS 2026-11-27T03:58:42.1261103Z Late result replayed by the harness with the retired fence rejected as stale-attempt after reassignment.
- PASS 2026-11-27T03:58:42.1855417Z Stale base rejected; valid completion replayed byte-for-byte without new events; conflicting key rejected.
- PASS 2026-11-27T03:58:45.6572243Z Real Exhaustion worker left eligible work queued; harness acquisition as that exhausted identity returned 204.
- PASS 2026-11-27T03:58:45.7184271Z Drain preserved active renewal and completion while blocking acquisition of queued work.
- PASS 2026-11-27T03:58:45.7371232Z Exhaustion retained across resume and blocked acquisition of an eligible queued task.
- PASS 2026-11-27T03:58:51.2015454Z Restarted controller retained stream, tasks, and idempotency; restarted worker completed queued work.
- PASS 2026-11-27T03:58:51.2648714Z Export is contiguous, ordered, single-stream v0.1 JSONL with all failure and recovery beats.

Only assertion summaries are recorded. Child output and authenticated HTTP bodies are never copied.
