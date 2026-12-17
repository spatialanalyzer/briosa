# Runtime boundary and lifecycle

- Status: Current
- Last reviewed: 2026-11-30

## Process and COM ownership

SpatialAnalyzer exposes its SDK through the out-of-process
`SpatialAnalyzerSDK.exe` OLE Automation/DCOM server. Briosa targets .NET 10 on
Windows x64, but the public gRPC host never activates or owns the SDK COM object.

Starting `Briosa.Server` brings up only the loopback gRPC control plane. It does
not start a worker, activate the SDK, launch SpatialAnalyzer, or call
`ConnectEx`. The public `SpatialAnalyzerSdkLifecycle` and
`SpatialAnalyzerLifecycle` services perform those transitions explicitly.

`Briosa.Server` supervises at most one `Briosa.Worker` generation at a time. The worker
owns exactly one SDK client, creates it on one dedicated STA thread, executes every
SDK call on that STA, and releases it there during graceful shutdown. The server
communicates with the worker through a private randomly named Windows named pipe
using versioned, length-prefixed, correlated control messages. COM types never
cross that pipe or enter public protobuf contracts.

The process boundary is the recovery boundary. If a synchronous SDK call hangs,
the server cannot safely cancel the COM call or reuse the worker. It terminates
that worker process tree, closes MP admission, records the incident and any
known execution disposition, and waits for an explicit generation-guarded
recovery request. Recovery creates a disconnected replacement and never replays
the interrupted command. Forced termination makes no claim that COM cleanup ran.

The worker exits if its parent server disappears. Normal server shutdown closes
admission, drains bounded in-flight control exchanges, requests a graceful worker
stop, and escalates to process-tree termination when acknowledgement or process
exit does not complete in time. Briosa never terminates a pre-existing
SpatialAnalyzer process it did not start.

The server owns a child immediately after launch, before waiting for its pipe
connection or ready message. Forced cleanup has a separate bound equal to the
worker shutdown timeout (five seconds in the production policy), including
process exit confirmation and resource disposal. If cleanup cannot finish, the
generation remains faulted with admission closed; the server retains the process
and any pending cleanup task. It does not report a successful stop or launch a
replacement while that ownership remains unresolved. An explicit stop or recovery
may retry a completed failed cleanup attempt, but never overlaps an outstanding
attempt. A late cleanup completion alone does not start a replacement or replay work.

## SDK attachment and ownership

SpatialAnalyzer must already be running before the worker calls
`ConnectEx(host, statusCode)`. The current public lifecycle contract always uses
`localhost`; caller-selected hosts and remote administration are deferred. The
public gRPC listener remains loopback-only.

`StartSpatialAnalyzerSdk` creates one disconnected worker/SDK generation and is
valid before or after SpatialAnalyzer starts. Only `ConnectToSpatialAnalyzer`
and `ReconnectToSpatialAnalyzer` call `ConnectEx`. One worker owns at most one
active SDK adapter. Concurrent lifecycle transitions are serialized and cannot
create competing adapters. Until exact `ConnectEx`
status codes receive reviewed transient classifications, a completed connection
failure is not retried speculatively. Reconnect reuses a healthy SDK generation;
recovery replaces a faulted generation without connecting it.

The worker identifies the exact `SpatialAnalyzerSDK.exe` process created during
COM activation and includes its liveness in the normal heartbeat. An unexpected
SDK engine exit faults the current generation, closes admission, and remains
observable through lifecycle state until explicit recovery. The server does not
adopt or terminate SDK processes it cannot associate uniquely with its worker.

A successful `ConnectEx` proves attachment only. Live testing showed that several
SDK clients may report successful connections while only the first eligible client
can execute an MP command and a later client may block indefinitely. Briosa
therefore keeps attachment and execution readiness separate.

## Exact-target identity

Every worker preserves three independent claims:

1. the exact SA release configured by the built target;
2. the version of the activated SDK engine/type library; and
3. the version of the connected SpatialAnalyzer application.

Configured target text is never copied into a runtime-observation field. Each
runtime claim records an optional version, evidence source, and match state.
Runtime evidence takes precedence. When runtime evidence for a claim is
unavailable, an operator may attest that claim with an explicit version and a
non-sensitive, change-controlled evidence reference. An attestation cannot mask a
runtime mismatch.

Both effective runtime claims must exactly match the built target before Briosa
admits MP execution. Once the activated-SDK claim matches, Briosa sends the
readiness probe to read the connected-SA version. The probe also runs when
connected-SA attestation is absent or names another release. Runtime evidence
takes precedence.
Missing, partial, malformed, unstable, or mismatched identity evidence fails
closed. Evidence references are configuration inputs only; they are not sent to
the worker, returned by discovery, or written to default logs.

For both targets, the worker reads matching file/product version resources
from the specific live SDK process already identified during COM activation.
It preserves vendor build padding, reports unavailable on failed or conflicting
observations, and never substitutes the installed target or registry path. This
is process-executable evidence; it does not inspect or execute an MP and makes no
claim about the connected SA application's identity. A known mismatched
activated SDK blocks lifecycle attachment before `ConnectEx` (diagnostic
`activated-sdk-version-mismatch`, guidance `CORRECT_ENVIRONMENT`) as well as
execution, and an unavailable activated-SDK claim blocks the probe on Connect
(`runtime-identity-not-ready`) and on pre-connected Start
(`worker-ready-identity-not-ready`). The local 2026 desktop validation
observed Windows activating a registered 2024 SDK, motivating this check.

For both targets, reading the connected application's version with the
readiness probe (`Make a System String` with `String Content` = `SA Version` and
no format string) is **Provisional**. The observed output format
(`SA 2026.1.0529.7 ( x64 )`, and `SA 2024.1.0508.5 ( x64 )` recorded on
2026-11-29 in
[the 2024 observation record](../../targets/2024.1.0508.5/docs/testing/evidence/sa-version-system-string-2026-11-29.md))
comes from one installation per release with no vendor statement. One licensed
mixed-release check on 2026-11-30 (Gate G2, `#482`) recognized
`2024.1.0508.5` while the activated SDK was `2026.1.0529.7` and applications
of both releases were running, so the string did not report the SDK's release
([mixed-release record](../../targets/2026.1.0529.7/docs/testing/evidence/connected-sa-version-mixed-release-2026-11-30.md)).
That is a single observation of one mixed pair, and which application the SDK
was attached to is inferred from the start order and returned release. A
licensed check of a packaged 2026 build on a matching station on 2026-12-01
(Gate G3, `#482`) verified both versions at runtime with no attestation and
reported runtime verification for both when matching attestation was also
configured
([packaged matching-station record](../../targets/2026.1.0529.7/docs/testing/evidence/connected-sa-version-packaged-match-2026-12-01.md)).
A licensed check of a packaged 2024 build on a matching station on 2026-12-02
(`#483`) gave the same two results for SA `2024.1.0508.5`
([2024 packaged matching-station record](../../targets/2024.1.0508.5/docs/testing/evidence/connected-sa-version-packaged-match-2026-12-02.md)).
The probe stays **Provisional** on both targets until the vendor confirms the
format. One read-only MP step reaches an
application whose release is not yet known, and an SA release that lacks the
`SA Version` choice fails the probe's MP step as a probe failure rather than a
mismatch. Connected-SA operator attestation can arm execution only when the
probe succeeds with MP code `2` and retrieves text in an unrecognized format.
Control Center can store explicit evidence outside the package and pass it to
future managed host launches; the host removes identity configuration from
worker environments (passing only a Boolean indicating whether a matching
connected-SA attestation is configured inside `VerifyExecution`). Evidence
references stay with the server.

## Execution-channel verification

