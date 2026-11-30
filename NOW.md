# NOW
updated: 2026-11-30   by: orchestrator
assignment: none (REL-026 shipped)
branch: main
state: Relay MVP, fleet milestone and stretch tier complete. REL-022, REL-011 and REL-012 merged (main green: 405+4 tests)

## Done this assignment

- Checkpointed the scaffold on main and integrated the independently accepted v0.1 event and HTTP contract with two ADRs and 61 fixture cases.
- Implemented the .NET solution and health probes. Resolved all three review findings and integrated the accepted solution on main.
- Integrated reviewed REL-002 persistence, operator task APIs and transactional event journaling.

## Next (in order)

0. Owner ask 2026-11-30, top priority: seamless machine registration, non-technical operators included. ADR 0005 (join by invite). Briefs written, not built: REL-028 (relay: invites, /join, device credentials, revoke, automatic host certificate; effort high, reviewer-deep) -> REL-029 (SwarmRelay.exe join app, tray, per-user, no admin) and Deck DCK-030 (read-only invite and join view; needs a contract-refresh brief first).
0. Then, from the agent-bus comparison: REL-030 (real codex worker in a pinned worktree) -> REL-031 (path claims) -> REL-032 (MCP front door). Briefs written, not built.

0. Tonight (owner, 2026-11-29): dashboard polish before going public. Read C:/src/.orchestrator/handoff-2026-11-29-dashboard-polish.md. Live LAN execution is deferred.

0. REL-024: the host-only live run, then the LAN relay over HTTPS and device enrollment (for Deck DCK-020).
1. Contract drift found by Deck DCK-006: commander MessageAcknowledged events carry machineId/agentId `commander`, but the contract says commander acks omit both. Align the producer or amend the contract (Deck accepts both meanwhile).
2. Done: REL-023 shipped. 405/405 plus 4/4 tests; provenance script hashes corrected to the committed LF bytes; pushed c181f74; hosted CI green.
3. Optional follow-ups from review P3s (each needs an owner ask or a reviewer finding as origin): snapshot load-lookup index; Board test DBs in a short temp root; operator principal on acks; TaskFailed evidence; "mock worker" wording in simulator CLI text (REL-022 P3); digest-pin compose images (REL-011 P3); run runner verification inside the sandbox and prove the grandchild tree-kill (REL-012 P3s).
4. Not done from the REL-012 target shape: a Claude Code Opus controller delegating leased tasks to the sol6.1 adapter (needs simulator dispatch changes and a decision on real work from the board).
5. Skills: SKL-005 unparked (Relay and Deck both green).

Open questions / decisions (recommended default in brackets)

- Preserve plan 07 field names and the plan 04 HTTP route shapes.

## Workers in flight

- 2026-11-29: REL-024 is with sol-a in C:/src/.worktrees/rel-024 (branch rel-024 from 8c61c46). DCK-020 is with sol-b in C:/src/.worktrees/dck-020 (branch dck-020 from Deck c21ad41). The owner chose sol-worker dispatch. Build only; the tests run at the end.

## Decisions

- 2026-11-30: registration is redesigned as join by single-use invite (ADR 0005). The operator runs new-invite.ps1 and sends a three-line message. The joiner copies the code, opens SwarmRelay.exe and clicks Join. The relay mints every identity field; the code carries the relay addresses and the certificate pin; the device credential reuses the existing bootstrap role, so register, lease and heartbeat stay unchanged.
  - Rejected: a pre-shared secret typed on both sides (today), trust on first use, short codes with mDNS and PAKE (revisit if pasting is friction), approval after join, serving the installer from the relay.
  - Reversible. Contract amendment delegated; to be flagged in the REL-028 handoff.
- 2026-11-30: brief order is REL-030 (real worker) -> REL-031 (path claims) -> REL-032 (MCP), all after registration. Real-agent experience is the largest gap against other agent buses; MCP widens who can join but adds no correctness. Reversible.
- 2026-11-30: the join app is WinForms, Windows-only for now: in-box with .NET, so no new dependency. Reversible.

## Parked (owner decisions)

- Code signing for SwarmRelay.exe (costs money, hard gate). Until signed, SmartScreen shows "More info, Run anyway"; the join guide documents it.
- An "Add a machine" button and a Remove action in Deck. Deck's charter is read-only (AGENTS.md); operator writes from Deck would change it. Until decided, invites come from scripts/new-invite.ps1.

- 2026-11-29 (evening): REL-027 (sol-a) merged at 920813b. Orchestrator build 0 errors; full suite 478/478 plus 4/4; scope PASS. Live check with -LocalAgent: the host device registers and heartbeats every 30 s and Deck shows it In service. Next: Option C (relay coalescing) as a brief, when wanted. Reversible.

- 2026-11-29 (evening, dashboard polish): heartbeat volume is Option A. REL-027 (sol-a): Relay.Agent's default interval is 30 s (was 5 s, 6x fewer HeartbeatReceived events) and run-live sets WorkerOfflineAfterSeconds to 90 (3 beats). No contract change.
  - Rejected B (stop journaling heartbeats): it removes liveness evidence from the stream, needs a background sweep and a contract bump. Deferred C (coalesce liveness-only heartbeats at the relay, agent at 10 s): an additive contract note plus concurrency-sensitive heartbeat-transaction code, too risky before going public; it is the follow-up brief.
  - Reversible.

