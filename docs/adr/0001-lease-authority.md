# ADR 0001 — SQLite leases and fencing are authoritative

**Status** Accepted for v0.1.

An operator submits an assignment to one ASP.NET Core controller. Workers pull eligible tasks and may disconnect or restart in the middle of work. A heartbeat reports liveness and can renew a live lease. The controller decides which attempt owns finalization using durable state and its clock.

Store tasks, leases, idempotency records and the ordered event stream in SQLite. Claim a task and append its assignment event atomically. A unique active lease constraint and conditional state changes prevent concurrent claims. Each task increments its fencing token on acquisition. Renewal, progress, completion and expiry check live persisted state and server time under SQLite write authority before mutating state and appending events. A worker that wakes after its lease expires cannot replace a newer result. Pin each task to its immutable base commit and reject completion on a different reported base.

Advisory claims plus a periodic reclaim scan would leave claim and completion races between workers. A broker, distributed database or consensus protocol would increase setup and verification work for a single-controller demo. SQLite gives the local proof of concept durable authority across restart. The demo uses isolated, side-effect-limited attempts because an expired worker may still execute concurrently. External side effects require separate safeguards.

The [HTTP contract](../contracts/task-lease-v0.1.md) defines the durable operations and the [event contract](../contracts/event-v0.1.md) defines their observable records. Verify the decision with concurrent claims, expiry and reassignment, rejection of stale attempts and bases, duplicate calls, and persistence across restart.
