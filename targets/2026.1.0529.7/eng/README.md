# Engineering scripts

Licensed local lifecycle validation is documented in
[`../docs/licensed-local-lifecycle-validation.md`](../docs/licensed-local-lifecycle-validation.md).

The scripts in this directory validate handwritten Briosa source, standard protobuf artifacts, Windows packaging, the supervised worker runtime, and the opt-in licensed read-only operation paths. None reconstructs or verifies a custom command catalog.

## Ordinary validation

```powershell
dotnet restore Briosa.slnx --locked-mode
dotnet build Briosa.slnx -c Release --no-restore
dotnet test Briosa.slnx -c Release --no-build --no-restore
./eng/Verify-Protocol.ps1
./eng/Verify-InteropArtifacts.ps1 -NoBuild
```

- `Verify-Protocol.ps1` formats, lints, and builds the handwritten protobuf contracts with Buf. `-AgainstRef` optionally runs the file-level breaking check. Current baselines use all file-level rules. The historical record still guards against reintroductions. See [operation retirement](../../../docs/development/operation-retirement.md).
- `Verify-InteropArtifacts.ps1` verifies the approved interop assembly, canonical API manifest, provenance, and binary allowlist.
- `Test-LocalSpatialAnalyzerHost.ps1` verifies Debug source-host composition without starting SpatialAnalyzer.
- `Test-RuntimePerformance.ps1` runs vendor-independent fake-worker measurements and structural bounded-state checks.

Add `-IncludeGrpc` to measure generated clients through loopback HTTP/2, production
typed mappings, policy/admission, the supervisor, and the named-pipe codec. It
records scalar, nested, and 32/1,024/4,096-double list calls, concurrency 16, and a
256-request delayed burst with typed overload rejection. Logging is measured both
enabled and disabled; the run also verifies drained accounting and an idle
heartbeat. Each measured case has 40 warmups and 400 samples with p50/p95/p99,
throughput, and allocation reports in `grpc-*.json` beside the existing evidence.
Run from this target directory with the locked dependencies restored:

```powershell
./eng/Test-RuntimePerformance.ps1 -IncludeGrpc -OutputDirectory artifacts/performance-local
```

The SDK peer is synthetic and owns no COM state. Client, host, and test assertions
share the parent allocation measurement; worker allocations are reported
separately. Timing includes scheduling and GC, and concurrent machine activity can
affect results. Compare repeated Release runs on the same idle machine. The checks
enforce state/accounting invariants, not hardware-dependent latency thresholds;
these results do not establish SpatialAnalyzer throughput.

## Packaging and smoke tests

```powershell
./eng/Test-WindowsPackage.ps1 -Version 0.1.0-local
./eng/Test-ProtocolArtifact.ps1 -Version 0.1.0-local
./eng/Test-ClientConformancePackage.ps1 -Version 0.1.0-local
./eng/Test-ClientScenarios.ps1 `
  -PackagePath artifacts/package-smoke/briosa-0.1.0-local-sa-2026.1.0529.7-win-x64.zip
./eng/Test-CliScenarios.ps1 `
  -PackagePath artifacts/package-smoke/briosa-0.1.0-local-sa-2026.1.0529.7-win-x64.zip
```

