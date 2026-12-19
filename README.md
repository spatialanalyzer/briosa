# Briosa

[Documentation](https://briosa.dev/) | [API Reference](https://briosa.dev/api/grpc) | [First MP Command](https://briosa.dev/docs/getting-started/first-request)

Briosa is an open-source gRPC bridge around the Hexagon SpatialAnalyzer SDK. This repository builds a separate, version-locked Briosa product for every supported SpatialAnalyzer release.

Briosa does not include SpatialAnalyzer, its SDK, or a license. Install and license the matching SpatialAnalyzer separately. SpatialAnalyzer must be running before the SDK connects.

> **Server 0.14.0 is available.** It declares compatibility 4.1.
> When upgrading from 0.13.x, upgrade the server and client together. See
> [upgrading to Server 0.14.0](docs/development/contract-major-4.md) for the
> package combinations, required inputs, recovery behavior and rollback.

## Supported targets

| SpatialAnalyzer target | Product source | Public protobuf package | Generated C# namespace |
| --- | --- | --- | --- |
| `2026.1.0529.7` | [`targets/2026.1.0529.7`](targets/2026.1.0529.7) | `briosa` | `Briosa` |
| `2024.1.0508.5` | [`targets/2024.1.0508.5`](targets/2024.1.0508.5) | `briosa` | `Briosa` |

Briosa Server [0.14.0](https://github.com/spatialanalyzer/briosa/releases/tag/v0.14.0) is available for SpatialAnalyzer 2024.1.0508.5 and 2026.1.0529.7. It was published on 2026-12-19. Choose your exact SpatialAnalyzer release in Briosa Installer 0.4.2 or download the signed Windows ZIP from the release page. If your client starts the server from the ZIP, follow the [upgrade guide](docs/development/contract-major-4.md) to select the extracted `Briosa.Server.exe` by absolute path with `portable` scope. Clear any installation ID from the client configuration when using an executable path.

Two client generations work with Server 0.14.0. For the 95 inputs that gained item fields, prefer .NET or JavaScript/TypeScript 0.8.0 or Python 0.7.0. These clients send item references and require compatibility 4.1 or a later 4.x revision. .NET and JavaScript/TypeScript 0.7.0 and Python 0.6.0 send object references and accept compatibility 4.0 or a later 4.x revision. Install the package for your exact SpatialAnalyzer release.

| Client | Sends item references | Sends object references |
| --- | --- | --- |
| .NET | 0.8.0 for [SA 2024](https://www.nuget.org/packages/Briosa.2024.1.0508.5/0.8.0) and [SA 2026](https://www.nuget.org/packages/Briosa.2026.1.0529.7/0.8.0) | 0.7.0 for [SA 2024](https://www.nuget.org/packages/Briosa.2024.1.0508.5/0.7.0) and [SA 2026](https://www.nuget.org/packages/Briosa.2026.1.0529.7/0.7.0) |
| JavaScript/TypeScript | 0.8.0 for [SA 2024](https://www.npmjs.com/package/@spatialanalyzer/briosa-2024.1.0508.5/v/0.8.0) and [SA 2026](https://www.npmjs.com/package/@spatialanalyzer/briosa-2026.1.0529.7/v/0.8.0) | 0.7.0 for [SA 2024](https://www.npmjs.com/package/@spatialanalyzer/briosa-2024.1.0508.5/v/0.7.0) and [SA 2026](https://www.npmjs.com/package/@spatialanalyzer/briosa-2026.1.0529.7/v/0.7.0) |
| Python | 0.7.0 for [SA 2024](https://pypi.org/project/briosa-2024-1-0508-5/0.7.0/) and [SA 2026](https://pypi.org/project/briosa-2026-1-0529-7/0.7.0/) | 0.6.0 for [SA 2024](https://pypi.org/project/briosa-2024-1-0508-5/0.6.0/) and [SA 2026](https://pypi.org/project/briosa-2026-1-0529-7/0.6.0/) |

Moving to item references changes the code of some calls. See the [migration steps](docs/development/contract-major-4.md#move-to-the-item-reference-clients).

**Never repeat `ConstructTcpFixture` to recover its answer.** With .NET or JavaScript/TypeScript 0.7.0 or Python 0.6.0, the call can complete in SpatialAnalyzer and still end with `DataLoss`, because the object result cannot represent the type `TCP Fixture`. The newer clients return the fixture as an item. Their call can also fail after completion if the returned reference is incomplete. In every case the fixture may already exist. Inspect the job before continuing.

On 2026-12-19 each signed package passed the 57-step Silent sweep on its exact SpatialAnalyzer release, including the final read of a plane variable. In a separate scratch job on each release, .NET and JavaScript/TypeScript 0.7.0, Python 0.6.0 and the bundled CLI and MCP server passed point workflow checks ([record](https://github.com/spatialanalyzer/briosa/issues/619)). These checks do not cover .NET and JavaScript/TypeScript 0.8.0, Python 0.7.0, every item input or every typed output. The corrected radial projection call still needs a licensed check.

Server [0.13.1](https://github.com/spatialanalyzer/briosa/releases/tag/v0.13.1) was published on 2026-12-14 for both SpatialAnalyzer releases. It works with the same 0.5.x clients and gRPC bindings as Server 0.13.0. It accepts relationship updates with at least one nonempty list, corrects several values sent for omitted inputs, rejects ambiguous references before dispatch, and reports clearer startup and recovery diagnostics. Upgrade the server and worker together from the same package. The licensed checks for these changes used a pre-release build on both targets. The [Server 0.13.1 validation record](docs/development/contract-major-3.md#server-0131) describes what remains unverified.

Server [0.13.0](https://github.com/spatialanalyzer/briosa/releases/tag/v0.13.0) was published on 2026-12-08. It added `Briosa.Cli.exe` (the JSON command-line tool, local stdio MCP server, and opt-in lifecycle controls) to the `2024.1.0508.5` Windows package, reported caller cancellation consistently on CLI and MCP lifecycle commands, declared long-path awareness on the five Briosa executables in each package (effective where Windows long paths are enabled), and built protocol descriptors at start-up on both targets. Starting with Server [0.12.0](https://github.com/spatialanalyzer/briosa/releases/tag/v0.12.0) (published on 2026-12-04), Briosa automatically checks the connected SpatialAnalyzer version on both targets, so on a matching station you no longer need to save that version in Control Center or the server configuration before running MP commands; this check stays Provisional until the vendor confirms the format and meaning of the version text that SpatialAnalyzer returns. The `2026.1.0529.7` Windows package added opt-in SDK and application lifecycle commands to the CLI and MCP server in 0.12.0. On the signed Server 0.12.0 package for SpatialAnalyzer 2026.1.0529.7, Status, Start, Connect, Stop, and one read-only query over the CLI and MCP, and Launch and Close over the CLI, passed a licensed SpatialAnalyzer check on 2026-12-04 ([record](targets/2026.1.0529.7/docs/testing/evidence/cli-lifecycle-licensed-2026-12-04.md)); the remaining lifecycle gaps are tested against fakes only, and no licensed check has been run against the signed Server 0.13.0 packages.

The Windows packages include `Briosa.Cli.exe`, a JSON command-line tool and local stdio MCP server, from Server 0.11.0 for SpatialAnalyzer 2026.1.0529.7 and from Server 0.13.0 for SpatialAnalyzer 2024.1.0508.5. The CLI and MCP server attach to a running Briosa server for the matching SpatialAnalyzer release on the same computer and can run read-only MP operations. A [licensed check](https://github.com/spatialanalyzer/briosa/issues/616) on each target used Server 0.14.0-dev.2 to read a new plane fit through the CLI and MCP. The SA 2024 [lifecycle checks](https://github.com/spatialanalyzer/briosa/issues/534) remain pending. Use the CLI and MCP guides for your exact SpatialAnalyzer release: [SA 2026 CLI](targets/2026.1.0529.7/docs/operations/briosa-cli.md), [SA 2026 MCP server](targets/2026.1.0529.7/docs/operations/briosa-mcp.md), [SA 2024 CLI](targets/2024.1.0508.5/docs/operations/briosa-cli.md), and [SA 2024 MCP server](targets/2024.1.0508.5/docs/operations/briosa-mcp.md).

If you stay on Server 0.13.1 or roll back to it, pin a compatible client for the same exact SpatialAnalyzer release. [.NET 0.6.0](https://github.com/spatialanalyzer/briosa-dotnet/blob/c9235668a67d69c56d00354a42ef2e5ba141b0ce/README.md#breaking-changes-in-060), [JavaScript/TypeScript 0.6.0](https://github.com/spatialanalyzer/briosa-js/blob/9a261b2402d01fb58a9428cf3aa016b6bedb95cb/README.md#changes-in-client-060), and [Python 0.5.3](https://github.com/spatialanalyzer/briosa-py/releases/tag/v0.5.3) are available for both targets. Both 0.6.0 clients work with Servers 0.10.0 through 0.13.1 and keep 0.10.0 as their minimum. Earlier 0.5.x clients remain supported. Update pinned server versions and server and worker paths to the matching 0.13.1 package. See [versioning and compatibility](https://github.com/spatialanalyzer/briosa/blob/main/docs/versioning.md) and the [Server 0.13.1 release notes](https://github.com/spatialanalyzer/briosa/releases/tag/v0.13.1).

**Upgrade the Python client from 0.5.0 or 0.5.1 to 0.5.3.** Python clients 0.5.0 and 0.5.1 could silently send the wrong value for eight enum choices, including `ObjectType.SURFACE`. Python 0.5.2 corrected those choices. Python 0.5.3 keeps the corrections and improves startup diagnostics. Check earlier results before deciding whether to repeat an operation.

**Rebuild .NET applications when you move from 0.5.2 to 0.6.0.** `CreatePictureCalloutAsync` and `LrApdisActivateMcmCalibrationAsync` have new signatures, and a caller compiled against 0.5.2 can throw `MissingMethodException`. `Vector` now requires `X`, `Y`, and `Z`. With default `System.Text.Json` settings, JSON that lacks a coordinate throws `JsonException`, including in an application that was not rebuilt. See the [.NET 0.6.0 upgrade notes](https://github.com/spatialanalyzer/briosa-dotnet/blob/c9235668a67d69c56d00354a42ef2e5ba141b0ce/README.md#breaking-changes-in-060).

**Check your Node.js version before you move JavaScript/TypeScript from 0.5.x to 0.6.0.** Client 0.6.0 declares Node.js `^20.19.0 || ^22.13.0 || >=23.5.0 <27`. On a supported version, 0.6.0 loads from CommonJS with synchronous `require()` as well as dynamic `import()`. If your Node.js version meets the 0.5.3 requirement (`>=20.19.0`) but falls outside the 0.6.0 range, stay on 0.5.3 and use dynamic `import()` from CommonJS. See the [JavaScript/TypeScript 0.6.0 upgrade notes](https://github.com/spatialanalyzer/briosa-js/blob/9a261b2402d01fb58a9428cf3aa016b6bedb95cb/README.md#changes-in-client-060).

For `SetRelationshipAssociatedData` on Server 0.13.1, supply at least one of the four lists. Every list you send must contain at least one entry. On the 2026 target, it also accepts `ExtractGeometryFromPointClouds` without bounding points. These omissions need Server 0.13.1 and .NET 0.5.2 or 0.6.0, Python 0.5.2 or 0.5.3, or JavaScript/TypeScript 0.6.0. JavaScript/TypeScript 0.5.x requires all of them. With Servers 0.10.0 through 0.13.0, supply all four lists and, for geometry extraction on the 2026 target, the bounding points. Server 0.10.0 and later accept an omitted report template and the five scalar inputs that .NET 0.6.0 now leaves unset on omission. See the [relationship list guide](docs/development/argument-defaults-migration.md#relationship-lists) and the [optional scalar and template rules](docs/development/argument-defaults-migration.md#optional-scalars-and-the-report-template).

JavaScript/TypeScript 0.5.3 and 0.6.0 keep the larger HTTP/2 receive window introduced in 0.5.2 to mitigate missing replies after large responses. The issue remains open. [#450](https://github.com/spatialanalyzer/briosa/issues/450)

Server 0.10.2 introduced field-level validation details, `mp_step` in capability discovery, a bundled `descriptor/briosa.protoset`, and the `briosa-caller-restriction` header to narrow admission for one MP operation call. These features are available to direct gRPC callers using the exact-target protocol artifact. Servers before 0.10.2 ignore that header. Server 0.10.1 raised the worker result budget from 64 KiB to 1 MiB, added typed policy-denial details, per-capability request options, lifecycle bounds, and the configured interaction mode to discovery, which client 0.5.1 exposes, and shipped the bundled dependency notices. [Server 0.10.2 release notes](https://github.com/spatialanalyzer/briosa/releases/tag/v0.10.2) · [Server 0.10.1 release notes](https://github.com/spatialanalyzer/briosa/releases/tag/v0.10.1)

Published 0.4.0 clients reject Server 0.13.1 before launch. Keep Server 0.9.2 installed side by side for those clients or upgrade the application to one of the client versions listed above for Server 0.13.1. Direct gRPC callers moving from Server 0.9.x should regenerate bindings from the exact-target protocol artifact. Server 0.10.0 replaced allow/deny lists with named admission profiles and a narrower `standard` default, made some previously defaulted inputs required and selected optional arguments omissible, removed nine operations, and added typed partial-success and SDK-fault outcomes alongside explicit lifecycle bounds. See the [Server 0.10.0 release record](docs/development/contract-major-3.md) and its [admission](docs/development/admission-profile-migration.md), [argument](docs/development/argument-defaults-migration.md), and [retirement](docs/development/operation-retirement.md) guides.

For the 2024 target, earlier local licensed checks covered six read-only operations, two string-setter operations, and basic lifecycle behavior. Broader runtime coverage remains outstanding. See the [compatibility and validation record](targets/2024.1.0508.5/docs/development/sa2024-compatibility.md).

Each target subtree owns its solution, protobuf definitions, server, worker, tests, tools, dependency pins, interop boundary, reference evidence, packaging scripts, and target-specific documentation. Target projects must not reference projects or source from another target. A running server is built for exactly one SA release and controls one active SDK/SA instance; there is no runtime SA-version selector.

A Briosa semantic release such as `1.2.3` produces one server artifact and one protocol artifact per supported target. Artifact and client-package names carry the SA release, while public RPC names and generated language namespaces remain stable to make ordinary SA upgrades straightforward.

## Build a target

Requirements are Windows x64, the .NET 10 SDK selected by [`global.json`](global.json), and Buf.

```powershell
cd targets/2026.1.0529.7
dotnet restore Briosa.slnx --locked-mode
dotnet build Briosa.slnx -c Release --no-restore
dotnet test Briosa.slnx -c Release --no-build --no-restore
./eng/Verify-Protocol.ps1
./eng/Verify-InteropArtifacts.ps1 -NoBuild
```

Ordinary builds and tests do not require SpatialAnalyzer or a license. See the [SA 2026.1.0529.7 target guide](targets/2026.1.0529.7/README.md) for its API, package, smoke-test, and licensed-development workflows.

## Add another SpatialAnalyzer target

Adding a target is an explicit product fork, not a shared-project extension:

1. Create `targets/<exact-sa-release>/` as a complete copy of the closest reviewed target.
2. Change the exact SA identity, interop input/provenance, dependency pins, evidence, and target documentation inside the new subtree.
3. Review every retained MP operation against the new release; do not assume compatibility merely because the public `briosa` package is stable.
4. Keep all project references and source includes inside the new target subtree.
5. Add the target to the explicit matrices in CI and release workflows and add or update its protected licensed workflow.
6. Produce target-qualified server and protocol artifacts and validate exact-version mismatch rejection before MP execution.

Repository-wide governance, current architecture, workflow policy, and release orchestration remain at the root. See the [exact-target product model](docs/architecture/exact-target-product-model.md).

## Maintainer Infrastructure

See the [maintainer runbooks](docs/maintainers/README.md) for Azure release signing
and the `briosa.dev` domain, documentation, and download hosting setup.

## License

Briosa is licensed under Apache-2.0. SpatialAnalyzer, the SA SDK, their brands, proprietary binaries, and proprietary implementation remain Hexagon intellectual property.
