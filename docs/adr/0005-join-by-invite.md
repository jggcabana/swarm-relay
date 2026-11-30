# ADR 0005: Machines join by single-use invite code

**Status:** Accepted for v0.2, additive. Decided 2026-11-30 by the orchestrator under the delegated approval for shared contracts. Owner ask: registration must be seamless, including for machines run by non-technical staff such as business analysts. Reversible by a reviewed revision.

## Context

Joining a laptop today takes about 13 manual steps across two machines:

- **Host:** create a certificate with a password, start the runner, run `enroll-device.ps1` in a second terminal (worker ID, the laptop's exact hostname, agent ID, capacity, devices-file path), invent a bootstrap secret, and add a firewall rule.
- **Laptop:** install Git, PowerShell 7 and the .NET SDK, clone the repository, copy `relay.cer` by hand, build, set an environment variable to the same secret, and start a DLL with the relay URL, worker ID and certificate path.

Engineers get these wrong. A business analyst cannot be expected to do them at all.

## Decision

1. **The operator creates an invite; the relay mints the identity.** `POST /invites` (operator bearer) returns a one-time **join code**. The relay stores only a hash of the invite secret. Defaults: one use, expires after 30 minutes (maximum 24 hours), capacity 1, no capabilities. That makes the machine a heartbeat-only device until the operator grants more. The operator may set a display label, a capability ceiling and a capacity ceiling on the invite.
2. **The join code carries everything the device needs, so nobody types an address, a hostname or a secret.** It holds:
   - a version;
   - the relay's addresses, its hostname first and then its RFC 1918 IPv4 addresses;
   - the HTTPS port;
   - the SHA-256 pin of the relay's leaf certificate;
   - the invite ID and the invite secret.

   It is encoded as Crockford base32 in dash-separated groups with the prefix `SR1-`. It is meant to be pasted, not typed. The certificate pin inside the code replaces copying `relay.cer`.
3. **Redemption over pinned TLS.** `POST /join` takes `{ inviteId, secret, hostname, os }` with no bearer. It runs in one SQLite write transaction:
   - verify the secret in constant time, and check the invite is unexpired, unused and unrevoked;
   - mark the invite used;
   - create a database-backed enrollment. `machineId` is the reported hostname, with a short suffix only if an active machine already uses it. `workerId` is a slug of the hostname plus 4 random characters. `agentId` is `device-agent`;
   - issue a long-lived **device credential**, returned once and stored as a hash.

   The device then uses the existing `POST /workers/register` with that credential in the bootstrap role. The registration, lease and heartbeat contracts are unchanged. Failed redemptions are rate-limited per remote address. Invite secrets and device credentials never appear in events, logs or snapshots.
4. **Enrollment sources.** Configuration and devices-file enrollments keep precedence, as today. Database enrollments are additive, so existing demos and recordings are unaffected.
5. **Removal.** `POST /workers/{id}/revoke` (operator) and `POST /workers/{id}/leave` (the worker's own token) invalidate the device credential and the current token. Live leases expire through the normal path, so fencing still protects against late results.
6. **The device side is one self-contained Windows executable** (no SDK, Git, PowerShell or admin rights). It installs per user, picks up a join code from the clipboard, joins in one click, starts at logon, and shows its state in the tray in plain language. The headless CLI stays for engineers and servers.
7. **The host certificate is generated automatically** on the first LAN start when none is configured. Its SANs are the hostname, `hostname.local` and the host's RFC 1918 addresses. The private key is protected with DPAPI for the relay's user, so there is no password prompt. The explicit `new-relay-cert.ps1` path remains.
8. **Events are additive:** `InviteCreated`, `InviteRedeemed`, `InviteRevoked` and `WorkerRevoked`. None carries secret material. Expiry is derived when the invite is read, not swept.

## Rejected

- **Pre-shared bootstrap secret typed on both machines** (today's model): error-prone, and the secret travels through chat.
- **Trust on first use with a fingerprint the user checks:** non-technical users cannot verify fingerprints.
- **Short typed codes with relay discovery over mDNS plus a password-authenticated key exchange:** cryptographically sound but a large new attack surface for a LAN proof of concept. Revisit if pasting proves to be friction.
- **Operator approval after the device joins:** an extra round trip. The single-use, 30-minute invite is the approval, and revocation is one click.
- **Serving the installer from the relay:** browsers warn on the self-signed certificate.

## Consequences

- The relay gains three unauthenticated surfaces: `POST /join`, plus the TLS listener it already had. They are rate-limited and single-use.
- Regenerating the host certificate breaks every device's pin. Rotating the pin is a later brief. Until then, re-invite.
- An unsigned executable triggers Windows SmartScreen ("More info, Run anyway"). Code signing costs money, so it is an owner decision, parked in NOW.md.
- The firewall rule remains a one-time step on the host, done by the operator.