Once the activated-SDK claim is an exact match, the
worker performs one bounded, read-only, worker-internal MP probe (`Make a System
String` with `String Content` = `SA Version` and no format string) once per SDK
attachment using the same SDK adapter and STA that will execute ordinary work,
under the existing `ReadinessProbeTimeout` bound (leaving published
`LifecycleBounds` unchanged). The probe is internal to the worker: public
operation policy (including denying `construction_operations.make_system_string`),
auditing, and duration classes do not apply to it, and the public
`GetWorkingDirectory` and `MakeSystemString` RPCs are unchanged. The worker
strictly matches the entire returned text by ordinal ASCII comparison against
`SA `, four dot-separated groups of 1 to 8 ASCII digits (keeping vendor zero
padding such as `0529`), and ` ( x64 )`, at most 128 characters. The raw text is
discarded inside the worker, never logged, and never sent over the pipe; only
the canonical four-part version is published.

Probe outcomes on both targets:

- **Terminal probe failure** (`OperatorRecoveryRequired`, existing diagnostic
  codes): SDK fault, `ExecuteStep` returning false, an MP result that is not
  retrieved or whose code is not `2` (including an SA release without the
  `SA Version` choice), or an output that is not retrieved or has the wrong
  shape.
- **Exact runtime match**: MP code `2` with a recognized version equal to the
  built target arms `ExecutionReady` (discovery reports `RUNTIME_VERIFICATION`
  and `VERIFIED_MATCH`).
