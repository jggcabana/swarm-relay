# Synthetic file board

With a local controller configured for workspace `fixture` and write root `src`,
set `RELAY_BOARD_OPERATOR_BEARER` to its operator credential through your local
environment. Do not put credentials in item files or command arguments.

Run from the repository root:

```text
dotnet run --project src/Relay.Board --no-build -- http://localhost:5080 demo/board
```

Each invocation imports Ready items, drains available events and exits. Invoke it
again to follow later assignments and outcomes. This demo contacts only a local
controller. The supplied commit and task are synthetic; adjust the deadline for
later runs. Item filenames match their ids (`letters`, digits, `_` and `-`).
States are New, Ready, InProgress, Done and Failed. Imports leave Ready unchanged
until assignment. Each item's manifest is pinned in `adapter-state.json` before
submission; its id becomes both the submission idempotency key and `boardRef`.
Keep that checkpoint alongside the board across restarts. Use one adapter writer
per board; concurrent human edits during synchronization are unsupported.

Only confirmed imports can receive event writeback. Assignment records the attempt
id and clears older outcome evidence; completion writes headCommit and verification.
TaskFailed currently carries no commit or verification in the relay contract, so
Failed records contain null and an empty list for those fields. Attempt failures
may be followed by another relay assignment; the adapter makes no lease decisions.

Item and checkpoint replacement each use a sibling temporary file and atomic rename.
An interrupted write retries from the last persisted cursor. The files are not a
cross-file transaction: item writes precede checkpoint advancement so replay is safe.
On a different stream id, replay starts at zero and old import authority is discarded.
Ready items are imported into the replacement relay; old InProgress/Done/Failed
items remain untouched until explicitly made Ready for that new relay. Foreign
tasks, even ones reusing an old task id, never inherit import authority.

The independent test project lives under `tests/Relay.Tests/Board` to stay within
REL-016's write paths. Its explicit `.cs.source` compile input and hidden build
directory keep it out of the parent test project's default source glob.
