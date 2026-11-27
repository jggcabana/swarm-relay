# REL-011 Compose simulation tier

Source: 1b04cf04c54b383716d4cb739ff9a264203e8117 (worktree dirty: False).

- PASS 2026-11-27T16:54:27.9281510Z Relay server container ready behind its gateway; operator API on host loopback :5181 only; anonymous reads rejected.
- PASS 2026-11-27T16:54:30.6924463Z machine-one container leased 'partition' (fence 1) and renewed it across the private network.
- PASS 2026-11-27T16:54:43.7533426Z Disconnected machine-one's network namespace; its lease expired and machine-two completed 'partition' with fence 2.
- PASS 2026-11-27T16:54:45.6724659Z Reconnected machine-one: its next heartbeats show it idle (it drops a lease only on a stale-attempt answer); the completed task is unchanged.
- PASS 2026-11-27T16:54:46.9819267Z Froze machine-one (docker pause) while it held 'zombie' (fence 1).
- PASS 2026-11-27T16:54:57.1226853Z Frozen lease expired; machine-two completed 'zombie' with fence 2.
- PASS 2026-11-27T16:55:00.7900255Z machine-one's late result with fence 1 was rejected (409); 'zombie' stays completed by machine-two.
- PASS 2026-11-27T16:55:01.9902416Z Export: 99 contiguous v0.1 events; all usage and resource samples are flagged simulated.

Only assertion summaries are recorded. Container logs and authenticated HTTP bodies are never copied.
