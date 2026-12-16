# Execution outcomes and recovery

- Status: Current
- Last reviewed: 2026-11-30

## Serialized MP execution

One server supervisor owns a bounded, single-consumer execution queue for its one
worker generation. One worker-owned STA serializes each complete MP sequence:

1. select the exact MP step;
2. set every supplied input argument in reviewed order;
3. call `ExecuteStep`;
4. retrieve the MP result with `GetMPStepResult`; and
5. retrieve requested output arguments only after MP success (code `2`) or
   partial success (code `4`).

No request may interleave another request's sequence. Queue serialization protects
the SDK call protocol; it does not create application transactions or isolate
SpatialAnalyzer global state across several RPCs.

Admission checks operation policy and reserves a queue slot before mapping the
protobuf request. The production queue holds at most 64 reservations (including
requests being mapped), in addition to the one active execution. There are no
callers waiting outside that bound for a queue slot. A full queue returns
`ResourceExhausted`, failure kind `Overloaded`, diagnostic `worker-admission-full`,
and `NotStarted`. `MayReplay` permits the caller to submit a new request later;
it never enables automatic retries in first-party clients.

Three separate limits bound message sizes: the public gRPC receive limit
(64 KiB), the private request budget from host to worker (64 KiB), and the
private response budget from worker to host, which covers every execution
result (1 MiB from Server 0.10.1). Changing one moves neither of the others. The
largest public response a 1 MiB private frame can produce stays under the 4 MiB
default receive limit of the first-party clients. The worker encodes into a
buffer bounded by the budget and stops at most one write past it, so encoding
a result holds at most 25 chunks of 64 KiB (1.56 MiB) plus 16 KiB of escaping
scratch, however large the result. A
host and worker built for different budgets disagree on the private protocol
version and fail at startup, before any command runs; see
[worker response budget](../development/worker-response-budget.md). The public
limit applies before operation mapping.
JSON envelope overhead can still make a smaller protobuf request exceed the
request budget; encoding rejection returns typed `InvalidArgument`/`Validation`
with `NotStarted`, names no request field, and does not retire a healthy worker. These limits bound encoded
message sizes, not an exact amount of managed memory. A transport-level size
rejection can occur before the service runs and therefore need not include an
`OperationError` trailer.

