# Security and observability

- Status: Current for local single-tenant use; remote deployment remains unresolved
- Last reviewed: 2026-11-30

## Supported deployment boundary

Briosa currently exposes an unauthenticated cleartext HTTP/2 gRPC endpoint to
trusted local processes only. `Briosa:Endpoint:Address` must be an IPv4 or IPv6
loopback IP literal, and the port must be from 1 through 65535. The default is
`127.0.0.1:50051`.

Kestrel is configured in code for HTTP/2. Generic ASP.NET Core URL, port, and
Kestrel endpoint settings are rejected so a routine override cannot silently widen
the listener. Hostnames, wildcards, any-address, LAN, public, reverse-proxy,
tunnel, and other remotely reachable topologies are unsupported.

Loopback is not authentication. It does not isolate processes running as the same
user or on the same machine. Remote support requires a separate accepted design
for TLS, authenticated caller identity, authorization, abuse controls, topology,
and audit policy; there is no insecure remote opt-in.

## Runtime operation policy

The compiled handwritten source is the immutable upper bound of operations a
target can express. Runtime policy may reduce that set but cannot enable an RPC
absent from the protobuf contract, implementation, and `SpatialAnalyzerApi`
registry.

Admission comes from each target's reviewed classification table
(`Security/OperationClassification.cs`). It holds one row per registered
operation with risk flags, duration class, validation status, and isolation
class. The operator selects `Briosa:Security:Operations:Profile` (`read-only`,
`standard`, `device`, or `full`). It can be adjusted with
`Flags:<risk_flag>` and `Overrides:<service>:<operation>` set to `allow` or
`deny`. The packaged default is `standard`: document automation including file
reads, file writes, and destructive model edits. It excludes device, external
IO, code execution, file deletion, and interactive operations.

The first matching rule decides:

1. unregistered or binding mismatch;
2. unreviewed metadata;
3. `ExclusiveWorkflow`, which nothing can override (invariant 13);
4. per-operation deny;
5. per-operation allow;
6. flag deny;
7. the profile; and
8. only when the steps above admit, a caller restriction the call carries.

Step 8 is the per-call `briosa-caller-restriction` request header (Server
0.10.2 and later). A caller names an admission profile and risk flags to deny,
and the server checks them on the same effective risks and effect as steps 4
to 7, with no help from the operator's `allow` flags or overrides. It can only
turn an admission into a denial, so it never widens the operator's policy or
admits an exclusive workflow. A malformed header fails the call closed before
dispatch. Lifecycle and discovery RPCs ignore it. A caller must check for
compatibility revision 2 or later before relying on it, because earlier
servers ignore the header. See the
[policy guide](../../targets/2026.1.0529.7/docs/operations/command-policy-and-auditing.md#caller-restriction).

`interactive_ui` is in no profile and needs an explicit opt-in. Each request
is also read against a reviewed table of caller options before mapping or
dispatch: an option that opens operator UI makes the request `interactive_ui`
with the `interactive` duration class, and an option that lets the call return
while device work keeps running makes it an exclusive workflow. An unreadable
request fails closed. A missing
`Profile`, the retired `Allow`/`Deny` arrays, and unknown names or values fail
startup. Policy is fixed for the process lifetime. Discovery reports only the
admitted subset. Validation status never affects admission. On
`targets/2026.1.0529.7`, the worker-internal readiness probe (`Make a System
String` with `SA Version`) bypasses public operation policy, auditing, and
duration classes, so denying `construction_operations.make_system_string` does
not affect it. See the
[migration note](../development/admission-profile-migration.md).

Each operation descriptor explicitly records:

- operation ID and exact MP step;
- read/mutation effect;
- execution scope;
- replay safety; and
- any risk flags.

The classification row, not the descriptor, supplies the reviewed risk flags
and isolation class. Descriptor risk flags remain author declarations recorded
in audit events, and an `unknown` descriptor flag still fails closed. A missing
classification row, unknown effect, unspecified or unknown replay safety, or
unreviewed scope fails closed. An `ExclusiveWorkflow` row becomes the operation's effective
execution scope. Policy denial occurs before worker
enqueue or SDK execution and returns a typed value-free `PermissionDenied` outcome
with `NotStarted` disposition.

Command policy is deployment policy, not caller authorization. The initial server
is single-tenant and suitable only for mutually trusting local callers. A caller
restriction is a caller limiting itself, not authentication: any local caller
can omit it.

## Audit and diagnostic data

One correlation identifier follows a request through host audit events, the policy
decision, worker-control messages, and the worker outcome. Stable events may record
actor category, endpoint, operation ID, effect, risk flags, execution scope,
worker generation, queue/SDK timing, MP outcome, output-retrieval outcome, raw MP
result code, gRPC status, and curated diagnostic code.

Audit APIs do not accept raw request arguments or returned values. Default logs,
debug logs, traces, status messages, discovery, and error metadata exclude:

- geometry, measurements, identifiers, and proprietary operation data;
- paths, credentials, license material, and evidence references;
- target hostnames, peer details, process identifiers, and executable paths; and
- raw SDK exceptions or arbitrary vendor text (including the raw text returned
  by the `targets/2026.1.0529.7` readiness probe, which is discarded inside the
  worker while only a canonical four-part version is published and an
  unrecognized string logs value-free warning event `1204`,
  `ConnectedSaVersionUnrecognized`).

Operators own log sink access, collection, and retention. Retention should be no
longer than operational or compliance requirements demand.

The current exact-target host provides bounded asynchronous JSONL files and a
nonblocking console sink, plus cached-state metrics and optional host-side OTLP
tracing. The supervisor records eventual execution resolution independently of
caller completion. File delivery is best effort; it is not a durable audit ledger.
Provider failure never changes execution disposition or replay guidance. See the
[server observability guide](../../targets/2026.1.0529.7/docs/operations/server-observability.md)
for defaults, retention, metadata boundaries, and opt-in export.

## Protected licensed validation

Real-SA validation executes repository-produced code on a Windows machine with a
separately licensed desktop application. It must never expose that machine to
untrusted pull-request code.

The protected design uses these controls together:

- a dedicated Windows x64 machine or isolated VM with no personal data or
  unrelated credentials;
- a restricted organization runner group limited to this repository and the exact
  trusted licensed workflow on `main`;
- an exact-target runner label and protected GitHub environment with explicit
  maintainer approval;
- manual dispatch from reviewed `main`, never pull-request or caller-supplied code;
- package and smoke-client construction on a GitHub-hosted runner;
- a short-lived hashed payload downloaded by the licensed runner without checking
  out the repository;
- serialization without canceling an in-flight licensed run; and
- preflight/postflight enforcement of one exact SA instance and no residual
  Briosa or standalone SDK clients.

The workflow never installs, starts, updates, licenses, or terminates
SpatialAnalyzer. It leaves the pre-existing SA process untouched and deletes its
temporary Briosa payload. A failed postflight quarantines the runner until an
operator restores a clean SA/SDK state.

Provisioning the dedicated runner, environment, licensing arrangement, and vendor
guidance remains an explicit administrative decision. Local licensed development
evidence is useful but is not protected-runner or release evidence.

See the target [endpoint security](../../targets/2026.1.0529.7/docs/operations/endpoint-security.md),
[licensed runner](../../targets/2026.1.0529.7/docs/operations/licensed-sa-runner.md),
and [threat model](../../targets/2026.1.0529.7/docs/security/threat-model.md) for
operating details.
