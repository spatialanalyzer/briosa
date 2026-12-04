# Health and discovery

Briosa exposes the standard gRPC health service and a read-only core discovery service. Reading either service does not invoke another SpatialAnalyzer MP command. A freshly started server is live but not MP-ready; readiness reflects verification performed only after explicit SDK startup and connection for the current generation.

## Development-only reflection

A Debug build exposes standard gRPC server reflection only when the ASP.NET Core environment is `Development`. Registration and endpoint mapping both enforce the runtime environment check, while the server's Debug compilation controls whether the reflection implementation exists at all. Production and other runtime environments do not map the service, and the Release package excludes both the reflection host and protocol assemblies from its dependency closure.

Reflection describes every mapped health, discovery, and exact-target service. A reflected method is not an enabled capability: reflection never invokes a worker, changes readiness, supplies identity evidence, or bypasses request validation and the admission policy. Treat `ListCapabilities` as the authority for the current process's admitted operation set.

Without reflection, a tool such as `grpcurl` can describe and call a packaged server from the protobuf descriptor set that the Windows package ships at `descriptor/briosa.protoset`. It is the same file as in the protocol artifact for the same release; see the Windows package guide (`README.md` in the package). Like reflection, it describes the schema, not the admitted operations.

## Health checks

Use a standard `grpc.health.v1.Health` client with one of these service names:

| Service name | Meaning |
| --- | --- |
| `briosa.liveness` | The public Briosa host is serving. SpatialAnalyzer and worker state do not affect it. |
| `briosa.readiness` | The worker is control-ready, attached to SpatialAnalyzer, has completed the bounded execution-channel probe for its current generation, and has exact-match evidence for both runtime identities. |

The standard empty service name returns the aggregate health state. Deployment probes should use the explicit names so a SpatialAnalyzer outage does not restart an otherwise healthy public host.

### Execution-channel verification

Live SA 2026.1.0529.7 experiments showed that a second SDK client can report a successful `ConnectEx` while blocking indefinitely in `ExecuteStep`. No repeat of this experiment is recorded for SA 2024.1.0508.5. This target applies the same rule: Briosa treats successful attachment as `Unverified` and does not admit ordinary MP work.

After an explicit connect request and an exact-match activated-SDK check, the server sends a dedicated private verification request once per SDK attachment. A known activated-SDK mismatch rejects public Connect before attachment with `FAILED_PRECONDITION`, `IDENTITY_MISMATCH`, diagnostic `activated-sdk-version-mismatch`, and guidance `CORRECT_ENVIRONMENT`. An attachment whose SDK identity is unavailable reports `runtime-identity-not-ready` on Connect, and a pre-connected Start that cannot probe succeeds with a supervised, unverified worker and diagnostic `worker-ready-identity-not-ready`. No probe is sent in any of these cases. Only the readiness probe supplies a connected-SA version; a worker `Ready` or `Connect` reply that already claims one is refused (`worker-startup-failed` or `sdk-connection-control-failed`). Otherwise the worker performs the worker-internal MP step `Make a System String` (`String Content` = `SA Version`, no format string) through the normal SDK sequence on its owning STA. Because the probe is internal to the worker, public operation policy (including denying `construction_operations.make_system_string`), auditing, and duration classes do not apply to it; the public `GetWorkingDirectory` and `MakeSystemString` RPCs are unchanged. The worker checks MP result code `2` and the expected output shape, then strictly matches the entire returned text by ordinal ASCII comparison against `SA `, four dot-separated groups of 1 to 8 ASCII digits (keeping vendor zero padding such as `0508`), and ` ( x64 )`, at most 128 characters. The raw text is discarded inside the worker, never logged, and never leaves the worker; only the canonical four-part version is published.

