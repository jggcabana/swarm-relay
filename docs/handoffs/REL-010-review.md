# REL-010 review

- Head: f9c2ea30ca2ffd4357442372734c8eb291de46cc (feat/rel-010-demo-docs)
- Review base (REL-018 branch): 0485e4f0d66433b4a8e9896fdbe4acd506e7e0ca; merge-base with main: 188402f4ab4c8ab4d712c8826c2cc21fccee19f5
- main tip: 114f141307f791712c55fb9ff546bd3a6c44bc54
- `git merge-tree --write-tree main HEAD`: clean (tree 22daf35969dbfa0795295f1104cee69c04d164fa, no conflicts).
- Changed lines at head: README.md (M), docs/demo/process-demo.md (A), docs/handoffs/REL-010.md (A). 205 insertions, 86 deletions = 291, under expected_diff 300. Matches the claim.
- write_paths: all 3 paths inside. No renames or deletes. `check-scope.ps1 -Base feat/rel-018-fleet-demo`: PASS (3 paths).

## Verification (re-run)
- dotnet build: PASS (0 warnings, 0 errors)
- dotnet test: PASS (Relay 383/383, Board 4/4)
- git diff --check: PASS
- Relative links in the 3 files: PASS (all targets exist; `REL-018.md#orchestrator-update-round-2` matches the heading "Orchestrator update (round 2)").
- Live demo re-run, gitleaks, sync-skills: NOT-RUN (the recording is checked-in evidence; not needed for a docs review).
- Deep-path clone failure: NOT-RUN (taken from the orchestrator).

## Checks
1. Error codes: PASS. Every code and action in the README table matches the vocabulary and additive tables in docs/contracts/task-lease-v0.1.md (400/401/403/404/409/413/503, `capacity-*`, `control-not-allowed`, message codes, the 2048-byte cap). Quick start and architecture are present.
2. Fleet-model lead: PASS. The README opening and the process-demo opening state commander, per-machine controller with sub-agents, board as the work source, and the fleet inbox. ADR 0003 is linked.
3. Figures: PASS. Source ddc9d696f9ba288a6d93e81e2269d7f0a7cbd07f, 148 events, elapsedSeconds 40.78 (shown as 40.8) and recordedAt 2026-11-27T14:02:02.7843332Z match fleet/provenance.json. REL-009 figures (326b354b..., 97 events, 23.38 s) match demo/recordings/provenance.json.
4. Boundaries: PASS. The docs say "simulated machines on one host" and "mock controllers". They don't claim a real Opus controller or sol6.1 sub-agents, and don't mention REL-012. Org identity, TLS, real board adapters and two-machine LAN are listed as outside the MVP. No claim goes beyond the recordings.
5. Clean room: PASS. A grep for employer, ticket and system names found nothing. Only internal REL-nnn ids appear.
6. Links: PASS (see above).

## Findings
- P3 docs/demo/process-demo.md:7 and the handoff trace: "10/10 beats" is attributed to the orchestrator, but fleet/transcript.md has 9 PASS lines and the demo table has 9 rows. The doc hedges ("orchestrator reports"), so it is not a false claim. Add a note saying what the tenth beat is, or say "9 listed assertions".
- P3 docs/handoffs/REL-010.md header: states Head 3515e81, but the branch head is f9c2ea3. Base wording also differs from the merge-base. A stale handoff pointer, not a docs error.
- P3 docs/demo/process-demo.md final section: the verification state is "orchestrator-reported", not worker-run. I re-ran build and test independently at f9c2ea3 and they pass. The doc could cite that.

No P1 or P2 findings. No creep: no code, tests, scripts or recordings changed. Every out_of_scope item is respected.

## Verdict: accept