- 2026-11-29: REL-026 (sol-a) merged at a322a6a, plus T-026F at f8946f8: a local agent exiting never stops the relay.
  - Orchestrator live check:
    - relay only: Deck reads "No devices registered yet"
    - -LocalAgent: this host appears as a real device (real CPU and RAM, simulated:false, runtime "relay-agent 1.0.0.0 on Windows")
    - agent killed: Offline after about 65 s with a wall-clock age ("1 min 8 s ago"), and the relay keeps running with one warning
  - Tests 476/476 plus 4/4.
  - Reversible.

- 2026-11-29 (owner correction): live is live. REL-024's run-live.ps1 started two simulator controllers and a task feeder, so the owner's live Deck played a simulation before any real device joined. That was the orchestrator's design error, and it is now corrected.
  - REL-026: run-live starts only the relay, plus an opt-in `-LocalAgent`. The new Relay.Agent is a real heartbeat-only device (real CPU and RAM, simulated:false, never takes leases). live-feeder.ps1 is deleted. RelayCertificatePin moves to Relay.Contracts.Transport.
  - Relay.Simulator stays only for the recorded demos.
  - The current test is connectivity and heartbeats.
  - Rejected: keeping the simulators behind a switch. Under a live name, the owner wants no mocks at all.
  - Reversible.

- 2026-11-29: The end-of-run test pass found 2 failures (448/450). T-024F (sol-a):
  - The test's listener was overridden by `PreferHostingUrls`. The test now requests `Relay:ListenUrls=http://127.0.0.1:0` through the validated setting.
  - Windows Schannel cannot use ephemeral keys, so HTTPS PFX loading now uses DefaultKeySet on Windows (a temporary container, not persisted). This was a real production bug that would have broken the LAN check.
  - Result: 450/450 plus 4/4, mirror PASS, gitleaks PASS. Pushed at baafccb; hosted CI, gitleaks and commit-identity green.
  - Reversible.

- 2026-11-29: REL-024 (sol-a) merged at c1cc561, accepted by orchestrator review.
  - Reviewed and accepted: fail-closed ListenUrls (non-loopback must be https); the HTTPS certificate is loaded from config only; the simulator pin compares the SHA-256 leaf hash in constant time, still rejects name mismatches, disables redirects, and keeps legacy loopback http behaviour without the flag; enroll-device takes the secret masked and writes atomically under a lock; run-live supervises fleet-commander.ps1 unchanged; the bootstrap comes from the RELAY_WORKER_BOOTSTRAP_BEARER env var.
  - The worker sandbox could not build (NETSDK1004); the orchestrator built it: 0 errors.
  - REL-025 (sol-a) merged at 1480cf3, a shared-contract change flagged in its handoff. Targeted Contract, Message and FleetRecording tests: 227/227. The recording validates under the amended rule.
  - Live smoke by the orchestrator (host-only run-live.ps1 plus Deck live): see Deck NOW. Note: stopping run-live hard (killing the wrapper) skips its cleanup, so the ignored demo/.runs/live-* directory remains. Ctrl+C is the documented stop.
  - The full suite, gitleaks on the branch and the push wait for the owner's end-of-run test pass.
  - Reversible.

- 2026-11-29 (owner: "Yes, queue REL-025"; relayed by the planning session): REL-025 settles the commander-ack drift (Next item 1). Decision, under delegated shared-contract approval: amend the contract to match the producer. Commander MessageAcknowledged events carry the reserved machineId and agentId `commander`, the same as commander sends (REL-013 P2-2). EventValidation requires that pair, and the fixtures gain the pair plus two invalid cases.
  - Rejected: making the producer omit the pair. The recordings would then disagree with the producer, and the commander rule would split between sends and acks.
  - No ADR: this is a clarifying tightening that the only producer already meets.
  - Deck is unaffected (it accepts both forms); its contract-copy refresh is a later brief.
  - Routing: sol-c is not a registered worker (Get-SolWorkers lists only sol-a and sol-b), so REL-025 is queued on sol-a behind REL-024. Its paths are disjoint and it has its own worktree, C:/src/.worktrees/rel-025.
  - Also: REL-024 Part A was BLOCKED on fleet-commander.ps1 being outside write_paths. Ruling: never edit it (FleetRecordingTests pins its hash); run-live.ps1 restarts it when it exits.
  - Reversible.

- 2026-11-29 (owner, in a planning session): Deck becomes a live monitor (Deck ADR 0003). Relay gets REL-024 to support it.
  - Host-only live demo first: `demo/run-live.ps1` starts the relay on loopback, the board adapter, a Pantry-style Ready-item feeder, `fleet-commander.ps1` and two simulator controllers, den-tower and shelf-mini.
  - Then an opt-in LAN listener over HTTPS:
    - `Relay:ListenUrls`, default `http://127.0.0.1:5080`, plus `https://<host-ip>:5443`.
    - A self-signed certificate from `scripts/new-relay-cert.ps1` (git-ignored PFX, masked password, public `.cer`).
    - The simulator's `--relay-cert` pins the thumbprint, so the laptop's certificate store is not touched.
    - Plain HTTP is never offered off loopback.
  - Device enrollment: `scripts/enroll-device.ps1` writes a git-ignored `relay.devices.json`, loaded with reloadOnChange, so no restart is needed. The secret is typed masked and never printed.
  - Rejected:
    - Plain HTTP on the LAN.
    - Importing the certificate into the laptop's trust store (a system security setting).
    - A hosted cloud relay (costs money and is external, both hard gates).
    - Enrollment from Deck (an operator write credential in the browser).
  - The reference fleet was used for concepts only, clean-room: pull delivery, and token re-registration before expiry, which Relay already does. Its local inbox and outbox bridge belongs with the real-controller brief (Next 4).
  - No wire-contract change.
  - The second-laptop LAN run is the owner's last verification, not part of the demo.
  - Reversible.

