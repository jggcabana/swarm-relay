# REL-011 Compose simulation tier

Source: 2ec69997ba2548ffe9301bf11b4e08e86fb3d9a7 (worktree dirty: False).

- PASS 2026-11-27T16:58:16.4772992Z Relay server container ready behind its gateway; operator API on host loopback :5181 only; anonymous reads rejected.
- PASS 2026-11-27T16:58:18.8879942Z machine-one container leased 'partition' (fence 1) and renewed it across the private network.
- PASS 2026-11-27T16:58:30.4465654Z Disconnected machine-one's network namespace; its lease expired and machine-two completed 'partition' with fence 2.
- PASS 2026-11-27T16:58:31.8924225Z Reconnected machine-one: its next heartbeats show it idle (it drops a lease only on a stale-attempt answer); the completed task is unchanged.
- PASS 2026-11-27T16:58:33.3373257Z Froze machine-one (docker pause) while it held 'zombie' (fence 1).
- PASS 2026-11-27T16:58:43.4954028Z Frozen lease expired; machine-two completed 'zombie' with fence 2.
- PASS 2026-11-27T16:58:47.1651684Z machine-one's late result with fence 1 was rejected (409); 'zombie' stays completed by machine-two.
- PASS 2026-11-27T16:58:48.3521672Z Export: 97 contiguous v0.1 events; all usage and resource samples are flagged simulated.

Only assertion summaries are recorded. Container logs and authenticated HTTP bodies are never copied.
