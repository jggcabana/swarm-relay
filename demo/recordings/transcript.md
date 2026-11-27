# REL-009 synthetic process demonstration

Source: f6740e20f66b5845af6c33a39da6075d33624309 (worktree dirty: False).

- PASS 2026-11-27T03:46:14.1275874Z Authenticated smoke: readiness, snapshot, and anonymous read rejection.
- PASS 2026-11-27T03:46:15.1708074Z Two real worker processes acquired distinct tasks and leases with independent identities.
- PASS 2026-11-27T03:46:15.1947667Z Killed mock-one while it owned the loss task; mock-two remains running.
- PASS 2026-11-27T03:46:25.3733733Z Lease expired and was reassigned with a higher fence; surviving worker completed both tasks.
- PASS 2026-11-27T03:46:25.4955164Z Late result from the killed worker rejected as stale-attempt after reassignment.
- PASS 2026-11-27T03:46:25.6048174Z Stale base rejected; valid completion replayed byte-for-byte without new events; conflicting key rejected.
- PASS 2026-11-27T03:46:27.1932936Z Real Exhaustion worker reported simulated usage, failed its synthetic task, and stopped acquiring.
- PASS 2026-11-27T03:46:27.2595641Z Drain preserved active renewal and completion while blocking acquisition of queued work.
- PASS 2026-11-27T03:46:27.2764030Z Exhaustion retained across resume and blocked acquisition of an eligible queued task.
- PASS 2026-11-27T03:46:32.7368397Z Restarted controller retained stream, tasks, and idempotency; restarted worker completed queued work.
- PASS 2026-11-27T03:46:32.8085600Z Export is contiguous, ordered, single-stream v0.1 JSONL with all failure and recovery beats.

Only assertion summaries are recorded. Child output and authenticated HTTP bodies are never copied.
