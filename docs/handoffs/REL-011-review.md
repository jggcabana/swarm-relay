# REL-011 review

- Head: 78080052e4bcc555cb6289f8b8b61c1e9e076ceb (feat/rel-011-compose)
- Base / main tip: 213563a07377c5050acd174499d486feb931d653
- `git merge-tree --write-tree main HEAD`: clean (tree 760b2e6a18530152cd859a6f4e10458a495a4511).
- Changed lines at head: 10 files added, 682 insertions, 0 deletions. Hand-written code is about 330 lines (compose.yaml 98, script 227, confs 16, Dockerfile 8). The rest is docs and recordings. Handoff discloses this against expected_diff 300; no unreported overrun.
- write_paths: all 10 paths inside (compose.yaml, Dockerfile, demo/compose/**, docs/demo/compose.md, handoff). No renames or deletes. `check-scope.ps1 -Base main`: PASS (10 paths).
- out_of_scope: no src/ changes; demo/run-demo.ps1, run-fleet-demo.ps1 and the other process-tier files are untouched; no VM or cloud resources.

## Verification (re-run)
- docker compose config -q: PASS
- git diff --check main...HEAD: PASS
- check-scope.ps1: PASS
- pwsh ./demo/compose/run-compose-demo.ps1: PASS (exit 0, 8 asserted beats plus the credential scan; 105 events in this run against 99 recorded). No containers left after the run. Recordings restored with `git checkout -- demo/compose/recordings`.
- dotnet build/test: NOT-RUN (no code changed).

## Checks
1. Acceptance: PASS. The same Debug server and simulator binaries are bind-mounted read-only into containers. The fleet network is `internal: true`. The partition uses `docker network disconnect` and the zombie uses `docker pause`; the script has no fault injection. Usage and heartbeat samples are asserted `simulated`. provenance.json `cgroupStats` has 3 measured samples from `docker stats --no-stream`, with the source named.
2. Recording honesty: PASS. sourceCommit 1b04cf0 is an ancestor of head and sourceWorktreeDirty is false. The script and compose.yaml are unchanged since then; the later differences are docs and the handoff plus the recording itself. scriptSha256, composeSha256 and eventsSha256 all match the files at head. events.jsonl has 99 contiguous events: 2 TaskLeaseExpired, 2 TaskRequeued, 4 TaskAssigned, 2 TaskCompleted, and 1 ResultRejected (code stale-attempt, task zombie, machine-one). The transcript's fence 1 and fence 2 claims are asserted in the script. A grep found no bearer or enrollment secrets. The script scans for them before writing.
3. Hygiene: PASS. The operator port is `127.0.0.1:5181` only, and the script asserts the network is internal. Teardown is in `finally` (unpause then `down -v`).

## Findings
- P2 compose.yaml:14-18 (gateway anchor): the nginx sidecars have no `user:` and run their master process as root. relay, relay-init and the simulators run as `app` (Dockerfile USER app). The "containers run as non-root" expectation is only partly met. They are internal forwarders with no published port except relay-gw. Fix with a non-root nginx image or unprivileged config, or document the exception in docs/demo/compose.md.
- P3 compose.yaml:14 and :37: `nginx:latest` is not pinned, and the aspnet image is not digest-pinned. This is disclosed in the handoff, and the demo is local-only.
- P3 run-compose-demo.ps1:~140: machine-two is paused briefly so machine-one wins the zombie lease. docs/demo/compose.md does not list this orchestration step. It is a harmless sequencing detail but should be documented.
- P3 The recording predates the merge of main. It is valid because the script and compose hashes are unchanged, and my re-run passed at head.

No P1 findings. No unrequested behaviour found.

## Verdict: accept
(P2 may be fixed or documented as a follow-up; it does not affect the isolation or fencing claims.)
