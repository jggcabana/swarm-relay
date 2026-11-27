# REL-005 independent review

**Verdict** Rework. Fenced completion and durable retries meet the brief's tested acceptance. The direct progress endpoint still needs negative authority coverage.

## Revisions reviewed

- Base and current main `b9a270fd62acc682b413919d4d49686914c5e517`
- Assignment setup `3ce086f5285b685d305dd4e01fcc5ccca5f4fcf1`
- Implementation `4fc2e9c0f88c44fbf51986bfec738f57bed0fb64`
- Handoff `02e107d87fe03142a3d591c0b77761650e26b6af`
- Branch checkpoint `8e0db441f9e564f461f98628ac7bb7a9b825c0e4`

## Finding

1. **P3** `tests/Relay.Tests/Leases/LeaseLifecycleTests.Reports.cs:27` — Exercise the progress endpoint with a foreign owner, an incorrect fence, and a stale attempt after expiry or reassignment. Existing progress cases establish successful reports and rejection of malformed input. Completion cases cover bad authority through a separate handler, so a regression in the progress ownership or liveness checks could still start an attempt and append progress unnoticed. Check the response and unchanged task, attempt and event sequence after rejected progress.

## Verification

- **PASS** — `git merge-tree --write-tree main HEAD` returned `bdbc4ba4a9792b5b96afc6bce5a262f98fecfc2f`. All 12 implementation paths match the brief. `git diff --check main...HEAD` passed.
- **PASS** — Plain `dotnet build` completed with zero warnings and errors. `dotnet test --no-build` passed all 46 tests.
- **PASS** — Inspected write transactions, stored precedence, audit payloads and accepted result replay. SQLite write authority precedes the clock and authentication. The tests exercise exact FakeTimeProvider expiry under actual contention, stale completion fences, valid renewal, replay across re-registration and restart, and rollback when journal insertion fails.
- **PASS** — `gitleaks git --redact --no-banner --ignore-gitleaks-allow --log-opts=--all .` scanned 52 reachable commits with no leaks.
- **NOT-RUN** — Hosted CI and the live recovery demo await integration and the later demo assignment.
