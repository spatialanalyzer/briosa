# Briosa threat model

## Scope and security posture

This threat model covers the public gRPC host, development-only gRPC reflection, disposable SDK worker, SpatialAnalyzer SDK connection, handwritten read-only and state-mutating operations, packaging, and operator configuration for exact target SA 2024.1.0508.5.

The currently supported deployment is one trusted user on one Windows machine. Briosa accepts cleartext HTTP/2 only on an IP loopback address. It provides no client authentication or per-caller authorization. LAN, Internet, reverse-proxy, SSH-tunnel, port-forward, shared-host, container-host-bridge, and other remotely reachable deployments are unsupported.

Loopback is a reachability boundary, not an identity boundary. Any local process able to connect to the selected port can call the public API. Operators must not run Briosa in a session or machine where other local users or untrusted processes need to be treated as hostile.

## Security objectives

- Prevent network callers outside the local machine from reaching an unauthenticated MP endpoint.
- Prevent endpoint configuration drift from silently widening the listener.
- Preserve the integrity of exact-target request shapes and the serialized SDK execution sequence.
- Treat command inputs and returned values as protected data.
- Keep geometry, paths, object identifiers, measurements, credentials, license information, and proprietary data out of default logs and diagnostics.
- Bound SDK hangs and crashes without claiming that client cancellation cancels synchronous COM work.
- Make unsupported deployment assumptions explicit instead of silently accepting them.

## Protected assets

| Asset | Security concern |
| --- | --- |
| SpatialAnalyzer session and license | Unauthorized use, state change, disruption, or license exhaustion |
| MP execution authority | Invocation of unsafe, destructive, file, network, or administrative operations |
| Returned results | Exfiltration of paths, geometry, identifiers, measurements, statistics, tolerances, and proprietary result data |
| Request inputs | Disclosure or tampering involving geometry, paths, credentials, object names, or production parameters |
| Local files and network resources reachable by SA | Read, write, overwrite, delete, import, export, or network-side effects initiated through MPs |
| Process availability | Request flooding, worker hangs, SDK port ownership loss, SA instability, or repeated restarts |
| Compatibility identity | Executing a request against the wrong exact SA release or command shape |
| Logs, diagnostics, and crash artifacts | Secondary disclosure of protected inputs, outputs, host details, or license information |
| Build and release artifacts | Substitution, configuration drift, or inclusion of unauthorized vendor binaries |

## Actors

| Actor | Trust level and capability |
| --- | --- |
| Authorized local operator | Controls installation, configuration, SA startup, package selection, and process recovery |
| Authorized local client | Uses a generated client and is permitted to invoke the curated API |
| Local agent with the SDK lifecycle grant | Can change SDK readiness and generation for every program using the station |
| Local agent with the application lifecycle grant | Can start the configured application or ask the server to close one it launched |
| Untrusted local process or user | Can attempt to connect to loopback, flood requests, inspect same-user data, or alter user-writable configuration |
| LAN or Internet attacker | Can scan or connect only if an operator, proxy, tunnel, firewall rule, or binding error exposes the endpoint |
| Malicious or defective client | Can send malformed, oversized, concurrent, repeated, cancelled, or deadline-constrained requests |
| Briosa host and worker | Trusted project code with different process and failure boundaries |
| SpatialAnalyzer and its SDK | Separately installed proprietary dependency with license, process, and transport behavior outside Briosa's implementation control |
| Maintainer or build system | Can change source, generated contracts, dependencies, workflows, and release artifacts |

## Trust boundaries and data flow

1. **Client to public host:** cleartext HTTP/2 over an IPv4 or IPv6 loopback socket. Requests and successful returned values cross this boundary. There is no authentication.
2. **Public host to worker:** private local named-pipe control channel. The host supervises one disposable worker and sends Briosa-owned command contracts rather than public protobuf or COM types.
3. **Worker to SDK/SA:** one worker-owned COM/OLE Automation client on a dedicated STA. The complete MP sequence and result retrieval are serialized.
4. **SA to machine and external resources:** SpatialAnalyzer may access local files, network paths, devices, license services, and other resources according to the selected MP and the operator account.
5. **Build and operator boundary:** trusted source and configuration become a package executed under the operator's Windows identity. Package checksums and provenance identify the artifact but do not authenticate a runtime caller.
6. **Diagnostics boundary:** logs, gRPC statuses, health, discovery, and crash artifacts can leave the process. They must remain value-free by default.

The successful result path reverses the first four boundaries: SA produces MP results, the SDK getter returns them to the worker, the host maps them to the exact-target protobuf result, and the generated client receives them. Output data requires the same confidentiality treatment as input data.

## Deployment scenarios

| Scenario | Current status | Rationale |
| --- | --- | --- |
| Dedicated or single-user Windows machine, loopback client | Supported | Matches the enforced listener and local trust assumption |
| Multiple trusted applications under the same operator account | Conditionally supported | Every local process can call the endpoint; clients still share one serialized SDK connection |
| Shared workstation with mutually untrusted local users or processes | Unsupported | Loopback provides no caller identity or authorization |
| Direct LAN binding, wildcard binding, or public IP binding | Rejected at startup | No TLS, authentication, authorization, or network abuse controls exist |
| Reverse proxy, port proxy, SSH tunnel, VPN publication, or container port forwarding | Unsupported | These mechanisms can turn loopback cleartext into a remote unauthenticated endpoint |
| Public host local but SDK target set to a remote SA host | Unresolved | Separate outbound SDK transport, firewall, licensing, and integrity questions are tracked by issue #23 |

