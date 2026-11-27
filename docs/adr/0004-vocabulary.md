# ADR 0004: One meaning per word

**Status:** Accepted. Decided 2026-11-27 by the owner in chat; recorded by the orchestrator (REL-022). Reversible by a reviewed revision.

## Context

The same words meant different things in different places. The central service was the project `Relay.Controller`, while ADR 0003, the README and the automation relay used "controller" for the per-machine Opus session. "Worker" meant the registered relay identity, the mock executor project `Relay.Worker`, and, in NOW.md, the sol6.1 build sessions. The build process reused product words for its own roles.

## Decision

1. The central service is the **relay server**, project `Relay.Server`. "Controller" means only a worker with role `controller`.
2. "Worker" means only a registered relay identity. The mock executor is the **simulator**, project `Relay.Simulator`.
3. The build process uses its own words: orchestrator, implementer, reviewer, assignment, handoff, checkpoint.
4. [docs/GLOSSARY.md](../GLOSSARY.md) is the single source for terms.
5. The wire contract keeps its names (`/workers`, `workerId`, role `controller`). They already match the glossary.

## Rejected

- **Keep `Relay.Controller` and rename the per-machine role.** It contradicts ADR 0003, the README, the wire role value and the automation relay's usage.
- **"Hub" for the central service.** "Relay server" says what it is and matches the product name.
- **"Machine" for the registered identity.** It collides with `machineId`, which is a separate field.
- **Glossary only, no renames.** The project names are where readers meet the trap first.

## Consequences

Accepted ADRs, past handoffs, past assignments, NOW.md history and committed demo recordings keep their wording; the glossary's historical-usage table maps the old terms.
