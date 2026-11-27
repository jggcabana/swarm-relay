# REL-018 fleet demonstration

Simulated machines on one host. Source: ac32b7456d2a7eca32d0062224cc94edb1ab040e; clean worktree.

- PASS simulated machines on one host: relay, board adapter, commander reader and two capacity-3 controllers.
- PASS Board imported six items once; immediate re-run imported zero.
- PASS Both slates filled: three assigned tasks and three visible sub-agents per controller.
- PASS Killed machine with three live leases; whole slate requeued to survivor with higher fences; harness late result rejected.
- PASS All six successful outcomes written back to board with head commit and PASS verification.
- PASS STATUS and QUESTION reached the separate commander reader and were acknowledged.
- PASS Exhausted controller drained its three outcomes and left eligible board work unclaimed while alive.
- PASS idle-with-work flagged for a live three-lease slate reporting zero active sub-agents.
- PASS Relay restart restored tasks, three identical live leases and a pending message, acknowledged after restart.