## Threat register

| ID | Threat or abuse case | Impact | Current mitigation | Residual risk or follow-up |
| --- | --- | --- | --- | --- |
| T01 | Wildcard or non-loopback listener exposes MP execution | Remote command execution and output theft | Programmatic Kestrel listener accepts only `IPAddress.IsLoopback`; generic URL and endpoint settings are rejected | A tunnel or proxy created outside Briosa can still expose loopback |
| T02 | Remote caller impersonates an authorized client | Unauthorized MP use | Remote reachability is unsupported and rejected | No local caller identity; remote support requires authentication |
| T03 | Network request or result is observed or modified | Input tampering and proprietary result disclosure | Traffic is confined to loopback | Cleartext remains visible to sufficiently privileged local software; remote support requires TLS |
| T04 | Local untrusted process calls discovery or MP methods | Capability discovery, path/result exfiltration, command abuse | Documented single-user/trusted-process deployment on a loopback-only listener; the handwritten operation registry bounds the exposed surface. The shipped `standard` admission profile admits document automation, including state-mutating, file-writing, and destructive model operations. It excludes device, external IO, code execution, file deletion, interactive, and exclusive-workflow operations; operators narrow or widen it with `Profile`, `Flags`, and `Overrides`. Discovery reports the resolved profile, a value-free policy fingerprint, and each operation's reviewed classification; with `include_denied` it names the precedence step behind each denial, never a configured value | Any local process that can reach the port can invoke every admitted operation. Runtime policy is not caller authorization; authenticated identity is required for hostile local multi-user scenarios |
| T05 | A successful result leaks through logs or diagnostics | Disclosure of paths, geometry, identifiers, or measurements | Audit logger APIs accept metadata only; redaction tests include sensitive results with verbose logging enabled | Client, collector, and third-party middleware logging remain operator responsibilities |
| T06 | Malicious client floods or overlaps requests | SA starvation, queue pressure, timeouts, or denial of service | One serialized worker execution path, deadlines, watchdog replacement, process isolation | Admission limits, quotas, identities, and per-actor rate policy are unresolved |
| T07 | SDK call hangs or worker crashes | Availability loss and stale SDK ownership | Disposable worker, bounded watchdog, host survival, explicit readiness | Terminating a worker may leave SDK state requiring operator recovery |
| T08 | Dangerous MP is exposed or arguments are reinterpreted across SA releases | File/network side effects, production changes, or semantic misuse | Exact-release bindings, reviewed handwritten operation descriptors, a reviewed per-operation classification table (risk flags and isolation class) with fail-closed denial of missing rows, unknown effect, unspecified or unknown replay safety, an `unknown` risk flag, or an unknown or unsupported execution scope, exclusive workflows denied under every setting, and pre-worker binding checks. The shipped `standard` profile excludes device, external IO, code execution, file deletion, and interactive operations | State-mutating, destructive, and file-writing operations are admitted by default. Classification review quality and operator policy remain trusted; profiles, flags, and overrides decide per operation, not per argument |
| T09 | Returned result is treated as less sensitive than input | Proprietary-data exfiltration | Threat model and diagnostics rules classify both directions as protected | Client applications remain responsible for their own storage and logging |
| T10 | Operator uses the wrong SA release | Semantically incorrect execution | Exact package coordinates, the configured target reported by discovery, runtime identity gate (activated-SDK match by process-version evidence or, if unavailable, by SDK attestation before the probe; then the bounded read-only `Make a System String` (`SA Version`) readiness probe reading the connected SA version and taking precedence over any attestation), fail-closed unsupported service | One read-only MP step (`Make a System String` with `SA Version`) now reaches an application whose release is not yet known; mixed-version attribution when SDK and application differ rests on one licensed observation of one mixed pair using the 2026 probe and has no vendor statement. The 2024 readiness probe passed one local licensed matching-station check on 2026-12-02 and stays **Provisional** without a vendor statement ([SA 2024 validation record](../development/sa2024-compatibility.md)); an SA release without the `SA Version` choice fails as a probe failure rather than a mismatch; the independent SDK attestation remains an operational dependency when the SDK process version is unavailable, and the separate connected-SA attestation can authorize execution only when a successful probe retrieves unrecognized text |
| T11 | Generic ASP.NET configuration silently overrides the listener | Accidental network exposure | `--urls`, `ASPNETCORE_URLS`, HTTP/HTTPS port keys, and `Kestrel:Endpoints` are rejected; protocols are set in code | Hosting behind IIS or another process is unsupported and must not override the boundary |
| T12 | Remote SDK connection crosses an unknown transport boundary | SDK tampering, eavesdropping, firewall exposure, or licensing violation | Local SDK target remains the default | Issue #23 must resolve ports, transport security, firewall, and licensing before support claims |
| T13 | Build or package is substituted | Execution of malicious server/worker code | Reproducible package, SHA-256 files, source revision, provenance, protected release workflow | Operators must acquire artifacts through a trusted channel and verify checksums |
| T14 | Licensed CI runner executes untrusted code | License and machine compromise | Selected-workflow organization runner group, protected environment, trusted-main payload, no checkout on licensed runner | Hardware and license provisioning remain open in issue #20 |
| T15 | Reflection reveals schemas for operations that policy does not admit | Local capability reconnaissance or mistaken authorization assumptions | Reflection requires a Debug build and `Development`; Release packages exclude its runtime; operation policy, identity, readiness, validation, worker isolation, and audit controls remain unchanged | Any trusted local process can inspect shipped protocol artifacts; reflection is discovery, not authorization |
| T16 | Agent with `sdk-lifecycle` changes a station another program uses | Lost MP readiness, worker replacement, or a different SpatialAnalyzer attachment | Explicit CLI/MCP grant, expected SDK generation, state checks for known target ambiguity and operator action, and one submission per request | The rules bind `Briosa.Cli.exe` only. An agent with shell access or another local client can use the public lifecycle RPCs directly. A generation does not identify a server run. |
| T17 | Agent with `application-lifecycle` launches or closes SpatialAnalyzer on a shared station | A desktop process opens under the server account or a normal close interrupts another program's work | Explicit CLI/MCP grant, configured executable, server-owned process and stopped SDK check for Close, exact application generation, one submission per request | Observations can become stale within an application generation. Close takes no expected state revision. The server can miss inaccessible processes and skips scanning while it owns a process. The grant binds `Briosa.Cli.exe` only. Set aside a station for unattended launch and attachment. |

