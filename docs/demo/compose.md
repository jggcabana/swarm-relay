# Compose simulation tier (REL-011)

The same Debug `Relay.Server` and `Relay.Simulator` binaries the process demo and tests use,
run in containers on a private Docker network. Synthetic configuration only; no external
service, VM or cloud resource.

```powershell
dotnet build
pwsh ./demo/compose/run-compose-demo.ps1
```

Requires Docker Engine with Compose v2 and cgroup v2, and host port 5181 free (override
with `RELAY_COMPOSE_PORT` for manual `docker compose up`; the script uses 5181). The script
always tears the project down (`docker compose -p relay-compose-demo down -v`).

## Topology

| Service | Role | Networks |
|---|---|---|
| `relay-gw` | nginx TCP forwarder (all gateways run as uid 101, no capabilities, read-only root): `fleet:5081` → `127.0.0.1:5080` | `fleet` (internal), `operator` (host loopback `127.0.0.1:5181` only) |
| `relay` | `Relay.Server.dll`, shares `relay-gw`'s network namespace | — |
| `relay-init` | one-shot `--initialize-db` into the `relay-data` volume | none |
| `machine-{one,two}-gw` | nginx TCP forwarder: `127.0.0.1:5080` → `relay-gw:5081` | `fleet` |
| `machine-one` | `Relay.Simulator.dll machine-one Stall` (holds and renews) | shares its gateway's namespace |
| `machine-two` | `Relay.Simulator.dll machine-two Success` | shares its gateway's namespace |

Why forwarders: the server binds `127.0.0.1:5080` and the simulator accepts only a loopback
relay URL. REL-011 forbids code changes, so each process keeps its loopback view and a
sidecar sharing its network namespace carries plain TCP across the private network. The
`fleet` network is `internal: true`: machines have no route off it.

The binaries are bind-mounted read-only from the host build. The simulator writes an
ownership file beside its binaries, so its entrypoint copies the build output byte-for-byte
into a tmpfs first. The server runs without a shell because `sh` drops environment names
containing `-` (the enrollment keys).

## Beats (asserted, recorded in `demo/compose/recordings/`)

1. Relay ready behind its gateway; anonymous reads rejected.
2. machine-one leases `partition` and renews it across the network.
3. **Partition:** `docker network disconnect` isolates machine-one's namespace; its lease
   expires and machine-two completes the task with a higher fence.
4. Heal: machine-one reconnects, its stale proof is answered `stale-attempt` (observed as it
   going idle) and the completed task is unchanged.
5. **Zombie:** machine-two is paused briefly so machine-one wins the `zombie` lease, then unpaused;
   `docker pause` freezes machine-one (cgroup freezer) while it holds `zombie`.
6. The frozen lease expires; machine-two completes with a higher fence.
7. The zombie's late result, sent from its own network namespace with its original lease
   and fence, is rejected 409; the task stays completed by machine-two.
8. Export is contiguous v0.1 JSONL; every usage and resource sample is flagged `simulated`.

## Usage and resource data

Usage in the event stream is the simulator's synthetic token count (`source: "simulated"`),
and heartbeat CPU/RAM is synthetic (`simulated: true`). Separately, `provenance.json`
`cgroupStats` holds **measured** container CPU and memory from `docker stats --no-stream`
(the Docker Engine's cgroup v2 counters) at three points, with that source named. The
frozen container measuring 0.00% CPU is the freezer's observable effect.

## Limits

- One host; "machines" are containers, not separate hosts.
- The late-result probe re-registers the zombie identity after stopping its container,
  because the simulator itself never sends a result after a `stale-attempt` answer.
- Not run in hosted CI (needs a Docker engine); `docker compose config` is the CI-safe check.
