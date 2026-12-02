# Run the local gRPC server with SpatialAnalyzer

This guide exercises Briosa's real public gRPC host and separately supervised
worker from source against a licensed SpatialAnalyzer instance. This guide uses
an application the developer started before Briosa; the lifecycle API can also
launch a server-owned instance. It is a developer success-path check, not a portable test, a failure
injection environment, or protected release evidence.

The workflow uses the Debug-only `SpatialAnalyzer` launch profile and
Development-only gRPC reflection. It does not require a Windows package,
archive extraction, custom smoke client, or a manually configured worker path.

## Prerequisites

Before Briosa connects, confirm all of the following:

- Use a Windows x64 workstation with the .NET SDK selected by the repository `global.json`.
- Install and license SpatialAnalyzer 2024.1.0508.5 and its matching SDK
  separately. Briosa does not install, license, or redistribute them. The
  lifecycle API can start the configured exact-target application and SDK.
- Ensure the activated SDK engine/type-library version and the connected
  SpatialAnalyzer application version are both `2024.1.0508.5`. The worker
  verifies the activated SDK from its process executable and, once it matches,
  reads the connected SpatialAnalyzer version with the readiness probe
  (`Make a System String` with `SA Version`). Independent operator attestation
  is needed only as a fallback when runtime evidence is unavailable.
