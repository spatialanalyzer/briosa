# Versioning and compatibility

Briosa server releases and first-party client libraries (.NET, JavaScript/TypeScript, and Python) are versioned independently. Each server and client package is also built for one exact SpatialAnalyzer release (`2026.1.0529.7` or `2024.1.0508.5`). Choose the client package and server package for the same SpatialAnalyzer release.

## Compatible server and client versions

For either supported SpatialAnalyzer release, .NET, JavaScript/TypeScript and Python clients 0.5.0 and 0.5.1 work with Briosa Server 0.10.0, 0.10.1, 0.10.2, 0.11.0, 0.12.0 and 0.13.0. JavaScript/TypeScript client 0.5.2 works with those same servers and is the recommended JavaScript/TypeScript version. Use the client and server packages for the same exact SpatialAnalyzer release.

[JavaScript/TypeScript client 0.5.2](https://github.com/spatialanalyzer/briosa-js/releases/tag/v0.5.2) raises the HTTP/2 receive window to mitigate an issue in which a call can occasionally receive no reply after a large response. The issue remains open. [#450](https://github.com/spatialanalyzer/briosa/issues/450)

| Server line | Published server releases | Compatible first-party clients | Published client releases | Status |
| --- | --- | --- | --- | --- |
| `0.13.x` | `0.13.0` | `0.5.x` | `0.5.0`, `0.5.1`; JavaScript/TypeScript also `0.5.2` | Current release line |
| `0.12.x` | `0.12.0` | `0.5.x` | `0.5.0`, `0.5.1`; JavaScript/TypeScript also `0.5.2` | Earlier compatible release |
| `0.11.x` | `0.11.0` | `0.5.x` | `0.5.0`, `0.5.1`; JavaScript/TypeScript also `0.5.2` | Earlier compatible release |
| `0.10.x` | `0.10.0`, `0.10.1`, `0.10.2` | `0.5.x` | `0.5.0`, `0.5.1`; JavaScript/TypeScript also `0.5.2` | Earlier compatible releases |
| `0.9.x` | `0.9.0`, `0.9.1`, `0.9.2` | `0.4.x` | `0.4.0` | Server `0.9.2` remains available side by side for `0.4.x` clients |
| `0.7.0`, `0.8.0` | `0.7.0`, `0.8.0` | `0.2.0`, `0.3.0` | `0.2.0`, `0.3.0` | Earlier tested releases |
| `0.6.1` | `0.6.1` | `0.1.1`, `0.2.0`, `0.3.0` | `0.1.1`, `0.2.0`, `0.3.0` | Client `0.1.1` requires exactly Server `0.6.1` |
| `0.6.0` | `0.6.0` | `0.1.0` | `0.1.0` | Client `0.1.0` requires exactly Server `0.6.0` |

You can install these servers side by side. On a fresh start, a 0.5.x client with automatic selection chooses Server 0.13.0 when it is the newest eligible installation for its target. An explicit version or path takes precedence, and a running session keeps its selected server through recovery. Update any server version or executable path you pin to move to 0.13.0. Applications using client 0.4.0 should continue to use Server 0.9.x. To move those applications to Server 0.13.0, upgrade to a 0.5.x client for the same SpatialAnalyzer target.

Starting with Server 0.12.0, Briosa checks the connected SpatialAnalyzer version automatically for both supported targets. This check stays Provisional until the vendor confirms the format and meaning of the version text that SpatialAnalyzer returns. The Windows package for SpatialAnalyzer 2024.1.0508.5 first includes the CLI and local stdio MCP server (including opt-in lifecycle controls) in Server 0.13.0; on SA 2024, the CLI and MCP server have been tested only with fake servers, fake workers and a simulated SpatialAnalyzer application ([#534](https://github.com/spatialanalyzer/briosa/issues/534)). For SpatialAnalyzer 2026.1.0529.7, the CLI and MCP server first shipped in 0.11.0 and gained opt-in lifecycle controls in 0.12.0; no licensed check has been run against the signed Server 0.13.0 packages. Use the CLI and MCP guides for your exact target and server version: [SA 2026 CLI](../targets/2026.1.0529.7/docs/operations/briosa-cli.md), [SA 2026 MCP server](../targets/2026.1.0529.7/docs/operations/briosa-mcp.md), [SA 2024 CLI](../targets/2024.1.0508.5/docs/operations/briosa-cli.md), and [SA 2024 MCP server](../targets/2024.1.0508.5/docs/operations/briosa-mcp.md).

## Version convention

This convention applies starting with Server `0.10.1`. Earlier releases worked only with the client versions listed in the table above.

A server patch release changes the third number and keeps working with clients that supported the preceding release on that server line. A server minor release changes the second number. It can add features while keeping the same clients, as Server 0.13.0 does, or it can require a client upgrade. Each release's notes state which client versions work with it. Features introduced in a newer server release require that release or a later compatible release.

If you use gRPC directly, use the protocol artifact for your exact SpatialAnalyzer target. Bindings generated for Server 0.10.2, 0.11.0, or 0.12.0 continue to work with Server 0.13.0 (and bindings generated for Server 0.10.0 or 0.10.1 remain compatible). The bundled descriptor set `descriptor/briosa.protoset` has the same SHA-256 in Server 0.12.0 and Server 0.13.0 for each target; the 0.13.0 protocol archive has its own checksum.
