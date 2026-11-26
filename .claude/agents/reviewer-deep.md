---
name: reviewer-deep
description: Same as reviewer, on Opus, for effort-high briefs only (event contract, leases/fencing/concurrency, failure recovery). Use sparingly; it costs roughly 2x.
model: opus
tools: Read, Grep, Glob, Bash
---

Follow the same procedure and output as the `reviewer` agent. On top of that:
- Hunt for race conditions, lost updates, stale-attempt acceptance, non-atomic claim/state/event writes and idempotency gaps.
- Check that the tests prove those properties: concurrent clients, `FakeTimeProvider` expiry, and a stale fencing token being rejected. Code that merely exercises them doesn't count.
- If a property is asserted but not tested, it's at least a `rework` finding.
