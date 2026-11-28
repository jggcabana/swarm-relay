# Pantry: presenter script

Pantry is a fictional recipe and meal-planning app. Every worker, sub-agent,
resource reading and verification result is simulated. No Pantry code changes.
Use the matching fleet or recovery recording in SwarmDeck; event addresses vary
between recordings, so find the named item and event rather than a fixed number.

## Fleet act 1: A machine drops out

- Tasks: PAN-101 Add CSV export to the shopping list, PAN-102 Fix rounding when
  converting grams to cups, and PAN-103 Paginate the recipe list enter den-tower's
  slate. Fleet: den-controller holds three leases and reports three sub-agents.
- PAN-104 Add a print layout for recipes, PAN-105 Debounce ingredient search, and
  PAN-106 Upgrade the date library go to shelf-mini/shelf-controller.
- The den-tower process is killed while all three leases are live. Events: find
  their TaskLeaseExpired events. Fleet: den-tower's stopped heartbeat eventually
  turns its line grey on the replay clock; expiry can precede that offline threshold.
- Tasks: PAN-101 shows its first attempt expired and its replacement on shelf-mini.
  Events: the late result from den-tower's lost sub-agent is rejected as stale-attempt
  while the replacement is live. The same recovery happens for PAN-102 and PAN-103,
  each under a higher fence. The numeric fencing token is not in Deck's wire stream.
- Tasks: all six items finish. Their board outcomes include a head commit and
  PASS test suite (simulated); this is a scripted result, not evidence of real edits.

## Fleet act 2: The inbox

This act is interleaved with the work, rather than a new scheduling phase.
Inbox: choose Questions. PAN-101 to PAN-103 ask whether an ambiguous brief needs
a commander decision. Each sentence includes its item key and title. The separate
commander reader acknowledges the questions. STATUS messages for completed items
say finished; tests pass (simulated), and their ack events are visible in detail.

## Fleet act 3: Out of budget

Tasks: PAN-107 Migrate meal-plan charts to the new chart component, PAN-108 Write
integration tests for recipe sync, and PAN-109 Refactor the recipe import pipeline
fill den-tower's next slate. Usage/Fleet: worker state becomes exhausted even if
its last reported percentage is low; inspect both facts. Events: all three attempts
fail with usage window exhausted. Inbox: their STATUS messages name that reason.
PAN-110 to PAN-112 remain queued while the exhausted process is still alive.

## Fleet act 4: Holding work, doing nothing

Fleet: shelf-mini leases PAN-110 Refresh README screenshots, PAN-111 Localise
ingredient quantity formatting, and PAN-112 Fix lint warnings in the API client.
Its filled slate has zero active sub-agents: look for the idle-with-work warning.
The relay restarts with the same live leases and tasks. Inbox/Events: find the
QUESTION Relay restart check: this question should still be here after the restart,
then its acknowledgement after restart. The question is a persistence probe.

## Recovery: one laptop, two workers

- PAN-201 Add a servings scaler to recipes stalls on attic-worker-1. PAN-202 Fix
  the broken link in the footer runs on attic-worker-2. Fleet: two worker identities
  share attic-laptop; this older scenario uses mock workers, not controller fan-out.
- The first process is killed after a renewal. Tasks: PAN-201's first lease expires,
  then attic-worker-2 completes it and PAN-202. Events: its late result is rejected.
- PAN-203 Cache nutrition lookups demonstrates stale-base rejection, an accepted
  completion, an identical retry with no new events, and a conflicting retry rejected.
- PAN-204 Speed up the recipe search index fails with usage window exhausted.
  PAN-205 Add alt text to recipe photos waits while that worker remains exhausted.
- The harness clears exhaustion, leases PAN-205, and drains the worker. Events:
  renewal and completion still succeed, but PAN-206 Remove the unused legacy theme
  stays queued. Resuming does not override reported exhaustion.
- The relay restarts with its journal and idempotency intact. A restarted successful
  worker completes PAN-206. Tasks/Events: confirm the final completion and retained
  attempts. No extra failure or hang beats were added to this existing runner.