- `New-WindowsPackage.ps1` creates the self-contained Briosa Windows package. It includes build and interop provenance, the protocol descriptor set `descriptor/briosa.protoset`, and `Briosa.Cli.exe` at the package root, but does not duplicate the runtime operation registry or include a catalog. The CLI shares the server's runtime files; a file that both publish with different bytes stops the build and is named. It requires Buf (`-BufPath`, default `buf`) and stops before publishing when Buf is missing.
- `Test-WindowsPackage.ps1` builds twice, checks byte reproducibility, that the packaged descriptor set is the same in both builds and equals the one in a protocol artifact built from the same revision, manifests, checksums, license notices, the exact files Briosa signs, the CLI's six files and that the assemblies it shares are the server's, `Briosa.Cli.exe version` and `help` from the extracted package without a server, diagnostics, loopback startup, and rejection of unsafe endpoint binding.
- `Test-CliScenarios.ps1` runs the packaged CLI and MCP server against the packaged server, started inert with a fake application and worker: without a server; before SpatialAnalyzer is connected; and connected through the public lifecycle RPCs, with `status`, `ops categories`, `ops search`, `ops describe`, a read-only `call`, a `call` refused for its tier, one the read-only caller restriction denies, one the server's field-level validation rejects, partial success (MP code 4), a result spilled to a file and one that cannot be written, and the same over stdio MCP, with `initialize`, `tools/list`, all six default tools and arguments outside a tool's schema. The packaged scenarios also exercise SDK and application lifecycle changes with their explicit grants, using the packaged server with a fake SpatialAnalyzer application and a fake worker. It then runs `tests/Briosa.Cli.Tests/PackagedCliTests.cs` against the same executable and the test fake server: broken and missing error trailers, refusal of earlier servers, acceptance of the first supported version, hostile text, the working frame through both transports, and a cancelled MCP call with reattachment; their test results are kept with the diagnostics when they fail. Both check exit codes, envelope members, the verified server identity at the run's endpoint, exact standard error, strict JSON-RPC message shapes and IDs, and that no output repeats a request value. Every CLI and MCP process runs with a profile the script created and checked below its own temporary directory, which it creates new and holds until it deletes it, so nothing is written to the real per-user results directory; every wait, and every write to the MCP server, has a deadline.
- `New-ProtocolArtifact.ps1` packages the handwritten `.proto` sources and Buf descriptor set for normal ecosystem client generation.
- `ProtocolDescriptor.psm1` is the one descriptor build that both scripts use: it copies `buf.yaml` and the `proto` tree with LF line endings and runs Buf on that copy.
- `Test-ProtocolArtifact.ps1` verifies reproducibility, manifests, checksums, and descriptor equivalence.
- `New-ClientConformancePackage.ps1` composes the real self-contained server (built by `New-WindowsPackage.ps1`, so it also needs Buf), a deterministic fake worker, the handwritten scenario definitions, and the language-neutral runner into a target-qualified first-party client test artifact.
- `Test-ClientConformancePackage.ps1` builds that artifact twice, verifies its manifest, schema, checksums, and byte reproducibility, and exercises the runner with a minimal fixture. The artifact requires no SpatialAnalyzer installation, SDK binary, or license.
- `Test-ClientScenarios.ps1` starts the packaged server inert, uses the public lifecycle RPCs with a fake application and worker, and then runs standard generated gRPC scenarios. It covers success, unavailability, policy rejection, MP failure, getter failure, deadlines, cancellation, explicit watchdog recovery, and unsupported services.

Both packaged scenario scripts verify readiness with no attestation configured.
They also verify that a different runtime release blocks readiness when a matching
connected SpatialAnalyzer attestation is configured.

## Interop provenance

`Generate-SpatialAnalyzerInterop.ps1` is an explicit maintainer tool for a properly installed and licensed SDK/type library. It uses `TlbImp.exe` and `Briosa.InteropInspector`; it is unrelated to operation generation.

Do not run it merely to satisfy an ordinary build. Confirm redistribution approval before changing or publishing interop artifacts.

## Licensed SpatialAnalyzer

Run `./eng/Test-HarnessServerConfiguration.ps1` to verify settings isolation
and identity-source validation with synthetic inputs. The fixture runs in
ordinary Windows CI for SA `2026.1.0529.7` and requires no SpatialAnalyzer
installation or license.

`Test-LicensedSpatialAnalyzer.ps1` is the explicit local/package runner for the reviewed read-only generated-client workflow. It requires:

- Windows x64;
- a separately installed and licensed SpatialAnalyzer `2026.1.0529.7`;
- no competing SpatialAnalyzer SDK clients;
- an activated-SDK attestation version and evidence reference; and
- `-ConfirmLicensedSpatialAnalyzerTest`.

It starts or uses only the explicitly authorized exact-target environment, exercises the public gRPC API, and emits structural status. Leave both connected SpatialAnalyzer attestation parameters omitted to require `RUNTIME_VERIFICATION` from discovery in both client reports. Supply both parameters to allow fallback. A runtime-verified mismatch blocks readiness in either case. The script invokes a client executable directly and runs a client DLL through `dotnet`.

