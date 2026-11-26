# ADR 0002 — Use local processes first, then Docker Compose

**Status** Accepted for v0.1.

The first demo runs the real controller and real HTTP protocol on one host with separate worker processes. The scripted mock executor uses a seeded scenario and synthetic usage and resource samples. Capture expected and observed outcomes from live API calls, terminate a worker to exercise lease expiry, and restart the controller against the same database. Export the resulting ordered events for Deck. Label the demo “simulated machines on one host.”

Once the process demo is green, optionally run the same binaries in Docker Compose on a private network. Container resource sampling can provide measured cgroup values. Network disconnect and process freeze exercise a partition and a late result from a resumed worker. Keep those measurements distinct from synthetic process-demo samples in the event stream.

VMs would increase RAM, setup and network configuration requirements for the initial failure modes. Both chosen tiers can exercise claim races and recovery using the actual protocol. A second physical host remains a separate verification step before reporting any LAN result.
