# Versioning and compatibility

Briosa server releases and first-party client libraries (.NET, JavaScript/TypeScript, and Python) are versioned independently. Each server and client package is also built for one exact SpatialAnalyzer release (`2026.1.0529.7` or `2024.1.0508.5`). Choose the client package and server package for the same SpatialAnalyzer release.

<a id="server-0140-in-development"></a>

## Server 0.14.0

Server [0.14.0](https://github.com/spatialanalyzer/briosa/releases/tag/v0.14.0)
was published on 2026-12-19 for both SpatialAnalyzer releases. It declares
compatibility 4.1. It requires explicit values in nested fields and changes
the recovery instructions for worker refusals. Read the
[upgrade guide](development/contract-major-4.md) before installing it.

Two client generations work with Server 0.14.0. Prefer .NET or
JavaScript/TypeScript 0.8.0 or Python 0.7.0, which send item references. The
upgrade guide links the exact packages and the
[migration steps](development/contract-major-4.md#move-to-the-item-reference-clients).

The .NET and JavaScript/TypeScript 0.7.0 and Python 0.6.0 clients send object
references. They accept compatibility 4.0 or a later revision of 4. With Server
0.14.0 they can use every value their object fields can express. Their object
fields cannot express every item type. A `ConstructTcpFixture` call from these
clients can complete and still end with `DataLoss`. Inspect the job and never
repeat the construction.

The .NET and JavaScript/TypeScript 0.8.0 and Python 0.7.0 clients add
[typed item inputs](development/contract-major-4.md#revision-1) and require
compatibility 4.1 or a later revision of 4. They refuse a server that
declares compatibility 4.0, such as `0.14.0-dev.2`, before launch. The CLI and
MCP tools in the Server 0.14.0 package also require compatibility 4.1. Check
the version at installation selection and again at live discovery. Choose the
same exact SpatialAnalyzer release on both sides.

To return to Server 0.13.1, restore its worker, tools and matching clients
together. See the [rollback steps](development/contract-major-4.md#roll-back-to-server-0131).

## Compatible server and client versions

If you stay on Server 0.13.1 or roll back to it, pin a compatible client for the same exact SpatialAnalyzer release. [.NET 0.6.0](https://github.com/spatialanalyzer/briosa-dotnet/blob/c9235668a67d69c56d00354a42ef2e5ba141b0ce/README.md#breaking-changes-in-060), [JavaScript/TypeScript 0.6.0](https://github.com/spatialanalyzer/briosa-js/blob/9a261b2402d01fb58a9428cf3aa016b6bedb95cb/README.md#changes-in-client-060), and [Python 0.5.3](https://github.com/spatialanalyzer/briosa-py/releases/tag/v0.5.3) are available for both targets. Both 0.6.0 clients work with Servers 0.10.0 through 0.13.1 and keep 0.10.0 as their minimum. Earlier 0.5.x clients remain supported.

**Upgrade the Python client from 0.5.0 or 0.5.1 to 0.5.3.** Python clients 0.5.0 and 0.5.1 could silently send the wrong value for eight enum choices, including `ObjectType.SURFACE`. Python 0.5.2 corrected those choices. Python 0.5.3 keeps the corrections and improves startup diagnostics. Check earlier results before deciding whether to repeat an operation.

**Rebuild .NET applications when you move from 0.5.2 to 0.6.0.** The upgrade has two binary breaks. `CreatePictureCalloutAsync` changes `scaleImagePercent` from `int` to `int?`, and `LrApdisActivateMcmCalibrationAsync` changes `calibrationId` the same way. A caller compiled against either 0.5.2 signature can throw `MissingMethodException`, even when it passes an integer. `Vector` now requires `X`, `Y`, and `Z`, so `new Vector()` and a partial initializer no longer compile. With default `System.Text.Json` settings, JSON that lacks a coordinate throws `JsonException`, including in an application that was not rebuilt. After a rebuild, a direct call with an omitted `optionalGroupNameSuffix`, `pointSuffix`, `scaleImagePercent`, `calibrationName`, or `calibrationId` leaves that field out of the request. Pass the 0.5.2 value explicitly to preserve it. For a custom delegate, use `int?` for the changed integer parameters and set the delegate's own optional defaults to `null` for fields you want to omit. See the [.NET 0.6.0 upgrade notes](https://github.com/spatialanalyzer/briosa-dotnet/blob/c9235668a67d69c56d00354a42ef2e5ba141b0ce/README.md#breaking-changes-in-060).

**Check your Node.js version before you move JavaScript/TypeScript from 0.5.x to 0.6.0.** Both 0.6.0 packages declare Node.js `^20.19.0 || ^22.13.0 || >=23.5.0 <27`. That range leaves out 21.x, 22.0 through 22.12, 23.0 through 23.4, and 27 or later, all of which 0.5.x accepts. On those versions `npm install` warns with `EBADENGINE`, or stops when `engine-strict` is on. Stay on 0.5.3 there and load it from CommonJS with dynamic `import()`. On a supported version, 0.6.0 loads the same ES module build through `import`, dynamic `import()`, and synchronous `require()`. Client 0.5.x fails a synchronous `require()` with `ERR_PACKAGE_PATH_NOT_EXPORTED`. See the [JavaScript/TypeScript 0.6.0 upgrade notes](https://github.com/spatialanalyzer/briosa-js/blob/9a261b2402d01fb58a9428cf3aa016b6bedb95cb/README.md#changes-in-client-060).

For `SetRelationshipAssociatedData` on Server 0.13.1, supply at least one of the four lists. Every list you send must contain at least one entry. On the 2026 target, it also accepts `ExtractGeometryFromPointClouds` without bounding points. These omissions need Server 0.13.1 and .NET 0.5.2 or 0.6.0, Python 0.5.2 or 0.5.3, or JavaScript/TypeScript 0.6.0. JavaScript/TypeScript 0.5.x requires all of them. With Servers 0.10.0 through 0.13.0, supply all four lists and, for geometry extraction on the 2026 target, the bounding points. Server 0.10.0 and later accept an omitted report template and the five scalar inputs that .NET 0.6.0 now leaves unset on omission. See the [relationship list guide](development/argument-defaults-migration.md#relationship-lists) and the [optional scalar and template rules](development/argument-defaults-migration.md#optional-scalars-and-the-report-template).

JavaScript/TypeScript 0.5.3 and 0.6.0 keep the larger HTTP/2 receive window introduced in 0.5.2 to mitigate missing replies after large responses. The issue remains open. [#450](https://github.com/spatialanalyzer/briosa/issues/450)

If Python 0.5.3 detects that the server it launched has exited before it accepts both `GetServerInfo` and `ListCapabilities` replies, it reports `server-configuration-invalid` for exit code 2 and `server-endpoint-bind-failed` for exit code 3. Other exits still give `server-process-exited`. Python 0.5.0 through 0.5.2 used that last code for every detected early exit. Server 0.13.0 uses 2 for invalid logging or telemetry settings and has no dedicated exit code for a busy port. Server 0.13.1 uses 2 for invalid configuration and 3 for an endpoint bind failure. See the [Python upgrade notes](https://github.com/spatialanalyzer/briosa-py/releases/tag/v0.5.3).

The table lists compatible client releases. For the exact packages tested together with a simulated SDK, see the [compatibility evidence](../compatibility/README.md). The [Server 0.14.0 release checks](../compatibility/evidence/2026-12-19/) cover .NET and JavaScript/TypeScript 0.7.0 and Python 0.6.0 on each target. They also confirm that the 13 earlier packages per target refuse Server 0.14.0 before launch. The table lists .NET and JavaScript/TypeScript 0.8.0 and Python 0.7.0 from their declared compatibility with Server 0.14.0. The release checks predate those three client releases. The [Server 0.13.1 release checks](../compatibility/evidence/2026-12-14/) are the first to include .NET and Python 0.5.2 and JavaScript/TypeScript 0.5.3. The [Server 0.13.0 release checks](../compatibility/evidence/2026-12-08/) predate those client releases. The Python 0.5.3 checks against Servers 0.13.0 and 0.13.1 ran separately with a simulated SDK. The table lists .NET and JavaScript/TypeScript 0.6.0 from their declared compatibility with Servers 0.10.0 through 0.13.1. The 26 reports from the Server 0.13.1 release checks predate both 0.6.0 releases. In [separate simulator checks](https://github.com/spatialanalyzer/briosa/issues/612#issuecomment-7720235501), each 0.6.0 package passed all 16 scenarios against both Server 0.13.0 and Server 0.13.1 for its target. Each rejected Server 0.9.2 before launch.

| Server line | Published server releases | Compatible first-party clients | Published client releases | Status |
| --- | --- | --- | --- | --- |
| `0.14.x` | `0.14.0` | .NET and JavaScript/TypeScript `0.7.0` and `0.8.0`. Python `0.6.0` and `0.7.0` | `0.7.0` and `0.8.0` for .NET and JavaScript/TypeScript. `0.6.0` and `0.7.0` for Python | Current release line |
| `0.13.x` | `0.13.0`, `0.13.1` | `0.5.x`. .NET and JavaScript/TypeScript also `0.6.0` | `0.5.0` through `0.5.2` for all three clients. JavaScript/TypeScript and Python also `0.5.3`. .NET and JavaScript/TypeScript also `0.6.0` | Earlier compatible releases |
| `0.12.x` | `0.12.0` | `0.5.x`. .NET and JavaScript/TypeScript also `0.6.0` | `0.5.0` through `0.5.2` for all three clients. JavaScript/TypeScript and Python also `0.5.3`. .NET and JavaScript/TypeScript also `0.6.0` | Earlier compatible release |
| `0.11.x` | `0.11.0` | `0.5.x`. .NET and JavaScript/TypeScript also `0.6.0` | `0.5.0` through `0.5.2` for all three clients. JavaScript/TypeScript and Python also `0.5.3`. .NET and JavaScript/TypeScript also `0.6.0` | Earlier compatible release |
| `0.10.x` | `0.10.0`, `0.10.1`, `0.10.2` | `0.5.x`. .NET and JavaScript/TypeScript also `0.6.0` | `0.5.0` through `0.5.2` for all three clients. JavaScript/TypeScript and Python also `0.5.3`. .NET and JavaScript/TypeScript also `0.6.0` | Earlier compatible releases |
| `0.9.x` | `0.9.0`, `0.9.1`, `0.9.2` | `0.4.x` | `0.4.0` | Server `0.9.2` remains available side by side for `0.4.x` clients |
| `0.7.0`, `0.8.0` | `0.7.0`, `0.8.0` | `0.2.0`, `0.3.0` | `0.2.0`, `0.3.0` | Earlier tested releases |
| `0.6.1` | `0.6.1` | `0.1.1`, `0.2.0`, `0.3.0` | `0.1.1`, `0.2.0`, `0.3.0` | Client `0.1.1` requires exactly Server `0.6.1` |
| `0.6.0` | `0.6.0` | `0.1.0` | `0.1.0` | Client `0.1.0` requires exactly Server `0.6.0` |

You can install these servers side by side. On a fresh start, clients in the 0.5.x series and the .NET and JavaScript/TypeScript 0.6.0 clients automatically select Server 0.13.1 when it is the newest eligible installation for their target and no pin is set. An explicit version or path takes precedence, and a running session keeps its selected server through recovery. Update any server version or executable path you pin to move to 0.13.1. Server 0.13.1 needs the worker from its own package, so update a pinned worker path together with the server path. Applications using client 0.4.0 should continue to use Server 0.9.x. To move those applications to Server 0.13.1, use one of the client versions listed above for Server 0.13.1 and the same SpatialAnalyzer target. These clients skip Server 0.14.0 during automatic selection. Server 0.14.0 is the matching published server for the .NET and JavaScript/TypeScript 0.7.0 and 0.8.0 and Python 0.6.0 and 0.7.0 clients. They refuse Server 0.13.1 before launch.

Starting with Server 0.12.0, Briosa checks the connected SpatialAnalyzer version automatically for both supported targets. This check stays Provisional until the vendor confirms the format and meaning of the version text that SpatialAnalyzer returns. The Windows package for SpatialAnalyzer 2024.1.0508.5 first includes the CLI and local stdio MCP server (including opt-in lifecycle controls) in Server 0.13.0. A [licensed check](https://github.com/spatialanalyzer/briosa/issues/616) on each target used Server 0.14.0-dev.2 to read a new plane fit through the CLI and MCP. The SA 2024 [lifecycle checks](https://github.com/spatialanalyzer/briosa/issues/534) remain pending. For SpatialAnalyzer 2026.1.0529.7, the CLI and MCP server first shipped in 0.11.0 and gained opt-in lifecycle controls in 0.12.0; no licensed check has been run against the signed Server 0.13.0 packages. The licensed checks for the Server 0.13.1 changes used a pre-release build on both targets. On 2026-12-19 each signed Server 0.14.0 package passed the 57-step Silent sweep on its exact release. In a separate scratch job, the published .NET and JavaScript/TypeScript 0.7.0 and Python 0.6.0 clients and the bundled CLI and MCP server passed point workflow checks ([record](https://github.com/spatialanalyzer/briosa/issues/619)). These checks do not cover .NET and JavaScript/TypeScript 0.8.0 or Python 0.7.0. Use the CLI and MCP guides for your exact target and server version: [SA 2026 CLI](../targets/2026.1.0529.7/docs/operations/briosa-cli.md), [SA 2026 MCP server](../targets/2026.1.0529.7/docs/operations/briosa-mcp.md), [SA 2024 CLI](../targets/2024.1.0508.5/docs/operations/briosa-cli.md), and [SA 2024 MCP server](../targets/2024.1.0508.5/docs/operations/briosa-mcp.md).

## Version convention

This convention applies starting with Server `0.10.1`. Earlier releases worked only with the client versions listed in the table above.

A server patch release changes the third number and keeps working with clients that supported the preceding release on that server line, as Server 0.13.1 does. A server minor release changes the second number. It can add features while keeping the same clients, as Server 0.13.0 does, or it can require a client upgrade, as Server 0.14.0 does. Each release's notes state which client versions work with it. Features introduced in a newer server release require that release or a later compatible release.

If you use gRPC directly, use the protocol artifact for your exact SpatialAnalyzer target. Bindings generated for Server 0.10.2, 0.11.0, 0.12.0, or 0.13.0 continue to work with Server 0.13.1 (and bindings generated for Server 0.10.0 or 0.10.1 remain compatible). The bundled descriptor set `descriptor/briosa.protoset` has the same SHA-256 in Server 0.12.0 and Server 0.13.0 for each target; the 0.13.0 protocol archive has its own checksum. Server 0.13.1 keeps the RPCs, messages, fields and enum values of Server 0.13.0. Its descriptor set has a new SHA-256 on each target because comments changed in three `.proto` files. Update any build that pins the 0.13.0 descriptor checksum.

Server 0.14.0 adds fields to the protocol and checks more [required members](development/contract-major-4.md#send-every-required-member). Regenerate bindings from its protocol artifact to send item references or to opt in to incomplete relationship data.
