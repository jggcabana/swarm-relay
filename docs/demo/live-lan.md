# Real device over pinned LAN HTTPS

Live never uses a simulator or feeder. The laptop runs Relay.Agent to report connectivity and real machine resources; it does not execute tasks. Neither script changes firewall rules or certificate trust.

The agent beats every 30 seconds by default. The live relay marks a device offline after 90 seconds without a beat, and Deck marks a live device stale after 90 seconds. Every journaled heartbeat remains one HeartbeatReceived event; relay coalescing is deferred to Option C.

## Host

Install PowerShell 7 and the pinned .NET SDK. Use the host's RFC 1918 IPv4 address and real hostname:

```powershell
pwsh ./scripts/new-relay-cert.ps1 -Address 192.168.1.10 -HostName $env:COMPUTERNAME
pwsh ./demo/run-live.ps1 -Lan 192.168.1.10
# Add -LocalAgent only if the relay host should also appear as a device.
```

The certificate helper prompts masked for the PFX password, exports ignored .certs/relay.pfx and public .certs/relay.cer, then removes its temporary CurrentUser/My store entry. It refuses existing outputs. The runner reads the PFX password from Relay__Https__CertificatePassword or a masked prompt. Listeners are loopback HTTP 5080 and HTTPS 192.168.1.10:5443. Deck's local proxy continues using loopback. Until a real agent joins, Deck shows **No devices registered yet**.

In a second host terminal, enroll the laptop using its actual hostname, the chosen worker ID and the exact devices-file path printed by the runner:

```powershell
pwsh ./scripts/enroll-device.ps1 -WorkerId attic-laptop -MachineId LAPTOP-HOSTNAME -AgentId device-agent -Capacity 1 -DevicesFile '<printed devices-file path>'
```

Enter a distinct bootstrap at the masked prompt and use that same value on the laptop. The helper writes the ignored file atomically; the running relay reloads it without a restart. Environment/command-line enrollments retain precedence. The agent requests no capabilities and never acquires work, irrespective of enrollment ceilings. Run-local enrollments disappear when the runner cleans up. For a manually launched relay, Relay:DevicesFile defaults to relay.devices.json in the content root; explicitly configure its path beside your database if that is elsewhere.

The owner adds this inbound firewall rule manually in an elevated terminal, only for the Private profile and local subnet:

```powershell
New-NetFirewallRule -DisplayName 'SwarmRelay LAN HTTPS' -Direction Inbound -Action Allow -Protocol TCP -LocalPort 5443 -Profile Private -RemoteAddress LocalSubnet
```

No script runs it. Never expose loopback HTTP 5080 or enable a Public-profile rule.

## Laptop

Install Git, PowerShell 7 and the pinned SDK. Clone the authorized repository to a short path. Copy **only** the host's public relay.cer into the laptop checkout's ignored .certs/relay.cer. Do not copy the PFX/password or import the CER into a trust store.

```powershell
git clone https://github.com/jggcabana/swarm-relay.git C:/src/swarm-relay
cd C:/src/swarm-relay
dotnet build ./src/Relay.Agent/Relay.Agent.csproj
$env:RELAY_WORKER_BOOTSTRAP_BEARER = Read-Host -MaskInput 'Bootstrap entered during enrollment'
dotnet ./src/Relay.Agent/bin/Debug/net11.0/Relay.Agent.dll https://192.168.1.10:5443 attic-laptop --relay-cert ./.certs/relay.cer
```

The agent compares the presented leaf certificate's SHA-256 hash to the copied CER in constant time. Only the exact match bypasses chain errors; SAN/name checks remain enforced and redirects are disabled. Pinned HTTPS permits RFC 1918 IPv4, single-label names, .local/.lan and loopback. LAN HTTP, public IPs and public multi-label domains are rejected. Without --relay-cert, only loopback HTTP is accepted. A missing bootstrap or interval outside 1..60 is rejected, with no credential disclosure.

Verify the actual laptop hostname and worker in Deck Fleet, plus AgentRegistered and HeartbeatReceived events with simulated:false. CPU is measured across the whole machine; RAM is used physical memory. Unsupported readings are omitted, never fabricated. No usage or task execution is reported. Turn the laptop's Wi-Fi off: after about 90 seconds without a beat Fleet should show offline. Restore Wi-Fi: the agent retries automatically, re-registering if required, and heartbeats resume. A different CER must fail TLS before registration. Changing the host address/certificate requires a new SAN/pin distribution.

Ctrl+C the laptop agent separately. Ctrl+C the host runner stops only its owned local processes and removes its unique run directory. No trust-store or system networking changes are performed by either process.
