# Engineering scripts

The [2024 validation record](../docs/development/sa2024-compatibility.md)
distinguishes portable verification from the unexecuted licensed scenarios.

The scripts in this directory validate handwritten Briosa source, standard protobuf artifacts, Windows packaging, the supervised worker runtime, and the opt-in licensed read-only operation paths. None reconstructs or verifies a custom command catalog.

## Ordinary validation

```powershell
dotnet restore Briosa.slnx --locked-mode
dotnet build Briosa.slnx -c Release --no-restore
dotnet test Briosa.slnx -c Release --no-build --no-restore
./eng/Verify-Protocol.ps1
./eng/Verify-InteropArtifacts.ps1 -NoBuild
```

- `Verify-Protocol.ps1` formats, lints, and builds the handwritten protobuf contracts with Buf. `-AgainstRef` optionally runs the file-level breaking check. `RetiredOperations.psm1` removes only the operations listed in `docs/development/retired-operations.json` from the baseline first; see [operation retirement](../../../docs/development/operation-retirement.md).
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
  -PackagePath artifacts/package-smoke/briosa-0.1.0-local-sa-2024.1.0508.5-win-x64.zip
```

- `New-WindowsPackage.ps1` creates the self-contained Briosa Windows package. It includes build and interop provenance and the protocol descriptor set `descriptor/briosa.protoset`, but does not duplicate the runtime operation registry or include a catalog. It requires Buf (`-BufPath`, default `buf`) and stops before publishing when Buf is missing.
- `Test-WindowsPackage.ps1` builds twice, checks byte reproducibility, that the packaged descriptor set is the same in both builds and equals the one in a protocol artifact built from the same revision, manifests, checksums, diagnostics, loopback startup, and rejection of unsafe endpoint binding.
- `New-ProtocolArtifact.ps1` packages the handwritten `.proto` sources and Buf descriptor set for normal ecosystem client generation.
- `ProtocolDescriptor.psm1` is the one descriptor build that both scripts use: it copies `buf.yaml` and the `proto` tree with LF line endings and runs Buf on that copy.
- `Test-ProtocolArtifact.ps1` verifies reproducibility, manifests, checksums, and descriptor equivalence.
- `New-ClientConformancePackage.ps1` composes the real self-contained server (built by `New-WindowsPackage.ps1`, so it also needs Buf), a deterministic fake worker, the handwritten scenario definitions, and the language-neutral runner into a target-qualified first-party client test artifact.
- `Test-ClientConformancePackage.ps1` builds that artifact twice, verifies its manifest, schema, checksums, and byte reproducibility, and exercises the runner with a minimal fixture. The artifact requires no SpatialAnalyzer installation, SDK binary, or license.
- `Test-ClientScenarios.ps1` starts the packaged server inert, uses the public lifecycle RPCs with a fake application and worker, and then runs standard generated gRPC scenarios. It covers success, unavailability, policy rejection, MP failure, getter failure, deadlines, cancellation, explicit watchdog recovery, and unsupported services.

The packaged gRPC scenarios verify readiness with no attestation configured
and verify that a different runtime release blocks readiness when a matching
connected SpatialAnalyzer attestation is configured.

## Interop provenance

`Generate-SpatialAnalyzerInterop.ps1` is an explicit maintainer tool for a properly installed and licensed SDK/type library. It uses `TlbImp.exe` and `Briosa.InteropInspector`; it is unrelated to operation generation.

Do not run it merely to satisfy an ordinary build. Confirm redistribution approval before changing or publishing interop artifacts.

## Licensed SpatialAnalyzer

Run `./eng/Test-HarnessServerConfiguration.ps1` to verify settings isolation
and identity-source validation with synthetic inputs. The fixture runs in
ordinary Windows CI for SA `2024.1.0508.5` and requires no SpatialAnalyzer
installation or license.

`Test-LicensedSpatialAnalyzer.ps1` is the explicit local/package runner for the reviewed read-only generated-client workflow. It requires:

- Windows x64;
- a separately installed and licensed SpatialAnalyzer `2024.1.0508.5`;
- no competing SpatialAnalyzer SDK clients;
- an activated-SDK attestation version and evidence reference; and
- `-ConfirmLicensedSpatialAnalyzerTest`.

It starts or uses only the explicitly authorized exact-target environment, exercises the public gRPC API, and emits structural status. Leave both connected SpatialAnalyzer attestation parameters omitted to require `RUNTIME_VERIFICATION` from discovery in both client reports. Supply both parameters to allow fallback. A runtime-verified mismatch blocks readiness in either case. The script invokes a client executable directly and runs a client DLL through `dotnet`.

`Test-LocalLicensedLifecycle.ps1` is an opt-in lifecycle suite for
`OwnedApplication`, `ExternalApplication`, and `SdkLossRecovery`. The SA 2024 readiness
probe passed a local licensed check on a matching station on 2026-12-02 and
stays **Provisional** until the vendor confirms the format. See the
[validation record](../docs/development/sa2024-compatibility.md).
The [instrument scenarios](../docs/operations/legacy-instruments.md) are separately
opt-in and require approved hardware fixtures.

`Test-LicensedRunnerState.ps1` and `Verify-LicensedRunnerWorkflow.ps1` protect the separately dispatched self-hosted runner workflow.

## Binding facts

`Update-Sa2024BindingFacts.ps1` is a local maintainer tool that curates the
[SA 2024 binding facts](../evidence/sa/2024.1.0508.5/README.md) for the registered
operations from the published MP command catalog. Only for embedded-quote labels does
it read private exports, and only when given a local clone. CI never runs it; the
portable `Sa2024BindingFactsTests` read only the committed file. It neither generates
nor gates operations.

## Removed pipeline

Issue #132 retired the custom catalog generator, disposition-completeness checks, generated operation documentation, generated conformance manifests, release audit, and stale-artifact gates. Git history preserves those tools and outputs. The 2024 port uses the completed command-difference review; it does not import the 2026 reference snapshots or use them as build inputs.
