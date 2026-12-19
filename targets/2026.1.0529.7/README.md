# Briosa for SpatialAnalyzer 2026.1.0529.7

Briosa is an open-source gRPC bridge around the Hexagon SpatialAnalyzer SDK. It exposes SpatialAnalyzer MP commands as strongly typed, language-neutral RPCs while keeping COM and SDK state inside a separately supervised Windows worker process.

Briosa does not include SpatialAnalyzer, its SDK, or a license. Install and license the matching SpatialAnalyzer separately. SpatialAnalyzer must be running before the SDK connects.

Briosa Server [0.14.0](https://github.com/spatialanalyzer/briosa/releases/tag/v0.14.0) (published on 2026-12-19) declares compatibility 4.1. Two client generations work with it. Prefer the clients that send item references. They require compatibility 4.1 or a later 4.x revision. The clients that send object references accept compatibility 4.0 or a later 4.x revision. Upgrade the server and client together. The [upgrade guide](../../docs/development/contract-major-4.md) covers required inputs, recovery and rollback.

| Client | Package | Sends item references | Sends object references |
| --- | --- | --- | --- |
| .NET | `Briosa.2026.1.0529.7` | [0.8.0](https://www.nuget.org/packages/Briosa.2026.1.0529.7/0.8.0) | [0.7.0](https://www.nuget.org/packages/Briosa.2026.1.0529.7/0.7.0) |
| JavaScript/TypeScript | `@spatialanalyzer/briosa-2026.1.0529.7` | [0.8.0](https://www.npmjs.com/package/@spatialanalyzer/briosa-2026.1.0529.7/v/0.8.0) | [0.7.0](https://www.npmjs.com/package/@spatialanalyzer/briosa-2026.1.0529.7/v/0.7.0) |
| Python | `briosa-2026-1-0529-7` | [0.7.0](https://pypi.org/project/briosa-2026-1-0529-7/0.7.0/) | [0.6.0](https://pypi.org/project/briosa-2026-1-0529-7/0.6.0/) |

With .NET or JavaScript/TypeScript 0.7.0 or Python 0.6.0, `ConstructTcpFixture` can complete and still end with `DataLoss`. The newer clients return the fixture as an item, and their call can also fail after completion. In every case the fixture may already exist. Inspect the job and never repeat the construction.

On 2026-12-19 the signed package passed the 57-step Silent sweep on this release, including the final read of a plane variable. In a separate scratch job, .NET and JavaScript/TypeScript 0.7.0, Python 0.6.0 and the bundled CLI and MCP server passed point workflow checks ([record](https://github.com/spatialanalyzer/briosa/issues/619)). These checks do not cover .NET and JavaScript/TypeScript 0.8.0 or Python 0.7.0. The corrected radial projection call still needs a licensed check.

Keep the client versions below for Server 0.13.1.

Briosa Server [0.13.1](https://github.com/spatialanalyzer/briosa/releases/tag/v0.13.1) (published on 2026-12-14) works with the same 0.5.x clients and gRPC bindings as Server 0.13.0. It accepts `SetRelationshipAssociatedData` requests with one to four nonempty lists and `ExtractGeometryFromPointClouds` requests without bounding points, corrects several values sent for omitted inputs, rejects ambiguous references before dispatch, and reports clearer startup and recovery diagnostics. Upgrade the server and worker together from the same package. The licensed checks for these changes used a pre-release build ([record](docs/testing/evidence/probe-session-6-2026.1.0529.7-2026-12-13.md)), and the release notes list what remains unverified.

For Server 0.13.1 on this target, use [.NET 0.6.0](https://github.com/spatialanalyzer/briosa-dotnet/blob/c9235668a67d69c56d00354a42ef2e5ba141b0ce/targets/2026.1.0529.7/README.md#breaking-changes-in-060) (`Briosa.2026.1.0529.7`), [JavaScript/TypeScript 0.6.0](https://github.com/spatialanalyzer/briosa-js/blob/9a261b2402d01fb58a9428cf3aa016b6bedb95cb/targets/2026.1.0529.7/README.md#changes-in-client-060) (`@spatialanalyzer/briosa-2026.1.0529.7`), or [Python 0.5.3](https://github.com/spatialanalyzer/briosa-py/releases/tag/v0.5.3). Both 0.6.0 clients work with Servers 0.10.0 through 0.13.1, and earlier 0.5.x clients remain supported.

Rebuild .NET applications that move from 0.5.2, because two method signatures changed and `Vector` now requires all three coordinates. Check the Node.js range of JavaScript/TypeScript 0.6.0 before you move from 0.5.x.

Omitting a relationship list or the bounding points of `ExtractGeometryFromPointClouds` needs Server 0.13.1 and .NET 0.5.2 or 0.6.0, Python 0.5.2 or 0.5.3, or JavaScript/TypeScript 0.6.0. Server 0.10.0 and later accept omissions of the report template and the five scalar inputs in the [upgrade table](../../docs/development/argument-defaults-migration.md#optional-scalars-and-the-report-template). Licensed checks have not established whether SpatialAnalyzer keeps or clears the entries of an omitted list. The omitted picture scale and LR APDIS calibration selectors also remain unverified. See [versioning and compatibility](../../docs/versioning.md) and the [argument rules](../../docs/development/argument-defaults-migration.md#relationship-lists).

Server [0.13.0](https://github.com/spatialanalyzer/briosa/releases/tag/v0.13.0) (published on 2026-12-08) added consistent caller-cancellation reporting on CLI and MCP lifecycle commands, long-path awareness on the five Briosa executables in the Windows package (effective where Windows long paths are enabled), and start-up protocol descriptor initialization. Starting with Server [0.12.0](https://github.com/spatialanalyzer/briosa/releases/tag/v0.12.0), Briosa automatically verifies the version of the connected SpatialAnalyzer on a matching station; this check stays Provisional until the vendor confirms the format and meaning of the version text that SpatialAnalyzer returns. See the [Control Center](docs/operations/control-center.md) and [health and discovery](docs/operations/health-and-discovery.md) guides for fallback and mismatch handling. The Windows package has included `Briosa.Cli.exe` since Server 0.11.0 and added opt-in CLI and MCP lifecycle controls in Server 0.12.0; on the signed Server 0.12.0 package, status, Start, Connect, Stop, and one read-only query over the CLI and MCP, and Launch and Close over the CLI, passed a licensed SpatialAnalyzer check on 2026-12-04 ([record](docs/testing/evidence/cli-lifecycle-licensed-2026-12-04.md)), while the remaining lifecycle gaps are tested against fakes only and no licensed check has been run against the signed Server 0.13.0 package. See the [CLI](docs/operations/briosa-cli.md) and [MCP server](docs/operations/briosa-mcp.md) guides.

## Current API

The current exact target is SpatialAnalyzer `2026.1.0529.7`. The handwritten [protobuf definitions](proto/briosa) and [operation registry](src/Briosa.Server/Operations/SpatialAnalyzerApi.cs) define the compiled MP surface; `DiscoveryService/ListCapabilities` reports the runtime-policy-admitted subset. Inventory entries, retained evidence, former catalog entries, prose lists, and code present only in Git history are not supported operations.

The wire package is `briosa` and the generated C# namespace is `Briosa`; the exact SA release belongs to this product and its artifact identity, not to public RPC or type names. The handwritten server mappings are under [src/Briosa.Server/Operations](src/Briosa.Server/Operations). The [operation and workflow guide index](docs/operations/README.md) organizes this target's guides.

## Operation strategy

Briosa delivers complete handwritten MP-operation vertical slices, either individually or in coherent batches. Each operation includes:

1. an MP-compatible strongly typed protobuf RPC;
2. handwritten host, worker-command, result, and SDK mapping;
3. capability and policy registration;
4. portable success and failure tests;
5. an explicit real-SA validation status; and
6. user documentation.

Related operations may share service, workflow, test, and documentation context when every command remains independently reviewable. There is no fixed batch maximum. Standard protobuf and gRPC tools still generate transport plumbing and clients. Briosa has no custom operation generator and no generic public `ExecuteCommand` RPC. See the [operation and protocol model](../../docs/architecture/operation-and-protocol-model.md).

Generative-AI tools may draft a vertical slice from maintainer-provided MP and SDK evidence. Committed source, tests, observations, and engineering review are authoritative.

## Runtime architecture

- The public ASP.NET Core host never owns COM state.
- Starting the public host alone does not start the SDK or SpatialAnalyzer.
- One supervised worker process owns one SDK connection.
- One worker-owned STA serializes the full `SetStep` → setters → `ExecuteStep` → MP result → getters sequence.
- A timeout or caller cancellation does not imply that an in-flight COM operation stopped.
- SDK recovery is explicit, creates a disconnected replacement, and never automatically replays an ambiguous command.
- Readiness requires exact-match activated-SDK evidence, a bounded execution-channel probe (`Make a System String` with `SA Version`) that reads the connected-SA version at runtime, and an exact-match connected-SA identity (falling back to a matching connected-SA attestation only when the probe returns unrecognized text).
- The initial target is single-tenant; queue serialization is not cross-client workflow isolation.
- The endpoint binds to loopback by default.
- Audit events contain operation identity and structural outcomes, not command arguments or returned values.

The repository-wide [current architecture](../../docs/architecture/README.md) describes these constraints in detail.

## Build and test

Requirements:

- Windows x64;
- .NET 10 SDK selected by the repository [`global.json`](../../global.json); and
- Buf for protobuf formatting, linting, descriptors, and compatibility checks.

From this target directory:

```powershell
dotnet restore Briosa.slnx --locked-mode
dotnet build Briosa.slnx -c Release --no-restore
dotnet test Briosa.slnx -c Release --no-build --no-restore
./eng/Verify-Protocol.ps1
./eng/Verify-InteropArtifacts.ps1 -NoBuild
```

These commands do not require SpatialAnalyzer, a license, or proprietary SDK installation beyond the approved committed interop boundary.

Package and standard generated-client smoke validation:

```powershell
./eng/Test-WindowsPackage.ps1 -Version 0.1.0-local
./eng/Test-ProtocolArtifact.ps1 -Version 0.1.0-local
./eng/Test-ClientConformancePackage.ps1 -Version 0.2.0-local
./eng/Test-ClientScenarios.ps1 `
  -PackagePath artifacts/package-smoke/briosa-0.1.0-local-sa-2026.1.0529.7-win-x64.zip
```

The smoke scenarios start the packaged server inert, drive public lifecycle RPCs with fake application and worker processes, and cover readiness, MP failure, output retrieval failure, policy rejection, caller deadline, cancellation, explicit watchdog recovery, and unsupported services without starting SpatialAnalyzer. The separate first-party client conformance artifact lets each language client run a shared versioned set of lifecycle, failure, recovery, and cleanup scenarios against the same real packaged server.

## Local licensed SpatialAnalyzer workflow

The conventional source workflow is documented in [Local gRPC server development](docs/development/local-grpc-server.md). It requires a separately installed and licensed exact-target SpatialAnalyzer. The worker verifies the activated SDK from its process executable and reads the connected SpatialAnalyzer version with the readiness probe; operator attestation is needed only when runtime evidence is unavailable (for example, unrecognized probe text).

After starting exactly one eligible SpatialAnalyzer instance (and configuring any fallback attestation only if runtime evidence is unavailable):

```powershell
dotnet run --project src/Briosa.Server --launch-profile SpatialAnalyzer
```

In a second shell:

```powershell
grpcurl -plaintext -d '{}' 127.0.0.1:50051 `
  briosa.SpatialAnalyzerSdkLifecycle/StartSpatialAnalyzerSdk

# Supply the sdkGeneration returned above.
grpcurl -plaintext -d '{"expectedSdkGeneration":1}' 127.0.0.1:50051 `
  briosa.SpatialAnalyzerSdkLifecycle/ConnectToSpatialAnalyzer

grpcurl -plaintext -d '{}' 127.0.0.1:50051 `
  briosa.FileOperations/GetWorkingDirectory

grpcurl -plaintext -d '{}' 127.0.0.1:50051 `
  briosa.AnalysisOperations/GetNumberOfCollections

grpcurl -plaintext -d '{"collectionIndex":0}' 127.0.0.1:50051 `
  briosa.AnalysisOperations/GetIthCollectionName

grpcurl -plaintext -d '{}' 127.0.0.1:50051 `
  briosa.ConstructionOperations/GetActiveCollectionName

grpcurl -plaintext -d '{}' 127.0.0.1:50051 `
  briosa.UtilityOperations/GetActiveUnits

grpcurl -plaintext -d '{}' 127.0.0.1:50051 `
  briosa.UtilityOperations/GetWorkingFrameProperties
```

Do not attach competing SDK clients. The protected licensed workflow and local runner intentionally report only structural success and never print returned SpatialAnalyzer values.

The opt-in server-owned, external-application, and unexpected-SDK-loss lifecycle
scenarios are documented in
[Licensed local lifecycle validation](docs/licensed-local-lifecycle-validation.md).

## Adding an MP operation

Start with a focused GitHub issue for one command or a coherent command batch. Preserve each MP command's established names wherever protobuf and the implementation language permit it. A developer familiar with MP programming should recognize the RPC and fields directly.

The [command-surface selection guide](docs/development/v1-command-surface.md)
records the accepted selection and v1 freeze rules. Inventory or
historical-candidate membership does not select an operation. The separate
[public MP catalog workstream](https://github.com/spatialanalyzer/briosa-docs/issues/13)
documents every retained command—including unsupported commands—without becoming
a runtime or implementation authority.

A typical slice changes:

- `proto/briosa/...`;
- `src/Briosa.Server/Operations/...`;
- the worker SDK seam only when a new exact binding or value codec is needed;
- `SpatialAnalyzerApi.Operations`;
- one reviewed row in `src/Briosa.Server/Security/OperationClassification.cs`;
- portable protocol, server, worker, and smoke tests as appropriate; and
- operation documentation and real-SA validation status.

The follow-up must build without editing or extending a Briosa-specific generator.

## Reference evidence

The retained [inventory](inventory), [bindings](bindings), and [values](values) trees are non-authoritative reference snapshots. The [exact-target evidence guide](docs/development/exact-target-evidence.md) explains provenance, precedence, and limits. These snapshots do not define support, approve commands, generate source, or participate in ordinary build completeness gates.

Raw installed documentation, raw View SDK Code, ObjectiveSA source, proprietary binaries, paths, credentials, and licensed data are not copied into the repository. Removed catalogs, dispositions, generated conformance manifests, and historical generated operation artifacts remain recoverable from Git history.

## Packaging and security

The Windows package is self-contained for Briosa but does not bundle SpatialAnalyzer. It contains safe build coordinates and the approved interop provenance; the runtime discovery service reports the admitted operation surface. See [Windows package](docs/operations/windows-package.md), [health and discovery](docs/operations/health-and-discovery.md), and [protocol artifacts](docs/operations/protocol-artifacts.md).

Remote authentication, authorization, TLS, and command-risk policy remain unresolved. Keep production bindings loopback-only.

## License

Briosa is licensed under Apache-2.0. SpatialAnalyzer, the SA SDK, their brands, proprietary binaries, and proprietary implementation remain Hexagon intellectual property.