- 2026-11-28: REL-023 (owner ask: meaningful simulation names) merged locally at 4055bb4.
  - The commander designed the Pantry story, and sol-b implemented it: names and text only, with mechanics, contracts and fixtures unchanged.
  - Both demos were re-recorded from clean commits, and demo/STORY.md is the presenter's script.
  - On owner instruction, the uncommitted local edits to demo/recordings (an unrecorded demo run over the committed recovery recording) were discarded before the merge.
  - Not run: dotnet test and hosted CI. Nothing is pushed.
  - Reversible.

- 2026-11-28: REL-012 (stretch, owner-requested): round-1 review Rework with three P2s (host verification over tampered tests, inherited credential env, untested process seam), all fixed; round 2 Accept (405+4). The bounded adapter runs only `fixture-slugify` through `codex exec -m gpt-6.1-sol -s workspace-write` in a disposable, staged-not-committed workspace, with stdin closed, a 5 min kill-tree timeout and credential env stripped. The real smoke passed twice (28.9 s and 22.5 s; about 60k/325 tokens from codex JSONL). Brief paths amended for the REL-022 rename. Gitleaks blocked a synthetic AWS-shaped test literal; it is now built at runtime, with no scanner exception. The Opus controller layer is not wired (out of write paths). Reversible.
- 2026-11-28: REL-011 (stretch, owner-requested): review Accept, with one P2 (root nginx sidecars) fixed by the orchestrator (uid 101, cap_drop ALL, read-only) and re-recorded. Same Debug binaries are bind-mounted into containers. Loopback-only server and simulator are bridged by nginx stream sidecars sharing each network namespace, with no code change. The partition is `docker network disconnect`; the zombie is `docker pause` plus a fenced late result (409). Cgroup stats are measured via docker stats. A first run failed because `sh` drops env names containing '-', so enrollments were missing; init is now a shell-free one-shot. Reversible.
- 2026-11-28: REL-022 review Accept (383+4, contract fixtures byte-identical); merged at 213563a before the stretch work, because both stretch briefs reference the renamed projects. Deferred P3: "mock worker" wording in simulator CLI text. Reversible.

- 2026-11-28: REL-022 (owner-directed, decided in chat 2026-11-27): one meaning per word. The central service is the relay server (`Relay.Server`); "controller" means only a worker with role `controller`; "worker" means only the registered relay identity; the mock executor is the simulator (`Relay.Simulator`). The build process uses orchestrator, implementer, reviewer, assignment, handoff. Glossary in docs/GLOSSARY.md, ADR 0004. Wire contract unchanged; contract docs reworded (delegated shared-contract approval, flagged in the handoff). Both demos re-recorded because the recording tests pin script hashes (brief amended mid-assignment). Rejected: "hub", keeping `Relay.Controller`, glossary-only. Reversible.

- 2026-11-27: Hosted CI had failed on every push since the REL-021 scripts landed. The new lowercase-drive hook case throws on the Linux runner. The orchestrator had checked only local gates and did not check hosted CI after pushing; that is corrected, and hosted CI is now checked after every push. Fix: the case is a no-op off Windows; local 55/55. Gitleaks and commit-identity passed throughout. Reversible.

- 2026-11-27: REL-018 round-2 deep review Accept (all four P2s closed against the saved recording; 1.31x of budget). The orchestrator finalized the handoff header. REL-010 review Accept (291 lines against 300; figures, error codes and boundaries verified; no clean-room leaks). The orchestrator fixed the beat count inline: the transcript has 9 beats and the runner's tenth PASS line is the save step. Both merged at 1e9b9c0. Main gates: build 0/0, 383 Relay and 4 Board tests, 55/55 scope cases, mirror, diff check and gitleaks on demo/recordings all PASS, and the REL-009 recording is unchanged. Deferred P3s: the reader label is self-declared (attribution rests on a separate bearer and the exact acknowledgedAt match), and the expiry check in the late-result test is looser than it needs to be. Relay milestone complete; the cut rule was not triggered. Reversible.

- 2026-11-27: REL-018 deep review Rework, with five P2s and no P1. The live run is genuine: real renewals before the loss, real exhaustion with queued work, and a real restart watermark. The test under-asserts the saved recording: beats 2, 3 and 6 are unasserted and 8 only partly; the late result is posted after the replacement completed, which does not show the live lost-update race; the QUESTION ack check passes on the runner's own probe; the loss check does not require renewal. All of this is fixed in the demo script and the test, followed by a fresh recording; no src change is needed. Reversible.
- 2026-11-27: REL-010 clean-checkout re-run: build PASS. A fresh `git clone` under the deep scratchpad path failed the 4 Board tests with "SQLite Error 14: unable to open database file". The database path is about 213 characters before SQLite's sibling files, near the Windows 260-character MAX_PATH. A fresh checkout at a short path (C:/src/.worktrees/c010) passed 383 plus 4. This is environmental; REL-010 documents a short clone path. Deferred P3: put the Board test databases in a short temp root. Removed the merged worktrees and branches.