`Test-LocalLicensedLifecycle.ps1` is the serial opt-in lifecycle suite described
in [`../docs/licensed-local-lifecycle-validation.md`](../docs/licensed-local-lifecycle-validation.md).

`Test-LicensedRunnerState.ps1` and `Verify-LicensedRunnerWorkflow.ps1` protect the separately dispatched self-hosted runner workflow.

### Packaged CLI and MCP smoke check

Run this check only after the maintainer authorizes the reviewed script and its fixed requests. Before authorizing,
the maintainer confirms that the process listening at `-ServerAddress` is the installed `Briosa.Server.exe` for
SpatialAnalyzer `2026.1.0529.7`, with its real worker connected to a running SpatialAnalyzer and ready for MP work.
The evidence records the responses from that endpoint. The `licensed` label records the maintainer's assertion
about the worker, which Server `0.10.2` discovery cannot verify.
Use an open, idle job with at least one collection and a working frame. A single-collection job also lets the
check compare the active collection with collection zero. Keep the server and job steady for the full run.
Use the released Server `0.10.2` package or a later compatible release. The check requires exact matching SDK and
SpatialAnalyzer identities, compatibility `3.2` or a later `3.x` revision, and a reported `source_revision`.
A local server build may omit `source_revision`.
The server's own policy must admit Get Number of Collections, Get Active Collection Name, Get Active Units,
Get i-th Collection Name, Get Working Frame Properties, Get Defined Report Tags, and
`analysis_operations.query_points_to_objects` as operations. If any is denied outright, the description
checks stop the run before any MP call.

The check verifies status and discovery on both surfaces and runs six fixed read-only operations.
The active-units read must spill to a verified file. The other five accept inline or verified file delivery.
It also checks that a mutating request and a request with an operator dialog are refused before MP execution.
If the server already denies the dialog under its own policy, the script checks
that denial. The portable scenarios exercise both that case and denial by the caller restriction.

From this target directory, set the package directory, loopback address and evidence directory for the
authorized run. The package directory is the extracted Windows package root that contains `Briosa.Cli.exe`.
Use Git on PATH and pass the full reviewed commit SHA. The guard checks HEAD and the two smoke scripts
at verification time. Other files, the package, and replacement between hashing and launch are outside its scope.

```powershell
pwsh -NoProfile -NonInteractive -File ./eng/Test-LicensedCliSmoke.ps1 `
    -PackageDirectory 'C:\staging\briosa-package' -ServerAddress 'http://127.0.0.1:50051' `
    -EvidenceDirectory 'C:\staging\cli-smoke-evidence' -ScriptCommit '<reviewed-commit-sha>' `
    -ConfirmLicensedSpatialAnalyzerTest
```

The script writes `briosa-cli-smoke-licensed-*.json` in the requested directory outside the repository.
Keep both the evidence directory and the system temporary directory separate from the real per-user results
directory and its ancestors and descendants. The final record is published only after its temporary file is
flushed and closed. If publication fails, the console names the temporary file left in the evidence directory.
A leftover `.tmp` file is unpublished and cannot be used as the run result, even if its JSON is complete.
The record contains identities, disposition, timings, counts and check results. A companion `.progress.jsonl`
file records each started step and the disposition before and after each MP request. If the harness stops
unexpectedly, use its last complete line and the console to determine what may have run. The script warns
when the configured interaction mode is other than Silent.

The script creates a disposable
profile and verifies Windows resolves Local AppData there before starting the CLI. It verifies the spill in that
profile and compares the real per-user results listing and file metadata before and after the run. It attempts
profile cleanup on success and failure, leaving any unverified entries in place and reporting incomplete cleanup.
The spill is checked through one open file handle. An identical replacement made before the file is opened is
indistinguishable from the original ([#474](https://github.com/spatialanalyzer/briosa/issues/474)).
The package scenarios exercise the same fixed requests against a fake worker and label their records `fake-worker`.

## Removed pipeline

Issue #132 retired the custom catalog generator, disposition-completeness checks, generated operation documentation, generated conformance manifests, release audit, and stale-artifact gates. Git history preserves those tools and outputs. The retained `inventory`, `bindings`, and `values` trees are reference snapshots, not inputs to these scripts.
