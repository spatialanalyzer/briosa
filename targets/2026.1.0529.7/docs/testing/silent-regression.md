# Silent regression check for Server 0.14.0

This is a licensed release check for SpatialAnalyzer `2026.1.0529.7`.
A passing run covers the checks below on one exact Windows ZIP and one
disposable job. The [release strategy](../../../../docs/architecture/verification-strategy.md)
also requires separate private client checks. Neither the numbered
[exploratory probes](licensed-probe-session.md) nor a simulated SDK counts
as a licensed run.

## Preview without SpatialAnalyzer

Build the harness from the release commit, from this target directory.
The preview makes no connection. The portable tests use in-memory jobs,
synthetic ZIPs and the managed SDK call recorder.

```powershell
$project = 'tools/Briosa.LicensedProbes'
dotnet build "$project/Briosa.LicensedProbes.csproj" -c Release
dotnet build tools/Briosa.LifecycleClient/Briosa.LifecycleClient.csproj -c Release
$harness = "$project/bin/Release/net10.0-windows/Briosa.LicensedProbes.exe"
& $harness --silent-regression --dry-run
dotnet test tests/Briosa.LicensedProbes.Tests -c Release --filter FullyQualifiedName~Silent
```

The preview lists 57 steps using 41 distinct methods. A job with one to
eight initial collections takes 63 to 77 sweep calls. Enumeration and
point checks read several values in sequence and stop on the first
contradiction. The server checks and the final mode change are separate.

## Before you connect

1. Obtain maintainer approval for this target, release ZIP, scratch job,
   changes to interaction mode and recovery procedure. Reserve the station
   for one operator and one client at a time. Confirm the exact installed
   SA and SDK versions and a working license. Record the original SDK
   registration before any approved change. Stop on
   another installation running, an unexpected process, a prompt or a hang.
2. Verify signatures, published or draft checksums, provenance and package
   contents independently. Use an unmodified extraction. Match the running
   binaries and the port owner to this extraction. Build the harness at the
   same clean Git revision. Keep the verified ZIP and its SHA-256 separate
   from the new, empty evidence directory. Use a fixed local drive for
   both paths. Do not use a share, mapped drive, junction or symbolic link.
   Keep the files and parent directories under the operator's exclusive
   control until postflight. The harness compares the
   ZIP digest, manifest and discovery coordinates. It cannot establish the
   origin of a checksum or prove which files the listener loaded.
3. Have the operator confirm the intended return mode, `manual` or
   `automatic`. **Silent persists across restarts.** There is no SA mode
   getter. Setting the mode also sets the MP mode to *Halt on Failure or
   Partial Success* and the MP dialog mode to *Allow Application Interaction*.
   Confirm these are suitable and record any other settings to restore by
   hand. See [interaction mode](../operations/windows-package.md).
