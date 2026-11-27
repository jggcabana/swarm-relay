# Relay assignments

| Assignment | Scope |
| --- | --- |
| [REL-000](REL-000.md) | Event and HTTP contracts |
| [REL-001](REL-001.md) | .NET solution and readiness probes |
| [REL-002](REL-002.md) | Persist and submit tasks |
| [REL-003](REL-003.md) | Register and authenticate workers |
| [REL-004](REL-004.md) | Acquire, renew and expire leases |
| [REL-005](REL-005.md) | Fence progress and task outcomes |
| [REL-006](REL-006.md) | Worker control and telemetry |
| [REL-007](REL-007.md) | Run a bounded deterministic mock worker |
| [REL-008](REL-008.md) | Expose ordered events and consistent snapshots |
| [REL-009](REL-009.md) | Record two-worker failure and recovery |
| [REL-010](REL-010.md) | Document the reproducible process demo |
| [REL-011](REL-011.md) | Add the Compose simulation tier |
| [REL-012](REL-012.md) | Verify one bounded real controller adapter |
| [REL-013](REL-013.md) | Freeze the additive fleet contract |
| [REL-014](REL-014.md) | Give controllers a fenced lease slate |
| [REL-015](REL-015.md) | Add the fleet inbox |
| [REL-016](REL-016.md) | Source tasks from a board |
| [REL-017](REL-017.md) | Run the mock worker as a controller with sub-agents |
| [REL-018](REL-018.md) | Record the commander and two-machine fleet demo |
| [REL-019](REL-019.md) | Mechanical scope check and Claude scope hook |
| [REL-020](REL-020.md) | Validate and journal the task boardRef |
| [REL-021](REL-021.md) | Close the scope-check review gaps |

REL-002 through REL-009 are done. REL-019 (the plan 12 scope check) gates every later brief. The fleet recenter (ADR 0003) runs next: REL-013, then REL-014 and REL-016 in parallel, then REL-015, REL-017 and REL-018. REL-010 documents the result. The Compose tier (REL-011) and the real controller adapter (REL-012) are stretch work.