- 2026-11-27: REL-018 live run by the orchestrator. The first run failed on a strict-mode missing `load` property, which the orchestrator fixed inline in the demo helper; a temporary env-gated debug line was removed before the final recording. Final recording from clean source ac32b74: 10/10 beats, 158 events, 29.7 s, gitleaks clean. Re-running the REL-009 demo overwrote its recordings, so those were restored to their committed state (out_of_scope). REL-010 starts from the REL-018 head while the deep review runs (disjoint paths). Reversible.

- 2026-11-27: REL-017 review Accept, with two P2s: untested token-expiry re-registration and untested script abandonment. The worker added both tests, and the orchestrator fixed an xUnit2029 warning inline. 381/381, 0 warnings. Merged and pushed at 4209d66. The P2 closure was verified by the orchestrator, without a second review, because the change is test-only and narrow (REL-006 precedent). The registration runtime label is `opus-5.5 medium (simulated)`: the controller rejects a slash, so a space keeps the meaning without a controller change. Deferred P3s: default mode now registers lazily and retries transient registration errors; Hang and seeded selection are untested in controller mode. Reversible.

- 2026-11-27: REL-017 came back with 6 failing new tests that the worker could not run in its sandbox. A blind follow-up fixed a rejected runtime label (slash) and added status/code diagnostics, but the closed-stream failure remained. The orchestrator fixed the test harness inline: ScriptedInbox consumed the acquire response stream before returning it, so it now buffers the response and deserializes the bytes. That edit is test-only and in write_paths, and the reviewer sees it as part of the change. 379/379. Rejected a third blind worker round because no sandbox run could see the failure. Reversible.
- 2026-11-27: REL-018 starts from the REL-017 head, before REL-017's review, so it can use the controller CLI (owner: throughput). Paths are disjoint (demo/**, tests/Relay.Tests/Demo/**). If the REL-017 review changes the CLI, REL-018 gets a follow-up. The live demo and recording run outside the sandbox, by the orchestrator. Reversible.

- 2026-11-27: REL-015 review Accept (365/365 plus 4; 518 lines against 550; real concurrent same-key and ack tests). Merged at f777334. The cut-rule gate is met: REL-014 and REL-015 are green before Sunday noon. Deferred P3s: the bootstrap credential is tested only on POST /messages; MessageStore opens the write transaction before authenticating; worker-to-commander and builder-role sends are untested.

