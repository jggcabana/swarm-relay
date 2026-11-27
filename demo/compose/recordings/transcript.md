# REL-011 Compose simulation tier

Source: 213563a07377c5050acd174499d486feb931d653 (worktree dirty: True).

- PASS 2026-11-27T16:53:37.0534941Z Relay server container ready behind its gateway; operator API on host loopback :5181 only; anonymous reads rejected.
- PASS 2026-11-27T16:53:39.7391053Z machine-one container leased 'partition' (fence 1) and renewed it across the private network.
- PASS 2026-11-27T16:53:51.9297837Z Disconnected machine-one's network namespace; its lease expired and machine-two completed 'partition' with fence 2.
- PASS 2026-11-27T16:53:53.7583744Z Reconnected machine-one: its stale lease proof was fenced (stale-attempt); it went idle and the completed task is unchanged.
- PASS 2026-11-27T16:53:55.1944754Z Froze machine-one (docker pause) while it held 'zombie' (fence 1).
- PASS 2026-11-27T16:54:05.3128345Z Frozen lease expired; machine-two completed 'zombie' with fence 2.
- PASS 2026-11-27T16:54:08.9884603Z machine-one's late result with fence 1 was rejected (409); 'zombie' stays completed by machine-two.
- PASS 2026-11-27T16:54:10.2092340Z Export: 97 contiguous v0.1 events; all usage and resource samples are flagged simulated.

Only assertion summaries are recorded. Container logs and authenticated HTTP bodies are never copied.
