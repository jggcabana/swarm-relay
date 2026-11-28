# Pantry fleet demonstration (simulated)

Simulated machines on one host. Source: 130ce7bda217e18015a31b52f029b63636be8ad4; clean worktree.

- PASS simulated machines on one host: relay, board adapter, commander reader and two capacity-3 controllers.
- PASS Board imported PAN-101 to PAN-106 once; immediate re-run imported zero.
- PASS den-tower and shelf-mini slates filled: three assigned tasks and three visible sub-agents per controller.
- PASS Killed den-tower with three live leases; PAN-101 to PAN-103 requeued to shelf-mini with higher fences; harness late result rejected.
- PASS All six successful outcomes written back to board with head commit and PASS verification.
- PASS STATUS and QUESTION reached the separate commander reader and were acknowledged.
- PASS den-tower exhausted its usage window on PAN-107 to PAN-109 and drained its three outcomes and left eligible board work unclaimed while alive.
- PASS shelf-mini idle-with-work flagged for PAN-110 to PAN-112 in a live three-lease slate reporting zero active sub-agents.
- PASS Relay restart restored tasks, three identical live leases and a pending message, acknowledged after restart.