4. Open one visible, externally owned instance of this SA release and a
   new blank job with default units and the identity working frame. Check
   the job, frame and units by hand. The count guard cannot prove these
   properties. Do not open a user job. Use the
   [public API preflight](licensed-probe-session.md#phase-1-public-api)
   for this target, with the server settings below in place of the
   numbered-probe settings. Run `./eng/Test-LicensedRunnerState.ps1 -Phase Preflight`
   before starting the server. Retain the result and stop if it fails.

Start the verified package's server on loopback. Use an isolated process
environment. Clear any inherited connected-SA attestation and other
policy overrides for that process. An independently attested activated
SDK needs explicit permission, the matching version and a non-sensitive
reference as described in the preflight.

```powershell
& $serverExe --Briosa:Desktop:Mode=Disabled --Briosa:Endpoint:Port=50051 `
  --Briosa:Security:Operations:Profile=standard `
  --Briosa:Security:Operations:Overrides:utility_operations:set_interaction_mode=allow `
  --Briosa:SpatialAnalyzer:InteractionMode=Silent
```

Use only this operation override for the reserved server. The standard
profile alone admits the method but denies requests for Manual and
Automatic. The harness checks the exact policy fingerprint and the
`sa_interaction_mode` option. Keep the window attended during connection.
Use the external connection procedure from the same public API preflight.
Connect itself can change persistent settings, even if the sweep never
starts. Require event 1202 (`interaction-mode-applied`), `ready_for_mp`,
a runtime-verified connected SA, the correct SDK identity and both
positive generation numbers from that connection. Do not reconnect or
let another tool operate the job.

## Run once

Use the absolute path of the verified ZIP in `$zip`, its independent
digest in `$sha256`, and the absolute path of a new empty local directory
in `$evidence`. Supply the two generations and the agreed return mode.
Keep the arguments in this order. Only if approved for an attested SDK,
append `--allow-attested-sdk`. A connected-SA attestation is never sufficient.

```powershell
& $harness --silent-regression --confirm-licensed-sa2026 `
  --confirm-exclusive-use --confirm-blank-job `
  --zip $zip --sha256 $sha256 --output-directory $evidence `
  --application-generation $applicationGeneration --sdk-generation $sdkGeneration `
  --restore-sa-interaction-mode $returnMode
```

There are no checkpoints between calls. The deadline is 15 minutes for
the session after the package check, 15 seconds for each group of four
identity reads and 60 seconds per MP call. The server's own execution
watchdog may act sooner. **Stop on any prompt, job change, loss of
responsiveness or uncertainty.** Press Ctrl+C or place a new file in the
evidence directory. The file stops the sequence at the next check.
Cancellation does not prove an in-flight MP stopped. The harness never
retries a call, replaces a worker or ends another process.

The directory is claimed once with `silent-regression.started`. Keep the
marker and the private `silent-regression.json`. A missing or unreadable
record after launch leaves the result unverified. Never restart in another
directory to recover an answer.

The last stop check after the final reply decides the outcome. If it
detects a stop, the record retains any known restore result and reports
the run as stopped. Once that check finishes, cancellation cannot revise
the decision or interrupt the evidence write. A failed final console
message does not change a saved result. The `stop_reason` field identifies
the failed check, including a process count change, a stop signal or a
session deadline. A failed check alone cannot diagnose the underlying
cause.

## What the sweep compares

| Steps | Evidence required |
| --- | --- |
| 1–11 | Exact set of collection names before and after two additions, count increase of two, original active name and subsequent selection of an existing scratch collection. |
| 12–30 | Boolean changes in both directions, integer, double, text, vector, ordered string and double lists, extrema and all 16 transform entries. |
| 31–45 | Five points in one collection and one in another group and collection. Scalar and vector coordinates, point counts, names and point references must agree. |
| 46–52 | Plane through the five fixture points, unit normal up to sign, point on the known plane and residual for each input. Check transform decomposition, frame construction, matrix and typed names. |
| 53–57 | Mixed object references, the item form of the plane and the single typed plane reference. |

Each ordinary result needs gRPC success, no operation-error trailer, MP
success with code 2 and all declared output rows retrieved in order.
The check uses absolute tolerances of `1e-6` for round trips and `1e-5` for
the fit. It bounds each coordinate of the returned plane point by `1e6`
to guard against loss of precision. It checks D for finiteness only.
Reference lists use exact membership and cardinality. They do not
assert an ordering. The fit supplies no RMS value.

## Coverage limits on 2026.1.0529.7

[Session 5](evidence/probe-session-5-2026.1.0529.7-2026-12-11.md)
observed coordinate and active collection reads.
[Session 6](evidence/probe-session-6-2026.1.0529.7-2026-12-13.md)
covered frame construction and retrieval. Neither record validates this
sweep or the translated frame comparison. The earlier
[variable checks](../development/variables-runtime-validation.md)
cover several of the same value families on this release. The new fixture,
ordering and tolerances still need an exact-package run.

The exact-criteria wildcard queries, mixed references and typed object
variable require fresh evidence. An unexpected result on a first
observation needs investigation before it can be called a regression.
A missing type on the final object getter can stop the run.

The 41 methods use 15 distinct SDK setter names and 13 getter names.
They cover Boolean, integer, double, string, collection, vector, plain
transform, point and typed object names, string and reference lists,
and double arrays. The sweep also sets object and geometry choices and
reads both object and item lists. The connection and restore use the
three interaction-mode setters separately. A method count does not
establish independent coverage of all value shapes or fallback paths.

**Coverage remains incomplete.** Examples include world transforms with
scale, plain object names, vector and group references, file paths, edit
text, units, hardware identifiers, colors, tolerance and fit options,
and specialized choice encoders. Do not infer an unmasked raw value
from a defaulted public result. Keep gaps explicit in the release
decision. Never extend this run with hardware, import, UI selection,
radial projection or the separate relationship investigation.

## Finish or stop

Only a fully matched sweep on the same application, SDK generation,
admission policy and identity evidence allows the final Set Interaction
Mode call. A successful restore is one MP code 2 result for the supplied
mode. It cannot verify the previous mode or establish what the UI now
shows. The server still has Silent configured for its next connection.

- Exit 0 for a licensed invocation requires a complete passing record
  and accepted restore. The preview also exits 0 and produces no record.
- Exit 2 means an invalid command. Other nonzero exits, interruption,
  a missing step or incomplete evidence leave verification open.
- On interruption, preserve evidence and check the application and worker
  before recovery. The harness withholds further calls, including an
  automatic restore after a failed sweep. If a restore may already have
  run, never repeat it to obtain a different result. Resolve any unknown
  outcome with the operator. Use the [stopped-session procedure](licensed-probe-session.md#when-a-session-stops)
  only with separate recovery approval.
- A saved `preflight` refusal means the sweep sent no MP calls. Connect
  may already have changed interaction mode. After resolving the cause
  and confirming station state, obtain separate approval before a fresh
  attempt with a new scratch job and evidence directory. Never resume
  a partial run or repeat an uncertain operation.
- After verified success, confirm the agreed settings with the operator.
  Use the lifecycle client's `stop-sdk` scenario, then stop the reserved
  server under the agreed procedure. Keep SA open and run
  `./eng/Test-LicensedRunnerState.ps1 -Phase Postflight`. Record its
  result. If it fails, pause for recovery. Only then discard the approved
  scratch job and close the reserved SA instance. The sweep leaves the
  scratch collection active. Verify any approved restoration of SDK
  registration against the original record before declaring the station
  restored.
- Record the target, ZIP SHA-256, release revision, evidence sources,
  step decisions, restore and postflight outcome, and gaps in the release
  issue. Keep values, counts, local paths, screenshots and logs private.
