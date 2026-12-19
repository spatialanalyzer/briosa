# Windows x64 package

Briosa release archives contain a self-contained .NET 10 Windows x64 server and worker, the Control Center, and the [Briosa CLI and MCP server](#briosa-cli-and-mcp-server) for one exact SpatialAnalyzer target. The initial artifact name is:

```text
briosa-<briosa-version>-sa-2026.1.0529.7-win-x64.zip
```

## Prerequisites

- 64-bit Windows supported by .NET 10.
- SpatialAnalyzer 2026.1.0529.7 installed separately.
- A valid SpatialAnalyzer license appropriate for the operations you perform.
- SpatialAnalyzer running before Briosa can become ready for MP execution.
- Runtime-verified exact identity for the activated SDK and connected application (observed automatically on a matching station in Server 0.12.0 and later, with optional per-claim operator attestation backed by retained evidence only when runtime evidence is unavailable).

SpatialAnalyzer, its installer, SDK executable, original type library, license material, and vendor documentation are not included. Briosa can start and report liveness without SpatialAnalyzer, but readiness remains not serving until its worker connects and completes the bounded execution-channel probe.

## Verify and extract

Download the ZIP and its `.sha256` file from the [release page](https://github.com/spatialanalyzer/briosa/releases). Server [0.14.0](https://github.com/spatialanalyzer/briosa/releases/tag/v0.14.0) was published for this target on 2026-12-19. If Briosa Installer does not list the release you need, use the ZIP from its release page. The [upgrade guide](https://github.com/spatialanalyzer/briosa/blob/main/docs/development/contract-major-4.md) lists the matching clients and the rollback steps.

Verify the downloaded ZIP against its adjacent `.sha256` file before extraction. The archive also includes `files.sha256`, which covers every packaged file except that checksum list itself.

If a client starts the server, select the extracted `Briosa.Server.exe` by absolute path and allow `portable` scope. Clear any installation ID from the client configuration when using an executable path. A version pin alone does not tell the client where you extracted the ZIP.

The archive contains one top-level directory. Extract that complete directory; do not move `Briosa.Server.exe`, `Briosa.Worker.exe`, `Briosa.Cli.exe`, or `Briosa.SpatialAnalyzer.Interop.dll` away from one another or from the runtime files beside them.

Keep the full path of the extracted directory, the one that holds `Briosa.Server.exe`, at 175 characters or fewer; `C:\Briosa\briosa-<briosa-version>-sa-2026.1.0529.7-win-x64` is well within it. Every packaged file then stays within the 260-character Windows path limit. Deeper directories are not supported: Windows, and the .NET process start that Briosa uses for its worker and the Control Center app, can fail there. Starting with Server 0.13.0, the Briosa server, worker, CLI, Control Center launcher, and Control Center app declare long-path awareness. With Windows long paths enabled (`LongPathsEnabled` set to 1), this keeps the .NET host from writing lines of its own to standard error when the CLI's `.deps.json` path reaches that 260-character limit.

See `licenses/README.md` and `licenses/index.json` for the included third-party
components, versions, copyright attributions, licenses and notices.
The Microsoft runtime files listed under `perFileLicenses` carry Microsoft's
terms and fall outside Briosa's Apache-2.0 license. The archive includes both
applicable texts, the .NET Library License and the Windows SDK License.

## Diagnostics

Run the offline diagnostics command before starting the server:

```powershell
./Briosa.Server.exe diagnostics
```

It prints JSON containing Briosa, protocol, target-SA, source, and interop identities plus booleans for required packaged files. It does not start the web host, activate COM, connect to SpatialAnalyzer, or expose paths, hostnames, ports, license information, or raw diagnostics. Exit code `0` means the static package layout and platform checks passed; exit code `2` means a required file or platform condition is missing.

## Start the server

The package also includes `Briosa.ControlCenter.exe`. Interactive launches show
an optional tray companion; use `--Briosa:Desktop:Mode=Disabled` for headless use.
See [Control Center](https://github.com/spatialanalyzer/briosa/blob/main/targets/2026.1.0529.7/docs/operations/control-center.md) (or `CONTROL-CENTER.md` in the ZIP) for
ownership, lifecycle controls, activity, and support export.

The packaged default binds unencrypted HTTP/2 to loopback only at `127.0.0.1:50051`:

```powershell
./Briosa.Server.exe
```

The server reads its packaged `appsettings.json`, including the operation admission profile, from the package directory regardless of the current working directory. Only an explicit `--contentRoot`, `ASPNETCORE_CONTENTROOT`, or `DOTNET_CONTENTROOT` selects a different configuration directory.

The default SpatialAnalyzer SDK target is `localhost`. That configured target identifies where Briosa connects; it does not identify the activated SDK or connected application release. The worker observes the file/product version of the SDK process uniquely created during activation and, once the activated SDK matches, reads the connected SA version during the readiness probe (`Make a System String` with `SA Version`). On a matching station no operator attestation is needed. Supply an operator attestation version/reference pair through Control Center's Connection setup or the configuration documented in [the health and discovery guide](https://github.com/spatialanalyzer/briosa/blob/main/targets/2026.1.0529.7/docs/operations/health-and-discovery.md) only as a fallback when runtime evidence is unavailable (for example, if the probe returns unrecognized text). Runtime evidence takes precedence over attestation in both directions: earlier servers could admit a different SA release on the strength of a target-version attestation, whereas when this probe recognizes a different release Briosa refuses MP work even with that attestation (in a licensed check on 2026-11-30 the probe recognized a release other than the activated SDK's while applications of both releases were running; see the [mixed-release record](https://github.com/spatialanalyzer/briosa/blob/main/targets/2026.1.0529.7/docs/testing/evidence/connected-sa-version-mixed-release-2026-11-30.md) for what was and was not observed). Missing evidence remains live but not ready; a verified mismatch cannot be overridden.

The public endpoint has one authoritative configuration surface: `Briosa:Endpoint:Address` and `Briosa:Endpoint:Port`. The address must be an IPv4 or IPv6 loopback IP literal. Generic ASP.NET Core URL settings, configured Kestrel endpoints, hostnames, wildcards, LAN addresses, and public addresses are rejected at startup.

LAN, Internet, reverse-proxy, tunnel, shared-host, and other remotely reachable deployments are unsupported. Briosa currently has no client authentication, per-operation authorization, or TLS configuration. See the [public endpoint operator guide](https://github.com/spatialanalyzer/briosa/blob/main/targets/2026.1.0529.7/docs/operations/endpoint-security.md) and [current threat model](https://github.com/spatialanalyzer/briosa/blob/main/targets/2026.1.0529.7/docs/security/threat-model.md) before deployment.

The worker admission budget defaults to 32 MiB and can be set with `Briosa__Worker__MaxRetainedWorkMiB`, a decimal integer from 1 through 1024 MiB. Hexadecimal values are refused. Each accepted request reserves 16 KiB plus eight times its protobuf wire size, capped at 1 MiB, before MP command mapping. The reservation remains charged while queued or in flight; this is a conservative retained-work budget, not an exact CLR heap measurement. The existing queue count remains an independent limit. Results have their own size limit (below), with one active exchange per worker.

### Startup refusals

Before it reports that it is listening, the server validates its effective
configuration and binds its endpoint. If either step fails, the server refuses
to start: it writes one line to standard error, with no stack trace, and exits
with one of these codes.

| Exit code | Cause | Next step |
| --- | --- | --- |
| `2` | A setting is malformed or out of range, or a configuration file cannot be read. The line names the setting where it can and never repeats the configured value. | Correct the setting or the file, then start the server again. |
| `3` | The server could not listen on its configured endpoint, usually because another program, such as another Briosa server, is using the port. | Stop that program, or set `Briosa:Endpoint:Port` to a free port, then start the server again. |

These codes apply to starting the server; the `diagnostics` command keeps its
own exit codes (above). A refused server never records `ControlPlaneReady` or
`EndpointListening`. Once the server has read its logging settings, a refusal is
also recorded as a `StartupFailed` event in each enabled log destination
regardless of category filters. See the
[server log](https://github.com/spatialanalyzer/briosa/blob/main/targets/2026.1.0529.7/docs/operations/server-observability.md).
An unreadable configuration file, or an invalid Control Center, logging or
telemetry setting, is reported on standard error only. Control Center shows the
reason for a server it started, and for a monitored server that refused to
start after reading its Control Center settings.

### Request and result sizes

Requests and results have separate size limits.

- **Requests.** A request message can be up to 64 KiB (65,536 bytes), as in
  Server 0.10.0. gRPC rejects a larger request with `RESOURCE_EXHAUSTED` before
  Briosa runs it. The server passes each request to its worker as JSON, which
  can be larger than the request message. A request whose JSON is over 64 KiB
  fails with the typed `INVALID_ARGUMENT` validation error and does not start.
- **Results.** From Server 0.10.1, one result can be up to 1 MiB (1,048,576
  bytes) in the worker's JSON encoding; Server 0.10.0 allowed 64 KiB. About
  this much fits:
  - text of about 1,000,000 plain ASCII characters, or less when it has
    characters that JSON escapes. Quotes, `<`, `&`, control characters and
    non-ASCII letters take up to 6 bytes per UTF-16 code unit, so a character
    outside the Basic Multilingual Plane, such as an emoji, takes 12;
  - about 55,000 full-precision numbers in a double list, or about 520,000
    single-digit values;
  - name lists with fewer entries, because each entry carries its collection
    and group names.
- **When a result is too large.** The MP command has run. The call fails with
  `DATA_LOSS`, disposition `COMPLETED`, replay guidance `DO_NOT_REPLAY`, and
  the MP result code in the error details. The failure kind and the reported
  outputs depend on whether an output getter also faulted:
  - **No getter faulted.** The failure kind is `OUTPUT_RETRIEVAL_FAILURE`, and
    the call's diagnostic code is `worker-output-encoding-rejected`. Every output
    is reported as failed, without repeating that code on each output. This is
    the same as in Server 0.10.0.
  - **A getter also faulted.** The failure kind is `SDK_CALL_FAULTED`, and each
    output keeps its own status. A faulted getter stays failed. Successfully
    retrieved values retained in the combined frame are marked retrieved; values
    dropped to fit it are marked `worker-output-encoding-rejected`.

  Because a 1 MiB result holds more, a call with a getter fault can report more
  outputs as retrieved than Server 0.10.0 did. Its status, failure kind,
  disposition, replay and recovery guidance, MP result code and diagnostic code
  are the same.

  Running the call again repeats the command and does not return the outputs;
  split the work so that each result is smaller.
- **Clients.** The published 0.5.0 clients for .NET, JavaScript/TypeScript
  and Python receive every result up to this limit from Server 0.10.1 with no
  configuration. The largest response a 1 MiB result produced in Briosa's tests
  was 4,192,459 bytes, 1,845 bytes under the clients' default 4 MiB
  (4,194,304-byte) receive limit. A client you build from the published
  protocol needs a receive limit of at least 4 MiB, the default of grpc-dotnet,
  grpc-js and grpcio.
- **Memory.** In Briosa's tests, processing one result at the limit (six double
  lists in one response) allocated about 30 MB (28.76 MiB) of server memory in
  total. In one recorded cold measurement, the first call after the server
  started allocated 37 MB, including one-time initialization. That is a
  measurement, not a cap: how much initialization a first call includes varies.
  These are totals allocated for one result,
  not memory in use at one time. Concurrent calls, and responses still waiting
  for a slow client to read them, each add their own. Encoding one result in
  the worker holds at most 25 buffers of 64 KiB (1.56 MiB) plus 16 KiB of
  escaping scratch, however large the result SpatialAnalyzer returns.

### Worker time bounds

The server chooses each request's execution budget from its effective duration class (`quick`, `long_running`, or `interactive`). That is the operation's reviewed class in the target's classification table, unless admission escalates it: a request whose caller option turns on operator UI, such as `show_results_dialog`, is admitted only with the `interactive_ui` opt-in and runs under the interactive budget. A request never receives less than its operation's reviewed budget. The readiness probe, worker startup, and the SpatialAnalyzer application's launch and close have their own bounds; duration classes never apply to them. Every value is a .NET `TimeSpan` (`hh:mm:ss`). The server validates them at startup and refuses to start with exit code `2`, naming the configuration key, if a value is malformed, not positive, above its maximum, or a longer-class budget is shorter than the quick budget. The defaults are defined once, in the server; the packaged `appsettings.json` does not repeat them.

| Configuration key (environment variable form) | Bounds | Default | Maximum |
| --- | --- | --- | --- |
| `Briosa__Worker__ExecutionWatchdogTimeout` | Execution of `quick` operations | 30 seconds | 10 minutes |
| `Briosa__Worker__LongRunningExecutionWatchdogTimeout` | Execution of `long_running` operations (device actions, motion, scans, heavy document and cloud work) | 10 minutes | 2 hours; not shorter than the quick budget |
| `Briosa__Worker__InteractiveExecutionWatchdogTimeout` | Execution of `interactive` operations (prompts, runtime selection, pick, drag, manual guide) | 30 minutes | 8 hours; not shorter than the quick budget |
| `Briosa__Worker__ReadinessProbeTimeout` | The private execution-readiness probe after an explicit connect | 30 seconds | 10 minutes |
| `Briosa__Worker__StartupTimeout` | Worker launch, COM activation, the worker Ready message, `ConnectEx`, and Connect's application association | 10 seconds | 5 minutes |
| `Briosa__SpatialAnalyzer__ApplicationStartupTimeout` | `LaunchSpatialAnalyzer`: the wait for the launched application's main window | 30 seconds | 10 minutes |
| `Briosa__SpatialAnalyzer__ApplicationShutdownTimeout` | `CloseOwnedSpatialAnalyzer`: the wait for the owned application to exit after a normal close request | 30 seconds | 10 minutes |

Connect uses the startup bound twice. It bounds `ConnectEx`, and, after a successful readiness probe, the check that the application generation observed before `ConnectEx` is still current (the application association). A Connect therefore takes up to twice `StartupTimeout` plus `ReadinessProbeTimeout`, plus a liveness check and forced worker cleanup on failure, which have fixed 5-second bounds: 60 seconds to a typed failure at the defaults. Increasing `StartupTimeout` by one second raises the published Connect allowance by two seconds. First-party clients use these bounds to set their startup waits.

Every execution budget is enforced by the same watchdog. When it expires after dispatch, the supervisor terminates the worker, reports `OPERATION_FAILURE_KIND_WORKER_WATCHDOG_TIMEOUT` with `EXECUTION_DISPOSITION_STARTED_OUTCOME_UNKNOWN`, and requires explicit SDK recovery. If a SpatialAnalyzer modal dialog is open at that moment, the diagnostic is `sa-modal-dialog-open`; see [SpatialAnalyzer interaction mode](#spatialanalyzer-interaction-mode). The interrupted operation is never replayed. An operation without a reviewed duration class does not execute: the call is rejected as a policy denial before dispatch, with `EXECUTION_DISPOSITION_NOT_STARTED` and the diagnostic `operation-duration-unreviewed`.

The defaults are conservative starting points, not measurements. The quick budget keeps its 0.9 value. Ten minutes covers routine long operations, while a hung device or document call still releases the single serialized worker in bounded time. Thirty minutes gives an operator time to answer a prompt without leaving the worker blocked for a whole session. The readiness probe keeps its earlier effective bound of 30 seconds, which it used to share with the quick watchdog; it performs one trivial MP read, but no licensed evidence yet supports a shorter bound for the first call after `ConnectEx`. Each bound is configured independently, so changing the quick budget no longer changes the probe bound. Startup keeps its earlier fixed 10 seconds. Raise a bound only when deployment evidence justifies it, and note that the queue is serialized: other requests wait, and a stop or recovery request waits for an in-flight call, for up to the longest budget in use.

A client deadline or cancellation stops that caller from waiting; it does not claim to cancel synchronous COM work already in flight. An MP request that the supervisor has not yet claimed is abandoned and never executed. Once the server accepts Start, Connect, Reconnect, or Recover, the exchange continues under the startup, readiness-probe, and shutdown bounds above even if the caller stops waiting. An accepted `LaunchSpatialAnalyzer` likewise keeps waiting for the application window under the application startup bound.

Stopping the server (Ctrl+C, or **Stop server** in Control Center) lets accepted lifecycle work finish and then stops the worker. The server sets the host's shutdown bound from the settings above: `ApplicationStartupTimeout`, plus the longest accepted SDK exchange to a typed failure (the longer of Connect and Recover; Connect is longer at the defaults), plus 15 seconds for the worker stop. That is 105 seconds at the defaults; a stop with nothing in flight is not slower. An MP command still in flight is not included. The stop waits for it under its execution budget, and if it outlasts the shutdown bound the host reports a shutdown failure and the server exits with an error after the command ends. The runtime lifecycle architecture (`docs/architecture/runtime-boundary-and-lifecycle.md` in the Briosa repository) gives the derivation.

Server 0.10.1 and later publish the allowances that follow from these settings in `GetServerInfo`, as `lifecycle_bounds` in milliseconds: Start, launch, Connect, Recover, Stop, and close, the startup sizing rule with and without a launch, and the host shutdown bound. The first six cover individual lifecycle operations; the two startup values size a startup of several requests and are not server deadlines; the host shutdown bound describes the host's graceful shutdown cancellation window. A client can size its waits from them instead of from fixed defaults. See `HEALTH-AND-DISCOVERY.md` for each field's scope and units. The 0.5.0 clients ignore them and work with Server 0.10.1 unchanged.

### SpatialAnalyzer interaction mode

Job state or an argument value can make SpatialAnalyzer open a blocking dialog even when no caller asked for UI. Examples are "No objects matched specified criteria." from a wildcard selection that matches nothing, and "Template Chart Not found". The dialog holds the MP, and with it the single SDK worker, until someone clicks OK. On an unattended station that lasts until the execution watchdog fires. `eng/classification/conditional-ui.json` lists the observed cases.

`Briosa__SpatialAnalyzer__InteractionMode` (configuration key `Briosa:SpatialAnalyzer:InteractionMode`) sets SpatialAnalyzer's Interaction Mode for Briosa. The value is case-sensitive. Any other value stops the server at startup with exit code `2` and an error that names the key.

| Value | Effect |
| --- | --- |
| `Unchanged` (default) | Briosa never sets the mode. SpatialAnalyzer keeps the mode it has. |
| `Silent` | Recommended for unattended stations. SpatialAnalyzer shows the fewest dialogs. |
| `Automatic` | SpatialAnalyzer's middle setting. |
| `Manual` | SpatialAnalyzer's most interactive setting. |

Server 0.10.1 and later report this setting in `GetServerInfo` as `configured_spatial_analyzer_interaction_mode`, whether or not SpatialAnalyzer is connected. It is the configured value, never a reading of SpatialAnalyzer's current mode; see `HEALTH-AND-DISCOVERY.md`.

With any value other than `Unchanged`, each worker generation runs Set Interaction Mode after its readiness probe accepts the connected SA identity and before it reports ready, so the mode is in place before the first admitted MP (when the probe holds an attachment back, no interaction-mode command is sent). Because the packaged worker starts disconnected, after an ordinary Start or SDK recovery this runs on the subsequent explicit Connect (a worker that starts already attached applies it after verification accepts that attachment). The step sends the configured SA mode, MP mode `Halt on Failure or Partial Success` and MP dialog mode `Allow Application Interaction`. The probe and the step share one `Briosa__Worker__ReadinessProbeTimeout` bound, so the setting does not raise the longest time a Start, Connect or recovery can take. If SpatialAnalyzer does not accept it (an MP code other than 2) or the step does not finish in time, the generation does not become ready. It then requires operator recovery, with diagnostic `interaction-mode-not-applied`, `interaction-mode-apply-timeout`, or `sa-modal-dialog-open` if the server detects an open modal dialog. Each attempt is recorded as the `InteractionModeApplied` event (1202) in the [observability log](https://github.com/spatialanalyzer/briosa/blob/main/targets/2026.1.0529.7/docs/operations/server-observability.md).

**The mode persists, and there is no getter.** SpatialAnalyzer keeps the SA mode and the MP dialog mode it is given, even across SpatialAnalyzer restarts, and has no getter for either. So Briosa cannot read or restore the operator's previous mode: after Briosa sets `Silent`, SpatialAnalyzer stays in Silent for interactive work too, until someone changes it. Change it in SpatialAnalyzer, or with `UtilityOperations/SetInteractionMode` while the setting is `Unchanged`. The registry value `InteractionMode` under `HKCU\Software\New River Kinematics\Spatial Analyzer\Settings` is not a getter either: in the licensed probe session it read `0` before Silent, under Silent and after the restore. The MP mode returns to `Halt on Failure or Partial Success` when a script exits. A caller can still change the mode with `SetInteractionMode`; Briosa sets the configured mode again at the next Connect.

**What Silent did in the licensed probe session.** On this target ([evidence](https://github.com/spatialanalyzer/briosa/blob/main/targets/2026.1.0529.7/docs/testing/evidence/probe-session-2-2026.1.0529.7-2026-10-25.md#probe-25-silent-suppresses-the-blocking-dialogs)), Silent turned each observed blocking dialog into an immediate MP failure (code 3) with no side effect. Operator prompts, such as a runtime selection and Ask for String, were still shown and still worked. These are observations of one bounded session, not vendor guarantees.

**When a dialog blocks anyway.** An MP, the readiness probe or the interaction mode step can still stall past its bound while SpatialAnalyzer shows a modal dialog. Briosa then reports the diagnostic `sa-modal-dialog-open` instead of the generic timeout code. For an MP, the failure kind stays `OPERATION_FAILURE_KIND_WORKER_WATCHDOG_TIMEOUT` with `EXECUTION_DISPOSITION_STARTED_OUTCOME_UNKNOWN`, and the recovery guidance is `RECOVERY_GUIDANCE_OPERATOR_INTERVENTION_REQUIRED`: someone must read and dismiss the dialog in SpatialAnalyzer before the explicit SDK recovery, because the dialog still blocks SpatialAnalyzer after the worker is replaced. Briosa never dismisses a dialog. When the bound elapses, it checks whether a visible standard dialog of the exact-target SpatialAnalyzer process has disabled its owner window. It reads no window text and sends no input. When it cannot observe SpatialAnalyzer, for example when SpatialAnalyzer runs from another path, the generic timeout code remains. It also remains while more than one exact-target SpatialAnalyzer instance is running, because Briosa cannot tell which instance a dialog belongs to.

Use standard gRPC health checks named `briosa.liveness` and `briosa.readiness`. See `HEALTH-AND-DISCOVERY.md` for discovery and response semantics.

If readiness reports `OPERATOR_RECOVERY_REQUIRED`, do not repeatedly restart Briosa. Inspect the station first. For `sa-modal-dialog-open`, read and dismiss the dialog in SpatialAnalyzer. Resolve any competing SDK client and verify which SpatialAnalyzer instance owns the SDK ports. When the SDK state allows recovery, request SDK recovery for the faulted generation (**Recover SDK** in Control Center), then connect. Restarting Briosa does not perform this recovery: a restarted server has no SDK generation, so start the SDK, then connect.

## Protocol descriptor

`descriptor/briosa.protoset` is a protobuf descriptor set (`FileDescriptorSet`) of every service and message that this server's protocol defines, built with Buf from the same `.proto` sources as the server. It is byte-identical to `descriptor/briosa.protoset` in the protocol artifact for the same release, `briosa-protocol-<briosa-version>-sa-2026.1.0529.7.zip`, and `files.sha256` lists it.

The package does not enable gRPC server reflection, so a tool that discovers services through reflection cannot list them from a running server. Give the tool the descriptor instead. For example, with [`grpcurl`](https://github.com/fullstorydev/grpcurl), from the package directory and with the server running on its default endpoint:

```powershell
grpcurl -plaintext -protoset descriptor/briosa.protoset 127.0.0.1:50051 list
grpcurl -plaintext -protoset descriptor/briosa.protoset -d '{}' 127.0.0.1:50051 briosa.DiscoveryService/ListCapabilities
```

The descriptor describes the schema, which does not depend on configuration. `ListCapabilities` says which operations the running server admits; each entry's `mp_step` gives the exact MP command name that the operation executes (see `HEALTH-AND-DISCOVERY.md`). The descriptor carries few comments, so it is not a source of operation descriptions. To generate a client, use the protocol artifact.

## Briosa CLI and MCP server

`Briosa.Cli.exe` lets an AI agent or a script inspect a live SpatialAnalyzer session
through this package's running server: as a command line that writes one JSON document
per command, and, as `Briosa.Cli.exe mcp`, as a local stdio MCP server for AI hosts. It
runs read-only MP operations. Without a grant it only attaches and reads. With
`--allow sdk-lifecycle`, it can ask the running server to start, connect, reconnect,
recover or stop the SDK. With `--allow application-lifecycle`, it can ask the server to
launch SpatialAnalyzer or close the instance that server launched. It never starts a
Briosa server. Lifecycle tests used an in-process fake server and the packaged Briosa
server with a fake worker and application. On the signed Server 0.12.0 build, status,
Start, Connect, Stop, and one read-only query over the CLI and MCP, and Launch and Close
over the CLI, passed a licensed SpatialAnalyzer check on 2026-12-04
([record](https://github.com/spatialanalyzer/briosa/blob/main/targets/2026.1.0529.7/docs/testing/evidence/cli-lifecycle-licensed-2026-12-04.md));
the remaining lifecycle cases are tested against fakes only. On 2026-12-19 the CLI and MCP server
from the signed Server 0.14.0 package also passed point workflow checks on this release
([record](https://github.com/spatialanalyzer/briosa/issues/619)).
The CLI's `version` and
`help` work offline, and the MCP server starts and lists its tools without a Briosa
server. Status, lifecycle status and discovery need a running Briosa server, not
SpatialAnalyzer. Running an MP operation needs a separately installed and licensed
SpatialAnalyzer 2026.1.0529.7 that the server is connected to and ready for. The
[CLI guide](https://github.com/spatialanalyzer/briosa/blob/main/targets/2026.1.0529.7/docs/operations/briosa-cli.md)
describes the commands. The
[MCP guide](https://github.com/spatialanalyzer/briosa/blob/main/targets/2026.1.0529.7/docs/operations/briosa-mcp.md#starting-it)
includes a host configuration for the installed package.

It sits at the package root and runs on the same bundled runtime as the server. It adds
six files to the server's own:

| File | What it is |
| --- | --- |
| `Briosa.Cli.exe`, `Briosa.Cli.dll` | The CLI. Briosa signs both, as it signs the server. |
| `Briosa.Cli.deps.json`, `Briosa.Cli.runtimeconfig.json` | Its dependency and runtime records. |
| `ModelContextProtocol.Core.dll` | The official MCP C# SDK, `ModelContextProtocol.Core` 2.4.0 (Apache-2.0). |
| `Microsoft.Extensions.AI.Abstractions.dll` | `Microsoft.Extensions.AI.Abstractions` 10.11.0 (MIT), which the SDK uses. |

The two third-party assemblies keep their publishers' state: Microsoft signs
`Microsoft.Extensions.AI.Abstractions.dll`, and `ModelContextProtocol.Core.dll` carries
no Authenticode signature. Briosa signs neither. Their licenses and notices are in
`licenses/index.json`: their NuGet packages carry no license or notice text, so the
package ships the reviewed texts from each package's recorded source commit, including
the MCP SDK's third-party notices. `includedSources` on the SDK's row names the
`System.Net.ServerSentEvents` code from dotnet/runtime that its assembly compiles in, and
the notice that credits it.

Every other file the CLI's publish produces is one the server already ships, byte for
byte: the package build stops, naming the file, if any file that both publish differs,
and the package test checks that every assembly the CLI loads, other than its own three,
is one the server lists at the same versions. A .NET servicing update, or a dependency
update for either, that breaks that alignment therefore fails CI instead of shipping.

## Provenance

`manifest.json` records:

- Briosa version and full source revision;
- runtime identifier and self-contained/trimming choices;
- exact SpatialAnalyzer target;
- stable protocol package;
- canonical interop fingerprint; and
- explicit statements that SpatialAnalyzer is not bundled and requires a separate license.

Implemented operations are reported by `DiscoveryService/ListCapabilities` after
runtime policy is applied; they are not duplicated in package metadata.

`metadata/` retains the approved interop provenance used to build the distribution.

## Build locally

From the target directory (`targets/2026.1.0529.7/`) of a clean repository checkout:

```powershell
./eng/New-WindowsPackage.ps1 -Version 0.1.0
```

The script uses locked `win-x64` restores, clean self-contained publishes, deterministic ZIP ordering and timestamps, and writes the ZIP, external checksum, and external provenance manifest to `artifacts/`. It needs [Buf](https://buf.build) on `PATH`, or its path in `-BufPath`, to build `descriptor/briosa.protoset` the same way as `New-ProtocolArtifact.ps1`; without Buf it stops before publishing anything.

`Test-WindowsPackage.ps1` builds the archive twice and requires identical ZIP hashes. It also requires the same `descriptor/briosa.protoset` bytes in both builds and in a protocol artifact built from the same source revision. Its startup check explicitly selects the vendor-independent worker test host, so it never activates or connects to SpatialAnalyzer.

The Debug source-host composition is not a packaging input. The Release package script continues to publish server, worker, Control Center and CLI independently, then merges their reviewed runtime cohorts; a shared file whose bytes differ between two of them stops the build and is named. Package verification requires the production worker and approved interop assembly while rejecting `launchSettings.json`, `appsettings.Development.json`, and the Debug user-secrets project identity.

Run `./eng/Test-WindowsPackage.ps1 -Version 0.1.0-test` to build twice and verify identical archive hashes, the protocol descriptor, all checksums, the license notices, the exact set of files Briosa signs, the CLI's files and its shared runtime, manifest/default configuration, offline diagnostics, `Briosa.Cli.exe version` and `help` from the extracted package, and host launch without SpatialAnalyzer.

Run `./eng/Test-CliScenarios.ps1 -PackagePath artifacts/package-smoke/briosa-0.1.0-test-sa-2026.1.0529.7-win-x64.zip` to run the packaged CLI and MCP server against the packaged server with a fake application and worker, and, through the `PackagedCliTests` class, against a test server for what only it can produce: broken or missing error trailers, older servers, hostile text, the working frame through both transports, and a cancelled MCP call. The script creates its temporary directory new and holds it open while the scenarios run, so nothing else can take its place during the run; it releases it only to delete it, and a directory it cannot vouch for is left in place and named in the output. Every CLI and MCP process it starts, those of `PackagedCliTests` included, gets a profile the script created below that directory (`USERPROFILE` set for that process), so the files the CLI writes below `%LOCALAPPDATA%` go there; the script checks each profile before any call that can write a result file, refuses to continue without it, and checks at the end that the real per-user results directory is unchanged. Because none of its own processes write there, a change means another process changed that directory during the run, for example another Briosa CLI or MCP server under the same account, and the run fails saying so.

## Release production

Releases are dispatched on `main` with a version higher than the existing stable releases. An open `release/<major>.<minor>` branch can also produce a signed hotfix when the commit and version meet that line's release rules. A dispatch on any other branch is an unsigned dry run and never creates a release. The release workflow runs the verified package build, signs it after the maintainer approves the signing deployment, and retains the ZIP, checksum, and provenance manifest as workflow artifacts. With `publish: true` it also creates a draft GitHub Release holding those files and the runtime-neutral protocol ZIP, checksum, and provenance manifest described in the [protocol artifact guide](https://github.com/spatialanalyzer/briosa/blob/main/targets/2026.1.0529.7/docs/operations/protocol-artifacts.md). Publishing the reviewed draft creates its release tag if that tag does not already exist.