- Install the standard [`grpcurl`](https://github.com/fullstorydev/grpcurl)
  client and make its executable available on `PATH`. Optionally install
  [`grpcui`](https://github.com/fullstorydev/grpcui) for the browser-based
  examples; it is not required for the acceptance path.
- Reserve the loopback endpoint `127.0.0.1:50051`. The current server is
  intentionally loopback-only and uses cleartext HTTP/2.
- Close every other Briosa server or worker, ObjectiveSA probe, SDK experiment,
  and `SpatialAnalyzerSDK` client. Do not use a second SDK client to inspect or
  diagnose this run.
- Close any extra SpatialAnalyzer instances. Start exactly one matching
  instance before Briosa, and wait for it to finish starting and acquire the
  SDK communication ports. Closing the first port owner does not transfer
  ownership to an already-open instance.

Run commands below from `targets/2024.1.0508.5`. A locked restore is a useful
one-time checkout check and does not contact SpatialAnalyzer:

```powershell
dotnet restore Briosa.slnx --locked-mode
```

## Optional: configure fallback identity attestation

On a normal matching SA `2024.1.0508.5` workstation, no user-secrets
configuration is required: the worker observes the activated SDK process file
version and reads the connected SpatialAnalyzer version during the readiness
probe. The SA 2024 readiness probe passed a local licensed check on a matching
station on 2026-12-02. It stays **Provisional** pending vendor confirmation of
the version format and its meaning. Configure user-secrets only as a fallback if runtime evidence is
unavailable (for example, if the SDK process version cannot be read or the
readiness probe returns unrecognized version text):

```powershell
# Only if the activated SDK file version cannot be observed at runtime:
dotnet user-secrets set "Briosa:SpatialAnalyzer:Identity:ActivatedSdk:OperatorAttestation:Version" "2024.1.0508.5" --project src/Briosa.Server
dotnet user-secrets set "Briosa:SpatialAnalyzer:Identity:ActivatedSdk:OperatorAttestation:Reference" "<non-sensitive-activated-SDK-evidence-reference>" --project src/Briosa.Server

# Only if the readiness probe returns unrecognized SA version text:
dotnet user-secrets set "Briosa:SpatialAnalyzer:Identity:ConnectedSpatialAnalyzer:OperatorAttestation:Version" "2024.1.0508.5" --project src/Briosa.Server
dotnet user-secrets set "Briosa:SpatialAnalyzer:Identity:ConnectedSpatialAnalyzer:OperatorAttestation:Reference" "<non-sensitive-connected-SA-evidence-reference>" --project src/Briosa.Server
```

Replace each placeholder with a short identifier for separately retained
evidence, such as an approved change or validation record. Do not put the
evidence itself, a filesystem path, hostname, credential, license value, or
returned SpatialAnalyzer data in a reference. Do not copy the configured target
version into either claim merely to make readiness succeed.

Each configured claim requires both its `Version` and `Reference`; a partial
pair fails server startup. User-secrets keeps these local values out of tracked
settings and the launch profile, but it is not an evidence vault. Runtime
evidence takes precedence over attestation for each claim: a runtime mismatch is
still refused even with a matching attestation. The activated SDK must match
before probing (if SDK process-version evidence is unavailable, a non-matching
SDK attestation blocks Connect before attachment). Once the activated SDK
matches, a stale connected-SA attestation neither blocks the probe nor overrides
the version it recognizes. Update or clear the secrets whenever the installed or
connected software changes.

## Start the daily workflow

After the prerequisite clean start of exactly one SpatialAnalyzer instance,
start the Briosa control plane with one command:

```powershell
dotnet run --project src/Briosa.Server --launch-profile SpatialAnalyzer
```

The profile sets `ASPNETCORE_ENVIRONMENT=Development`. A Debug build places the
complete real `Briosa.Worker` cohort beside the server, but it does not start
that worker, activate the SDK, launch SpatialAnalyzer, or call `ConnectEx`.
The profile does not supply identity evidence, change the endpoint, or widen
the packaged `standard` admission profile.

Leave this terminal open. In another PowerShell terminal, use the commands in
the following sections.

## Exercise reflection and the public API with grpcurl

List every reflected service:

```powershell
grpcurl -plaintext 127.0.0.1:50051 list
```

The list includes `grpc.reflection.v1alpha.ServerReflection`,
`grpc.health.v1.Health`, `briosa.DiscoveryService`, and the
exact-target services. Reflection proves only that a schema is
mapped; it does not authorize an operation or prove SpatialAnalyzer readiness.

Check host liveness and MP readiness separately:

```powershell
'{"service":"briosa.liveness"}' | grpcurl -plaintext -d '@' 127.0.0.1:50051 grpc.health.v1.Health/Check
'{"service":"briosa.readiness"}' | grpcurl -plaintext -d '@' 127.0.0.1:50051 grpc.health.v1.Health/Check
```

Passing the named health request through standard input avoids Windows PowerShell's native-argument handling removing the embedded JSON quotes before `grpcurl` receives them.

Inspect the value-free runtime summary and effective capabilities:

```powershell
grpcurl -plaintext -d '{}' 127.0.0.1:50051 briosa.DiscoveryService/GetServerInfo
grpcurl -plaintext -d '{}' 127.0.0.1:50051 briosa.DiscoveryService/ListCapabilities
```

`ListCapabilities` also reports the `admissionProfile`, the value-free
`policyFingerprint`, and each operation's `riskFlags`, `durationClass`, and
`validationStatus`. To see every registered operation with the reason the
policy denies it, request the denied entries too:

```powershell
'{"includeDenied":true}' | grpcurl -plaintext -d '@' 127.0.0.1:50051 briosa.DiscoveryService/ListCapabilities
```

The initial summary reports a stopped SDK generation and `readyForMp: false`.
Start the SDK explicitly, retain its generation, and connect it to the
already-running local application:

```powershell
grpcurl -plaintext -d '{}' 127.0.0.1:50051 `
  briosa.SpatialAnalyzerSdkLifecycle/StartSpatialAnalyzerSdk

# Replace 1 with the sdkGeneration returned above.
grpcurl -plaintext -d '{"expectedSdkGeneration":1}' 127.0.0.1:50051 `
  briosa.SpatialAnalyzerSdkLifecycle/ConnectToSpatialAnalyzer
```

Starting the SDK creates a disconnected generation. Only the second call uses
`ConnectEx("localhost", ...)`, checks that the activated SDK matches, and runs
the readiness probe (`Make a System String` with `SA Version`) to prove the
execution channel and verify the connected SpatialAnalyzer version.

A ready source run reports:

- liveness and readiness health status `SERVING`;
- `workerState` equal to `WORKER_RUNTIME_STATE_READY`;
- `spatialAnalyzerConnectionState` equal to
  `SPATIAL_ANALYZER_CONNECTION_STATE_CONNECTED`;
- `spatialAnalyzerExecutionReadinessState` equal to
  `SPATIAL_ANALYZER_EXECUTION_READINESS_STATE_EXECUTION_READY`;
- `readyForMp` equal to `true`;
- both identity `matchState` values equal to
  `RUNTIME_IDENTITY_MATCH_STATE_EXACT_MATCH`, with source
  `RUNTIME_IDENTITY_EVIDENCE_SOURCE_RUNTIME_VERIFICATION` on a normal matching
  station (and `OPERATOR_ATTESTATION` only when a fallback attestation stood in
  for unavailable runtime evidence); and
- the reviewed operations admitted by the committed runtime policy, matching
  the operation IDs reported by `ListCapabilities`.

Finally, call the reviewed read-only operations:

```powershell
grpcurl -plaintext -d '{}' 127.0.0.1:50051 briosa.FileOperations/GetWorkingDirectory

grpcurl -plaintext -d '{}' 127.0.0.1:50051 briosa.AnalysisOperations/GetNumberOfCollections

grpcurl -plaintext -d '{"collectionIndex":0}' 127.0.0.1:50051 briosa.AnalysisOperations/GetIthCollectionName

grpcurl -plaintext -d '{}' 127.0.0.1:50051 briosa.ConstructionOperations/GetActiveCollectionName

grpcurl -plaintext -d '{}' 127.0.0.1:50051 briosa.UtilityOperations/GetActiveUnits

grpcurl -plaintext -d '{}' 127.0.0.1:50051 briosa.UtilityOperations/GetWorkingFrameProperties
```

The responses contain developer-visible SpatialAnalyzer data. Confirm that the
calls succeed, but do not paste returned values into logs, screenshots, public
issues, or validation reports.

## Optionally exercise the same API with grpcui

Start the reflection-driven local UI:

```powershell
grpcui -plaintext 127.0.0.1:50051
```

The populated service and method selectors prove reflection is available. Use
the UI to make the same calls:

| Service and method | Request data |
| --- | --- |
| `grpc.health.v1.Health/Check` | `{"service":"briosa.liveness"}` |
| `grpc.health.v1.Health/Check` | `{"service":"briosa.readiness"}` |
| `briosa.DiscoveryService/GetServerInfo` | `{}` |
| `briosa.DiscoveryService/ListCapabilities` | `{}` |
| `briosa.AnalysisOperations/GetNumberOfCollections` | `{}` |
| `briosa.AnalysisOperations/GetIthCollectionName` | `{"collectionIndex":0}` |
| `briosa.ConstructionOperations/GetActiveCollectionName` | `{}` |
| `briosa.FileOperations/GetWorkingDirectory` | `{}` |
| `briosa.UtilityOperations/GetActiveUnits` | `{}` |
| `briosa.UtilityOperations/GetWorkingFrameProperties` | `{}` |

Apply the same data-handling rule to the UI: do not retain or share returned
SpatialAnalyzer values.

## Review the admitted operations

The handwritten operation registry is the maximum API surface the binary can
express, not an authorization list. `ListCapabilities` is the authority for the
operations the current process admits. The committed runtime policy in
`src/Briosa.Server/appsettings.json` selects the `standard` admission profile;
reflection and Development mode do not expand it. `standard` admits document
automation, including file reads, file writes, and destructive model edits. It
does not admit device, external IO, code execution, file deletion, interactive,
or exclusive-workflow operations. A reflected operation that is absent from
`ListCapabilities` remains denied before worker or SDK execution.

Each policy key is a single value, so a user secret, environment variable, or
command-line value can narrow or widen one decision. For example, deny one
operation for a run:

```powershell
dotnet run --project src/Briosa.Server --launch-profile SpatialAnalyzer -- `
  --Briosa:Security:Operations:Overrides:variables:set_double_variable=deny
```

or select a wider profile and opt in to operator prompts:

```powershell
dotnet user-secrets set "Briosa:Security:Operations:Profile" "device" --project src/Briosa.Server
dotnet user-secrets set "Briosa:Security:Operations:Flags:interactive_ui" "allow" --project src/Briosa.Server
```

Restart the server and confirm the result with `ListCapabilities`: its
`admissionProfile` and `policyFingerprint` change, and with `includeDenied` each
denied operation reports its `admission` reason. A missing
`Profile`, the retired `Allow`/`Deny` arrays, or an unknown name or value fails
startup. No setting admits an exclusive workflow.

Before calling any operation against a real session, review its exact
operation ID, inputs, effect, execution scope, replay safety, and expected
result. In particular, do not run mutation, failure-injection, hang, crash,
malformed-result, or getter-failure scenarios against this real production
session.

See the [command policy and auditing guide](../operations/command-policy-and-auditing.md)
for the exact configuration shape and policy semantics.

## Troubleshoot with value-free states

Use explicit health status and `GetServerInfo` state names when recording a
problem. Do not capture target hostnames, SDK status codes, process IDs, local
paths, license details, evidence contents, raw arguments, returned values, or
complete logs in a public report.

| Observed safe state | Meaning | Operator action |
| --- | --- | --- |
| Liveness is `SERVING`; readiness is not `SERVING`; SDK is `STOPPED` or connection is `DISCONNECTED` | The control plane is available but the explicit SDK startup/connect sequence has not completed. | Start one exact-target SpatialAnalyzer instance if needed, call `StartSpatialAnalyzerSdk`, then connect the returned generation. |
| SDK is `FAULTED`; recovery is available; `readyForMp` is `false` | The SDK engine, worker, control channel, or bounded execution exchange was lost. | Reconcile any ambiguous operation outcome, call `RecoverSpatialAnalyzerSdk` with the faulted generation and `REPLACE_WITHOUT_REPLAY`, then explicitly connect the replacement. |
| Either identity source or match state is `UNAVAILABLE`; execution readiness stays `UNVERIFIED`; `readyForMp` is `false` | Briosa lacks at least one effective identity claim. With no connected-SA attestation, the connected-SA claim is unavailable before verification, including after a disconnected Start, a failed `ConnectEx`, or a probe skipped because SDK identity was unavailable. Event `1204` (`ConnectedSaVersionUnrecognized`) confirms that the probe retrieved unrecognized version text. Its `MatchingAttestationConfigured` field tells you whether a matching fallback was configured for that generation. | Confirm that the SDK is connected and check the generation's diagnostic, evidence sources, and event `1204`. If SDK identity blocked the probe, establish that claim first. If event `1204` confirms unrecognized text, independently verify the running SA release before configuring a complete fallback user-secret pair and restarting Briosa. |
| Either identity match state is `MISMATCH`; readiness is not `SERVING`; `readyForMp` is `false` | An effective identity claim does not equal `2024.1.0508.5`. With source `RUNTIME_VERIFICATION`, the activated SDK or the version reported by the readiness probe differed (a connected-SA mismatch holds the attachment back: Connect fails with `IDENTITY_MISMATCH`, Reconnect returns `STOP_SDK_FIRST`, even if a matching attestation is configured). With source `OPERATOR_ATTESTATION`, runtime evidence was unavailable (for example unrecognized probe text, event `1204`, or a probe blocked before running) and a stale non-matching attestation produced the mismatch. | Check the evidence source and event `1204` first. Correct a runtime mismatch at the installation, COM registration, or SDK-owning SpatialAnalyzer instance (calling `StopSpatialAnalyzerSdk` first if attached), then start and connect again. For unrecognized text, independently verify the release, update or clear the fallback user-secret pair if warranted, and restart Briosa. Never alter a claim or target to conceal a mismatch. |
| Execution readiness is `COMPETING_CLIENT_SUSPECTED` or `OPERATOR_RECOVERY_REQUIRED`; readiness is not `SERVING` | An execution-channel probe timed out, failed (including on an SA release without the `SA Version` choice), or indicated unsafe SDK ownership. Replacement cannot make replay or port ownership safe. | Perform the required operator cleanup first. Then use the explicit recover-and-connect sequence; restart the control plane only if its own lifecycle is unhealthy. Reboot if ownership remains uncertain. |
| Reflection or grpcui reports the reflection service as unimplemented | The host is not both a Debug build and in the `Development` environment. | Start the source host with the documented `SpatialAnalyzer` profile. Do not try to enable reflection in a Release package. |
| An operation is reflected but returns `PERMISSION_DENIED` or is absent from `ListCapabilities` | Reflection described a compiled schema that runtime policy does not admit. | Leave it denied unless its exact operation has received a deliberate real-SA review. Do not broaden policy automatically. |

The clean recovery sequence is also required after a timeout, worker crash,
lost response, or uncertain port ownership. Caller cancellation alone does not
fault the generation: refresh SDK state first, because an accepted lifecycle
request finishes under its own bound. Do not automatically
replay a call whose completion is ambiguous. Never induce these failures during
this manual real-SA workflow; use the portable fake harness instead.

## Shut down cleanly

Before ending a normal session, call `StopSpatialAnalyzerSdk` with the current
SDK generation. Press Ctrl+C once in the Briosa server terminal and wait for
bounded cleanup. Server shutdown also stops its owned SDK generation, but it
does not stop SpatialAnalyzer. If a worker or SDK process appears to remain, do not start a
second run; follow the clean recovery sequence before reconnecting.

## Understand what this run proves

A successful manual run shows that this developer checkout can traverse the
public host, worker process, SDK connection, identity gate, execution-channel
probe, command policy, standard gRPC transport adapter, and the implemented
real read-only MP commands.
Record only the source commit, target version, time, successful state names, and
successful operation IDs. Do not record returned operation values or evidence
contents.

This workstation run is not the protected licensed-SA validation defined by the
[validation architecture](../../../../docs/architecture/validation-and-distribution.md), does not satisfy
the protected runner requirement, and is not release-readiness or authoritative
runtime-identity evidence. The protected workflow uses a reviewed package,
generated smoke client, dedicated licensed machine, trusted `main`, approval
environment, preflight/postflight checks, and the existing
`eng/Test-LicensedSpatialAnalyzer.ps1` path. See the
[licensed runner guide](../operations/licensed-sa-runner.md); do not run that
workflow from a personal development workstation.

Portable fake-backed tests remain the normal path for CI, offline development,
failure scenarios, hangs, crashes, cancellation, malformed results, and getter
failures. Run `./eng/Test-LocalSpatialAnalyzerHost.ps1` to verify the Debug
worker composition and graceful cleanup without SDK activation, and see the
[fake SDK harness guide](../testing/fake-sdk-harness.md) for deterministic
failure coverage.