An SDK fault, `ExecuteStep` returning false, an MP result that is not retrieved or whose code is not `2` (including an SA release without the `SA Version` choice, which surfaces as a probe failure rather than a mismatch), or an output that is not retrieved or has the wrong shape is a terminal probe failure (`OPERATOR_RECOVERY_REQUIRED`, with the existing diagnostic codes). When the probe completes with code `2`: a recognized version matching the target arms `EXECUTION_READY`; a recognized version differing from the target holds the attachment back; unrecognized text leaves the connected-SA version unavailable, logs server warning event `1204` (`ConnectedSaVersionUnrecognized`, recording only the worker generation and whether a matching attestation is configured), and arms `EXECUTION_READY` only if a matching connected-SA attestation is configured, otherwise holding the attachment back. A held-back attachment is not a fault: the worker stays alive, answers heartbeats, and stops cleanly with worker state `READY`, execution readiness `UNVERIFIED`, and diagnostic `runtime-identity-not-ready` (a pre-connected Start succeeds with that supervised, unverified state; Connect fails with `FAILED_PRECONDITION`, `IDENTITY_MISMATCH`, and guidance `CORRECT_ENVIRONMENT`, and Reconnect on that attached generation also reports `IDENTITY_MISMATCH` with guidance `STOP_SDK_FIRST`); no interaction-mode or ordinary MP command is sent. For a recognized mismatch, stop the SDK, run the matching SpatialAnalyzer as the SDK owner, and start and connect again. If event `1204` (`ConnectedSaVersionUnrecognized`) identifies unrecognized text, independently verify the running SA version; if it is the exact target, configure or correct the connected-SA attestation version/reference pair, restart the Briosa host to load it, then start the SDK and connect. The runtime connected-SA version belongs to one attachment: the worker clears it on SDK loss, fault, a new connection attempt, stop, or worker replacement, and keeps it across an idempotent Start or Connect. The server's published state also drops the connected-SA version as soon as a worker generation starts stopping (the supervisor publishes `Stopping` before sending Stop to the worker, so discovery no longer shows `VERIFIED_MATCH` or `VERIFIED_MISMATCH` while the worker process is still exiting), as well as when the generation is retired, quarantined, left with incomplete cleanup, or stopped. Discovery then shows `UNAVAILABLE` (or a configured attestation, if any), while earlier history snapshots keep the version they observed. `Briosa:Worker:ReadinessProbeTimeout` (default 30 seconds) bounds an issued exchange independently of operation execution budgets, and published `lifecycle_bounds` are unchanged; see [the Windows package guide](https://github.com/spatialanalyzer/briosa/blob/main/targets/2024.1.0508.5/docs/operations/windows-package.md#worker-time-bounds). A probe timeout, worker exit, SDK-engine exit, or lost response closes admission and records a faulted generation. After any required operator action, call `RecoverSpatialAnalyzerSdk` with that generation and `REPLACE_WITHOUT_REPLAY`, then explicitly connect the disconnected replacement. Recovery never replays the interrupted operation. Caller cancellation or a gRPC deadline does not interrupt an issued probe: it finishes under its own bound, and the caller refreshes state with `GetSpatialAnalyzerSdkState`.

## Server information

`briosa.DiscoveryService/GetServerInfo` returns:

- Briosa and protocol build coordinates;
- the configured exact SpatialAnalyzer target;
- stable protocol package, exact SA target, and interop fingerprint;
- safe worker, SDK connection, and execution-readiness states;
- the target-isolation mode (`single_tenant` for the current release);
- whether MP requests are currently ready;
- the effective [lifecycle bounds](#lifecycle-bounds), in milliseconds; and
- the [configured interaction mode](#configured-interaction-mode).

The response carries separate evidence objects for the activated SDK engine/type library and connected SpatialAnalyzer application. Each contains an optional version plus:

- a source: `UNAVAILABLE`, `RUNTIME_VERIFICATION`, or `OPERATOR_ATTESTATION`; and
- a match state: `UNAVAILABLE`, `EXACT_MATCH`, or `MISMATCH`.

The configured target is never substituted for an unobserved runtime version. Runtime verification takes precedence for its own claim in both directions, so a configured attestation cannot hide a runtime mismatch and an attestation naming another release does not block a runtime-verified match. On a matching station, discovery reports `RUNTIME_VERIFICATION` and `VERIFIED_MATCH` (earlier server releases reported `OPERATOR_ATTESTATION` and `OPERATOR_ATTESTED_MATCH`). On a held-back attachment, discovery reports the observed canonical version with `VERIFIED_MISMATCH`, `UNAVAILABLE` when the probe returned unrecognized text with no attestation, or the configured version with source `OPERATOR_ATTESTATION`, match state `MISMATCH`, and legacy state `OPERATOR_ATTESTED_MISMATCH` when the probe returned unrecognized text with a non-matching attestation (leaving the application's runtime version unknown). A runtime-verified connected-SA version is always in canonical four-part form; an operator-attested connected-SA version is shown exactly as it was configured, and if it is not the target's exact version text it is always a mismatch and never admits MP work. The legacy connected-version fields mirror the effective connected-SA claim for older clients and retain distinct runtime-verified and operator-attested states.

### Operator attestation when runtime evidence is unavailable

The production adapter observes the file/product version of the SDK process uniquely created during activation (without inferring it from COM registration or the configured target), and in Server 0.12.0 and later on this target the readiness probe reads the connected SA application's version at runtime via `Make a System String` (`SA Version`). On a normal matching station, no operator attestation is required. Earlier servers could admit a different SA release on the strength of a target-version attestation; when this probe recognizes a different release, Briosa refuses MP work even with that attestation. The 2024 probe passed a local licensed check on a matching station on 2026-12-02 and stays **Provisional** until the vendor confirms the version text it reads. See the [SA 2024 validation record](https://github.com/spatialanalyzer/briosa/blob/main/targets/2024.1.0508.5/docs/development/sa2024-compatibility.md). Operator attestation remains an optional fallback only when runtime evidence is unavailable: for the activated SDK if its process version cannot be observed, or for the connected SA if the readiness probe returns MP code `2` with text in an unrecognized format. If either effective identity is missing or mismatched, Briosa remains live but fails readiness and rejects MP admission with a not-started unavailable outcome. An operator may attest either claim independently; omit both pairs when runtime verification succeeds:

```json
{
  "Briosa": {
    "SpatialAnalyzer": {
      "Identity": {
        "ActivatedSdk": {
          "OperatorAttestation": {
            "Version": "2024.1.0508.5",
            "Reference": "change-record:SDK-identity-review"
          }
        },
        "ConnectedSpatialAnalyzer": {
          "OperatorAttestation": {
            "Version": "2024.1.0508.5",
            "Reference": "change-record:SA-install-review"
          }
        }
      }
    }
  }
}
```

Each configured claim requires both `Version` and `Reference`; a partial pair fails startup. The reference identifies separately retained evidence and must not contain a path, credential, license value, or sensitive host detail. It is validated for presence but never returned by discovery or written to default logs. Record the version actually supported by the evidence rather than copying the package target as an assumption. See the [runtime boundary](https://github.com/spatialanalyzer/briosa/blob/main/docs/architecture/runtime-boundary-and-lifecycle.md) for precedence and release-gate limits.

Debug source hosting enables the standard .NET user-secrets provider for these same four keys. User-secrets keeps the local values out of tracked settings and launch profiles, but it is not an evidence vault; retain the independently established evidence elsewhere. Release builds do not carry the user-secrets project identity. The complete source command and configuration procedure is tracked in issue #120.

### Lifecycle bounds

`lifecycle_bounds` reports the server's lifecycle allowances, in milliseconds. The server computes each value from the same bounds it enforces (see [worker time bounds](https://github.com/spatialanalyzer/briosa/blob/main/targets/2024.1.0508.5/docs/operations/windows-package.md#worker-time-bounds)), adds the parts first, and then rounds up to a whole millisecond once. It reads only server configuration, so it is the same before the SDK starts, while SpatialAnalyzer is disconnected, and while it is connected.

Server 0.10.1 and later publish it. Server 0.10.0 does not, and a client then keeps its own fixed waits. The 0.5.0 clients ignore the field and work with Server 0.10.1 unchanged.

The first six allowances, `start_sdk_milliseconds` to `close_owned_spatial_analyzer_milliseconds`, cover individual lifecycle operations; the two startup allowances size a startup of several requests and are not server deadlines; `host_graceful_shutdown` describes the host's graceful shutdown cancellation window. Each covers only the server's own work, from the event in the table. None includes network or transport time, and none promises that a response reaches the caller or that any process exits within it. In the formulas, `S` is `Briosa:Worker:StartupTimeout`, `P` is `Briosa:Worker:ReadinessProbeTimeout`, `A` is `Briosa:SpatialAnalyzer:ApplicationStartupTimeout`, and `B` is `Briosa:SpatialAnalyzer:ApplicationShutdownTimeout`. The heartbeat timeout and the worker shutdown timeout are fixed at 5 seconds each.

| Field | Covers | Computed as | Default |
| --- | --- | --- | --- |
| `start_sdk_milliseconds` | `StartSpatialAnalyzerSdk`, from acceptance to its typed outcome. Includes the readiness check when the new worker reports an already attached SDK, and forced worker cleanup after a failure. Excludes a request rejected for its state. | `S + P + 5 s` | 45,000 |
| `launch_spatial_analyzer_milliseconds` | `LaunchSpatialAnalyzer`, from the moment the process has started until its main window is ready, the process is seen to exit, or the allowance expires. Expiry does not close the application. Excludes the checks before the process starts. | `A` | 30,000 |
| `connect_spatial_analyzer_milliseconds` | `ConnectToSpatialAnalyzer` and `ReconnectToSpatialAnalyzer`, from acceptance to the typed outcome: `ConnectEx`, the readiness probe with the configured interaction mode, the application association, a liveness check when one falls due, and forced worker cleanup after a failure. Excludes waiting behind a launch in progress. | `2 × S + P + 10 s` | 60,000 |
| `recover_sdk_milliseconds` | `RecoverSpatialAnalyzerSdk`, from acceptance to the replacement's typed outcome: the old worker's drain and cleanup, then the replacement's start. Excludes any later Connect; recovery never replays a command. | `S + P + 15 s` | 55,000 |
| `stop_sdk_milliseconds` | `StopSpatialAnalyzerSdk`, from the start of the worker stop, after any MP command in flight has finished, to the typed stop or cleanup outcome, which can report that cleanup did not complete. Excludes that command's execution budget and any wait before the stop is accepted. | `15 s` | 15,000 |
| `close_owned_spatial_analyzer_milliseconds` | `CloseOwnedSpatialAnalyzer`, from the moment the application accepts the close request until the process is seen to exit, the allowance expires, or the caller cancels. The server never forces the application to end. Excludes the checks before the close request. | `B` | 30,000 |
| `startup_with_launch_milliseconds` | A sizing rule, not a deadline the server enforces: the ordinary Start of a disconnected SDK, then the launch, then Connect. Excludes the client's own server startup, discovery, and round trips, which a client adds as its margin. | `3 × S + P + A + 10 s` | 100,000 |
| `startup_without_launch_milliseconds` | The same sizing rule without the launch. | `3 × S + P + 10 s` | 70,000 |
| `host_graceful_shutdown` | The most a graceful stop of the server host may wait, from the moment the host stop begins. See below. | `A` + the longer of Connect and Recover + `15 s`, or the host's own longer setting | 105,000 |

`host_graceful_shutdown` holds one of two values:

- `finite_milliseconds`: a positive limit. A stop can finish sooner, or be cancelled sooner. An MP command still in flight counts against it, and expiry does not prove that the worker was released or that any process exited (see [server shutdown](https://github.com/spatialanalyzer/briosa/blob/main/targets/2024.1.0508.5/docs/operations/windows-package.md#worker-time-bounds)). A longer shutdown timeout configured for the host itself, such as the ASP.NET Core `shutdownTimeoutSeconds` setting, is published as configured.
- `unbounded`: the host is configured with no graceful shutdown time limit.

A finite host value is omitted if its ceiling exceeds 4,294,967,294 ms (about 49.7 days); `host_graceful_shutdown` is then absent. The server still starts with that value.

A client treats an absent or zero allowance, an absent `host_graceful_shutdown`, or a limit it does not recognize as unavailable, never as unbounded, and keeps its own default for that purpose only. A missing host bound does not make a usable startup allowance unavailable.

### Configured interaction mode

`configured_spatial_analyzer_interaction_mode` reports the [`Briosa:SpatialAnalyzer:InteractionMode`](https://github.com/spatialanalyzer/briosa/blob/main/targets/2024.1.0508.5/docs/operations/windows-package.md#spatialanalyzer-interaction-mode) setting: `UNCHANGED`, `SILENT`, `AUTOMATIC`, or `MANUAL`. It is server configuration only, published whether or not SpatialAnalyzer is connected. SpatialAnalyzer has no getter for its interaction mode, so Briosa never reads the value back, and an operator or a `SetInteractionMode` call can change SpatialAnalyzer's mode at any time. `UNCHANGED` means that the server never sets the mode. The setting is separate from the MP and MP dialog interaction modes.

`SILENT`, `AUTOMATIC`, and `MANUAL` correspond by name to the `SaInteractionMode` values that `SetInteractionMode` takes. Their numbers differ, so map them by name, never by number.

Server 0.10.1 and later report a known value. Server 0.10.0 leaves the field `UNSPECIFIED`. A client reports that value, or any value it does not recognize, as unknown. The 0.5.0 clients ignore the field and work with Server 0.10.1 unchanged.

## Capabilities

`briosa.DiscoveryService/ListCapabilities` lists only handwritten operations registered in the current build, supported by the current isolation mode, and enabled by runtime policy. The packaged `standard` admission profile, narrowed or widened by configured flags and overrides, decides the list; a missing profile fails startup. Unknown and `exclusive_workflow` scopes are not advertised in the current `single_tenant` mode. Entries are ordered by operation ID.

The response reports the active policy:

| Field | Meaning |
| --- | --- |
| `admission_profile` | The resolved profile name: `read-only`, `standard`, `device`, or `full`. |
| `policy_fingerprint` | The value-free `sha256:<hex>` policy fingerprint that startup also records in the audit log. It covers every admission input: the policy semantics version, the profile and its definition, the isolation mode, flag settings, overrides, and for every registered operation its descriptor metadata (MP step, effect, replay safety, execution scope, and author risk flags), reviewed classification, and request options. Any change to an input changes the fingerprint, and two servers with equal fingerprints make the same static admission decisions. It never reveals a configured value. |

Each entry includes its stable operation ID, gRPC service and RPC, fully qualified method, [MP step](#mp-step), reviewed read-only/mutating/unknown effect classification, replay safety, and execution scope, plus its reviewed classification row from [`OperationClassification.cs`](https://github.com/spatialanalyzer/briosa/blob/main/targets/2024.1.0508.5/src/Briosa.Server/Security/OperationClassification.cs):

| Field | Values |
| --- | --- |
| `risk_flags` | Zero or more of the closed vocabulary, in declaration order: `FILESYSTEM_METADATA`, `FILESYSTEM_READ`, `FILESYSTEM_WRITE`, `FILESYSTEM_DELETE`, `DESTRUCTIVE`, `CODE_EXECUTION`, `PHYSICAL_MOTION`, `DEVICE_SESSION`, `DEVICE_CONFIG`, `INTERACTIVE_UI`, `EXTERNAL_IO`. An empty list means no reviewed risk applies. |
| `duration_class` | `QUICK`, `LONG_RUNNING`, or `INTERACTIVE`. It selects the server execution budget; see [worker time bounds](https://github.com/spatialanalyzer/briosa/blob/main/targets/2024.1.0508.5/docs/operations/windows-package.md#worker-time-bounds). |
| `validation_status` | `NO_RECORDED_GAP`, `FIXTURE_PENDING`, or `AT_RISK_UNVALIDATED`. It is informational and never affects admission. |
| `admission` | `ADMITTED` for every entry of the default response. |
| `policy_denial` | Only on a denied entry; see the denial table below. Server 0.10.1 and later send it. |
| `request_options` | The operation's reviewed request options; see [request options in discovery](#request-options-in-discovery). Server 0.10.1 and later send it on every entry, with an empty list when no option applies. |

Server 0.10.0 sends neither `policy_denial` nor `request_options`, and clients built for Server 0.10.0, such as the 0.5.0 clients, ignore both. A client that reads them treats an absent `request_options` as "not described", never as "no options".

### MP step

`mp_step` is the exact name of the SpatialAnalyzer MP command that the operation executes, for example `Get Working Directory` for `file_operations.get_working_directory`. It comes from the handwritten operation registration that the server runs, so a person or tool that knows an MP command can find its operation, and its gRPC method, by that name. It names the command only and never carries an argument or result value.

Server 0.10.2 and later set it on every entry, admitted or denied. Earlier servers leave it empty, and clients that predate the field ignore it. It never affects admission. `policy_fingerprint` already covered each operation's MP step, so reporting the step left the fingerprint unchanged.

Discovery advertises the static row. A request option can still turn on operator UI or leave device work running at call time; the server then decides that request with the added `interactive_ui` flag or as an exclusive workflow, and can deny an advertised operation. See [request options](https://github.com/spatialanalyzer/briosa/blob/main/targets/2024.1.0508.5/docs/operations/command-policy-and-auditing.md#request-options).

Set `include_denied` to `true` to list every registered operation instead, so a client can explain why one is unavailable. Admitted entries are unchanged. Each denied entry carries its classification row and the precedence step that denied it:

| `admission` | Denied by |
| --- | --- |
| `DENIED_UNREVIEWED` | Unreviewed classification metadata. Its `risk_flags` are empty and its classes are `UNSPECIFIED`. |
| `DENIED_EXCLUSIVE` | An exclusive workflow, which no setting admits in the `single_tenant` mode. Its execution scope is `EXCLUSIVE_WORKFLOW`. |
| `DENIED_OVERRIDE` | A per-operation `deny` override. |
| `DENIED_FLAG` | A risk flag set to `deny`. |
| `DENIED_PROFILE` | The profile, widened by flags set to `allow`, does not admit every risk flag, or the `read-only` effect filter excludes the operation. |

A denied entry is not callable; the call returns the typed `PermissionDenied` outcome. The denial reason names a precedence step, never a configured value.

On Server 0.10.1 and later, each denied entry also carries `policy_denial`, the same detail that a denied call carries in its typed error (see [typed denial detail](https://github.com/spatialanalyzer/briosa/blob/main/targets/2024.1.0508.5/docs/operations/command-policy-and-auditing.md#typed-denial-detail)):

| `policy_denial` field | Meaning |
| --- | --- |
| `rule` | `PROFILE`, `FLAG`, `OVERRIDE`, `EXCLUSIVE`, or `UNREVIEWED`: the same step as the denied `admission` value with the same suffix. Match the two by name, because their numbers differ. |
| `denied_flag` | Only for `FLAG`: the flag set to `deny`, as the lowercase suffix of its `risk_flags` value, for example `filesystem_write` for `FILESYSTEM_WRITE`. When several of the operation's flags are set to `deny`, it names the first in `risk_flags` order. A newer server can name a flag that an older client does not know. |
| `admission_profile` | Only for `PROFILE`: the active profile. A profile denial names no flag, because the profile or its `read-only` effect filter can exclude an operation for more than one reason. |
| `request_option_field` | The request field that decided, when a request option did. An entry's own row decision never names one. |

Discovery never reports `CALLER_PROFILE` or `CALLER_FLAG`, or the caller fields of the detail. It does not read the `briosa-caller-restriction` header, so it lists the server's own decisions; a call that sends the header can be denied for an operation listed as admitted (see [caller restriction](https://github.com/spatialanalyzer/briosa/blob/main/targets/2024.1.0508.5/docs/operations/command-policy-and-auditing.md#caller-restriction)).

### Request options in discovery

On Server 0.10.1 and later, `request_options` lists the operation's reviewed request options, in no particular order. Each option has:

| Field | Meaning |
| --- | --- |
| `field_name` | The request field, by its protobuf name. |
| `effect` | `INTERACTIVE_UI`: the request opens or blocks on operator UI, so it gains `interactive_ui` and the `INTERACTIVE` duration class. `BACKGROUND_WORK`: the call returns while work keeps running, so the request is an exclusive workflow. |
| `condition` | `WHEN_TRUE`, `WHEN_FALSE`, `WHEN_PRESENT`, `WHEN_NON_EMPTY`, or `WHEN_ONE_OF`. For `WHEN_ONE_OF`, `enabling_enum_values` lists the enum value names that turn the effect on, and any enum number the server does not recognize turns it on too. |
| `omission` | `DOES_NOT_ACTIVATE`; `ACTIVATES`, when omitting the field turns the effect on, as for `display_view_control`; or `REQUIRED`. Required by request mapping: if mapping is reached, omission fails validation before worker dispatch. |
| `admission`, `policy_denial` | What the active policy decides for a request that turns on this option alone, with every other option inactive. |

The options of an admitted operation appear in the default response too. For example, under `standard` the default response lists `QueryPointsToObjects` as `ADMITTED`, and its `show_results_dialog` option as `DENIED_PROFILE` with `request_option_field` set. The per-option decision answers that one question only. The server decides a request that turns on several options with all of them together, and then names the first option of the deciding effect in its reviewed order. When the operation's own row is denied, an option can keep that decision without naming a field, or change it when a step of higher precedence applies: a `BACKGROUND_WORK` option is `DENIED_EXCLUSIVE` even when an override denies the operation. Clients do not pre-validate requests from this description; the server still decides each request.

Serialization covers one MP sequence, not a workflow spanning RPCs. See the [workflow-isolation guide](https://github.com/spatialanalyzer/briosa/blob/main/targets/2024.1.0508.5/docs/operations/workflow-isolation.md) before coordinating multiple operations through one target.

Discovery does not expose hostnames, ports, process IDs, status codes, raw diagnostics, license information, credentials, MP arguments, returned values, or the complete installed SpatialAnalyzer command inventory.