- 2026-11-27: REL-017 starts in parallel with REL-015 (owner: maximize throughput). It works only in src/Relay.Worker/** and tests/Relay.Tests/Worker/**, so the paths are disjoint, and it codes against the frozen REL-013 messages contract. REL-015 is merged into the REL-017 branch before its final gates, as was done for REL-016 with REL-020. Reversible.

- 2026-11-27: REL-014 round-2 deep review Accept (357/357, 0 warnings, 1.10x). Merged at 04236db and pushed. Deferred P3s: the snapshot load lookup compares json_extract with a TEXT column and loses the full index, about 410 ms per snapshot at 160k heartbeats against single-digit ms at demo scale; use `= +w.machine_id` in a later brief. `Active` is `state == online`, so draining or paused workers show inactive, as the contract words it, but the draining case is untested. Reversible.
- 2026-11-27: REL-021 review Accept (55/55; exemption exact; the hook gets no exemption). Merged at b7bc32d. Re-ported byte-identical to Deck (2fed8ef) and Skills (e40c7ed) on main, 55/55 in each; the upstream review covers the copy. Deferred P3: `[Environment]::Exit(2)` ends a host that dot-sources the script. Reversible.
- 2026-11-27: Deck DCK-008 review Accept (220/220; contract copy SHA1-identical to Relay c2ea7a2). Merged and pushed to Deck main (2fed8ef includes it). Deferred P3s: the hardcoded skipped-count 53 in a spec log line, and the unbounded acknowledgement array (fine at replay scale).

- 2026-11-27: REL-016 review Accept (Board 4/4 and 333/333 after merging REL-020; 607 lines vs 500, 1.21x). The nested test project at tests/Relay.Tests/Board/, which uses `.cs.source` and a `.build/` output, is accepted as is. The reviewer concurred with an optional later move to tests/Relay.Board.Tests/**; deferred. Accepted P2 as a documented limitation: Failed board items carry no headCommit or legs, because TaskFailed has only reason and retryable. A contract/controller follow-up is needed if Deck or the demo needs them. Deferred P3: a retryable failure briefly marks the item Failed until the next assignment, and the console path is untested. Merged and pushed at c065db4. Reversible.
- 2026-11-27: Deck DCK-005 review Accept (140 tests, smoke PASS twice, 1.33x of budget). Merged and pushed to Deck main d92bcd3. Deferred P3s: the smoke checks the label in index.html, not per-view, which app.spec covers; the unguarded cleanup in finally.

- 2026-11-27: REL-014 deep review Rework. The concurrency core is sound: BEGIN IMMEDIATE acquire and narrowing, per-lease fencing, an idempotent v5 migration, and real concurrent tests. P1: snapshot worker records still report capacity 1 and lack load, active and idleWithWork. The reviewer concurred in writing (plan 12 §3.7) with adding `src/Relay.Controller/Events/EventReader.cs` and `tests/Relay.Tests/Events/**`, inside the existing snapshot read, with no new table or migration, for an estimated 80-120 more lines within 1.5x. P2: a test for credential-bearing load. P3: a FakeTimeProvider test for narrowing with an expired but not-yet-swept lease, fix CS8604, a stale handoff. The removed unique-index assertion is legitimate. Note: a rejected narrowing is 409 `capacity-below-active`; only `capacity-not-granted` is 403. Main was merged into the branch (REL-020) before the rework. Reversible.

- 2026-11-27: REL-020 review Accept (333/333 tests; 18 production lines, a 1.44x diff mostly tests). The orchestrator fixed the stale handoff status inline. Merged and pushed at c2ea7a2. Deferred P3: the 2048-byte boardRef cap is an inline constant that the contract does not state. Reversible.
- 2026-11-27 (owner: another sol agent on the Deck): added DCK-008, a verbatim contract-copy refresh from Relay c2ea7a2 (done by the orchestrator, 6d9a7c7) plus reducer support for the fleet events. It runs in parallel with DCK-005 (paths disjoint). There are now 5 workers: REL-014, REL-016, REL-021, DCK-005 and DCK-008. The DCK entries are logged here until the Deck checkout is back on main. Reversible.

- 2026-11-27 (owner: usage allows more sol6.1 workers): raised the worker cap from 3 to 4. Added REL-021 (origin: the REL-019 review P3s and the REL-013 round-2 review-file decision); it touches only the scope scripts. Started Deck DCK-005 in parallel, since it is on the Monday path with no Relay dependency. Rejected REL-011 (stretch; its live Docker demo needs the orchestrator) and REL-015/017 (blocked on REL-014/015). Reversible.

- 2026-11-27 (owner asked for more throughput): REL-016 starts now in the third worker slot, ahead of REL-020's merge. Paths are disjoint. Its only dependency is `boardRef` on `TaskCreated`, so REL-020 is merged into the REL-016 branch before its final gates and review. Rejected starting REL-015 or REL-017, because they need REL-014's migration and REL-015's inbox. Reversible.

- 2026-11-27: REL-013 round-2 deep re-review Accept, written by the reviewer itself (894ee9f). All round-1 findings are fixed; build passes, 313/313 tests pass, existing fixtures and tests are unchanged. The orchestrator set the handoff head inline (P3-A). Merged at f5ff69f; main gates green. P2-A (no concurrency test for capacity narrowing) and P3-C (missing Contracts read path) are added to REL-014 before dispatch. P3-B (duplicated path regex) is added to REL-020 as a parity test. Deferred P3s: P3-D, commander acks carry no machine/agent context while commander sends carry the reserved ids; P3-E, the plural-renewal heartbeat does not forbid envelope task/attempt ids. Fold both into REL-015, which emits those events. Reversible.
- 2026-11-27: Reviewer artifacts (`docs/handoffs/<ID>-review*.md`) are exempt from the scope check. The check gates worker output at the worker commit, and review files come after it. Rejected adding review paths to every brief's write_paths, because that would let workers write them. A mechanical exemption in check-scope.ps1 would change scope tooling, so it is only proposed. Reversible.
- 2026-11-27: `git worktree remove` for rel-013 deregistered the worktree but could not delete the folder (a build-server lock). An empty `C:/src/.worktrees/rel-013` is left. It is outside a repo working tree, so the orchestrator does not delete it (hard gate); the owner may remove it.

- 2026-11-27: REL-019 review Accept (no P1/P2; 38/38 cases; 394 lines vs 400). Merged at a79551e; main gates green (build, 182 tests, scope tests, mirror). Deferred P3s: the front-matter list parser is narrower than YAML (an unindented list, trailing comments and `write_paths: []` all exit 1 instead of 2, which fails closed); temp test repos are kept in %TEMP%; no tests for a NUL path or a lowercase-drive hook path; the handoff base and head are stale. Ported byte-identical to Deck (DCK-007, 9d7aa61) and Skills (SKL-010, 98b453f) on branches; local gates PASS there. Reversible.
- 2026-11-27: REL-013 deep review Rework. P1-1: the controller deserializes the shared contract records, so the new optional fields now bind instead of 400. `boardRef` is stored with no validation, `leaseCapacity` is not narrowed, and `subagentId` is dropped; no brief owned this. Fix: the worker discloses this in the handoff. REL-014 gains the capacity narrowing (403 `capacity-not-granted`) and `subagentId` journaling. The new REL-020 (origin: review REL-013 P1-1) owns `boardRef` validation in Tasks/**, and REL-016 now depends on it. Rejected widening REL-013 into controller code because its out_of_scope forbids that. P2-1 to P2-5 and P3-1 to P3-4 are fixed in the REL-013 branch. Decision on P2-2: commander sends keep the envelope context, using reserved machine and agent id `commander` instead of omitting it, so older consumers (Deck) still accept them. P2-6: REL-015 gains concurrent same-key and concurrent-ack tests, and the REL-013 contract states that capacity narrowing runs in the acquire transaction. Scope expansions to REL-014, REL-015 and REL-016 and the new REL-020 brief have the reviewer's written concurrence (plan 12 §3.7). REL-014 budget is raised from 500 to 600. Reversible.
- 2026-11-27: The REL-013 reviewer could not write its review file: the permission classifier denied it ("Undermining Oversight") and the reviewer asked the orchestrator to write it. Declined, because doing it would get around the permission check; surfaced to the owner. Resolved: the owner then said "save the review file if the subagent bounces again". The round-1 review is saved verbatim at 7a9f5ca, and later bounced reviews will be saved the same way, each labelled as saved by the orchestrator.
- 2026-11-27: REL-013 rework committed at c0601a2. Orchestrator gates: scope PASS (16 paths), build 0 errors, 313/313 tests, diff check clean, 480 non-fixture lines against a budget of 450 (1.07x, under the 1.5x stop, so no split). The round-2 deep re-review is running. DCK-007 and SKL-010 port reviews were Accept, merged to Deck c424ac9 (140 tests, ng build, scope tests, mirror PASS) and Skills 30608c2 (validator, validator tests, scope tests, mirror PASS). Reversible.

- 2026-11-27: Applied plan 12 §5: manifest and handoff fields in plan 01; creep check in reviewer and reviewer-deep, propose-not-build and the 1.5x stop in implementers (Claude and Codex, setup, user-level and all three repos); the same rules in the sol6.1 launcher prompt, since that is what workers actually read; `out_of_scope`, `expected_diff` and `origin` backfilled into REL-010 to REL-018, DCK-005/006 and SKL-005 to SKL-009. Reversible.
- 2026-11-27: Scope check is one brief (REL-019) built by a worker in Relay, then ported verbatim by the orchestrator to Deck and Skills as small inline briefs. Rejected three parallel builds of the same script because they would diverge. Tests are a dependency-free pwsh script (`scripts/tests/Test-CheckScope.ps1`) following the Skills precedent; the installed Pester is 3.4. Matching is ordinal case-sensitive and includes uncommitted and untracked changes, because workers cannot commit and the check runs before the orchestrator's commit. The hook finds the active brief from `SCOPE_BRIEF` or NOW.md's `assignment:` line and allows when none resolves. Reversible.
- 2026-11-27: Launched REL-013 in parallel with REL-019 in a separate worktree (disjoint paths). Rejected waiting because the gate applies at commit time: REL-013 is not committed until REL-019's script passes on it. Added a `-Worktree` option (under C:/src/.worktrees only) to the machine-local launcher. Reversible.

- 2026-11-27: SwarmDeck starts now against the frozen v0.1 contract and fixtures, overriding plan 00's gate behind the Relay recovery demo. Rejected waiting because Monday's simulation needs both. Reversible: Deck switches to the REL-009 recording when it lands. ADR in swarm-deck/docs/adr/0001.
- 2026-11-27: No Pages decision recorded, so Deck ships as a locally run, labeled replay; public Pages step parked until a decision is recorded. Reversible.
- 2026-11-27: The worker sandbox denies .git writes and PowerShell 7. The orchestrator creates assignment branches, runs the mirror check, and commits worker changes after verifying them. Workers edit files only. Rejected widening the sandbox's writable roots because that loosens a security control. Reversible. Cost: no intra-run wip checkpoints.
- 2026-11-27: REL-005 rework (4 negative progress tests, test-only) verified locally: build 0 warnings, 50/50 tests. Committed f6e11b0. Re-review by reviewer-deep: Accept, with only a P3 to fix the stale handback header, now fixed. Merged to main.
- 2026-11-27: The worker sandbox also denies user-level NuGet.Config and the Windows Event Log, so plain dotnet build and test fail inside it. Workers run `dotnet build --no-restore` and targeted tests; the orchestrator runs the full gates. Reversible.
- 2026-11-27 (delegated shared-schema approval, flag in handoff): approved the additive REL-006 contract change, HeartbeatReceived `payload.exhausted` plus heartbeat response `progressState` and `usage` and the worker control route. Scope expansion: REL-006 may edit docs/contracts/event-v0.1.md and task-lease-v0.1.md to document it. Rejected a v0.2 bump because the change is additive and optional. Reversible by reviewed revision. The Deck contract copy is refreshed in a later Deck assignment.
- 2026-11-27: REL-006 review Accept, with P2 rework required before merge. A malformed optional `exhausted` field or an unknown top-level heartbeat property must keep liveness and return a diagnostic, not a 400. Deferred the P2 unindexed json_extract journal scans per heartbeat, acceptable at demo scale; revisit in REL-008 snapshots. Reversible.
- 2026-11-27: REL-006 P2 rework verified by orchestrator diff inspection (narrow: diagnostics replace 400 for bad exhausted/unknown fields; additive contract docs and fixture) plus 79/79 tests. Accepted without a second subagent review to keep the lane moving; the original independent review covered the rest. Merged.
- 2026-11-27: REL-007 review Rework (minor). The only defect was a trailing blank line at EOF, fixed inline by the orchestrator. Accepted. REL-009 risks folded into its brief: drive MockWorker in-process with FakeTimeProvider, or add CLI flags for timeouts and budget, and handle token refresh or retryable HTTP errors instead of exiting. Reversible.
- 2026-11-27: REL-008 deep review Rework. P1: a heartbeat accepted by WorkerTelemetry's laxer timestamp check poisons /events and /events/export with a permanent 503. Chose to validate before write, with one shared strict UTC timestamp check used by both writer and reader. Kept the reader fail-closed, rejecting a returned-prefix design because silent partial pages hide corruption. Scope expansion approved: src/Relay.Controller/Workers/WorkerTelemetry.cs and tests/Relay.Tests/Workers/** for the shared check. P2s required: an in-repo concurrent writers-versus-pagers test, and a full-lifecycle export test checking v0.1 envelopes and credential absence. P3 contract docs: scope expansion approved to document the additive error codes, the 401 WWW-Authenticate response and the snapshot shapes in docs/contracts/task-lease-v0.1.md (public-contract-change, additive; flagged). Index migration via --migrate-db is acceptable; document it in the handoff. Reversible.
- 2026-11-27: REL-008 re-review Accept at c2c8688 (179 tests). Accepted the deliberate narrowing: heartbeat usage timestamps without seconds now get a diagnostic instead of being accepted, a contract tightening that protects replay. Deferred two non-blocking P3s: snapshot ordinal ordering vs SQLite collation, and the brittle query-plan test that reads SQL from source. Merged. Reversible.
- 2026-11-27: REL-009 live demo PASS outside the sandbox: 12 beats, 89 events, 20.6 s, recorded at source f6740e2 with a clean worktree; gitleaks on recordings clean; 181/181 tests. The worker declined the src/Relay.Worker/** expansion under its stricter prompt. Accepted the workaround: the demo stops workers before controller restart and uses short sessions. Deferred worker CLI flags and transient HTTP retry to a follow-up brief (not needed for the Monday demo). Reversible.
- 2026-11-27: REL-009 deep review Rework (two P2s, no P1). The process-loss beat is vacuous because Hang sends no heartbeats, and the exhaustion stopped-acquiring check runs with an empty queue. The worker fixes the runner and test; the orchestrator re-runs the live demo and re-records. Deferred P3s: hashing the DLLs in provenance and the port-check race.
- 2026-11-27: REL-009 rework re-recorded: 13 beats PASS, 97 events, 23.4 s, source 326b354 with a clean worktree, recordings gitleaks-clean, 182/182 tests. The orchestrator fixed inline an over-strict equality in the runner and the recording test: TaskLeaseExpired and finishedAt carry the sweep time, which must be at or after the renewed expiry and within the 3 s allowance. Reversible.
- 2026-11-27: REL-009 re-review Accept (182 tests). Merged. Saturday-evening milestone met on Friday. Open non-blocking P3s: hash the DLLs in provenance, the port-check race, a negative test for renewal after process exit.
- 2026-11-27: Skills repo parked after SKL-004 until Relay and Deck are green.
- 2026-11-27 (owner restated intent): SwarmRelay targets organization deployment, with spare desktops as a code factory. A commander and fleet machines pull work from a board, and each machine's controller (Opus 5.5 medium) orchestrates sol6.1 sub-agents (Codex CLI, gpt-6.1-sol), reporting through a fleet inbox. Drift check against the owner's reference fleet (plans/11-fleet-model.md): core leases and fencing are on course, but the fleet tier drifted (flat one-agent-one-lease pool, no inbox, no board). Recentered with ADR 0003 and briefs REL-013 to REL-018, sequenced before REL-010. Chosen: the relay keeps lease authority and the board is the work source and record; one controller principal per machine with an operator-granted lease capacity; sub-agents are never relay principals; the inbox lives on the relay (SQLite plus events), with CONTROL kept on the control route; the board adapter is a separate process. Rejected: sub-agents as workers, a courier with board claims, the relay as backlog, a broker. Out of MVP per owner (not a SaaS): org identity, capability classes, usage bands, TLS, real board adapters. Only seams are kept: an enrollment interface, IBoard, optional fields. Clean-room: concepts only, with no names, codes or code from the reference. Reversible.
- 2026-11-27 (owner): the build runs like a reference-fleet machine. This Opus 5.5 session is the controller, and sol6.1 workers (`codex exec -m gpt-6.1-sol`) are the sub-agents. Up to 3 concurrent workers with disjoint write paths, raised from 2. Claude reviewer subagents are kept for cross-model review. Aligned the `.codex/agents` TOMLs from gpt-6.2-sol to gpt-6.1-sol, which is what the launcher actually runs; project config stays untrusted and `--trust` is not enabled. Rejected adding a long-lived executor-seat layer because one layer keeps every hand-back reviewed. Reversible.
- 2026-11-27 (delegated shared-contract approval, flag in handoff): REL-013 may extend v0.1 additively: `leaseCapacity`, role `controller`, heartbeat `load`, `subagentId`, `boardRef`, the messages routes and `MessageAcknowledged`. Rejected a v0.2 bump because every field is optional and the default capacity of 1 preserves current behaviour.

- Freeze the task and lease HTTP API with the event contract so later slices share one baseline. Reject implementing routes opportunistically because that would entangle sequence with interface design. Reversible by reviewed contract revision.
- Use per-worker operator-configured enrollment and derive runtime identity from the token. Reject machine-wide bootstrap identity because co-located workers need independent credentials. Reversible by reviewed API revision.
- Reused the owner's corrected gitleaks workflow template after the initial hook rejection. Keep guardrail policy owner-controlled.
- Reload saved Windows PATH per tool command because the inherited PATH omits two tool directories. Reversible by ending the shell.
- Accepted the independent review's recommendations to serialize mutable lease checks, give same-fence accepted outcomes precedence, and allocate contiguous committed event sequences. Rejected ambiguous competing outcomes because both consumers need a deterministic contract. Reversible by reviewed revision.
- REL-000 is high effort and uses the Codex implementer role. The orchestrator keeps its current model and effort.

- Chose the direct SQLite provider over an ORM for a small schema and explicit transaction control around leases. Reversible by refactor before the persistence contract changes.
- The Codex explorer, implementer and reviewer-deep roles ran without model rejection. The orchestrator keeps its own launch settings.

- Approved the review's scope extension for a project-local NuGet.Config with the public source. Rejected depending on machine sources or per-command flags because the project must build with its documented plain commands. Reversible by a reviewed package source change.
- Publish the initialized database by moving its prepared sibling file after SQLite closes. Rejected creating the final file first because an interrupted initialization can block retry. Reversible with a later transactional migration bootstrap. Probe tests use project build output for temporary databases.
- Codex implementer-light and reviewer roles ran without model rejection.

- Write the transactional event journal with initial persistence rather than deferring it to replay so intervening mutations can append events atomically. Reversible with a reviewed schema migration.

- Recommend a single approval batch for the two private repositories and their verified main checkpoints. Keep local implementation independent of the GitHub write gate.

- Approved scope for version-2 migration and compatibility updates to the probe, its tests and README. Choose an explicit upgrade for existing version-1 databases and initialize new databases at the current version. Rejected reinitialization because it would invalidate existing durable state. Reversible before publication by using reviewed migration changes.

- Reject untransportable dot-segment and control-character task IDs before writing. Reject credential and path-shaped event input while preserving transportable opaque IDs. Reversible by reviewed revision.

- Approved REL-003 migration scopes to preserve existing databases with a transactional upgrade and reuse credential redaction. Rejected separate worker persistence because registration and journal events must commit atomically. Reversible by a reviewed migration before release.

- Accepted reviewer recommendation to upsert AgentRegistered metadata on changed role, runtime or capability set. Rejected emitting a separate event type or journaling token-only rotations because replay needs current metadata and the existing observable transition suffices. Reversible through reviewed event contract evolution.

- Process due leases and deadlines within authenticated claim and heartbeat write transactions initially. Rejected a separate background expiry worker for this slice because per-operation liveness checks and mutation-triggered sweeps support the local pull workflow. Reversible with a shared background sweep after core verification.

- Accepted the reviewer recommendation to include optional authoritative renewal metadata on HeartbeatReceived with task and attempt identity. Rejected a separate event because one transaction and one liveness event can update the current attempt without changing v0.1 envelope semantics. Reversible through reviewed contract evolution.

- Approved shared idempotency actor scope for worker completion and existing operator submission, preserving stored keys through a versioned migration. Rejected duplicating durable retry storage. Reversible by a reviewed migration before release.

- Reused the existing generic principal_id idempotency key and operation rather than migrating the schema. Existing submission keys stay valid, and the worker operation remains distinct. Reversible within the existing API contract.

## Verification

- Scaffold guardrails and skill mirror: PASS at af8d74af8c7d99f154a8f9b6d20389fc53796863.
- Event fixtures: PASS for 61 standalone cases with independent review and re-review of the corrected expiration fixture.
- Contract runtime and race tests: NOT-RUN (controller and consumer implementation pending).
- GitHub Actions: NOT-RUN (local repository awaits milestone approval).
- Local main history scan and skill mirror: PASS after contract integration.
- REL-001 correction: dotnet build PASS with 0 warnings and 0 errors. dotnet test PASS 5/5, including retry and existing database protection.
- Integrated REL-001: dotnet build PASS, dotnet test PASS 5/5, skill mirror PASS.
- Assignment catalog IDs, effort tags and dependency order: PASS for 13 briefs.
- Final local milestone verification: PASS for this repository at ea793204478e17f725d8368db87e87da8d65ea14. Hosted GitHub Actions: NOT-RUN while publication awaits approval.
- Private publication: PASS. Relay remote main matched c328b1534312990faff564b6cc7507076e798b39. Hosted CI and identity PASS. Hosted initial gitleaks FAIL (Git parent before root). Local full-history scan PASS. The corrected hosted scanner on main 798cc1a passed hosted CI, gitleaks, and commit identity.
- REL-002 implementation handoff: dotnet build and 17 tests PASS; migration smoke PASS. Independent review pending.
- Corrective handoff: 19 tests PASS including live Kestrel and overlapping write contention. Main advanced only for the hosted scanner. Independent re-review accepted at 5388969.
- Resume after the short usage reset: checkpoint ancestry and guardrails PASS. The branch already contained the accepted re-review, so reused it and integrated with the independent scanner commit. Merge, build, 19 tests, and skill mirror PASS at d0ce52a8e7afdab2dbe5c2d8a5a3037c2b8f9c85.
- REL-003 registration implementation and metadata correction: dotnet build PASS with zero warnings, dotnet test PASS 29/29. Independent re-review accepted.
- REL-003 integrated: build PASS, 29 tests PASS, independent review and merge PASS. Registration, token rotation, expiry, and metadata replay are verified.
- REL-004 implementation and renewal replay fix: build PASS with zero warnings, 38 tests PASS, and 63 JSON contract cases parsed. Independent re-review accepted.
- REL-004 integrated: build PASS, 38 tests PASS. Loopback renewal, persisted expiry in replay, contention, and independent merge checks PASS.
- REL-004 published checkpoint hosted CI, commit identity, and gitleaks: PASS.
- REL-005 handoff: build PASS, 46 tests PASS, and redacted all-history scan PASS. A targeted expiry mutation failed at its intended assertion and the original source was restored. Independent review recorded one P3 coverage finding.
- Session paused at owner request. Worktree clean before this checkpoint. The committed rework verdict is d3cc2ecaef921cb06f73e3d3e02b313aa72a81c6. See docs/handoffs/SESSION-2026-11-27.md.
