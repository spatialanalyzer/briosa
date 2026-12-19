# First-party client behavioral contract

- Status: Current v1 design contract; client implementations may still be pre-conformance
- Last reviewed: 2026-12-12

## Purpose and authority

This document defines the language-neutral behavior shared by the first-party
Briosa clients for .NET, Python, and JavaScript/TypeScript. It is the central
contract for behavior that must remain equivalent across those libraries without
forcing them to expose identical syntax or type systems.

The public protobuf contract, handwritten server implementation, runtime
capability registration, and exact target remain authoritative for MP command
semantics. The target-qualified protocol artifact is the transport input consumed
by each client repository. This document defines how first-party idiomatic clients
present and preserve those semantics; it does not add commands, defaults, fields,
capabilities, or compatibility claims.

Each client repository owns its language-specific public API contract. The
reviewed language decisions are currently recorded in the
[.NET contract pull request](https://github.com/spatialanalyzer/briosa-dotnet/pull/4),
[Python review](https://github.com/orgs/spatialanalyzer/discussions/6#discussioncomment-17926452),
and
[JavaScript/TypeScript
review](https://github.com/orgs/spatialanalyzer/discussions/6#discussioncomment-17926469).
Their client-repository contracts must link back here when published.

The in-development compatibility-major-2 migration is documented in
[runtime redesign migration](../development/runtime-redesign-migration.md).
Clients adopting that major must preserve the overload failure kind and use the
corrected instrument-ID request fields for the three affected robot operations.
They must reject incompatible installed server majors before SDK admission.

Those contracts may choose idiomatic names, types, and resource-management
features, but they must not weaken or contradict the shared behavior below.
[Discussion #6](https://github.com/orgs/spatialanalyzer/discussions/6) records the
cross-language review that established this boundary.

## Contract layers

### Installed server discovery

Contract-aware first-party clients use the deterministic, exact-target selection in
[installation selection and compatibility](installation-selection-and-compatibility.md).
They discover registered and committed installations, choose a compatible stable
build within application constraints, and freeze that choice for the session.
Discovery never downloads a package or replaces runtime identity/readiness checks.
The [installed-store contract](installed-package-store.md#client-server-discovery)
also records the older exact-pinned client behavior for migration.

An executable path pin always has `portable` scope, even inside a store.
Apply `allowed_scopes` to it. If that excludes `portable`, explain that a
path requires `portable` and that callers can pin a store installation by ID.
Only elevated automatic machine-store discovery on Windows guarantees the
protection check. Neither non-elevated discovery nor a path pin provides it.

Report `server-installation-unprotected` for each path excluded by that check.
When the check alone excludes every candidate, use the same code for startup.
Keep `server-distribution-not-found` for an empty search and
`server-installation-invalid` for a damaged installation.

### Server logging startup controls

First-party StartOptions expose optional typed server logging overrides: global
minimum level, category minimum levels, console/file enablement, absolute log
directory, maximum file size in MiB, retained file count, maximum age in days,
and total directory size in MiB. Omitted fields preserve server configuration;
default client launches use the same logging defaults as a manual server launch.

Levels are Trace, Debug, Information, Warning, Error, Critical, and None. Category
keys contain 1–256 ASCII letters, digits, underscores or periods. The client
validates bounds and path qualification before spawning; the server validates
the effective configuration again. Bounds are 1–1024 MiB per file, 1–1000 files,
1–365 days and at most 10240 MiB total, with total at least the maximum file size.
These controls become standard Logging:LogLevel and Briosa:Logging startup
configuration through an argument list, never a shell command. Clients do not
parse records, select arbitrary providers, or change running-server logging.

Higher verbosity never unlocks payloads, SDK exceptions, or sensitive values.
The SpatialAnalyzer MP Set Logging State is independent of server logging.
The [target guide](../../targets/2026.1.0529.7/docs/operations/server-observability.md)
owns the server's defaults, metrics, and delivery semantics.

Validate the total against the per-file limit locally when both are supplied.
For a single override, the server checks the resulting configuration. A client
must not reject a valid override by assuming stock values for omitted settings.

### Owned server startup failures

If the owned process exits before answering discovery, use its exit status.
Keep configuration values, paths, ports and stderr out of the diagnostic.

| Exit status | Meaning | Startup diagnostic |
| --- | --- | --- |
| 2 | Invalid configuration | `server-configuration-invalid` |
| 3 | Endpoint or port bind failure | `server-endpoint-bind-failed` |
| Other or unavailable | Other early exit | `server-process-exited` |

Test these outcomes with a controlled child process or a server implementing
[the exit conventions](https://github.com/spatialanalyzer/briosa/issues/564).
Server 0.13.0 uses 2 for invalid logging or telemetry settings and has no
dedicated exit status for an occupied port. Server 0.13.1 reports both
statuses. Check a lone file-size override against a real, inert server with
both a conflicting and a compatible inherited total limit.

### Behavioral layers

Briosa client design has three distinct layers:

1. The server and protocol own MP operations, inputs, outputs, presence, fixed
   defaults, typed failures, compatibility coordinates, capabilities, execution
   disposition, and replay safety.
2. This document owns the common behavior and safety guarantees of first-party
   idiomatic clients.
3. Each client repository owns the language expression of those guarantees.

When a language client finds an ambiguous shared semantic, it must resolve that
ambiguity in `spatialanalyzer/briosa` instead of inventing a local rule. A
language-specific convenience cannot become shared policy merely because one
client implemented it first.

## Command identity and discovery

Every supported MP command has one canonical operation in each first-party
client. A developer who knows the exact MP command name must be able to find that
operation without knowing its MP Editor category.

Client operation names are mechanically derived from the exact MP command text:

- preserve every word in its original order;
- preserve MP abbreviations rather than expanding or replacing them;
- remove punctuation and apply the target language's documented identifier
  casing deterministically;
- do not introduce discretionary synonyms or grammatical cleanup; and
- review and test genuine reserved-word or normalized-name collisions.

The exact MP name remains in public documentation. Source and documentation may
use MP categories for organization, but categories are not required in the
ordinary call path. Async suffix conventions belong to the language contract.

## Idiomatic facade and transport boundary

Each first-party package exposes a handwritten idiomatic facade. Generated
protobuf messages, enums, service clients, call objects, transport metadata, and
raw channel types are private implementation details. They are not re-exported
and do not appear in supported public parameters, results, errors, discovery
models, or documentation.

An idiomatic command accepts MP inputs through handwritten language values rather
than a generated request envelope. The language contract decides whether those
inputs are direct parameters or one handwritten command-input object. Transport
controls remain separate from MP inputs.

V1 exposes one canonical public operation per MP command. It does not maintain
parallel singleton and collection forms, sync and async forms, callback forms,
aliases, generated and handwritten forms, or another convenience-overload matrix.
Consumers who want raw gRPC generate their own bindings from the published exact
target protocol artifact.

## MP-native values, presence, and results

Use a built-in language value only when it represents the MP value exactly and
losslessly. Otherwise, expose a handwritten public domain value or enum that
preserves the SA-native concept. Generated wire sentinels remain private unless a
sentinel has reviewed domain meaning.

Public output cardinality follows the top-level MP outputs:

- no output completes asynchronously without a value;
- one output returns that value directly; and
- multiple outputs return one named handwritten result value.

Ordinary success results do not use a generic command envelope and do not mix in
gRPC status, trailers, execution disposition, or other transport metadata.
Multiple-output properties preserve MP output identity and order.

### Partial success

An MP that returns code `4` (PARTIAL SUCCESS) did its work. The server returns
`OK` with its outputs, and `execution` reports state `PartialSuccess` and code
`4` (see
[execution outcomes](execution-outcomes-and-recovery.md#partial-success-mp-code-4)).
Starting with Server 0.10.0, every compatible first-party client must meet these requirements.

1. Treats a partial success as a success. It returns the outputs under the
   cardinality rule above, never throws for it, and never retries it.
2. Makes the MP completion observable for each call without changing return
   types. The completion is a typed value with a state (`Succeeded` or
   `PartialSuccess`) and the MP code. The language contract picks the idiom,
   for example an optional per-call callback or observer in the call options:
   `onMpCompletion` in JavaScript, a keyword-only `on_mp_completion` in Python,
   or an optional observer argument or call-options overload in .NET. It is a
   call control like cancellation, not a parallel operation form. A client-wide
   hook may be added on top, but it does not replace the per-call value,
   because concurrent calls must stay distinguishable.
3. Exposes `PartialSuccess` inside typed failure details as its own MP state,
   never folded into `Succeeded` or an unknown state. Code `4` from an
   operation on the server's exception list arrives as an ordinary `MpFailure`
   with code `4`.
4. Passes the `mp-partial-success` conformance scenario. Its third call checks
   item 3.
5. Documents that a partial success did its work, where to read the
   indication, and the exception list.

Every client for Server 0.10.0 or later also checks the `execution`
of each successful MP call, whether or not the caller observes the completion.
`execution` must be present, and its state and code must agree: `Succeeded`
with code `2`, or `PartialSuccess` with code `4`. The code must be present too,
because the server sets it on every success. Anything else, such as a missing
`execution`, a missing code, or a state that disagrees with its code, is a
protocol-contract failure.

When the caller observes the completion, the client calls the observer after
this check and before it maps the outputs, so the observer reports the
completion even when output mapping then fails. Observation leaves the wire
request, validation and return value unchanged. If the observer throws, let
the original exception propagate outside transport error translation. The MP
command has completed, the client never retries it, and the caller receives
no mapped outputs.

Public optionality follows the semantic success contract rather than protobuf
defaults, language truthiness, or zero values. A required-on-success value remains
required. A missing required wire value is a protocol-contract failure, while a
present empty string, zero, false, empty collection, or other default-like value
is preserved when valid.

Collection inputs are finite, deterministic language iterables or sequences. A
client consumes each input no more than once and fully materializes and validates
it before starting the RPC. Collection outputs are fresh detached language
collections that preserve order and duplicates. Present-but-empty and absent are
never collapsed into one state.

The language contracts own concrete domain-model, enum, named-result, optional,
integer, iterable, and collection types.

### Required nested request members in Server 0.14.0

When supplying any of these values, send every required member with
protobuf presence. A supplied zero or false is a value. Omitting a required
member fails request validation before dispatch. An optional outer argument
may still be omitted when its operation permits that.

- A vector needs all three coordinates, including a robot segment's center
  of gravity. A world transform needs the transform and an explicit scale.
  Use `1.0` for unit scale.
- An instrument or machine reference needs a nonblank collection name and
  its numeric ID, including references inside lists. This rule does not
  require a collection name on object, item, point, group, vector group or
  vector name references.
- Filter proximity settings need six distances, three supported modes and
  two Boolean flags. A missing mode fails with `REQUIRED`. An explicit
  unspecified mode fails with `SUPPORTED_CHOICE`.

### Opting in to incomplete relationship data

Server 0.14.0 keeps `GetRelationshipAssociatedData`
strict by default. The released 0.5.x clients and the .NET and JavaScript 0.6.0
clients cannot distinguish three refused getters from three retrieved empty lists.
Existing calls keep their signatures, result types and failure behavior.
Omitting `allow_partial_results` or sending `false` leaves the reviewed refusal
case a typed `OutputRetrievalFailure` with no result. A strict call must treat
an unexpected `OK` with failed rows as a protocol-contract failure.

These rules apply to first-party clients offering incomplete reads.

- Expose a distinct, explicit per-call opt-in. Only that call sends
  `allow_partial_results = true`. This is a Briosa result handling option.
  It changes no MP input and has no effect on MP code 4 or its observer.
- Validate the five ordered output rows and the values against the
  [reviewed pattern](execution-outcomes-and-recovery.md#refused-list-getters-on-one-reviewed-read).
  An ordinary success has five `Retrieved` rows without diagnostics. The only
  accepted incomplete result has MP code 2 and two `Retrieved` rows without
  diagnostics for the nonblank type and a nonempty list of individual points.
  Every point has a nonblank target name. The last three wire lists must be
  empty with `Failed` rows carrying `sdk-output-getter-refused`. Reject
  inconsistent evidence.
- Return the retrieved values and expose each output's name, state and
  diagnostic alongside them. Represent undelivered `point_groups`,
  `point_clouds` and `objects` as unavailable in the opted-in result. Preserve
  a retrieved list with no entries as an empty collection. Python uses
  `None` for an unavailable list and `()` for an empty one. JavaScript uses
  `undefined` and `[]` respectively. .NET uses `null` and an empty collection.
  The CLI and MCP retain the wire result, the output rows and a warning
  naming the undelivered lists.
- A raw gRPC request to an older server can receive the normal typed
  failure if the server ignores the new field. Propagate that failure.
  Never retry, issue a fallback read or infer empty lists from a refusal.
  The new first-party packages require a compatible installation before
  they can send the read.

## Reviewed fixed defaults

When the shared command contract declares a reviewed fixed MP default, every
first-party client makes that default visible through its ordinary language API,
computes the effective value, and sends it explicitly.

A client must not use null, omission, a language default value, a hidden
preliminary MP call, or current SpatialAnalyzer state as an undocumented
substitute for a real fixed default. Fixed structured defaults use named immutable
domain values. Context-dependent behavior is not presented as a fixed default.

The command contract owns the canonical value. Each language owns its idiomatic
signature or input-property expression. Changing a published default is a
behavioral API change.

An input that the server requires has no default at all. At compatibility
major 3, each first-party package requires every input that its target's server
rejects whenever it is absent or empty. The client never fills such an input
in, whether through a default value or a convenience overload: no identity
transform, no default settings value, and no empty list. Omitting one fails
before any call, in the language's idiom, such as a compile-time error or a
local argument error. The rule also decides three related cases:

- An input that the server accepts when absent stays optional, such as the
  template chart, the profile file, and the fit seed in the
  [argument defaults migration](../development/argument-defaults-migration.md#client-libraries).
- An input that the server requires only when another input has a certain
  value also stays optional, and the server rejects the omission when it
  matters. For example, `set_cloud_default_clipping_plane` requires
  `reference_object` only while clipping is enabled, as
  `set_instrument_weather_setting` requires its weather values only when
  `set_automatically` is false.
- When the server requires exactly one of a set of alternatives, the client
  requires exactly one. For example, a `ReportOutputOptions` value needs
  exactly one of `external_path` and `embedded_file`, and absent options get
  the server's default.

For `SetRelationshipAssociatedData`, the four lists are individually
optional. The caller supplies at least one of `individual_points`,
`point_groups`, `point_clouds` and `objects`. A client leaves the wrapper
absent for each omitted list. A supplied empty list stays present and fails
validation. The server checks the group as a whole if all four are absent.
The `ignore_empty_arguments` flag defaults to true and an explicit false
is preserved. Neither value makes an empty wrapper valid.

On SA 2026.1.0529.7, `ExtractGeometryFromPointClouds` also accepts an
absent `bounding_points` wrapper. A supplied boundary must be nonempty.
The relationship and cloud names, `seed_points` and `geometry_type` are
required. SA 2024.1.0508.5 has no such operation. See the
[relationship list migration](../development/argument-defaults-migration.md#relationship-lists)
for server version requirements.

The three Auto Filter operations take `FilterProximitySettings`. Each
first-party client requires all eleven members. Supply each distance in
the job's units. Server 0.14.0 [checks every member before dispatch](#required-nested-request-members-in-server-0140).
An explicit zero distance or false flag keeps its value.

On [compatibility major 3](../development/contract-major-3.md#what-major-3-leaves-out),
the server rejected an absent mode but read a missing distance as zero
and a missing Boolean as false. Raw gRPC callers moving from that line
must supply the intended values explicitly.

## Asynchronous calls and caller controls

All first-party MP operations are asynchronous and use the language's native
async primitive. The clients provide no synchronous wrappers around remote MP
work.

Cancellation and caller deadlines use language-native controls and remain
separate from MP inputs. In the absence of an explicitly configured client
command timeout or caller deadline, the client does not impose an additional
short MP-command deadline. Server watchdog and recovery policy remain independent.
Startup uses separate timeout and cancellation policy because establishing a
runtime generation is not an MP command.

Cancellation or deadline expiry stops that caller from waiting. It does not prove
that SpatialAnalyzer did not execute the command, that execution was cancelled,
or that effects were rolled back.

The server decides the disposition of an interrupted MP command atomically (see
[execution outcomes](execution-outcomes-and-recovery.md#cancellation-watchdogs-and-replacement)).
A command still queued when the caller's cancellation or deadline reaches the
server is abandoned: it is never executed later. A command the server had already
claimed drains under its server execution budget. gRPC does not deliver the
server's typed detail to a caller that cancelled or exceeded its deadline, so a
client cannot learn from that call which case applied. It reports caller
cancellation or the caller deadline without inventing an execution disposition,
never replays automatically, and leaves reconciliation to the application.

Lifecycle requests follow the same rule (see
[runtime boundary](runtime-boundary-and-lifecycle.md#execution-channel-verification)).
Cancelling Start, Connect, Reconnect, or Recover before the server accepts it
prevents the work. After acceptance the server finishes the exchange under its
own bounds even though the client stopped waiting, so a startup that the client
abandoned may still produce a running or ready generation. The client refreshes
SDK state before deciding what to do next. It treats
`sdk-lifecycle-transition-in-progress` as a signal to refresh and retry later,
and it stops a generation it owns only after the accepted transition has ended.
Clients adopting compatibility major 3 pass the `lifecycle-cancellation`
conformance scenario, which checks this sequence for Connect.
`LaunchSpatialAnalyzer` follows the same rule: after acceptance the server keeps
waiting for the application window under its own bound, and the client refreshes
application state before it launches again.
Client startup budgets do not shorten the server's lifecycle bounds.

From compatibility major 3, a lifecycle failure detail reports the caller's own
interruption with dedicated caller kinds. Both lifecycle failure enums carry
them: values 19 and 20 of `SpatialAnalyzerSdkLifecycleFailureKind`, and 10 and
11 of `SpatialAnalyzerLifecycleFailureKind`.
- When the caller cancelled, the detail has `CALLER_CANCELLED` with `CANCELLED`.
- When the caller's gRPC deadline had passed, it has `CALLER_DEADLINE_EXCEEDED`
  with `DEADLINE_EXCEEDED`.

A remote caller rarely receives this detail, because gRPC delivers no response
after a cancellation or a deadline. Clients adopting compatibility major 3
expose both values as distinct kinds. They surface them the way they surface
the operation caller kinds: as the language-native cancellation or deadline
outcome. They never report them as a state conflict and never retry
automatically. The diagnostic code still tells the client whether to refresh
state: `*-request-withdrawn` changed nothing, and `*-caller-stopped-waiting`
continues detached.

The default startup procedure runs within one overall client startup budget,
whatever phases it selects. Every first-party client defaults it to 120 seconds,
and its expiry is the client's startup timeout error. The clients apply no
default deadline to individual lifecycle RPCs. The budget is sized from the
server's lifecycle bounds so that, at the server defaults, a client does not give
up while the server is still inside its own bounds:

> client startup budget ≥ 3 × `StartupTimeout` + `ReadinessProbeTimeout` +
> `ApplicationStartupTimeout` (when launching) + 10 s, plus a margin

`StartupTimeout` (`Briosa:Worker:StartupTimeout`) bounds SDK start, `ConnectEx`,
and Connect's application association. `ReadinessProbeTimeout`
(`Briosa:Worker:ReadinessProbeTimeout`) bounds the readiness probe.
`ApplicationStartupTimeout` (`Briosa:SpatialAnalyzer:ApplicationStartupTimeout`)
bounds the wait for a launched application's window. The 10 seconds cover
Connect's liveness check and the forced worker cleanup before a typed failure,
5 seconds each. At the server defaults (10, 30, and 30 seconds), a startup that
launches SpatialAnalyzer reaches readiness within 95 seconds and receives a typed
server failure within 100 seconds. The 20-second margin covers server host
startup, process observation, installation discovery, and round trips. Raising
`StartupTimeout` by some amount raises the minimum budget by three times that
amount; raising either other bound raises it by the same amount.

Server 0.10.1 and later publish the server side of this rule, computed from
their effective settings, in `GetServerInfo`: `startup_with_launch_milliseconds`
and `startup_without_launch_milliseconds` in `lifecycle_bounds`, without the
client margin
([health and discovery](../../targets/2026.1.0529.7/docs/operations/health-and-discovery.md#lifecycle-bounds)).
For such a server, those published allowances, not the formula, are the source
of a 0.5.1 or later client's budget, as described below. Against Server 0.10.0,
which publishes no lifecycle bounds, and in the 0.5.0 clients, the budget stays
at the fixed 120 seconds or the caller's explicit timeout, and a deployment that
raises server bounds raises its client startup budget to match.

### Startup budget from published lifecycle bounds

Clients 0.5.1 and later adopt the published startup allowance as follows. The
120-second default stays the floor, so adoption only ever lengthens a default
budget.

1. Capture one monotonic start instant, `t0`, when startup begins, before host
   launch or discovery.
2. An explicit caller startup timeout always wins, including an explicit 120
   seconds. Clients therefore distinguish an omitted timeout from an explicit
   one, which the 0.5.0 clients do not.
3. When the timeout is omitted, arm the initial bootstrap deadline at
   `t0 + 120 s`. Against a server that publishes no `lifecycle_bounds`, such as
   Server 0.10.0, leave that deadline unchanged.
4. Adopt once, at the first validated startup snapshot: server information and
   capabilities, with a live identity that matches the selected installation.
   Choose the allowance for the selected actions:
   - Start SDK, Launch, and Connect: `startup_with_launch_milliseconds`;
   - Start SDK and Connect: `startup_without_launch_milliseconds`;
   - Start SDK and Launch: `start_sdk_milliseconds` +
     `launch_spatial_analyzer_milliseconds`;
   - Start SDK only: `start_sdk_milliseconds`;
   - Launch only: `launch_spatial_analyzer_milliseconds`;
   - none: there is no server phase.

   Connect without Start SDK is invalid. If any allowance that the selection
   needs is absent, zero, or unusable, keep the bootstrap deadline; never sum a
   partial budget.
5. Compute the new deadline from `t0`, so that time already spent counts:
   `deadline = t0 + max(120 s, selected allowance + 20 s)`. Adoption never
   revives an expired startup: if startup is already cancelled or finished, or
   the monotonic clock is at or past the current deadline, do not extend it or
   submit another phase. If the new deadline has already passed, expire
   immediately. Otherwise re-arm the timer for `deadline - now`. For example, a
   snapshot observed at 121 seconds must not extend the budget for a
   300-second allowance just because the timer callback has not yet run.
   Before replacing the bootstrap timer, check that `deadline - now` can be
   scheduled. If it cannot, keep the existing bootstrap deadline; do not
   schedule a clamped delay. Caller cancellation stays independent, and no budget restarts at the post-Connect
   refresh.
6. Keep no default deadline on individual lifecycle RPCs.

## Client validation boundary

Clients validate the integrity of their handwritten public values, collection
materialization, reviewed domain invariants, and safe construction of the complete
protocol request. Validation is strict and does not silently coerce, trim,
normalize, or reinterpret caller data.

The server remains authoritative for runtime MP semantics and executability,
including current SpatialAnalyzer state, object existence and runtime type,
licensing, geometry, cross-argument constraints, and command-specific conditions.
First-party clients do not maintain competing replicas of those rules.

The language contract owns its normal local validation exception types and the
exact async failure timing.

## Typed failures and transport isolation

Each first-party client presents a handwritten error boundary. Applications do
not need to catch gRPC-library exceptions, inspect generated error messages, or
parse status text.

Clients distinguish at least:

- a valid typed Briosa operation failure;
- a transport failure without a valid typed operation detail;
- lifecycle, startup, and compatibility failures before MP submission;
- caller cancellation; and
- local argument or domain validation failures.

Clients decode only the typed `briosa-operation-error-bin` trailer for operation
policy. The canonical gRPC status and typed operation detail remain separate.
Status text is never parsed to reconstruct policy. Public error values preserve
the server's execution disposition, recovery guidance, replay guidance, and
replay-safety classification as separate dimensions.

At compatibility major 3, every first-party client gives a transport failure
without a typed trailer the diagnostic code `transport-` followed by the gRPC
status name in lower kebab case. For example, `DEADLINE_EXCEEDED` becomes
`transport-deadline-exceeded`, and `UNAVAILABLE` becomes
`transport-unavailable`. Caller cancellation keeps its language-native form.

Clients expose every `OperationFailureKind` value as a distinct typed failure
kind, never folded into a generic or neighbouring kind. In particular,
`OPERATION_FAILURE_KIND_SDK_CALL_FAULTED` (17) reports that one SDK call threw
during the MP sequence. Clients surface it as its own kind and read the proven
phase from the execution disposition alone:

- `NotStarted`: the fault came before `ExecuteStep`. Replay guidance is
  `DoNotReplay`; nothing executed, but the SDK just threw, so the client never
  retries automatically.
- `StartedOutcomeUnknown`: `ExecuteStep` or MP result retrieval faulted. Replay
  guidance is `ReconcileBeforeReplay`.
- `Completed`: an output getter faulted after MP success. Retrieved outputs and
  the failed output remain distinguishable through output retrieval details.

Clients do not map this kind to `Internal`, `MpResultRetrievalFailure`, or
`OutputRetrievalFailure`, the interim 0.9.2 representations. Clients adopting
compatibility major 3 implement this mapping and the `sdk-call-faulted`
conformance scenario, which the shared host activates at that major.

Raw generated and transport error types are not part of the supported shared
contract. Whether a language retains an underlying diagnostic privately or
through its conventional cause mechanism is language-specific and must not require
consumer transport knowledge.

### Application state on SDK lifecycle errors

For SDK lifecycle failure kind `APPLICATION_NOT_FOUND`, report application
state `NOT_RUNNING`. For `APPLICATION_AMBIGUOUS`, report `AMBIGUOUS`. Both
states have ownership `NONE` and no application generation. Derive them from
the failure kind even when a prior snapshot shows a running application.
The SDK Connect and Reconnect paths in Server 0.13.0 do not produce the
ambiguous kind, so test that case at the mapping boundary.

## Completion ambiguity, recovery, and replay

A first-party client never automatically replays an MP command once the server may
have observed it. Timeout, cancellation, disconnection, worker loss, and a lost
response can leave completion unknown. Restoring transport or worker availability
does not make the original command safe to repeat.

Execution disposition, recovery guidance, replay guidance, and replay safety must
not be collapsed into a `retryable` or `canRetry` Boolean. Applications remain
responsible for reconciliation and any later caller-initiated replay.

With Server 0.14.0, an admitted MP request refused by the supervisor
on a retired generation for which the SDK lifecycle reports `RECOVERY_AVAILABLE` carries `WORKER_UNAVAILABLE`,
`sdk-recovery-required`, `NOT_STARTED`, `WORKER_REPLACEMENT` and
`MAY_REPLAY`. Preserve those details for that request only. The earlier
request that lost its reply can still have an unknown outcome. SDK recovery
requires a separate generation-checked request without replay. A hold for
operator action still carries `OPERATOR_INTERVENTION_REQUIRED`.

Low-level transport recovery is permitted only when the client can prove that the
server did not observe the command. A client must not configure a transparent
gRPC retry policy capable of resubmitting an accepted MP command.

## Construction, generations, and concurrency

Creating, registering, or importing a client is side-effect-free with respect to
external systems. Construction may validate and retain immutable handwritten
configuration and create local coordination state, but it does not:

- launch SpatialAnalyzer or Briosa;
- create or connect to an SDK engine;
- perform an RPC or readiness probe;
- open a transport channel eagerly; or
- make the first MP command trigger hidden startup.

Startup is explicit. It establishes one provisional runtime generation and
publishes that generation atomically only after the selected lifecycle mode has:

1. launched or located its runtime resources;
2. established transport liveness and MP readiness;
3. verified the exact target and locked protocol identity;
4. retrieved the admitted capability set; and
5. completed any required ownership checks.

A command cannot enter a partial or unverified generation. A command submitted
without a ready generation fails through the handwritten lifecycle boundary.
Every replacement generation repeats verification, even when it uses the same
endpoint.

The public client or handle is long-lived, uses effectively immutable
configuration, and may survive multiple start/stop generations. It is safe for
overlapping calls within the concurrency domain promised by its language contract.
That safety does not promise SpatialAnalyzer parallelism, implicit ordering, or
cross-language transaction isolation. Callers that depend on order await commands
sequentially.

Concurrent lifecycle calls cannot create competing generations, admit commands to
partial state, or publish a stopped generation. The detailed state machine and
supported runtime-ownership modes are defined by
[issue #147](https://github.com/spatialanalyzer/briosa/issues/147) and then
expressed idiomatically by each client.

## Stop, disposal, and resource ownership

Every first-party client provides explicit asynchronous cleanup. Stopping an
active generation closes command admission, unpublishes the generation, performs
bounded cleanup of resources the client owns, and releases local transport
resources. It makes no claim that in-flight MP effects were rolled back.

A reusable stop operation leaves the long-lived client dormant for a later
explicit start. A language may also provide final close, asynchronous disposal,
or context-management conveniences when its resource conventions warrant them.
Those conveniences must delegate to the same ownership rules and must not create a
second MP command surface.

A client may stop only a Briosa server generation that it launched and owns. It
must not terminate an externally owned Briosa server. Ordinary cleanup never
forcefully terminates SpatialAnalyzer.

SpatialAnalyzer, the SA SDK engine, the Briosa server, and the language client are
distinct lifecycle entities. A live SDK COM object never crosses a process or
language boundary. An application using the SDK directly must disconnect and
release that ownership before a Briosa worker creates its own connection. V1 does
not support competing direct-SDK and Briosa execution ownership.

Issue #147 owns the exact client-owned and externally managed runtime modes,
artifact discovery, endpoint selection, startup and partial-startup cleanup,
SpatialAnalyzer startup assumptions, and detailed ownership state machine.

## Compatibility and capabilities

First-party packages are target-specific and lock one reviewed target-qualified
protocol artifact for reproducible generation. Contract-aware startup validates
the runtime behavioral major/minimum revision and exact target, then compares
server build coordinates against the selected installation's manifest. Compatible
servers need not equal the generation artifact's release or source revision.
Only the documented exact 0.6.1 legacy entry permits absent contract metadata.
Published exact-pinned clients retain their original checks. The 0.5.x clients
and the .NET and JavaScript 0.6.0 clients require compatibility 3.0 or a
later revision of major 3 in installation selection and live discovery. Server 0.10.0 declares revision 0,
Server 0.10.1 declares revision 1,
and Servers 0.10.2 and 0.11.0 declare revision 2. Servers 0.12.0, 0.13.0 and
0.13.1 declare [revision 3](../development/contract-major-3.md#revision-3).

Server 0.14.0 declares compatibility 4.1. Its development line started at
compatibility 4.0. The published .NET and JavaScript 0.7.0 and Python 0.6.0 clients
require major 4 with minimum revision 0 for both installation selection and
live discovery. Revisions are compared only within the same major. Revision
zero on this line includes caller restrictions, typed denial detail, request
options, lifecycle bounds and the connected application version check.
A client for Server 0.13.1 must skip 0.14.0 during automatic selection.
A client for 0.14.0 must reject an explicit pin to 0.13.1 before launch,
even when a compatible installation is also present.

.NET and JavaScript 0.8.0 and Python 0.7.0 expose the
[revision 1 item fields](../development/contract-major-4.md#revision-1).
Clients that expose these fields require major 4 and minimum revision 1
at both checks. Use the client’s collection item type for every migrated
reference. Carry the collection, name and item type through the new field.
Keep list order and each entry’s own type. Omit an absent optional report
template. Preserve the distinction between an omitted type and an invalid
explicit type. Do not also populate the legacy object fields. Applications
using the old object types must migrate when they adopt these signatures.

On a successful reply, each single object or item reference must
have a nonblank collection and name, an explicit type defined for
that target and one matching `Retrieved` row without a diagnostic.
An explicit `Any` is valid only for the outputs that permit it. See
the [2024](../../targets/2024.1.0508.5/docs/development/single-name-outputs.md)
and [2026](../../targets/2026.1.0529.7/docs/development/single-name-outputs.md)
output tables. Report completion before rejecting a malformed result.
Never infer a missing type from the request or repeat the call. Request
selectors and members of reference lists keep their own presence rules.

For [TCP fixtures](../../targets/2026.1.0529.7/docs/operations/tcp-fixtures.md),
construction accepts and returns a collection item name. Add nominal
point, calculate uncertainties and get last solved covariance accept
that same item type. Send only the new item fields. A completed
construction must return a nonblank collection and item name, a known
type and exactly one retrieval row. That row must mark
`resulting_tcp_fixture_item` as retrieved without a diagnostic code.
Notify the completion observer before rejecting an incomplete item,
inconsistent retrieval evidence or any legacy object result, including
one alongside an item. Never coerce by enum number, switch encodings or
repeat a call to recover a result.

The client captures the admitted capability set for each generation. Runtime
policy may expose a supported subset, so startup does not infer that every RPC
compiled into the package is admitted. Capability and compatibility information
is represented with handwritten public values rather than generated discovery
messages.

`ListCapabilities` also reports the active admission policy and each
operation's reviewed classification
([health and discovery](../../targets/2026.1.0529.7/docs/operations/health-and-discovery.md#capabilities)).
Clients adopting compatibility major 3:

- expose the generation's `admission_profile` name and `policy_fingerprint`.
  The fingerprint is opaque: compare it only for equality, for example to tell
  whether a replacement generation runs under the same policy;
- expose each capability's risk flags, duration class, validation status, and
  admission as handwritten values. Risk flags form an ordered set, and an empty
  set means that no reviewed risk applies. An enum value added in a later
  revision maps to a distinct unknown member; it never fails discovery and is
  never folded into a known value;
- take admission from the server's `admission` value. They do not recompute it
  from risk flags or profile names, and they do not refuse an admitted
  operation because of its validation status, which is informational;
- treat a capability as the operation's reviewed row. A request option can still
  turn on operator UI or leave work running, and the server can deny that
  request with a typed `PermissionDenied`. Clients do not pre-validate request
  options from discovery;
- offer an explicit diagnostic listing that sets `include_denied` and returns
  one value: the admission profile name, the policy fingerprint, and each
  denied operation with its denial reason. Denied entries never enter the
  generation's admitted set and never make an operation callable; and
- may use `duration_class` to choose a default per-call deadline only where
  the language contract already provides a configured default command timeout.
  Such a default never applies a `QUICK` budget to a `LONG_RUNNING` or
  `INTERACTIVE` operation.

From Server 0.10.1, `GetServerInfo` also reports the server's lifecycle bounds
and its configured SpatialAnalyzer interaction mode
([lifecycle bounds](../../targets/2026.1.0529.7/docs/operations/health-and-discovery.md#lifecycle-bounds),
[configured interaction mode](../../targets/2026.1.0529.7/docs/operations/health-and-discovery.md#configured-interaction-mode)).
Server 0.10.0 reports neither. Clients 0.5.1 and later:

- expose each lifecycle allowance as an optional duration. An absent or zero
  allowance is unavailable;
- expose the host graceful shutdown bound as unavailable, finite, or unbounded,
  read from its `limit` case. An absent bound, an unset case,
  `finite_milliseconds = 0`, or a case the client does not recognize is
  unavailable, never unbounded;
- expose the configured interaction mode with a distinct unknown member for
  `UNSPECIFIED` and for any value the client does not recognize. They describe
  it as the server's configuration, never as SpatialAnalyzer's live mode; and
- fall back per purpose, not per reply. An unknown mode or a missing host bound
  does not make a usable startup allowance unavailable.

Server 0.10.1 adds typed denial detail and request option descriptions
([#397](https://github.com/spatialanalyzer/briosa/issues/397); see the
[discovery guide](../../targets/2026.1.0529.7/docs/operations/health-and-discovery.md#request-options-in-discovery)
and the [policy guide](../../targets/2026.1.0529.7/docs/operations/command-policy-and-auditing.md#typed-denial-detail)).
Server 0.10.0 sends none of it, and the 0.5.0 clients ignore it. The 0.5.1
clients surface it and still work with Server 0.10.0:

- A policy-denied failure exposes an optional typed denial detail from
  `OperationError.policy_denial`: the rule, the denied flag for a flag denial,
  the admission profile for a profile denial, and the request field the server
  attributed the denial to. One helper maps `denied_flag` to the public risk
  flag value, with a distinct unknown member for a name the client does not
  know, and every new site uses it.
- A denied capability exposes the same detail from
  `OperationCapability.policy_denial`, and the diagnostic listing returns it
  with each denied operation.
- When the enclosing message decodes, absent, inconsistent, or unrecognized
  denial detail does not change the typed failure or capability admission. If
  the enclosing message cannot be decoded, existing malformed-message handling
  applies.
- Each capability exposes its request options so that "not described"
  (`request_options` absent, Server 0.10.0) stays distinct from "none apply"
  (present and empty). Each option exposes its field name, effect, condition,
  enabling enum value names, omission, and the single-option admission and
  denial detail. That admission answers one question: what the policy decides
  for a request that turns on that option alone. Clients still do not
  pre-validate requests from it.
- An unknown rule, effect, condition, or omission value is unknown metadata,
  never permission, and never fails discovery.

Server 0.10.2 adds value-free request validation detail
([#442](https://github.com/spatialanalyzer/briosa/issues/442); see the
[request validation guide](../../targets/2026.1.0529.7/docs/operations/request-validation.md)).
Earlier servers send none of it, and clients that predate it ignore it. A
first-party client may surface it; one that does:

- exposes, on a validation failure, an optional detail from
  `OperationError.request_validation`: the request field path and the
  constraint the field did not meet;
- keeps the path exactly as the server sent it: protobuf field names joined by
  dots from the request message down, with no index for a repeated field. A
  language may add an idiomatic rendering of the path, but the protobuf path
  stays available unchanged;
- exposes the constraint with a distinct unknown member for `UNSPECIFIED` and
  for any value the client does not recognize, and keeps the path usable when
  the constraint is unknown;
- treats an absent detail as normal: the server omits it when the failed check
  does not belong to one field. When the enclosing message decodes, absent or
  unrecognized detail does not change the typed failure kind, diagnostic code,
  disposition, or guidance. If the enclosing message cannot be decoded, existing
  malformed-message handling applies;
- presents the detail as the first invalid field only, not as a complete list;
  and
- adds no request value when it renders the detail, in messages or logs.

The detail does not move validation into the client: clients still do not
pre-validate requests from it, and the server remains authoritative.

Server 0.10.2 also adds `OperationCapability.mp_step`, the exact name of the
SpatialAnalyzer MP command that the operation executes
([MP step](../../targets/2026.1.0529.7/docs/operations/health-and-discovery.md#mp-step)).
The server sets it on every listed capability, admitted or denied; earlier
servers leave it empty. Clients that predate the field ignore it and keep
working. A client may surface it:

- expose it with each capability exactly as the server reports it, without
  normalizing, translating, or deriving it from the client's own operation
  name. A client may use it to find an operation by its MP command name, as
  [command identity](#command-identity-and-discovery) requires of the client's
  own names;
- treat an empty value as "not reported", never as an error; and
- keep it descriptive. It never changes admission, never selects which RPC a
  call uses, and never makes an operation callable.

Server 0.10.2 also accepts a per-call caller restriction
([#443](https://github.com/spatialanalyzer/briosa/issues/443); see the
[policy guide](../../targets/2026.1.0529.7/docs/operations/command-policy-and-auditing.md#caller-restriction)).
A caller that must keep a call within limits of its own, such as an agent tool
that promises a query cannot change the job or open a dialog, sends one ASCII
request metadata entry, `briosa-caller-restriction`. Its value names an
admission profile, risk flags to deny, or both, for example
`profile=read-only; deny=interactive_ui`. The policy guide defines the grammar
exactly. The rules every client follows:

- **The server decides.** The server evaluates the restriction in its one policy
  evaluator, on the typed request and its effective classification, including
  request options that turn on operator UI. A client never evaluates a
  restriction itself, and never treats discovery as the restriction's answer:
  `ListCapabilities` does not read the header.
- **It only narrows.** A restriction can turn an admission into a denial and
  nothing else. The operator's `allow` flags and overrides do not apply to it.
  It never admits an exclusive workflow or an unreviewed operation, and a call
  without it is decided as before.
- **Check the server first.** Servers before 0.10.2 ignore the header, so the
  call would run under the server's configuration alone. A client that sends a
  restriction it relies on first requires compatibility major 3, revision 2 or
  later, from live discovery. Against an older server it fails before sending
  the call; it never sends the call unrestricted in its place. Unlike the
  validation detail and `mp_step`, whose absence is normal, the restriction
  needs this check, because an ignored header changes what the call may do.
- **Fail closed.** A malformed, empty, repeated, or binary header rejects the
  call before dispatch with a `VALIDATION` failure, diagnostic
  `caller-restriction-invalid`, `NOT_STARTED`, and `DO_NOT_REPLAY`. It is a
  client bug. A client builds the value from its handwritten profile and
  risk-flag values, sends exactly one entry, and never copies caller-supplied
  text into it.
- **Caller denials are distinct.** A denial by the restriction is a
  `POLICY_DENIED` failure whose `policy_denial.rule` is `CALLER_PROFILE` or
  `CALLER_FLAG`. A client that exposes typed denial detail exposes these rules as
  their own values, with `caller_admission_profile`, `caller_denied_flag`
  (through the same flag mapping as `denied_flag`), and `request_option_field`.
  It never presents a caller denial as the server's configuration, and never
  reads `caller_admission_profile` as the server's profile. Any rule a client
  does not recognize stays unknown metadata, never permission.
- **Lifecycle is not covered.** Lifecycle, discovery, and health RPCs have no
  operation policy and ignore the header.

First-party clients need not send the header, and the published 0.5.x clients
do not. A client that predates it reads a caller denial as a policy denial with
a rule it does not recognize, and ignores the new fields.

Package semantic version, Briosa server semantic version, exact SpatialAnalyzer
target, protocol artifact identity, and runtime architecture remain separate
coordinates as described by the
[exact-target product model](exact-target-product-model.md).

## Shared conformance testing

All first-party clients use one versioned, target-specific, language-neutral test
host owned by `spatialanalyzer/briosa`. The host runs the real packaged public
gRPC server over deterministic fake-worker scenarios for:

- lifecycle and readiness;
- exact-target and protocol compatibility;
- capability subsets, and from compatibility major 3 the admission profile,
  capability classification, and denial reasons;
- typed operation failures, including SDK call faults once clients adopt
  compatibility major 3;
- partial success (MP code `4`), also inside a typed failure, once clients
  adopt compatibility major 3;
- deadlines and cancellation, and from compatibility major 3 a lifecycle
  Connect whose caller stopped waiting after the server accepted it;
- disconnection, worker crash, and watchdog replacement;
- completion ambiguity, replay guidance, and recovery; and
- shutdown and partial-startup cleanup.

Each client repository owns only a thin idiomatic fixture plus local unit tests for
its public mappings, presence/default handling, malformed transport details, and
validation. It does not independently recreate fake MP semantics. The shared host
requires no SpatialAnalyzer installation, license, SDK binary, vendor
documentation, or proprietary data and is not a SpatialAnalyzer emulator.

The host, scenario contract, and artifact are delivered as the remaining shared
conformance scope of
[issue #147](https://github.com/spatialanalyzer/briosa/issues/147). Test-only
controls remain isolated in the fake worker and artifact runner; they do not enter
the production server or public protocol.

## Language-owned API choices

Subject to the shared guarantees above, each client contract owns:

- class methods versus module-level command functions;
- direct parameters versus a handwritten command-input object;
- identifier casing and async suffix conventions;
- concrete immutable domain, enum, named-result, integer, optional, and
  collection types;
- local validation exception types and async failure timing;
- cancellation and one-off deadline primitives;
- dependency-injection, factory, context-manager, and async-disposal
  conveniences;
- final-close behavior in addition to reusable stop; and
- source layout and public documentation organization.

Language-specific choices must remain deterministic, MP-recognizable, and covered
by public API tests. They cannot expose generated transport types or weaken shared
failure, lifecycle, ownership, compatibility, or replay guarantees.

## V1 non-goals

- Identical syntax or object models across .NET, Python, and JavaScript.
- A generated idiomatic facade, domain model, or documentation surface.
- Public generated protobuf or gRPC APIs inside the idiomatic packages.
- Synchronous wrappers, callback alternatives, aliases, or an MP overload matrix.
- Hidden startup on import, construction, registration, or first command.
- Hidden preliminary MP calls or contextual defaults.
- Automatic replay after execution may have started.
- Client-side replication of SpatialAnalyzer runtime semantics.
- Direct COM integration or live COM-object transfer through a core client.
- Independently maintained fake MP implementations in each client repository.
- Treating the shared test host as a SpatialAnalyzer emulator.

## Update process

Shared client behavior changes begin with an issue or architecture Discussion in
`spatialanalyzer/briosa`. The accepted change updates this document and any
authoritative server or protocol contract in the same coherent review sequence.

Each affected client then updates its language-specific contract, implementation,
tests, and documentation through its own issue and pull request. A client contract
links to this document and records only its idiomatic expression or an explicitly
reviewed language limitation. It does not copy this document and create a second
shared authority.

If a future language cannot express a shared guarantee without distorting its
normal API, maintainers review that tension centrally before granting an exception.
No one client repository may silently redefine cross-language behavior.

## MP Argument Qualifiers

Public MP input and output identifiers omit text enclosed in parentheses in the MP editor label. Keep the qualifier's meaning in parameter/result documentation, including units, sentinel values, coordinate systems, and conditional behavior. Preserve exact SDK label strings and all existing presence/default behavior. Retain identifier conventions outside the qualifier, including required prefixes for numeric labels.

If removing qualifiers causes a collision, preserve every existing argument and result name for that method. The current exceptions are Evaluate Feature Check, Reset Cloud Bounding Box, Define point of view, and Get point of view parameters. Apply this rule consistently to both exact-target server contracts and the first-party clients. See the [migration record](../development/mp-argument-name-migration.md) for this intentional source/JSON naming change.
