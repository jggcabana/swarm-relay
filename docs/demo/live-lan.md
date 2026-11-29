# Second-laptop check over pinned HTTPS

Run the [host-only check](live.md) first. This opt-in LAN setup uses synthetic enrollment, not real work. Neither script adds firewall rules, trusts a certificate, changes system network settings, or imports anything into a Root trust store.

## Host certificate and listener

Choose the host's RFC 1918 IPv4 address, for example 192.168.1.10. On the Windows relay host:

```powershell
pwsh ./scripts/new-relay-cert.ps1 -Address 192.168.1.10 -HostName relay-host
# Masked prompt creates .certs/relay.pfx and the public .certs/relay.cer.
pwsh ./demo/run-live.ps1 -Lan 192.168.1.10
```

The helper creates a one-year server certificate in CurrentUser/My with IP and hostname SANs, exports a password-protected PFX and a public CER, then removes only its temporary store copy. It refuses to overwrite existing output files. The runner prompts masked for the PFX password unless Relay__Https__CertificatePassword is already configured. It listens on loopback HTTP 5080 **and** HTTPS 192.168.1.10:5443; Deck's local proxy keeps using loopback.

For a manually launched relay, configure Relay__ListenUrls, Relay__Https__CertificatePath and Relay__Https__CertificatePassword through the process environment. The default without configuration remains exactly http://127.0.0.1:5080. Non-loopback HTTP, URL credentials, paths, queries and fragments are rejected. Configure endpoints only through Relay:ListenUrls; alternate Kestrel:Endpoints configuration is refused. HTTPS requires the configured PFX and password, never a development-certificate fallback.

## Enroll while running

The LAN runner prints the path to its unique relay.devices.json next to its database. In a second host terminal, use that exact path:

```powershell
pwsh ./scripts/enroll-device.ps1 -WorkerId attic-laptop -MachineId attic-laptop -AgentId attic-controller -Capacity 3 -Capabilities mock -DevicesFile '<path printed by run-live>/relay.devices.json'
```

Type a distinct synthetic bootstrap secret at the masked prompt; type the same value on the laptop below. The helper serializes writers with an ignored lock file and atomically replaces the ignored JSON file. It neither prints the secret nor writes operator bearers. The file is optional and reloads without restarting the relay; environment/command-line enrollment settings retain priority. Outside the runner, Relay:DevicesFile defaults to relay.devices.json in the content root. If your database is elsewhere, explicitly put the device file beside it and configure that path. Protect this file as a credential file. Run-local enrollments disappear on cleanup.

The owner adds the Windows firewall rule manually in an elevated terminal, **only** on the Private profile and local subnet:

```powershell
New-NetFirewallRule -DisplayName 'SwarmRelay LAN HTTPS' -Direction Inbound -Action Allow -Protocol TCP -LocalPort 5443 -Profile Private -RemoteAddress LocalSubnet
```

No script runs that command. Do not expose port 5080 or enable a Public-profile rule.

## Laptop

Install PowerShell 7, Git and the pinned .NET SDK (global.json). Clone your authorized repository to a short path and build it normally. Copy **only** the host's public relay.cer to the laptop's ignored .certs/relay.cer. Never copy the PFX or its password, and do not import the CER into a trust store.

```powershell
git clone https://github.com/jggcabana/swarm-relay.git C:/src/swarm-relay
cd C:/src/swarm-relay
dotnet build
$env:RELAY_WORKER_BOOTSTRAP_BEARER = Read-Host -MaskInput 'Same synthetic bootstrap secret entered during enrollment'
dotnet ./src/Relay.Simulator/bin/Debug/net11.0/Relay.Simulator.dll https://192.168.1.10:5443 attic-laptop Success 7 --controller --capacity 3 --budget 1000000000 --task-timeout-seconds 100 --run-timeout-seconds 86400 --relay-cert ./.certs/relay.cer
```

The simulator pins the SHA-256 hash of the presented leaf certificate to the copied CER. Only a matching pin can bypass chain errors; hostname/SAN mismatches are still rejected, and redirects are disabled. Pinning permits HTTPS roots on RFC 1918 IPv4, single-label names and .local/.lan names (plus loopback). Public IPs, public multi-label domains and LAN HTTP remain rejected. Without --relay-cert, the legacy loopback HTTP policy is unchanged. The standalone synthetic bootstrap fallback remains for recorded demos; live enrollment uses the explicitly supplied environment value.

Deck should show attic-laptop/attic-controller joining the same stream while the relay continues running, with capacity 3 and work acquired from the Ready queue. Let work arrive, or temporarily increase the feeder rate on a fresh run with `-IntervalSeconds 2`. Stop the laptop simulator while it holds a lease; the host controller should recover its expired work. A different CER must fail TLS before registration. Changing the host address/certificate requires a new SAN/pin distribution. Ctrl+C on the host cleans only its own local children and run directory; stop the remote simulator separately.
