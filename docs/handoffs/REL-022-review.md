# REL-022 review

Verdict: accept

- Base (main): 1110289d0e17c386decf1f3284434c3b75d3a5e9
- Head: 4d8ccd321c5f24f4e7bca02174e7778cbc95c439
- git merge-tree --write-tree main HEAD: clean (tree 4fe4442ecae98b03bb0b2d05ff84ec4ead76f720), no conflicts.

## Diff as claimed
68 files, +1760/-1543 (expected_diff 400). Most of the volume is the re-recorded demo events and provenance files plus 100% or near-100% renames. The overrun is inherent to the brief's own amendment (re-record). Four commits: rename, two re-recordings, handoff.

## Scope
check-scope.ps1 -Brief docs/assignments/REL-022.md -Base main: PASS (106 paths, renames included). No out_of_scope item built: no C# type renames, no wire changes, accepted ADRs 0001-0003 untouched.

## Verification (re-run by me)
- dotnet build: PASS, 0 warnings, 0 errors.
- dotnet test --no-build: PASS, 383 + 4 (equals the baseline in the handoff).
- sync-skills.ps1 -Check: PASS ("Skill copies match").
- git diff --check main...HEAD: PASS.
- Fixtures and contracts: `git diff --stat main...HEAD -- docs/contracts/fixtures src/Relay.Contracts` is empty. Contract doc changes are wording only (controller to relay server, plus a one-line glossary pointer).
- Stale references: no `Relay.Controller` or `Relay.Worker` in src, tests, demo scripts, scripts, .github or the slnx. Remaining hits are NOW.md history, the glossary's historical table, ADR 0004 context and a historical "then `src/Relay.Worker`" remark in demo/README.md:51. All legitimate.
- Provenance: demo/recordings/provenance.json sourceCommit 4d1b55c (ancestor of head, the rename checkpoint), sourceWorktreeDirty=false, scriptSha256 and eventsSha256 equal sha256 of the committed run-demo.ps1 and events.jsonl; script hash equals the one at the source commit. Fleet provenance: sourceCommit af38821, dirty=false, scriptSha256 be60bf9f... and eventsSha256 f7b085e5... match the committed files; script identical at source. Recording tests pass within the 383.
- Glossary and ADR 0004: consistent (relay server, simulator, controller as role only, wire names kept, rejected options match the glossary mapping table). Not independently re-run: the live demo scripts.

## Findings
- P3: CLI and exception text still says "mock worker" (src/Relay.Simulator/MockWorker.cs:166, Program.cs:22, WorkerCommandLine.cs:38, WorkerOptions.cs:27, README.md:37). The glossary maps "mock worker" to simulator, and the brief says "worker" means only the registered identity in CLI usage text. Cosmetic; fix in a follow-up or accept.
- P3: Diff is 4x expected_diff, though explained by re-recording. Ensure the handoff states the overrun.
- P3: Several renames are under 75% similarity (Program.cs R088/R073, WorkerOwnership R068); fine, but confirm content was only namespace and wording.