The lifecycle read works with Server 0.10.0 or later for SpatialAnalyzer
`2024.1.0508.5`. SDK and application lifecycle changes require Server 0.10.2
or later for the same target. See the [SDK lifecycle grant](../operations/briosa-mcp.md#sdk-lifecycle-grant)
and [application lifecycle grant](../operations/briosa-mcp.md#application-lifecycle-grant).

## Enforced endpoint configuration

The only endpoint settings are:

```text
Briosa:Endpoint:Address
Briosa:Endpoint:Port
```

The address must be an IPv4 or IPv6 loopback IP literal. Hostnames are rejected to avoid DNS and wildcard interpretation. The port must be an integer from 1 through 65535. The packaged defaults are `127.0.0.1` and `50051`.

The server rejects `urls`, `ASPNETCORE_URLS`, `HTTP_PORTS`, `HTTPS_PORTS`, and configured `Kestrel:Endpoints`. Kestrel is bound in code to one HTTP/2 endpoint. There is deliberately no `AllowInsecureRemoteAccess` escape hatch.

## Requirements before remote access can be designed

Remote access requires a new reviewed decision and implementation covering at least:

- TLS with certificate issuance, trust, rotation, revocation, and minimum protocol policy;
- authenticated caller identity suitable for services and human operators;
- operation-level authorization and command-risk policy;
- deny-by-default exposure, network segmentation, and firewall rules;
- request size, concurrency, queue, deadline, and rate controls;
- replay and credential-theft considerations;
- structured audit events, correlation, redaction, and retention;
- reverse-proxy identity and forwarded-header trust if a proxy is supported;
- returned-data confidentiality and client-side handling expectations;
- security tests for unauthorized, malformed, oversized, replayed, cancelled, and abusive requests; and
- an updated threat model for the chosen LAN or remote topology.

Changing only the listener address, adding a firewall exception, or placing an unauthenticated proxy in front of Briosa is not remote-access enablement.

## Assumptions and unresolved policy

- The Windows account running Briosa and SA is trusted and should not be an administrator unless SA independently requires it.
- Other local processes in that account are trusted by the current deployment model; loopback does not distinguish them.
- Windows firewall and network policy do not publish or proxy the loopback endpoint.
- The host and worker named-pipe access controls require continued review as service-account and multi-user deployment evolves.
- Remote SDK transport and licensing remain issue #23.
- Runtime command policy and value-free audit events are implemented. Caller identity, per-actor authorization, centralized retention policy, and admission control remain future remote-access requirements.
- Exact supported SA releases and connected-version verification remain separately governed decisions.

## Verification

- Unit tests cover default IPv4 loopback, explicit IPv6 loopback, port validation, non-loopback rejection, hostname rejection, generic URL keys, and Kestrel endpoint rejection.
- Package tests prove the default listener starts on loopback and a packaged server given `0.0.0.0` exits instead of listening.
- Portable generated-client scenarios cross the real packaged loopback HTTP/2 endpoint.
- Debug process tests prove reflection describes mapped services only in `Development`; Release package tests reject the reflection assemblies and dependency entries.
- Policy and audit tests cover fail-closed configuration, deny precedence, pre-worker rejection, discovery filtering, typed errors, correlation, outcome metadata, and sensitive-value redaction at verbose log levels.
- Ordinary CI requires no SA installation or license.
