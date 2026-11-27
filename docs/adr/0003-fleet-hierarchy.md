# ADR 0003: Controller tier, fleet inbox and board source

**Status:** Accepted for v0.1, additive. Decided 2026-11-27 by the orchestrator under the delegated approval for shared contracts. Reversible by a reviewed revision.

## Context

SwarmRelay's target is an organization that runs spare desktops as a distributed code factory. A Fleet Commander and several Fleet Machines pull work from a board. On each machine, one **controller** running a strong model plans the work and fans it out to cheap sub-agents. Machines report to the commander and to each other through a fleet inbox.

REL-000 to REL-009 built a flat pool. Every worker is one agent holding at most one live lease, and the operator submits tasks straight to the controller. Leases, fencing, base pinning and the event journal stay as they are; this ADR adds the fleet tier on top.

## Decision

1. **Controller principal.** A Fleet Machine registers one worker with role `controller`. Enrollment grants it a `leaseCapacity` from 1 to 16; the default of 1 keeps today's behaviour. The controller may hold up to that many live leases at once (its slate). Each lease keeps its own attempt and fencing token. A worker may narrow its capacity at registration but never widen it.
2. **Sub-agents are not relay principals.** They never register or hold tokens. The controller reports them as optional heartbeat telemetry, `load`: active sub-agents, assigned tasks, and per-sub-agent `{subagentId, runtime, taskId, state}`. Progress reports may carry `subagentId`. Bad load telemetry produces a diagnostic and never fails the heartbeat.
3. **Active machine is derived.** A machine is active when its controller is online, holds at least one live lease, and has reported progress within the stall threshold. A controller that holds leases while reporting zero active sub-agents is reported as `idle-with-work`. Both values are labeled heuristics.
4. **Fleet inbox.** `POST /messages`, `GET /messages/inbox?after=` and `POST /messages/{id}/ack`, persisted in SQLite and journaled as `AgentMessageSent` and `MessageAcknowledged`.
   - Types are a closed set: `WORK` (a pointer that must carry a task or board reference), `QUESTION`, `STATUS`.
   - Targets: one machine, the `commander`, or `broadcast`.
   - Idempotency key per sender. Body at most 2 KB, pointer plus one line. Inputs shaped like credentials or paths are rejected.
   - `CONTROL` is refused here. It stays on the attributed control route.
5. **The board is the work source and the record of outcomes. The relay keeps lease authority.** A separate `Relay.Board` process:
   - imports Ready items through `POST /tasks`, using the item id as the idempotency key and an optional `boardRef`;
   - follows `/events`, writing `InProgress`, `Done` or `Failed` back with `headCommit` and the verification legs;
   - only moves items it imported.

   The demo uses a file board. Real adapters, such as GitHub Issues or Azure Boards, implement the same `IBoard` interface later.
6. **Commander.** The commander is a role, not a new service: the operator credential, the board adapter, an inbox reader and the Deck view. It may also run its own controller.

## Rejected

- **Every sub-agent registers as a worker** (today's model). It erases the controller tier, multiplies credentials, and makes "machine active" unmeasurable.
- **Relay as a pure courier that claims on the board.** Advisory claims with a periodic reclaim double-claim items. Preventing that is why leases exist.
- **Relay as the backlog.** Work comes from a board in the target deployment.
- **A message broker or storage queues for the inbox.** That is a new dependency for an MVP that already has a single durable authority.
- **CONTROL through the inbox.** It mixes attributed machine control with chat-like traffic.

## Out of MVP (seams kept, nothing built)

Self-registration through an org identity provider, default and admin-granted capability classes, server-derived usage bands and routable priority, TLS and network authentication, and LAN verification on two physical machines.