An SDK argument setter returning false stops the sequence before `ExecuteStep`.
`ExecuteStep` returning true means only that the call was accepted. Briosa then
calls `GetMPStepResult`; its Boolean means that the numeric result was retrieved,
and result code `2` is the success state. Code `4` is a partial success (below).
All other codes are retained as MP failure. Output getters run only after
retrieved code `2` or `4`, and a failed getter is preserved separately rather
than replaced with a default value. A failed getter fails the RPC, with
[one opt-in exception](#refused-list-getters-on-one-reviewed-read).

### Partial success (MP code 4)

SpatialAnalyzer defines `PARTIAL SUCCESS` as a command that worked but did not
have its full intended effect, for example a fit that exceeded its tolerance or
a command that processed some, but not all, of the named objects
([#351](https://github.com/spatialanalyzer/briosa/issues/351)). Briosa reports
it as a success:

- The RPC returns `OK` with its outputs, retrieved as after code `2`.
- `execution.state` is `PartialSuccess` (`MP_EXECUTION_STATE_PARTIAL_SUCCESS`)
  and `execution.mp_result_code` is `4`. A full success reports `Succeeded` and
  code `2`. The state belongs to that one call.
- The disposition is `Completed`. A success carries no error trailer, so the
  replay rule is stated here: the work was done, and a caller must not replay
  the call to change its outcome.
- If an output then fails, the `DataLoss` error (`OutputRetrievalFailure`, or
  `SdkCallFaulted` for a getter that threw) carries `PartialSuccess` and code
  `4`, so the code is never lost. Both stay `Completed` and `DoNotReplay`.
- The audit MP outcome is `partial_success`.
- Both products' execution-readiness probes still require MP code `2`. A release
  without the `SA Version` choice fails the probe's MP step and surfaces as a
  probe failure. An attachment held
  back after code `2` because the recognized version differs (or the text is
  unrecognized with no matching attestation) is not a fault and not a recovery
  case in the execution-outcome sense: no interaction-mode or ordinary MP
  command is sent and the worker stays alive and stoppable. For a recognized
  mismatch, stop the SDK, run the matching SpatialAnalyzer as the SDK owner, and
  start and connect again; if event `1204` (`ConnectedSaVersionUnrecognized`)
  identifies unrecognized text, independently verify the running SA version and,
  if it is the exact target, configure or correct the connected-SA attestation
  pair, restart the Briosa host to load it, then start the SDK and connect.

The rule covers every operation, whether or not its target documentation lists
code `4`, except a reviewed per-target list of operations whose documentation
says code `4` leaves the requested work undone. Those keep the MP failure
mapping: `FailedPrecondition`, `MpFailure`, `mp-command-failed`, `Completed`,
`DoNotReplay`, state `Failed` and code `4`. None of them has outputs, because the
worker retrieves outputs after code `4` without knowing the operation. The list
is in each target's `MpPartialSuccessExceptions` and is the same on both targets:

| Operation | Code `4` in the target documentation |
| --- | --- |
| `construction_operations.construct_point_from_survey_target_center` | no target point was found, so no point is constructed |
| `file_operations.open_sa_file` | the file was found but could not be opened (2026); also listed on 2024 |
| `file_operations.open_template_file` | the template was found but could not be opened (2026); also listed on 2024 |
| `reporting_operations.set_report_options_for_object` | report options are not available for the object |

The 2024 documentation does not list code `4` for the two open-file commands.
They are listed on 2024 too, because a false success that discards the open job
is worse than a false failure. Neither discovery nor the policy fingerprint
changes: the fingerprint covers admission inputs only, and each call reports its
own state.

### Refused list getters on one reviewed read

A getter that returns false does not say why. Briosa records a failed output.
Under the proposed Server 0.14.0 contract for
[`GetRelationshipAssociatedData`](https://github.com/spatialanalyzer/briosa/issues/556),
omitting `allow_partial_results` or setting it to `false` keeps the strict
response for the three refusals below. The caller receives `DataLoss` with
`OutputRetrievalFailure`, `Completed`, `DoNotReplay` and no result. The error
and each failed row retain `sdk-output-retrieval-failed`. An older server can
ignore the field and return that same failure.

Only `allow_partial_results = true` permits the following incomplete reply.
Briosa binds this choice to the request before dispatch. It changes neither
the MP arguments nor admission, worker execution or replay safety.

- The operation is `GetRelationshipAssociatedData`, on either target. The MP
  result is code `2`. `relationship_type` was retrieved and is not blank.
  `individual_points` was retrieved with at least one point, and every point has
  a nonblank target name. The getters of `point_groups`, `point_clouds` and
  `objects` each returned false. Licensed runs on both targets returned this
  pattern for a new plane fit made from one point group.
- The result holds the type and the points. The three lists are empty in the
  result message, which cannot mark a list as not delivered. Their output rows
  are `Failed` with the diagnostic code `sdk-output-getter-refused`, and the
  other two rows are `Retrieved`. A caller must read the rows before it treats
  one of those lists as empty. A fully retrieved result has all five rows
  in MP order, each `Retrieved` without a diagnostic, even for empty lists.
- `execution.state` is `Succeeded` with code `2`, and the disposition is
  `Completed`. Briosa calls no getter twice and does not run the step again. A
  caller must not replay the call to recover the lists.
- The opted-in incomplete read produces audit event 2004 (Information).
  The strict failure retains event 2005 (Warning). The audit summary and the
  execution log still record output retrieval as `failed`. The execution log
  remains a warning.

If a getter refuses this read, code `4`, no individual points, a missing or
blank type, or a different combination of refusals still leads to
`DataLoss`/`OutputRetrievalFailure`. A malformed list still fails the read.
Every other operation keeps its own failure diagnostics. A getter that throws
stays `SdkCallFaulted`. The worker's private result tells a getter that returned false
from a value it could not decode. The public rows of a failure do not, so the
reviewed result is the only place where a caller sees that a getter was refused.

A refusal does not prove that a list has no entries. On each supported
release a licensed check of Server 0.14.0-dev.2 confirmed this outcome
for one new plane fit through gRPC, the CLI and MCP. Other relationship
shapes remain open. See each target's relationship associated data guide
([2026.1.0529.7](../../targets/2026.1.0529.7/docs/operations/relationship-associated-data.md),
[2024.1.0508.5](../../targets/2024.1.0508.5/docs/operations/relationship-associated-data.md)).

### SDK call faults

An exception from one SDK call is reported with the dedicated failure kind
`SdkCallFaulted` (`OPERATION_FAILURE_KIND_SDK_CALL_FAULTED`). The execution
disposition carries the phase that Briosa can prove. The worker sends a dedicated
private SDK-fault result with that phase and a value-free diagnostic code, never
the exception text:

| Faulting call | Diagnostic code | gRPC status | Disposition | Replay guidance | MP details |
| --- | --- | --- | --- | --- | --- |
| `SetStep` or an input setter | `sdk-call-faulted-before-execute` | `Internal` | `NotStarted` | `DoNotReplay` | none |
| `ExecuteStep` | `sdk-execute-step-faulted` | `Internal` | `StartedOutcomeUnknown` | `ReconcileBeforeReplay` | `ResultUnavailable`, outputs `NotAttempted` |
| `GetMPStepResult` | `sdk-mp-result-retrieval-faulted` | `Internal` | `StartedOutcomeUnknown` | `ReconcileBeforeReplay` | `ResultUnavailable`, outputs `NotAttempted` |
| An output getter after code `2` or `4` | `sdk-output-getter-faulted` | `DataLoss` | `Completed` | `DoNotReplay` | `Succeeded` with code `2`, or `PartialSuccess` with code `4`; each output `Retrieved` or `Failed` with its own code |

Recovery guidance is `None` in every phase. A fault before `ExecuteStep` is not
reported as `SdkArgumentRejected`, because no argument was rejected. It stays
`DoNotReplay` even though nothing executed: the SDK just threw, so automatic
retry into a possibly unhealthy SDK is not safe. Clients refresh SDK state and
retry deliberately. A fault in `ExecuteStep` or `GetMPStepResult` is
`ReconcileBeforeReplay` regardless of the operation's replay safety. A faulted
getter makes only its own output unavailable; the remaining getters still run,
and retrieved outputs are reported as `Retrieved`. Each failed output carries its
own value-free code: `sdk-output-getter-faulted` for the getter that threw,
`sdk-output-retrieval-failed` for a getter that returned no usable value, and
`worker-output-encoding-rejected` for a value the worker could not deliver.

An output-getter fault keeps its kind even when another output's value cannot
cross the private worker channel, for example because it is non-finite or larger
than the response budget. The worker drops only the values that cannot be
encoded, starting with any that cannot be encoded on their own and then the
largest, and keeps the phase, diagnostic code and every output's status. If even
the value-free output list does not fit, the worker withholds per-output
evidence: the error is still `SdkCallFaulted`, and every requested output is
`Failed` with `worker-output-encoding-rejected`. That frame has a fixed size, so
the fault always arrives. Faults before or during execution carry no output
values, so they cannot exceed the bound. Without an SDK call fault, an
undeliverable value still reports `DataLoss`/`OutputRetrievalFailure` with
`worker-output-encoding-rejected`.

`SdkCallFaulted` replaces the interim 0.9.2 mappings, which reported these faults
as `Internal`, `MpResultRetrievalFailure`, or `OutputRetrievalFailure`.

These per-call faults leave the worker STA healthy, so the worker generation stays
in service and the private pipe stays usable. Loss of the SDK process is still
detected by the heartbeat liveness probe. The adapter does not convert faults that
make its own state untrustworthy: a detached COM object, out-of-memory, stack
exhaustion, disposal, a native SEH exception, or an STA thread interrupt. Those
faults, and any fault from the serialized executor itself, stop the worker. It
writes only the exception type and HRESULT to standard error and exits without a
response. The supervisor then retires the generation and reports
`StartedOutcomeUnknown` with worker replacement.

On `targets/2026.1.0529.7`, an execution, interaction-mode, or heartbeat reply
that reports a typed SDK fault with the connected-SA version cleared retires the
worker under that fault (for example `sdk-process-exited`) rather than as an
invalid reply. For an ordinary MP call, the execution outcome and the retirement
incident both preserve the disposition proved by the reply (a command that did
not start stays `NotStarted`, and one that completed stays `Completed`). For the
automatic interaction-mode step, the lifecycle operation fails and the incident
records the step's disposition. A heartbeat retirement carries no command
disposition.

## Public result and error model

Every strongly typed result contains `MpExecutionDetails execution = 1000`. On
an `OK` result its state is `Succeeded` (code `2`) or `PartialSuccess` (code
`4`), and every output row is `Retrieved`, except in the
[one opted-in result](#refused-list-getters-on-one-reviewed-read) that reports
three refused list getters as `Failed`. Successful scalar fields use protobuf presence when absence must remain distinct
from an empty string, zero, or false. Output retrieval details identify the public
field and distinguish `Retrieved`, `NotAttempted`, and `Failed` without containing
the field value.

Non-OK RPCs use a canonical gRPC status and exactly one typed
`OperationError` trailer. That error keeps these dimensions separate:

- failure kind and curated diagnostic code;
- execution disposition;
- worker recovery guidance;
- replay guidance and the operation's reviewed replay safety;
- worker generation;
- MP and output-retrieval details when available; and
- for a validation failure on Server 0.10.2 and later, the first invalid request
  field, as a protobuf field path, and the constraint it did not meet, when the
  failed check belongs to one field.

The error contains no raw arguments or returned values. Status text is generic and
value-free. The validation detail names schema fields only; adding it changed
nothing else about a validation failure. See the
[request validation guide](../../targets/2026.1.0529.7/docs/operations/request-validation.md).

## Execution disposition

Briosa reports whether execution definitely did not start, may have started with
an unknown outcome, or completed:

- `NotStarted` means Briosa can prove the request did not enter SDK command
  execution.
- `StartedOutcomeUnknown` means the request may have entered execution, but Briosa
  cannot prove the final SpatialAnalyzer effect.
- `Completed` means Briosa obtained a trustworthy terminal MP result, even if that
  result was failure or a later output getter failed.

Missing or unspecified disposition is never interpreted as `NotStarted`.

| Condition | Disposition | Typical gRPC status |
| --- | --- | --- |
| Validation, unsupported operation, policy denial, or unavailable before enqueue | `NotStarted` | Request-specific or `Unavailable` |
| Admission capacity exhausted before mapping | `NotStarted` | `ResourceExhausted` |
| Setter rejected before `ExecuteStep` | `NotStarted` | `FailedPrecondition` |
| SDK call faulted before `ExecuteStep` (`SdkCallFaulted`) | `NotStarted` | `Internal` |
| Cancellation or deadline while queued, before the supervisor claims the request | `NotStarted`; the request is abandoned and never sent to the worker | `Cancelled` or `DeadlineExceeded` |
| Cancellation or deadline after the supervisor claims the request | `StartedOutcomeUnknown`; the exchange still drains | `Cancelled` or `DeadlineExceeded` |
| `ExecuteStep` invoked but response lost, watchdog elapsed, or worker failed | `StartedOutcomeUnknown` | `Unavailable` |
| MP result could not be retrieved | `StartedOutcomeUnknown` | `Internal` |
| `ExecuteStep` or `GetMPStepResult` faulted (`SdkCallFaulted`) | `StartedOutcomeUnknown` | `Internal` |
| Retrieved MP partial success (code `4`) | `Completed` | `OK` |
| Retrieved MP failure, or code `4` from a listed operation | `Completed` | `FailedPrecondition` |
| Output getter failed after MP success | `Completed` | `DataLoss` |
| The [reviewed read](#refused-list-getters-on-one-reviewed-read) opted in and matched the three refusals after code `2` | `Completed` | `OK` |
| Output getter faulted after MP success (`SdkCallFaulted`) | `Completed` | `DataLoss` |

## Cancellation, watchdogs, and replacement

Caller cancellation and gRPC deadlines stop that caller from waiting. They never
cancel a synchronous COM call. Each admitted request leaves the queued state
exactly once, by one atomic transition: either its caller abandons it, or the
supervisor's single consumer claims it to resolve or dispatch it.

- **Abandoned.** When cancellation or the deadline arrives while the request is
  still queued, the caller wins the transition. Only such a request's RPC fails
  with `NotStarted`: failure kind `CallerCancelled` or `CallerDeadlineExceeded`,
  diagnostic `queued-request-abandoned`, and replay guidance `MayReplay`. The
  request is never sent to the worker. Abandonment immediately frees its
  queue slot, if still held, and releases the command and its byte reservation.
  This also applies after dequeue while the consumer waits to claim the request.
- **Claimed.** Once the consumer has claimed the request, cancellation only ends
  the caller's wait. The RPC fails with `StartedOutcomeUnknown` and diagnostic
  `client-wait-cancelled`, even if the consumer then resolves the request before
  dispatch. A dispatched exchange drains under its execution budget and resolves
  with its own typed outcome, and the queue reads every worker response so the
  private pipe cannot become desynchronized.

Briosa never retries either request. The supervisor records one resolution per
admitted request (`ExecutionResolved`): an abandoned request has disposition
`not_started` and diagnostic `queued-request-abandoned`. A gRPC client that
cancels or exceeds its deadline does not receive the server's typed detail, so
its own call cannot tell abandonment from dispatch. It treats the outcome as
unknown and reconciles before any caller-initiated replay; the server audit
records which transition happened. Server shutdown races abandonment in the same
way: once shutdown closes admission, each request still queued is resolved
exactly once, either by its caller's abandonment or as `Unavailable` with
`NotStarted`, and none is dispatched.

A caller that cancelled receives failure kind `CallerCancelled` with gRPC
`Cancelled`. A caller whose gRPC deadline had passed when the server reported the
interruption receives `CallerDeadlineExceeded` with `DeadlineExceeded`. A
cancellation token does not say why it was cancelled, so the server compares the
call's deadline with the current time. Lifecycle requests use the same rule and
the two caller kinds of their own failure enums (see
[runtime boundary](runtime-boundary-and-lifecycle.md#execution-channel-verification)).

The independent execution watchdog protects worker availability. Its budget is
chosen on the server from the request's effective duration class (`quick`,
`long_running`, or `interactive`): the operation's reviewed class, escalated to
`interactive` when an admitted request turns on operator UI, and never shorter
than the reviewed class's budget. An operation without a reviewed class is not
executed.
The readiness probe and worker startup have separate bounds. When the watchdog
expires, the supervisor terminates the worker process tree and requires an explicit
generation-checked SDK recovery request. There is no automatic restart budget.
The affected operation remains
`StartedOutcomeUnknown`. A watchdog timeout is not reported as the caller's
deadline, and worker replacement does not establish the interrupted command's
result.

A SpatialAnalyzer modal dialog can hold an MP until an operator dismisses it
([#313](https://github.com/spatialanalyzer/briosa/issues/313)). When a bound
elapses (the execution watchdog, the readiness probe, or the interaction mode
step), the supervisor checks whether a modal dialog of the exact-target
SpatialAnalyzer process is open. It reads window ownership, visibility, enabled
state and class only, never window text or input, and it never dismisses the
dialog. If one is open, the diagnostic is `sa-modal-dialog-open` instead of the
generic timeout code. While more than one exact-target instance is running, the
connected instance is unknown, so the generic code remains. For an MP, the
failure kind stays `WorkerWatchdogTimeout`
with `StartedOutcomeUnknown`, and recovery guidance is
`OperatorInterventionRequired`, because the dialog still blocks SpatialAnalyzer
after the worker is replaced. A readiness probe held by a dialog requires
operator recovery and no longer suggests a competing SDK client.

The optional server setting `Briosa:SpatialAnalyzer:InteractionMode` (default
`Unchanged`) sets SpatialAnalyzer's Interaction Mode after every successful
Connect, before readiness is published, and audits each attempt. The step shares
the readiness probe's bound, so it does not lengthen a Connect's worst case.
Under `Silent`, the licensed probe sessions saw the observed state-triggered
dialogs become an immediate MP failure on both targets, while operator prompts
still worked. SpatialAnalyzer keeps the mode across restarts and has no getter
for it. See each target's Windows package guide.

### Calls refused on a retired generation

> **Proposed for Server 0.14.0.** This subsection describes a change that is
> not in a published release. Server 0.13.1 behavior is stated in its last
> paragraph.

A watchdog expiry, a worker failure, or a failed start can retire a generation.
The supervisor refuses any later admitted MP call on that generation before
dispatch. A call still queued behind the interrupted one receives the same
refusal, even when explicit recovery closes the old queue. Requests rejected
earlier by validation or admission policy keep their own errors.

`GetSpatialAnalyzerSdkState` reports `sdk_state` `FAULTED` and `recovery_state`
`RECOVERY_AVAILABLE` as long as explicit recovery can replace the generation.
In that state the refusal is one fixed combination.

| Field | Value |
| --- | --- |
| gRPC status | `Unavailable` |
| Failure kind | `WorkerUnavailable` |
| Diagnostic code | `sdk-recovery-required` |
| Execution disposition | `NotStarted` |
| Recovery guidance | `WorkerReplacement` |
| Replay guidance | `MayReplay` |
| Worker generation | The retired generation |

`WorkerReplacement` names the action that clears the refusal. Waiting does not
clear it, because readiness cannot return on a retired generation. The lifecycle
owner reads the lifecycle state and sends `RecoverSpatialAnalyzerSdk` with the
reported generation and mode `REPLACE_WITHOUT_REPLAY`. A request that names
another generation fails with `Aborted` and `sdk-generation-stale` and changes
nothing. The replacement generation starts disconnected, so a call sent before
the next Connect is refused with `WaitForReadiness`, as after any start.

`NotStarted` and `MayReplay` describe the refused call only. That call never
reached the worker, so its caller may send it again once a replacement
generation is ready. A call that was interrupted when the generation was
retired keeps its own `StartedOutcomeUnknown` outcome and its own replay
guidance. Recovery never sends it again, and `last_incident` in the lifecycle
state keeps its record after the replacement. First-party clients send neither
call again automatically.

The pairing holds in both directions. An MP refusal carries
`sdk-recovery-required` only in this combination, and a call that did not start
names `WorkerReplacement` only with this diagnostic. The failure kind is
`WorkerUnavailable` whatever connection state the retired generation last
reported, because the refusal is no finding about SpatialAnalyzer.

If explicit recovery is unavailable, use the lifecycle state to distinguish a
wait from an operator hold. Each row below is `Unavailable` with `NotStarted`
and `MayReplay`.

| State | Lifecycle `recovery_state` | MP refusal |
| --- | --- | --- |
| Never started, or stopped | `NOT_REQUIRED` | `WorkerUnavailable` with `WaitForReadiness` |
| Started and disconnected | `NOT_REQUIRED` | `SpatialAnalyzerUnavailable` with `WaitForReadiness` |
| Operator hold on the connection, such as a quarantined target | `OPERATOR_ACTION_REQUIRED` | `SpatialAnalyzerUnavailable` with `OperatorInterventionRequired` |
| Exit unconfirmed or resources unreleased with a connection | `OPERATOR_ACTION_REQUIRED` | `SpatialAnalyzerUnavailable` with `OperatorInterventionRequired` |
| Cleanup blocked before a connection was available | `OPERATOR_ACTION_REQUIRED` | `WorkerUnavailable` with `OperatorInterventionRequired` and `sdk-operator-action-required` |

When a failed start leaves no connection, Server 0.13.1 can advise waiting
even though the SDK reports an operator hold. Server 0.14.0 uses the same
cleanup evidence for the refusal as for the lifecycle state. No connection
identity is inferred. A queue reservation from an older generation inherits
neither a replacement's connection nor its recovery guidance.

Server 0.13.1 reports `sdk-recovery-required` when the supervisor refuses a
call because its generation needs replacement. It pairs that code with
`WaitForReadiness` and either `SpatialAnalyzerUnavailable` or
`WorkerUnavailable`. If recovery closes the queue while a call waits for
the execution gate, that call can instead receive `worker-supervisor-stopping`
and `WaitForReadiness`. Check `GetSpatialAnalyzerSdkState` before deciding
whether to request recovery.

## Replay safety

Every handwritten operation has an explicit exact-target replay-safety
classification:

- `Safe`: reviewed evidence establishes that replay is safe for the exact contract;
- `Unsafe`: replay can duplicate or compound effects; or
- `Unknown`: evidence is insufficient and automatic behavior treats it as unsafe.

A read-only label alone does not establish replay safety if a command changes
selection, caches, active state, measurement state, or an external resource.
Mutating operations start as `Unknown` unless exact evidence supports a stronger
claim.

Thin clients do not automatically replay `StartedOutcomeUnknown` operations by
default. Recovery of worker availability and permission to replay are independent
decisions. An output-getter failure after MP success never justifies replay merely
to recover the missing output, whether the RPC failed or returned the
[reviewed result](#refused-list-getters-on-one-reviewed-read), and a partial
success is never replayed to change its outcome.

## Global-state and workflow isolation

The initial deployment is single-tenant per worker/SpatialAnalyzer target: one
mutually trusting application or coordinated application group. Briosa does not
isolate unrelated local callers or provide independent SpatialAnalyzer sessions.

Each operation also has an execution scope:

- `SelfContained` completes within one serialized MP sequence;
- `GlobalStateRead` depends on named application-global state;
- `GlobalStateMutation` changes global state within one RPC; or
- `ExclusiveWorkflow` requires ownership across several RPCs or an interactive or
  device session.

Unknown scope fails closed. `ExclusiveWorkflow` operations remain unsupported
until a separate lease/session design defines authenticated ownership, lifetime,
renewal, fairness, disconnect behavior, revocation, worker-generation binding,
audit behavior, and denial semantics. Callers sharing a target must currently
coordinate application-global state outside Briosa.

See the target-local [workflow isolation guide](../../targets/2026.1.0529.7/docs/operations/workflow-isolation.md)
for operator-facing implications.
