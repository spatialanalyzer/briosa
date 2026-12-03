# Workflow isolation

Briosa's current target-isolation mode is `single_tenant`. One worker and its SpatialAnalyzer target belong to one mutually trusting application or coordinated application group. Briosa does not provide independent sessions between unrelated callers, even when the endpoint is bound to loopback.

The worker queue serializes each complete MP sequence. It does not reserve application-global state between separate RPCs. Callers in the same tenant must therefore coordinate changes to working frames, active collections and files, selections, view state, instrument state, and similar SpatialAnalyzer context. Unrelated tenants require separate Briosa worker/SpatialAnalyzer targets.

`DiscoveryService/GetServerInfo` reports the target-isolation mode. `ListCapabilities` reports each enabled operation's reviewed execution scope:

| Execution scope | Contract in single-tenant mode |
| --- | --- |
| `self_contained` | All state needed for correctness is contained in one serialized MP sequence. |
| `global_state_read` | Reads documented target-global state. The tenant coordinates concurrent mutations. |
| `global_state_mutation` | Changes documented target-global state and completes within one RPC. The tenant coordinates dependent calls. |
| `exclusive_workflow` | Requires ownership across RPCs, such as a device, trapping, watch, robot, or appliance session. Denied under every profile, flag, and override because leases are not implemented. |
| `unknown` or unspecified | Denied because the isolation review is incomplete. |

An operation can appear in capability discovery only when it has a reviewed classification row and descriptor scope, the current isolation mode supports it, and the runtime admission profile, flags, and overrides enable it. A row whose isolation class is `ExclusiveWorkflow` makes `exclusive_workflow` the operation's effective scope; no profile, flag, or `allow` override can bypass the isolation denial. A discovery request with `include_denied` lists such an operation with admission `DENIED_EXCLUSIVE`.

## Command-family inventory

The following inventory is an implementation guide, not a blanket classification. Exact command semantics can move an operation into a stricter scope, so every handwritten operation still requires an operation-specific isolation review. The reviewed per-operation record is the classification table, [`OperationClassification.cs`](../../src/Briosa.Server/Security/OperationClassification.cs): its `ExclusiveWorkflow` rows are the operations denied in single-tenant mode.

| Family | Typical global state or lifetime | Promotion expectation |
| --- | --- | --- |
| Working directory, units, language, backup, logging, wildcard, and other application settings | Process-wide settings | `global_state_read` or `global_state_mutation`; document the named setting and coordination requirement. |
| Active collection/file, working frames, selections, relationships, object visibility, and view state | Active document and application context | Usually `global_state_read` or `global_state_mutation`; require deterministic cleanup or restoration where applicable. |
| Collection objects, geometry, dimensions, analysis, variables, vectors, and reports | Named objects in a shared collection | Classify per command. Explicit-value calculations may be `self_contained`; reads or changes to named objects are global-state operations. |
| File import/export and generated reports | Collection state plus filesystem effects | Usually `global_state_mutation`; filesystem policy and replay review remain separate required gates. |
| Live measurement, scanning, targeting, guiding, projection, trapping, robot motion, and calibration | Device or interactive session spanning commands | `exclusive_workflow` unless an exact command demonstrably completes and cleans up within one RPC. |
| Event monitoring, relationship watching, and other start/continue/stop sequences | Long-lived application session | `exclusive_workflow`; ordinary RPCs remain blocked. |
| Operator prompts, runtime selection, dialogs, and other single-call operator UI | Blocks on operator input within one RPC | Admissible with the `interactive_ui` risk flag and `interactive` duration class. No profile admits them; an operator opts in with `Flags:interactive_ui=allow` or a per-operation override. |

Reference evidence may suggest a likely scope, but the operation pull request is where the execution scope and classification row become reviewed, tested, machine-enforced metadata.

## Lifecycle changes on a shared station

For SpatialAnalyzer `2026.1.0529.7`, `Briosa.Cli.exe` reads lifecycle state on
Server 0.10.0 or later. The `sdk-lifecycle` grant enables SDK changes on Server
0.10.2 or later. Every program on the station shares the resulting readiness
and SDK attachment. Stop waits behind dispatched work, then ends readiness for
all callers. Recover replaces the shared worker and cannot establish the result
of an interrupted call.

A generation guards a request within a server run. The number can recur after
restart. MCP requires an earlier lifecycle result from its current attachment
before accepting a generation. These checks bind `Briosa.Cli.exe` only. They
provide neither caller ownership nor exclusive multi-call workflow access. See
[SDK lifecycle commands](briosa-cli.md#sdk-lifecycle-commands).

The `application-lifecycle` grant enables launch and normal close on Server
0.10.2 or later for the same target. Any client can be affected when the
server closes the application it launched, regardless of who requested the
launch. The generation check guards against addressing a different application
generation. Observations can become stale within a generation, and Close takes
no expected state revision. The application transition gate serializes changes for
all clients. Each separate RPC can still interleave with another client's work.

The server can miss an eligible application it cannot inspect. It skips the
scan for other processes while it holds a process it launched. Use a station
set aside for unattended launch and attachment, with one SpatialAnalyzer
installation and nobody else's work open. See the
[application lifecycle commands](briosa-cli.md#application-lifecycle-commands).

## Worker replacement and future leases

The current release issues no workflow token and holds no cross-RPC ownership state. A worker can therefore never resume an owned workflow after replacement. A future lease protocol must bind every token to both the target and worker generation; exit, quarantine, connection loss, or replacement must revoke it. That future design must also define bounded lifetime, renewal, disconnect cleanup, fairness, operator revocation, authentication, audit events, and denial for callers without the lease before `lease_isolated` can be reported.

Audit events record the target-isolation mode, reviewed execution scope, policy decision, correlation ID, and worker generation where execution reaches the worker. They do not record arguments, results, workflow tokens, geometry, paths, device data, or proprietary values.

See [execution outcomes and recovery](../../../../docs/architecture/execution-outcomes-and-recovery.md) for the current decision and future lease boundary.
