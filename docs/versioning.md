# Versioning and compatibility

Briosa server releases and first-party client libraries (.NET, JavaScript/TypeScript, and Python) are versioned independently. Each server and client package is also built for one exact SpatialAnalyzer release (`2026.1.0529.7` or `2024.1.0508.5`). Choose the client package and server package for the same SpatialAnalyzer release.

## Compatible server and client versions

For Server 0.13.1, use the latest client package for the same exact SpatialAnalyzer release. [.NET 0.5.2](https://github.com/spatialanalyzer/briosa-dotnet/releases/tag/v0.5.2), [JavaScript/TypeScript 0.5.3](https://github.com/spatialanalyzer/briosa-js/releases/tag/v0.5.3), and [Python 0.5.3](https://github.com/spatialanalyzer/briosa-py/releases/tag/v0.5.3) are available for both targets. Earlier 0.5.x clients remain supported.

**Upgrade the Python client from 0.5.0 or 0.5.1 to 0.5.3.** Python clients 0.5.0 and 0.5.1 could silently send the wrong value for eight enum choices, including `ObjectType.SURFACE`. Python 0.5.2 corrected those choices. Python 0.5.3 keeps the corrections and improves startup diagnostics. Check earlier results before deciding whether to repeat an operation.

For `SetRelationshipAssociatedData` on Server 0.13.1, supply at least one of the four lists. Every list you send must contain at least one entry. On the 2026 target, it also accepts `ExtractGeometryFromPointClouds` without bounding points. The .NET 0.5.2 client and Python clients 0.5.2 and 0.5.3 support these omissions. JavaScript/TypeScript 0.5.3 still requires all of them. With Server 0.13.0, supply all four lists and, for geometry extraction on the 2026 target, the bounding points. See the [relationship list guide](development/argument-defaults-migration.md#relationship-lists).

JavaScript/TypeScript 0.5.3 keeps the larger HTTP/2 receive window introduced in 0.5.2 to mitigate missing replies after large responses. The issue remains open. CommonJS callers must use dynamic `import()`. [#450](https://github.com/spatialanalyzer/briosa/issues/450)

If Python 0.5.3 detects that the server it launched has exited before it accepts both `GetServerInfo` and `ListCapabilities` replies, it reports `server-configuration-invalid` for exit code 2 and `server-endpoint-bind-failed` for exit code 3. Other exits still give `server-process-exited`. Python 0.5.0 through 0.5.2 used that last code for every detected early exit. Server 0.13.0 uses 2 for invalid logging or telemetry settings and has no dedicated exit code for a busy port. Server 0.13.1 uses 2 for invalid configuration and 3 for an endpoint bind failure. See the [Python upgrade notes](https://github.com/spatialanalyzer/briosa-py/releases/tag/v0.5.3).

The table lists compatible client releases. For the exact packages tested together with a simulated SDK, see the [compatibility evidence](../compatibility/README.md). The [Server 0.13.1 release checks](../compatibility/evidence/2026-12-14/) are the first to include .NET and Python 0.5.2 and JavaScript/TypeScript 0.5.3. The [Server 0.13.0 release checks](../compatibility/evidence/2026-12-08/) predate those client releases. The Python 0.5.3 checks against Servers 0.13.0 and 0.13.1 ran separately with a simulated SDK.

| Server line | Published server releases | Compatible first-party clients | Published client releases | Status |
| --- | --- | --- | --- | --- |
| `0.13.x` | `0.13.0`, `0.13.1` | `0.5.x` | `0.5.0` through `0.5.2` for all three clients. JavaScript/TypeScript and Python also `0.5.3` | Current release line |
| `0.12.x` | `0.12.0` | `0.5.x` | `0.5.0` through `0.5.2` for all three clients. JavaScript/TypeScript and Python also `0.5.3` | Earlier compatible release |
| `0.11.x` | `0.11.0` | `0.5.x` | `0.5.0` through `0.5.2` for all three clients. JavaScript/TypeScript and Python also `0.5.3` | Earlier compatible release |
| `0.10.x` | `0.10.0`, `0.10.1`, `0.10.2` | `0.5.x` | `0.5.0` through `0.5.2` for all three clients. JavaScript/TypeScript and Python also `0.5.3` | Earlier compatible releases |
| `0.9.x` | `0.9.0`, `0.9.1`, `0.9.2` | `0.4.x` | `0.4.0` | Server `0.9.2` remains available side by side for `0.4.x` clients |
| `0.7.0`, `0.8.0` | `0.7.0`, `0.8.0` | `0.2.0`, `0.3.0` | `0.2.0`, `0.3.0` | Earlier tested releases |
| `0.6.1` | `0.6.1` | `0.1.1`, `0.2.0`, `0.3.0` | `0.1.1`, `0.2.0`, `0.3.0` | Client `0.1.1` requires exactly Server `0.6.1` |
| `0.6.0` | `0.6.0` | `0.1.0` | `0.1.0` | Client `0.1.0` requires exactly Server `0.6.0` |

You can install these servers side by side. On a fresh start, a 0.5.x client with automatic selection chooses Server 0.13.1 when it is the newest eligible installation for its target. An explicit version or path takes precedence, and a running session keeps its selected server through recovery. Update any server version or executable path you pin to move to 0.13.1. Server 0.13.1 needs the worker from its own package, so update a pinned worker path together with the server path. Applications using client 0.4.0 should continue to use Server 0.9.x. To move those applications to Server 0.13.1, upgrade to a 0.5.x client for the same SpatialAnalyzer target.

Starting with Server 0.12.0, Briosa checks the connected SpatialAnalyzer version automatically for both supported targets. This check stays Provisional until the vendor confirms the format and meaning of the version text that SpatialAnalyzer returns. The Windows package for SpatialAnalyzer 2024.1.0508.5 first includes the CLI and local stdio MCP server (including opt-in lifecycle controls) in Server 0.13.0; on SA 2024, the CLI and MCP server have been tested only with fake servers, fake workers and a simulated SpatialAnalyzer application ([#534](https://github.com/spatialanalyzer/briosa/issues/534)). For SpatialAnalyzer 2026.1.0529.7, the CLI and MCP server first shipped in 0.11.0 and gained opt-in lifecycle controls in 0.12.0; no licensed check has been run against the signed Server 0.13.0 packages. The licensed checks for the Server 0.13.1 changes used a pre-release build on both targets. Use the CLI and MCP guides for your exact target and server version: [SA 2026 CLI](../targets/2026.1.0529.7/docs/operations/briosa-cli.md), [SA 2026 MCP server](../targets/2026.1.0529.7/docs/operations/briosa-mcp.md), [SA 2024 CLI](../targets/2024.1.0508.5/docs/operations/briosa-cli.md), and [SA 2024 MCP server](../targets/2024.1.0508.5/docs/operations/briosa-mcp.md).

## Version convention

This convention applies starting with Server `0.10.1`. Earlier releases worked only with the client versions listed in the table above.

A server patch release changes the third number and keeps working with clients that supported the preceding release on that server line, as Server 0.13.1 does. A server minor release changes the second number. It can add features while keeping the same clients, as Server 0.13.0 does, or it can require a client upgrade. Each release's notes state which client versions work with it. Features introduced in a newer server release require that release or a later compatible release.

If you use gRPC directly, use the protocol artifact for your exact SpatialAnalyzer target. Bindings generated for Server 0.10.2, 0.11.0, 0.12.0, or 0.13.0 continue to work with Server 0.13.1 (and bindings generated for Server 0.10.0 or 0.10.1 remain compatible). The bundled descriptor set `descriptor/briosa.protoset` has the same SHA-256 in Server 0.12.0 and Server 0.13.0 for each target; the 0.13.0 protocol archive has its own checksum. Server 0.13.1 keeps the RPCs, messages, fields and enum values of Server 0.13.0. Its descriptor set has a new SHA-256 on each target because comments changed in three `.proto` files. Update any build that pins the 0.13.0 descriptor checksum.
