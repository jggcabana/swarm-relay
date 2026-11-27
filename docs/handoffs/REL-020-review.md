# REL-020 review

Verdict: accept

- Base: b2e21b5318be97cd61faadb544243946bc7ded28
- Head: d8d04a345685ff10c37c52bd3722bd2890ad3c8b
- main tip: c05c285185fdd415b654e9d644e99f61e823a0dd (merge-base is b2e21b5; main has moved on)
- `git merge-tree --write-tree main HEAD`: exit 0, clean, tree 314bb0053a3fb8d0ba8c6aacb0779935627a69a5.

## Creep check
Brief, out_of_scope and expected_diff were read before the diff.
- `check-scope.ps1 -Brief docs/assignments/REL-020.md -Base b2e21b5`: PASS (4 paths). The changed paths are TaskEndpoints.cs, TaskStore.cs, BoardRefTests.cs and the handoff. All are inside write_paths. There are no renames or deletes.
- Nothing in out_of_scope was built. There are no lease, worker, message, persistence, migration, board adapter or contract doc changes.
- Diff size: 18 production lines (15 in TaskEndpoints.cs, 3 in TaskStore.cs), 183 test lines and 58 handoff lines, 259 in total against expected_diff 180. That is 1.44x, under the 1.5x threshold. The handoff already reports the counts. Production code is small, and the overrun is tests plus the handoff. Not a finding.
- Trace in both directions: every acceptance bullet maps to a test.
  - Bullet 1: Invalid_references_..., Maximum_UTF8_reference_is_accepted.
  - Bullets 2 and 3: Reference_round_trips_after_restart_and_participates_in_idempotency.
  - Bullet 4: Controller_and_shared_pointer_path_rules_match.
  - Bullet 5: no existing test file is touched.
  - Each new test maps to a bullet. There are no new routes, flags or public types.

## Changed lines confirmed at head
- TaskEndpoints.cs:41-50 parses the body with `JsonDocument` and calls `FleetValidation.OptionalPointer(root, "boardRef")`. This is the shared Relay.Contracts rule, not a new regex. A non-object root, a null or non-string value, blank text, a control character, a path or a URI are all rejected, because Pointer requires a String.
- The same lines add a 2048 UTF-8 byte cap, consistent with the message summary cap in FleetValidation. The rejection is `400 invalid-request`.
- The deserializer is `JsonSerializer.Deserialize<TaskManifest>(WireJson)`, which has PropertyNameCaseInsensitive=false. A differently cased `BoardRef` therefore cannot bypass the check, because it binds to nothing.
- TaskEndpoints.cs:64 adds BoardRef to the existing configured and worker credential rejection.
- TaskStore.cs:92 sets `BoardRef = manifest.BoardRef` on TaskCreatedPayload. The journal's own EventValidation.Classify also checks boardRef with OptionalPointer, so there is a second guard.
- The idempotency comparison and the views and snapshots already carry the whole manifest. The test proves a conflict on a different boardRef (409 idempotency-conflict), replay after restart, and that one event remains.
- The parity test calls the private TaskValidation.IsDisplayValue by reflection and the public FleetValidation.Pointer on 14 identical inputs. It asserts both equal the expected value and equal each other. The inputs include the four required cases: `Done 3 / 4 legs`, `(C:\tmp)`, `\foo` and `./x`. It really exercises both rules. The reflection by method name is brittle but fails loudly (null dereference) if the method is renamed.

## Verification re-run by me
| Leg | Result |
| --- | --- |
| check-scope.ps1 | PASS (4 paths) |
| dotnet build | PASS, 0 warnings, 0 errors |
| dotnet test | PASS, 333/333 (includes the Kestrel test the implementer could not run in the sandbox) |
| git diff --check b2e21b5 HEAD | PASS |
| git merge-tree against main | PASS, clean |
| sync-skills.ps1 -Check | NOT-RUN. Outside the brief's verification list. |

## Findings
No P1 or P2.
- P3-1 TaskEndpoints.cs:45-46. The 2048 cap is an inline magic number local to the controller. The brief requires an oversize cap but the contract states no number, and the handoff records the assumption and proposes a contract clarification. If the contract later fixes a different number, this will need a follow-up. Suggest a named constant or a contract note later. This is not blocking.
- P3-2 TaskEndpoints.cs:41. The body is now parsed through JsonDocument and then deserialized. This is a small behaviour change: malformed JSON is still caught as JsonException, and all 333 tests pass. The cost is a second pass over the body, which is bounded by the existing size cap. No action.
- P3-3 docs/handoffs/REL-020.md. STATUS is PARTIAL and Head is still described as the base plus uncommitted changes. It is stale now that the head is d8d04a3 and the full verification passes. The orchestrator should update it. Not a code issue.
- P3-4 BoardRefTests.cs:25-28. Credential rejection is tested with the configured operator token and a worker-shaped token. That covers both configured paths, which is enough.