- **Held-back attachment**: MP code `2` with a recognized version differing from
  the target, or unrecognized text with no matching connected-SA attestation,
  holds the attachment back. It is not a fault: the worker stays alive,
  supervised, answers heartbeats, and stops cleanly; no interaction-mode or
  ordinary MP command is sent; published state is lifecycle `Ready`, execution
  readiness `Unverified`, diagnostic `runtime-identity-not-ready`, and failure
  `IdentityRejected`. A pre-connected Start succeeds with a supervised,
  unverified worker (diagnostic `worker-ready-identity-not-ready` if the SDK
  claim prevented probing, or `runtime-identity-not-ready` if the completed
  probe held the attachment back), whereas Connect fails with
  `FAILED_PRECONDITION`, `IDENTITY_MISMATCH`, diagnostic
  `runtime-identity-not-ready`, and guidance `CORRECT_ENVIRONMENT`, and
  Reconnect on that attached generation also reports `IDENTITY_MISMATCH` with
  guidance `STOP_SDK_FIRST`. Discovery reports the observed canonical version
  with `VERIFIED_MISMATCH`, `UNAVAILABLE` for unrecognized text with no
  attestation, or the configured version with `OPERATOR_ATTESTATION`,
  `MISMATCH`, and `OPERATOR_ATTESTED_MISMATCH` for unrecognized text with a
  non-matching attestation (leaving the application's runtime version unknown).
  For a recognized mismatch, stop the SDK, run the matching SpatialAnalyzer as
  the SDK owner, and start and connect again. If event `1204`
  (`ConnectedSaVersionUnrecognized`) identifies unrecognized text, independently
  verify the running SA version; if it is the exact target, configure or correct
  the connected-SA attestation version/reference pair, restart the Briosa host
  to load it, then start the SDK and connect.
- **Unrecognized-text fallback**: MP code `2` with retrieved text that does not
  match the recognized format leaves the runtime connected-SA version
  unavailable and writes a value-free server warning (event `1204`,
  `ConnectedSaVersionUnrecognized`, recording only the worker generation and
  whether a matching attestation is configured); the worker arms
  `ExecutionReady` only when a matching connected-SA attestation is configured,
  and otherwise holds the attachment back.

Only the readiness probe supplies a connected-SA version: a worker `Ready` or
`Connect` reply that already claims one is refused (`worker-startup-failed` or
`sdk-connection-control-failed`). Connected-SA runtime evidence belongs to one
attachment: the worker clears it on SDK loss, fault, a new connection attempt,
stop, or worker replacement, and keeps it across an idempotent Start or Connect.
The server's published state also drops the connected-SA version as soon as a
worker generation starts stopping (the supervisor publishes `Stopping` before
sending Stop to the worker, so discovery no longer shows `VERIFIED_MATCH` or
`VERIFIED_MISMATCH` while the worker process is still exiting), as well as when
the generation is retired, quarantined, left with incomplete cleanup, or
stopped. Discovery then shows `UNAVAILABLE` (or a configured attestation, if
any), while earlier history snapshots keep the version they observed. A second
verification on the same attachment sends no second probe. Both targets use
private worker protocol version `29`. This version carries the typed
object and item getter and the explicit permission for an `Any` result.
Version `28` added separate reasons for reference-list getter refusal
and decode failure. Both verification-request fields are
required. The channel rejects a verification payload, command, or execution
response on an unrelated message kind. A host and worker on different versions
fail at `Ready`.

Execution verification belongs to one worker generation. Only a successful probe
creates `ExecutionReady`; worker replacement loses that evidence. A probe timeout,
worker loss, or ambiguous ownership quarantines the target and requires explicit
operator recovery rather than repeatedly launching clients against an uncertain
SDK owner.

Caller cancellation or a gRPC deadline neither rolls back nor interrupts a
lifecycle exchange that the supervisor has accepted. Start, Connect, Reconnect,
and Recover each pass one atomic acceptance point after their generation and
state checks and before their first transition. Exactly one of the caller's
cancellation and the acceptance wins:

- **Before acceptance**, including while the request still waits for the
  supervisor's internal gates, cancellation withdraws the request.
  Nothing is launched, sent, or changed. The caller receives diagnostic
  `sdk-lifecycle-request-withdrawn` and recovery guidance `NONE`.
- **After acceptance**, the exchange no longer observes the caller's token. Worker
  launch, COM activation, and the Ready message finish under
  `Briosa:Worker:StartupTimeout`; `ConnectEx` under the same startup bound; the
  readiness probe, with the configured interaction mode step, under one
  `Briosa:Worker:ReadinessProbeTimeout` bound; and recovery cleanup under the
  shutdown bound. After a successful probe, Connect confirms
  that the application generation it observed before `ConnectEx` is still
  current, again under the startup bound, and publishes that association in the
  same state change that reports readiness. MP admission therefore opens only
  after the association, and admitted MP work can never delay it. Only an
  observation that the same generation is still `RUNNING` confirms it; an
  exited application, or one whose latest observation is unconfirmed (see
  [application observation](#spatialanalyzer-application-ownership)), does not.
  If the application generation changed or cannot be confirmed in time, the
  generation becomes ready without an application generation and with diagnostic
  `worker-execution-ready-application-unconfirmed`. Heartbeats cannot run while
  the lookup holds the supervisor, so Connect then applies the heartbeat's checks
  itself: an exited worker, or a heartbeat that fell due during the lookup and
  fails, retires the generation with the heartbeat's diagnostic (for example
  `worker-exited`), and Connect fails instead of reporting readiness. A caller
  that stops waiting receives diagnostic
  `sdk-lifecycle-caller-stopped-waiting`, the state at that moment, and recovery
  guidance `REFRESH_STATE`. The exchange holds the lifecycle transition until it
  finishes, so a concurrent lifecycle request gets
  `sdk-lifecycle-transition-in-progress`. It then records its terminal state and
  incident evidence exactly as it would for a caller that waited. The caller
  refreshes state through `GetSpatialAnalyzerSdkState`, discovery, or a later
  lifecycle RPC.

Caller cancellation therefore never terminates a starting worker, retires a
connecting generation, or quarantines a target during the readiness probe. Only
an exchange's own bound, its result, or worker loss can do that. Such outcomes are
the same as for a caller that waited: a timed-out `ConnectEx` faults the
generation, and a timed-out or ambiguous probe requires operator recovery. Stop
keeps its caller waiting for an accepted teardown, which its shutdown bound
limits; cancellation before Stop is accepted withdraws it the same way. Server
shutdown waits for an accepted exchange to reach its own outcome before stopping
the generation (see [server shutdown](#server-shutdown)).

The withdrawn and the stopped-waiting details both report the caller's
interruption as MP calls do (see
[execution outcomes](execution-outcomes-and-recovery.md#cancellation-watchdogs-and-replacement)).
A caller that cancelled receives `CANCELLED` with failure kind `CALLER_CANCELLED`.
A caller whose gRPC deadline had passed receives `DEADLINE_EXCEEDED` with
`CALLER_DEADLINE_EXCEEDED`. A cancellation token does not say why it was
cancelled, so the gRPC service compares the call's deadline with the current
time, by the same rule as for MP calls. An in-process caller such as Control
Center has no gRPC deadline and receives `CALLER_CANCELLED`. The diagnostic code
still says whether the request was withdrawn, which changed nothing, or
continues detached, which calls for a state refresh.

gRPC does not deliver a response to a caller that cancelled or exceeded its
deadline, so remote callers observe only the transport status. The typed
lifecycle detail and its audit record (`LifecycleRejected`, with the same gRPC
status) serve in-process callers and operators.

Public readiness requires all of the following:

- a live public host and control-ready worker;
- an attached SDK client;
- exact-match activated-SDK and connected-SA identities;
- `ExecutionReady` for the current worker generation; and
- open command admission under runtime policy.

Public liveness remains independent of worker and SpatialAnalyzer state.

## SpatialAnalyzer application ownership

The application lifecycle is independent from the server and SDK lifecycles.
`LaunchSpatialAnalyzer` resolves the exact-target executable through trusted
server configuration and accepts only the reviewed job, quick-start instrument,
and minimized launch inputs. The server retains the launched process ID and
creation time as an opaque application generation; public state never exposes
the operating-system identity.

A launch follows the same acceptance rule as the SDK exchanges. It is accepted
after its state, SDK, input, and installation checks, immediately before the
server starts the process. Cancellation before acceptance withdraws it: nothing
starts, and the caller receives diagnostic
`application-lifecycle-request-withdrawn` and recovery guidance `NONE`. After
acceptance the server waits for the application's main window under
`Briosa:SpatialAnalyzer:ApplicationStartupTimeout` whether or not the caller is
still waiting. A caller that stops waiting receives diagnostic
`application-lifecycle-caller-stopped-waiting`, the state at that moment, and
recovery guidance `REFRESH_STATE`. The launch holds the application lifecycle
until it ends, so a concurrent launch or close gets
`application-lifecycle-transition-in-progress`, and an application-state request
waits for it. When the window appears, the launch records `RUNNING`. If the bound
expires first, the launched process keeps running and stays `STARTING` until a
later observation sees its window or its exit; the server does not close it. As
for the SDK lifecycle, both details carry `CANCELLED` with `CALLER_CANCELLED`, or
`DEADLINE_EXCEEDED` with `CALLER_DEADLINE_EXCEEDED` when the caller's gRPC
deadline had passed.

An exact-target application observed by executable path but not launched by the
current server is `External`. Multiple eligible applications are `Ambiguous`.
Neither state grants close authority. `CloseOwnedSpatialAnalyzer` requires an
exact current generation, server-launched ownership, and a stopped SDK. It asks
the retained process to close normally and does not escalate to machine-wide or
uncertain process termination. Server shutdown stops its SDK generation but
does not close SpatialAnalyzer.

The server observes applications it did not launch on each application-state
request and twice during each Connect. It lists running processes and their
image names from one system snapshot and opens only processes with the
configured executable's image name (`Spatial Analyzer64`, compared without
regard to case) to confirm their exact executable path and start time. The cost
therefore follows the number of SpatialAnalyzer processes, not the number of
processes on the machine. A candidate that cannot be read is not selected.

A scan can miss a running application whose details it could not read, so one
missed scan does not end an external application's generation. The server
checks the selected process directly by process ID, image name, and start time,
without reading its modules:

- **Same process still running.** The miss is ignored. State, generation, and
  diagnostic stay as they were.
- **Exit confirmed.** The process ID is unused, belongs to another program or to
  a process with another start time, or the process has exited. The exit is
  reported at once: `EXITED` with the same generation, or a new generation for
  the one other eligible application found (a restart).
- **Check failed too.** The application stays `RUNNING` with the same generation
  and diagnostic `external-spatial-analyzer-unconfirmed`. Seeing the process
  again restores `external-spatial-analyzer-running`. The third consecutive
  unconfirmed observation treats the application as gone. If another eligible
  application is running meanwhile, the state is `AMBIGUOUS`, because a restart
  cannot be told apart from a second instance.

Application observation never opens or closes MP admission. Readiness rests on
the worker generation's own identity and probe evidence, and an unconfirmed
observation cannot confirm a Connect's application association.

## Server shutdown

A graceful server stop, such as Ctrl+C or Control Center's **Stop server**, lets
accepted lifecycle work reach its own outcome and then stops the worker. The
server sets the host's shutdown bound (`HostOptions.ShutdownTimeout`) from the
configured lifecycle bounds, so that this wait completes. A Connect can wait
behind an accepted launch, so the bound is the sum of:

1. the application startup bound, `Briosa:SpatialAnalyzer:ApplicationStartupTimeout`;
2. the longest accepted SDK exchange, counted to its typed failure:
   - Connect: `ConnectEx` and the application association under
     `Briosa:Worker:StartupTimeout` each, the readiness probe under
     `Briosa:Worker:ReadinessProbeTimeout`, the liveness check under the heartbeat
     timeout, and forced worker cleanup under the worker shutdown timeout;
   - Recover: the heartbeat drain and faulted-worker cleanup, then a replacement
     start that can include the readiness probe and its cleanup;
   - Start: the startup bound, plus the readiness probe and cleanup when the
     worker reports an attached SDK;
3. the worker stop: heartbeat drain, stop exchange, and forced cleanup.

The heartbeat timeout and worker shutdown timeout are fixed at 5 seconds each.
At the default settings Connect is the longest exchange (60 seconds), and the
bound is 30 + 60 + 15 = 105 seconds. A longer host shutdown timeout configured
for the host itself is kept. The bound limits only how long a stop may wait: a
server with nothing in flight stops as quickly as before.

From Server 0.10.1, `GetServerInfo` publishes this bound and the per-request
allowances it is built from as `lifecycle_bounds`, in milliseconds, computed
from the same policy and options the server enforces. The host bound is
published as finite only when the host can arm it, as unbounded only for an
infinite host timeout, and is otherwise absent; each target's
`docs/operations/health-and-discovery.md` describes the fields.

An MP command still in flight is not part of the bound. The worker stop waits
for it under its execution budget, which can be hours for an interactive
command. A command that outlasts the bound ends the host's graceful stop early:
the host reports a shutdown failure, still waits for the command and stops the
worker, and the server process then exits with an error.

## Observability boundary

Lifecycle and readiness diagnostics may include curated states, worker generation,
restart counts, timings, MP status codes, evidence source, match state, and stable
diagnostic codes. They exclude target hostnames, process identifiers, executable
paths, raw exceptions, license details, identity references, MP arguments, and
returned SpatialAnalyzer values (including raw readiness-probe text; discovery
publishes only a canonical four-part version when recognized).

Exact SA 2026.1.0529.7 observations and operating procedures are recorded in the
[target documentation](../../targets/2026.1.0529.7/docs/operations/health-and-discovery.md).
