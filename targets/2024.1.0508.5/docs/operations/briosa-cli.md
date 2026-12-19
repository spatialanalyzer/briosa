# Briosa CLI

> This guide covers Server 0.14.0. Use the CLI and
> MCP server bundled with your [server release](https://github.com/spatialanalyzer/briosa/releases).
> See the [upgrade guide](../../../../docs/development/contract-major-4.md)
> before changing versions. These tools require compatibility 4.1 for
> [typed item inputs](typed-item-inputs.md) and [TCP fixtures](tcp-fixtures.md).
> The tools stop at discovery if the server reports compatibility 4.0.

`Briosa.Cli.exe` lets an AI agent or a script inspect a live SpatialAnalyzer
session through a Briosa server that is already running on the same machine,
without writing a program. It writes one JSON document per command to standard
output. `Briosa.Cli.exe mcp` runs the same engine as a local stdio MCP server for AI
hosts; see [Briosa MCP server](briosa-mcp.md).

The CLI runs read-only MP operations. SDK and application lifecycle commands
require separate grants. What works depends on what is running:

- **Nothing else:** `version` and `help` work offline. A `status`, `lifecycle`, `ops` or `call` command
  that passes the checks the CLI makes before sending anything reports that the Briosa
  server could not be reached (`server_unreachable`). One that fails them, for example
  with an invalid operation ID, is refused first (`usage_error` or `rejected_locally`),
  and nothing is sent.
- **A running Briosa server:** `status`, `lifecycle status`, `ops categories`, `ops search` and `ops describe`
  work whether or not SpatialAnalyzer is connected; `status` reports whether the server is
  ready for MP work.
- **Lifecycle changes:** the `lifecycle` commands that start, connect, reconnect, recover
  or stop the SDK (`lifecycle start-spatial-analyzer-sdk`,
  `lifecycle connect-to-spatial-analyzer`, `lifecycle reconnect-to-spatial-analyzer`,
  `lifecycle recover-spatial-analyzer-sdk` and `lifecycle stop-spatial-analyzer-sdk`)
  need `--allow sdk-lifecycle`. Those that launch SpatialAnalyzer or close the one the
  server launched (`lifecycle launch-spatial-analyzer` and
  `lifecycle close-owned-spatial-analyzer`) need `--allow application-lifecycle`.
  Every lifecycle command works with Server 0.14.0 or later.
- **MP work:** `call` runs an MP operation in SpatialAnalyzer, which needs a separately
  installed and licensed SpatialAnalyzer 2024.1.0508.5 that the Briosa server is connected
  to and ready for. Until it is, the server does not start the operation and says why.

`Briosa.Cli.exe` is at the root of the Windows server package for SpatialAnalyzer
2024.1.0508.5, beside `Briosa.Server.exe`, starting with Server 0.13.0; see [Windows x64 package](windows-package.md#briosa-cli-and-mcp-server).
It uses the package's own .NET runtime, so nothing else needs installing. From the
package directory:

```powershell
.\Briosa.Cli.exe status
```

From a source checkout of this target, `dotnet run --project src/Briosa.Cli -c Release --
status` runs the same commands. See [what is not here yet](#what-is-not-here-yet).

## Operation and lifecycle access

- **Operator-managed server.** The CLI talks to a Briosa server the engineer
  started, for example with the Control Center. The engineer manages version
  evidence. The `sdk-lifecycle` grant enables SDK changes, and the
  `application-lifecycle` grant enables launch and normal close of SpatialAnalyzer
  through the running server.
- **Local only.** The endpoint is `http://127.0.0.1:50051` unless `--endpoint`
  names another. It must be `http://`, an IP loopback address (`127.0.0.0/8` or
  `[::1]`), and an explicit port. Hostnames, including `localhost`, are rejected,
  as the server rejects them. The CLI connects to that address directly, through
  no proxy.
- **One verified connection.** Each command opens one TCP connection, checks the
  server on it, and never opens another. If the connection drops, a server that
  took over the port, for example an older one, never receives the call. The MCP
  server keeps one such connection for a whole
  [attachment](briosa-mcp.md#session-and-attachment).
- **Read-only execution.** `call` runs only operations in the
  [read-only tier](#bridge-tiers), and the server enforces that promise (see
  [what the read-only promise rests on](#what-the-read-only-promise-rests-on)).
- **No hidden MP calls, one submission.** The CLI sends exactly the one MP call
  that `call` asks for, once. It never retries, replays, or repeats a call to fetch
  a result again. This holds below the gRPC client too: the HTTP client may resend a
  request on its own, for example after the server refuses the HTTP/2 stream or
  closes the connection, so the CLI lets each request open exactly one HTTP/2
  stream and never writes a second one. A blocked resend ends the call with
  `request-resend-blocked` and exit code 10. The CLI sees the second attempt, not
  why the first one ended, so whether the server received or processed the first
  attempt is not known; see [outcomes and exit codes](#outcomes-and-exit-codes).

## Server versions

The table covers server-facing commands for SpatialAnalyzer `2024.1.0508.5`.
The 0.14.0 and later row applies to releases that still pass this CLI's version
and target checks. The CLI checks the server with `GetServerInfo` first. If the
server version or target is unsupported by this CLI, it exits with code 5 after
that discovery read and sends no further request.

| Server | `status` and `ops` | `call` | `lifecycle status` | Lifecycle changes |
| --- | --- | --- | --- | --- |
| 0.14.0 and later | Full detail, including `mp_step` | Yes | Yes | Yes |
| 0.13.1 and earlier | Refused | Refused | Refused | Refused |

This CLI works with Server 0.14.0 or later for SpatialAnalyzer `2024.1.0508.5`. It
refuses earlier releases with the outcome `server_incompatible`. For Servers
0.7.0 through 0.13.1 the diagnostic is `server-compatibility-major-unsupported`.
Releases before 0.7.0 omit the compatibility field, so the diagnostic is
`server-compatibility-missing`. The envelope's `server` member still
carries the claims that release made. A grant does not change the refusal.
A lifecycle command given `--allow` ends after the same discovery read,
before any lifecycle request.

As `guidance` explains, a bundled `Briosa.Cli.exe` works with the server in
its own package. For SpatialAnalyzer `2024.1.0508.5`, the first package
with a CLI was Server 0.13.0. Earlier packages have no bundled CLI.

This CLI refuses Server 0.13.1 before sending an operation. With the CLI
bundled with 0.13.1, omit `allow_partial_results`. Both `true` and `false`
are unknown inputs to that build. See
[older CLI and MCP builds](relationship-associated-data.md#older-cli-and-mcp-builds).

## Commands

| Command | What it does |
| --- | --- |
| `status` | The server's identity, target, and compatibility; worker, connection, and execution-readiness states; the activated-SDK and connected-SpatialAnalyzer identity evidence (in Server 0.12.0 and later for this target, normally runtime-verified; a runtime-verified connected-SA version is always in canonical four-part form, while an operator-attested connected-SA version is shown exactly as it was configured and is always a mismatch that never admits MP work if it is not the target's exact version text); the configured interaction mode; the admission profile and policy fingerprint. It warns when the configured interaction mode is not `SILENT`, because an operator dialog can then block an MP call. |
| `lifecycle status` | The SDK and application lifecycle states, generations and revisions, plus the server's readiness, identity evidence, and lifecycle bounds. |
| `ops categories` | The MP service categories with the number of operations each has, how many the server admits and denies, and how many fall in each bridge tier. |
| `ops search` | A page of operations matching the filters. |
| `ops describe OPERATION_ID` | One operation: its classification, bridge tier, reviewed request options, and a JSON Schema for its request. |
| `call OPERATION_ID` | Runs one read-only operation. |
| `version` | This build's version and target. Sends nothing. |
| `help` | The usage lines. Sends nothing. |
| `mcp` | Runs the [stdio MCP server](briosa-mcp.md) until standard input closes. Standard output then carries JSON-RPC only, never an envelope. |

Every command except `version` and `help` accepts `--endpoint URL`.

`ops search` options:

| Option | Meaning |
| --- | --- |
| `--query TEXT` | Case-insensitive substring of the operation ID, MP step, RPC, or gRPC service, 1 to 200 Unicode code points. |
| `--category NAME` | The category, which is the operation ID's first part, for example `file_operations`. |
| `--effect read_only\|mutating\|unknown` | The reviewed effect. |
| `--risk-flag FLAG` | Repeatable. Every named flag must be on the operation's row, for example `filesystem_read`. |
| `--tier TIER` | A [bridge tier](#bridge-tiers). |
| `--include-denied` | Also list the operations the server denies, each with its typed denial detail. Without it, only admitted operations are listed. |
| `--validated-only` | Only operations whose `validation_status` is `NO_RECORDED_GAP`. Validation status is informational; it never affects admission. |
| `--offset N`, `--limit N` | Paging. The limit defaults to 25 and is at most 100. The response gives `total_matches` and `next_offset`, which is null on the last page. |

`call` options:

| Option | Meaning |
| --- | --- |
| `--json TEXT` or `--input FILE` | The request, exactly one of the two. A leading UTF-8 byte order mark in a file is ignored. |
| `--output FILE` | Write the full result to this file instead of standard output. The file must not exist yet. The CLI creates it before any RPC, so a path it cannot write is refused before anything is sent, and holds it exclusively until the result is written. If the call ends without a result, the empty file is removed through the CLI's own handle, so a file someone else put at that path is never removed. |
| `--max-inline-bytes N` | The inline cap, 0 to 4,194,304 bytes. Defaults to 65,536. |
| `--deadline-seconds N` | A deadline for the call, 1 to 86,400 seconds. Without it the CLI imposes none, and the server's own execution budget applies. |

Options are written `--name value`; the next argument is always the value. There
is no `--name=value` form. `--risk-flag` and `--allow` can be written more than
once, with a distinct value each time. Other options can appear once. Shells differ in how they pass quotes to a program; `--input
FILE` avoids that for a request.

### Describing a request

`ops describe` returns `data.request_schema`, a JSON Schema (draft 2020-12) built
from the compiled protocol descriptors, with the exact protobuf field names. It
describes the JSON form of each value. **It has no general `required`
list.** Protobuf `optional` indicates explicit presence. The server may
still require the field.

For a [typed item input](typed-item-inputs.md), each field's description
names the other encoding. Follow that rule separately for each pair.
If you supply both, the CLI can identify the pair from your request.
The server returns no single-field detail for that conflict. For a
field-specific rejection, see [request validation](request-validation.md).

`data.request_options` lists the operation's reviewed request options as the
server describes them: the field, its effect (operator UI, or work left running),
the condition that turns it on, and what the server decides for it alone. An
option that turns on its effect when the field is omitted has
`activates_when_omitted: true`, and the envelope carries the warning
`option-activates-when-omitted`. If a server does not describe an operation's
options, the envelope reports `described: false`, which is not the same as
"none apply".

## SDK lifecycle commands

`lifecycle status` and the changing commands work with Server 0.14.0 or later
for SpatialAnalyzer `2024.1.0508.5`. The SDK and application lifecycle commands first ship, with the
rest of the CLI, in the Briosa 0.13.0 Windows package for SpatialAnalyzer
2024.1.0508.5. Each of the
five SDK changes below requires `--allow sdk-lifecycle`. Available
grant values are fixed. An unknown or repeated value is a usage error. A
missing grant rejects the command with `lifecycle-not-allowed` before it
sends anything.

| Command after `lifecycle` | Required option in addition to the grant | Effect on the station |
| --- | --- | --- |
| `start-spatial-analyzer-sdk` | None | Starts the SDK worker on the running Briosa server. |
| `connect-to-spatial-analyzer` | `--expected-sdk-generation N` | Attaches the worker to SpatialAnalyzer. The server runs its readiness probe and applies its configured interaction mode when a mode is configured. |
| `reconnect-to-spatial-analyzer` | `--expected-sdk-generation N` | Attempts attachment again on the live generation left by a failed Connect. |
| `recover-spatial-analyzer-sdk` | `--expected-sdk-generation N` | Replaces the faulted worker for every program using the server, with `REPLACE_WITHOUT_REPLAY`. |
| `stop-spatial-analyzer-sdk` | `--expected-sdk-generation N` | Stops the SDK and ends MP readiness for every program using the server. A dispatched MP call keeps its own execution budget and finishes before Stop takes effect. |

Read the generation before submitting a change. It identifies an SDK generation
within a server run and can recur after a restart. After a new attachment,
inspect the working frame, active collection, and units again before using
measured results. The grant gives control of a shared station. It gates
`Briosa.Cli.exe` only, and an agent with shell access can use another client.
The server's lifecycle RPCs are available to other local clients.

### Connected SpatialAnalyzer version

From Server 0.12.0, the server for this target reads the connected
SpatialAnalyzer version itself. Its readiness probe runs once per attachment,
after the activated SDK version matches, by its process version or by evidence
the operator saved. On Connect:

- After the SDK starts and before the probe,
  `server_info.connected_spatial_analyzer_identity.source` depends on what the
  operator saved. With no connected-SpatialAnalyzer version saved, it is
  `RUNTIME_IDENTITY_EVIDENCE_SOURCE_UNAVAILABLE`. With one saved, it is
  `RUNTIME_IDENTITY_EVIDENCE_SOURCE_OPERATOR_ATTESTATION`, and `match_state`
  compares the saved version with this target. In both cases `ready_for_mp` is
  still false.
- When the probe reads `2024.1.0508.5`, Connect reaches readiness for MP work
  with no connected-SpatialAnalyzer version saved by the operator. `status` and
  `lifecycle status` report the version as runtime-verified
  (`RUNTIME_IDENTITY_EVIDENCE_SOURCE_RUNTIME_VERIFICATION`), in canonical
  four-part form.
- When the probe reads another release, the change is accepted but fails:
  `lifecycle_failed`, exit 14, `runtime-identity-not-ready`. The identity's
  `match_state` is `RUNTIME_IDENTITY_MATCH_STATE_MISMATCH`, and
  `ready_for_mp` is false.
- A connected-SpatialAnalyzer version the operator saved admits MP work only
  when it matches this target and the probe succeeds but returns text the
  server does not recognize. Runtime evidence otherwise takes precedence over
  it.

With Server 0.10.0 to 0.11.0 for this target, Connect reaches readiness only
where the operator saved connected-SpatialAnalyzer version evidence. The probe
format on this target is still provisional; see the
[SA 2024 validation record](../development/sa2024-compatibility.md).

### Checks and timing

Lifecycle commands start server discovery with `GetServerInfo` and ask
`ListCapabilities` if the server passes the version and target checks. Connect
and Reconnect then read the application state. A changing SDK command reads the
SDK state before submission.

- Connect and Reconnect are refused with `lifecycle-application-not-identified`
  if the server reports ambiguity or an unconfirmed external SpatialAnalyzer.
  The server can miss a second SpatialAnalyzer beside one it launched because it
  skips that process scan. A process can also start after the CLI reads the
  state. A successful attachment with no associated application generation
  carries `application-not-associated`.
- Recover and Stop are refused with `lifecycle-operator-action-required` if the
  SDK is faulted and recovery is unavailable, readiness reports a competing
  client or operator recovery, or an incident in this generation records a
  watchdog termination, an open dialog, or a consumer failure with a disposition
  other than not started. Ask the operator to inspect the station. A different
  incident with an unknown outcome, such as a worker exit during a call, can
  allow recovery with `earlier-command-may-have-run`.
- A failed prerequisite read returns `server_unreachable` with
  `lifecycle-read-failed`. If the caller cancelled the read, for example with
  `Ctrl+C`, the result is `rejected_locally` (exit 3) with
  `client-cancelled-before-send`, and no change was sent. `lifecycle status`
  reports its own reads the same way. An unrecognized
  lifecycle state returns `lifecycle-state-not-understood`. The lifecycle read
  emits `sdk-connected-application-not-running` if the SDK reports a
  connection while the server observes that SpatialAnalyzer is absent or exited.

Each request has its own deadline. Discovery and SDK state reads allow 15
seconds each. The application state read adds 10 seconds to the larger of the
server's launch and close bounds. The changing requests add 10 seconds to
their published bound. Connect and Reconnect also add the larger of the launch
and close bounds. Stop adds 40 seconds in place of 10 because an MP call in
flight can delay acceptance. An absent or zero bound uses the server's default
for that request.

| Command | Changing request at default bounds | Whole command at default bounds |
| --- | ---: | ---: |
| Status | — | 85 s |
| Start | 55 s | 130 s |
| Connect or Reconnect | 100 s | 215 s |
| Recover | 65 s | 140 s |
| Stop | 55 s | 130 s |
| Launch or Close | 40 s | 100 s |

The whole-command figures sum the request deadlines, including the refresh
where applicable. Local startup adds time. `--deadline-seconds N` overrides
only the changing request, from 1 to 86,400 seconds. In particular, a Stop
deadline can expire before a long or interactive MP call finishes.

## Application lifecycle commands

Launch and Close require Server 0.14.0 or later for SpatialAnalyzer
`2024.1.0508.5` and the `--allow application-lifecycle` grant. The SDK grant
is separate. Each command verifies the server with `GetServerInfo` and
`ListCapabilities` before sending its changing request. The server checks
the application and SDK preconditions.

| Command after `lifecycle` | Additional option | Effect on the station |
| --- | --- | --- |
| `launch-spatial-analyzer` | `--start-minimized` (optional) | Opens the configured licensed desktop application on this computer under the server's Windows account. The request sends neither a job file path nor an instrument name. Launch gives no particular job and no claim on the SDK ports. |
| `close-owned-spatial-analyzer` | `--expected-application-generation N` (required, positive) | Attempts a normal close of the named application this server launched, whoever requested launch. The server requires a matching generation and a stopped SDK. It never forces the application closed. |

Use a station set aside for unattended launch and attachment, with one
SpatialAnalyzer installation and nobody else's work open. Launch's duplicate
check refuses when the server observes an eligible process. The scan uses the
configured executable path and can miss an inaccessible process. While the
server holds an application it launched, it observes that process and skips
scanning for a second one. A generation number can recur after a Briosa server
restart. Other local clients can use the lifecycle RPCs directly.

Read `lifecycle status` and take the application generation from the result
before choosing Close. The generation check guards against addressing a
different application generation. Observations can become stale within a
generation, and Close takes no expected state revision. After an unknown or
continuing Close, read lifecycle
state and inspect the station before deciding what to do. A state read alone
does not authorize sending Close again.

| Server evidence | Application lifecycle result |
| --- | --- |
| A normal close attempt returned false. | Exit 14. The attempt ended without evidence that it reached the goal. |
| The startup bound expired. | Exit 15 with `server_stopped_waiting`. The process can keep starting, become ready, or exit. |
| The shutdown bound expired and the server observed `EXITED` for the named generation. | Exit 14 with `ended` and `reached`. |
| The shutdown bound expired with any other state. | Exit 15 with `server_stopped_waiting` and `unknown` effect. The server's close request returned true and it did not observe exit of the named generation. |
| A typed `application-lifecycle-request-withdrawn` arrives for Launch. | Exit 16. A fault while the caller cancels can produce this diagnostic after start. |
| A typed `application-lifecycle-caller-stopped-waiting` arrives for Launch. | Exit 15 with `continuing`. The server finishes the accepted launch under its startup bound. |
| The caller's own cancellation or deadline gives a bare status after hand-off. | Exit 16. Close has no separate acceptance point at the server. A caller cancellation reports `transport-cancelled` unless the CLI blocked a resend, in which case it reports `request-resend-blocked`. |

## Lifecycle results

The result uses envelope version 1. `execution` and `failure.kind` are null.
The `data` members are `lifecycle_version` (1), `allowed`, `request`,
`sdk_state`, `spatial_analyzer_state`, `state_source`, `server_info`,
`server_info_read`, and `grpc_requests`. State snapshots use exact protobuf JSON
field names. `state_source` reports `read`, `response`, or `lifecycle_error` for state returned by a
lifecycle read or the changing RPC. `server_info_read` is
`before_request`, `after_request`, or null when server information was unavailable.
`request` is null for `lifecycle status`.

`data.grpc_requests` lists the gRPC calls the command starts, including discovery,
the changing request, and any subsequent reads. In the timing data, order is
significant only for the entries in the array, which follow dispatch order.
`grpc_requests` is part of lifecycle version 1 from the first CLI for this
target, in the Server 0.13.0 package. Each entry
gives the full `method` path, the client-observed gRPC `status` (including
`CANCELLED` or `DEADLINE_EXCEEDED`), and `elapsed_milliseconds` from starting
the call to receiving its response or error, measured by the CLI on a monotonic
clock. It is an empty array when the command starts no gRPC calls. Time the CLI
process through exit to measure the whole command.

For example, the first entry of a successful lifecycle read can be

```json
{"method":"/briosa.DiscoveryService/GetServerInfo","status":"OK","elapsed_milliseconds":3.5}
```

For a change, `data.request` records `rpc` and `deadline_milliseconds` along
with four independent facts.

| Member | Values and meaning |
| --- | --- |
| `request_sent` | Whether the CLI handed the changing request to the transport. |
| `acceptance` | `not_accepted`, `accepted`, or `unknown`. Some refusals require a state revision equal to the one read immediately before dispatch. |
| `completion` | `ended`, `continuing`, `unknown`, or null before acceptance. `server_stopped_waiting` means the server stopped waiting at the application startup or shutdown bound. |
| `effect` | `reached`, `not_reached`, `unknown`, or null when no changing request was sent. State can show the goal even after a typed failure. A Close goal is reached at `NOT_RUNNING` or `EXITED` for the exact named generation. |

`evidence` records `response`, `lifecycle_error`, `cli`, or null.
`failure_kind` and `recovery_guidance` carry the typed lifecycle values, when
available. `transport` names the changing request after submission even if the
CLI performs supplementary reads. A prerequisite read failure names that read.

After a terminal typed reply the CLI refreshes `GetServerInfo` and then SDK
state. A failed refresh adds `lifecycle-refresh-failed` and preserves the
request's outcome. Interrupting the refresh preserves the outcome established by
the terminal reply. If `Ctrl+C` interrupts the changing request after hand-off
and the request ends with a bare gRPC status, the CLI exits with code 16. It
reports `transport-cancelled` unless it blocked a resend, in which case it
reports `request-resend-blocked`. `transport.status` and `grpc_requests` keep the status
the gRPC client observed. It can be `INTERNAL` or `UNAVAILABLE` when the
cancellation lands as the response begins to arrive. A typed reply or an OK
response that arrived first keeps its outcome. Either way, read lifecycle state
before choosing a next action.
Guidance on identity evidence uses the refreshed information
only when the last state read matches the generation and revision in the reply.
On Server releases containing the runtime version probe, recognized connected
SpatialAnalyzer evidence takes precedence over configured evidence. An operator
handles identity corrections and any needed server restart.

| Exit | Outcome | Meaning |
| ---: | --- | --- |
| 13 | `lifecycle_refused` | A typed server refusal established that the change was unaccepted. |
| 14 | `lifecycle_failed` | An accepted or attempted request ended and failed. |
| 15 | `lifecycle_continuing` | The accepted change can continue, including when the server stops waiting at an application bound. |
| 16 | `lifecycle_outcome_unknown` | The request may have reached the server and its acceptance is unresolved. A bare gRPC status after hand-off has this outcome. |

Treat `sdk-lifecycle-request-withdrawn` as an unknown outcome for every SDK change,
even when the revision is unchanged. An accepted transition can return this
diagnostic if it fails while the caller cancels.

The CLI sends each request once and reports the server's recovery guidance as
data. After exit 14, 15 or 16, read lifecycle state before deciding what to do
next. A later state shows the current station, with no attribution to a
particular caller or proof of an earlier MP outcome.

## Input rules

Before the protobuf JSON parser runs, the CLI checks the request against the
request message's descriptor and accepts exactly one form of each value:

| Rule | Accepted | Rejected with |
| --- | --- | --- |
| Field names | Exact protobuf names, such as `group_name` | `input-field-name-not-exact` for a camelCase JSON name (with `suggested_field_name`), `input-unknown-field` otherwise |
| Null | Never; omit the field instead | `input-null` |
| Duplicate keys | Never, at any depth | `input-duplicate-field` |
| Oneofs | At most one field of each oneof | `input-oneof-conflict` (the path names the oneof) |
| 32-bit integers | A JSON integer without a fraction or exponent, such as `7` | `input-number-form`, `input-out-of-range` |
| 64-bit integers | A decimal JSON string, such as `"18446744073709551615"`, as the protobuf JSON mapping writes them | `input-number-form`, `input-out-of-range` |
| Doubles | A finite JSON number, or one of the strings `"NaN"`, `"Infinity"`, `"-Infinity"` | `input-number-form`, `input-out-of-range` |
| Enums | The exact value name as a JSON string, such as `"OBJECT_TYPE_POINT_GROUP"` | `input-enum-name-required` for a number, `input-unknown-enum-name` |
| Booleans, strings, messages, lists | `true`/`false`; a JSON string; a JSON object; a JSON array | `input-type-mismatch`, `input-invalid-string` |
| Document | One JSON object, UTF-8, no comments or trailing commas | `input-root-not-object`, `input-malformed-json` |
| Size | At most 262,144 bytes of JSON | `input-too-large` |
| Nesting | At most 32 levels of objects and arrays | `input-too-deep` |
| Encoded request | At most 65,536 bytes, the server's receive limit | `request-too-large` |

Enum numbers are refused because similar enums number their values differently;
a name cannot be confused. The registered requests of this target use no other
field kinds; a field of any other kind is refused with
`input-unsupported-field-type`.

A local rejection is `rejected_locally` with exit code 3. No operation was submitted, so
`execution.disposition` is `EXECUTION_DISPOSITION_NOT_STARTED` with
`disposition_source: "cli"`. Whether anything at all was sent depends on the check that
refused it:

- **Before any RPC, nothing is sent:** a usage error, a rejected endpoint, an operation ID
  that is not well formed, an `--output` file that cannot be created, and the input's
  byte checks. Those are `input-too-large` for more than 262,144 bytes, whether given with
  `--json` or `--input`; `input-invalid-string` for `--json` text that cannot be encoded
  as UTF-8, such as a lone surrogate; and `input-file-unreadable`.
- **After discovery, only the discovery requests were sent:** `call` checks the request
  against the operation's schema, and every other input rule in the table above, only
  after `GetServerInfo` and `ListCapabilities` were answered, because it needs the
  operation's listing first. The same holds for an unknown operation, an operation outside
  the read-only tier, and cancellation after discovery. The MP request was not sent.

`failure.input` gives the field path (protobuf
names joined by dots, as the server writes them, or null at the top level), the
byte offset in the input as given, counting a leading byte order mark, and the
line and column. It never repeats the offending text, not even an unknown key.
Every `call` refused before any RPC, including a usage error or a rejected
endpoint, carries this not-sent `execution` block.

## The result envelope

Every command writes one envelope: one line of UTF-8 JSON without a byte order
mark, ending in a newline. Every top-level member is always present, null when it
does not apply. Standard error carries at most one value-free line, such as
`briosa-cli: invalid_request (request-validation-failed)`, and only when the exit
code is not 0. It names a diagnostic code only when the code is one of the CLI's
own or one of the server's documented codes; any other code the server sent is
shown as `server-diagnostic` there, and stays in `failure.diagnostic_code` as
data. This assumes a package directory that the
[package guide](windows-package.md#verify-and-extract) supports; from any other, the
.NET host can write lines of its own, naming the directory, before the CLI starts.

| Member | Meaning |
| --- | --- |
| `envelope_version` | `1`. It changes when a top-level member is added, removed, or changes meaning. |
| `command` | For example `call` or `ops search`. |
| `outcome` | The [overall outcome](#outcomes-and-exit-codes). It summarizes the members below; it never replaces them. |
| `exit_code` | The process exit code. |
| `endpoint` | The normalized endpoint, once one was accepted. |
| `server` | The server's claims (`briosa_version`, `source_revision`, `protocol_package`, `spatial_analyzer_target`, `interop_fingerprint`, `compatibility`), what this build expects, `verified`, `verification_problems`, and `execution_supported`. |
| `transport` | The gRPC `method` and canonical `status` name of the RPC that determined the result. Lifecycle changes keep the changing RPC here after dispatch. |
| `failure` | Why the command did not succeed: `source` (`server` for a typed error the CLI accepted as evidence, `transport` for a gRPC failure without one, `cli` for the CLI's own finding, including conflicting or malformed evidence), `kind` (the server's `OperationFailureKind`), `diagnostic_code`, `policy_denial`, `request_validation`, and `input`. Null on success. |
| `execution` | For `call` only; see below. |
| `data` | The command's payload. |
| `warnings` | Fixed warnings, each with a `code` and a `message`. |
| `guidance` | Fixed sentences on what to do next. |

`execution` keeps every dimension of the MP call separate, always with these
members in this order:

| Member | Meaning |
| --- | --- |
| `request_sent` | Whether the MP request was handed to the transport. |
| `caller_restriction` | The restriction header the call carried. |
| `disposition` | `EXECUTION_DISPOSITION_NOT_STARTED`, `..._STARTED_OUTCOME_UNKNOWN`, or `..._COMPLETED`, exactly as reported, or null when nothing trustworthy reported one, including when the evidence conflicts. A missing disposition is never read as "not started". |
| `disposition_source` | `operation_error` (the server's typed error), `grpc_ok` (a gRPC OK with consistent MP details, which the server documents as completed), `cli` (the CLI never sent the request), or null. |
| `completion_evidence` | `available`, or `unavailable` when nothing trustworthy says how the call ended. |
| `recovery_guidance`, `replay_guidance`, `replay_safety`, `worker_generation` | From the server's typed error. Null on gRPC OK, which carries none. |
| `mp_execution` | The `MpExecutionDetails`: `state`, `mp_result_code`, and each output's retrieval state. After a conflict found only in the outputs, only the reported `state` and `mp_result_code`; see [when a rule fails](#when-a-rule-fails). |

`data` for `call` has, in this order: `operation` (the discovery row and its
tier), `result_delivery` (`none`, `inline`, `file`, `file_unconfirmed`,
`file_unverified`, or `lost`; see [delivery states](#delivery-states)),
`result_message`, `result_json_bytes`, `inline_cap_bytes`, `result`,
`result_file` (the best file the call left on disk, with any others in its
`other_files`), `result_summary`, and `result_delivery_error`. It is null when the
command stopped before it found the operation.

Result data is the protobuf JSON of the result message with the exact field
names. A field without explicit presence is written even at its default value,
so a written field always means a value; a field with presence is written only
when it is set. Floating-point values keep the formatter's round-trip text and
are never rounded. An enum value this build does not know is written as its
number.

For example, a partial success, shortened:

```json
{"envelope_version":1,"command":"call","outcome":"partial_success","exit_code":9,
 "endpoint":"http://127.0.0.1:50051","server":{"briosa_version":"0.14.0","verified":true,"execution_supported":true},
 "transport":{"method":"/briosa.AnalysisOperations/GetIthPointFromGroup","status":"OK"},"failure":null,
 "execution":{"request_sent":true,"caller_restriction":"profile=read-only; deny=interactive_ui",
  "disposition":"EXECUTION_DISPOSITION_COMPLETED","disposition_source":"grpc_ok","completion_evidence":"available",
  "recovery_guidance":null,"replay_guidance":null,"replay_safety":null,"worker_generation":null,
  "mp_execution":{"state":"MP_EXECUTION_STATE_PARTIAL_SUCCESS","mp_result_code":4,"output_retrievals":[]}},
 "data":{"operation":{"operation_id":"analysis_operations.get_ith_point_from_group","tier":"read_only"},
  "result_delivery":"inline","result":{"point_name_only":"P1"}},
 "warnings":[{"code":"partial-success","message":"SpatialAnalyzer returned MP code 4 (partial success): ..."}],
 "guidance":[]}
```

## When the CLI relies on what the server sent

The CLI uses a discovery listing, a typed error, or a result only when it agrees
with everything else that came back and with what the server's own code produces
on this target. The rules below hold for every operation, without a table of
operations; tests derive them from the server's outcome mapper and check them
against it.

### The operation and its method

Before it uses any row of a discovery listing, the CLI checks the whole listing:
each operation ID is well formed and appears once, each row names one method that
no other row names, that method is `/<grpc_service>/<rpc>`, and the operation ID
names that method. On this target an operation ID is its service and RPC names in
snake case: with the underscores removed, `category.operation` equals
`Service.Rpc`, ignoring ASCII case, where the service is named without the
`briosa.` package. For example, `file_operations.get_working_directory` names
`/briosa.FileOperations/GetWorkingDirectory`. This holds for all 987 operations
this target registers, with no exception, and no operation ID names another
registered method; a test pins both over the whole registry. A listing that breaks
any of this is refused whole (`capabilities-inconsistent`, exit code 5) before
anything else is sent, so no listing can send a call for one operation to another
operation's method.

### Typed errors

A typed error is evidence about the call only when all of the following hold:

1. It names the requested operation in `operation_id`, and its `replay_safety` is
   the one discovery reported for that operation; the server copies it into every
   error. Otherwise: `operation-error-unrelated`.
2. Its failure kind, disposition, recovery guidance, replay guidance, replay
   safety, and any policy-denial rule are values this CLI knows. An unknown failure
   kind is `operation-error-kind-unrecognized`; any other unknown value is
   `operation-error-enum-unrecognized`.
3. Its gRPC status, disposition, replay guidance, recovery guidance, diagnostic
   code where the server fixes it, and MP details are one row of this table.
   "Ambiguous" replay guidance is `MAY_REPLAY` for a `SAFE` operation and
   `RECONCILE_BEFORE_REPLAY` for any other. Recovery guidance is `NONE` unless the
   row says otherwise. A diagnostic code the table leaves open can be any code.

   | Failure kind | gRPC status | Disposition: replay guidance | Recovery guidance | Diagnostic code | MP details |
   | --- | --- | --- | --- | --- | --- |
   | `VALIDATION` | `INVALID_ARGUMENT` | not started: `DO_NOT_REPLAY` | | | none |
   | `UNSUPPORTED` | `UNIMPLEMENTED` | not started: `DO_NOT_REPLAY` | | | none |
   | `OVERLOADED` | `RESOURCE_EXHAUSTED` | not started: `MAY_REPLAY` | | | none |
   | `POLICY_DENIED` | `PERMISSION_DENIED` | not started: `DO_NOT_REPLAY` | | | none |
   | `CALLER_CANCELLED` | `CANCELLED` | not started: `MAY_REPLAY`; unknown: ambiguous | | | none |
   | `CALLER_DEADLINE_EXCEEDED` | `DEADLINE_EXCEEDED` | not started: `MAY_REPLAY`; unknown: ambiguous | | | none |
   | `WORKER_WATCHDOG_TIMEOUT` | `UNAVAILABLE` | unknown: ambiguous | `OPERATOR_INTERVENTION_REQUIRED` | `sa-modal-dialog-open` | none |
   | `WORKER_WATCHDOG_TIMEOUT` | `UNAVAILABLE` | unknown: ambiguous | `WORKER_REPLACEMENT` | any but `sa-modal-dialog-open` | none |
   | `WORKER_FAILURE` | `UNAVAILABLE` | unknown: ambiguous | `WORKER_REPLACEMENT` | | none |
   | `SPATIAL_ANALYZER_UNAVAILABLE` | `UNAVAILABLE` | not started, `MAY_REPLAY` or unknown, ambiguous | `WAIT_FOR_READINESS` or `OPERATOR_INTERVENTION_REQUIRED` | excludes both reserved codes below | none |
   | `WORKER_UNAVAILABLE` | `UNAVAILABLE` | not started, `MAY_REPLAY` | `WORKER_REPLACEMENT` | `sdk-recovery-required` | none |
   | `WORKER_UNAVAILABLE` | `UNAVAILABLE` | not started, `MAY_REPLAY` | `OPERATOR_INTERVENTION_REQUIRED` | `sdk-operator-action-required` | none |
   | `WORKER_UNAVAILABLE` | `UNAVAILABLE` | not started, `MAY_REPLAY` or unknown, ambiguous | `WAIT_FOR_READINESS` | excludes both reserved codes above | none |
   | `SDK_ARGUMENT_REJECTED` | `FAILED_PRECONDITION` | not started: `DO_NOT_REPLAY` | | | `ARGUMENT_REJECTED`, no code, outputs not attempted |
   | `EXECUTE_STEP_REJECTED` | `FAILED_PRECONDITION` | unknown: ambiguous | | | `EXECUTE_STEP_REJECTED`, no code, outputs not attempted |
   | `MP_RESULT_RETRIEVAL_FAILURE` | `INTERNAL` | unknown: `RECONCILE_BEFORE_REPLAY` | | | `RESULT_UNAVAILABLE`, no code, outputs not attempted |
   | `MP_FAILURE` | `FAILED_PRECONDITION` | completed: `DO_NOT_REPLAY` | | | `FAILED`, a code other than 2, outputs not attempted |
   | `OUTPUT_RETRIEVAL_FAILURE` | `DATA_LOSS` | completed: `DO_NOT_REPLAY` | | | completed, outputs retrieved or failed, at least one failed unless the operation has no outputs |
   | `SDK_CALL_FAULTED` | `INTERNAL` | not started: `DO_NOT_REPLAY` | | | none |
   | `SDK_CALL_FAULTED` | `INTERNAL` | unknown: `RECONCILE_BEFORE_REPLAY` | | | `RESULT_UNAVAILABLE`, no code, outputs not attempted |
   | `SDK_CALL_FAULTED` | `DATA_LOSS` | completed: `DO_NOT_REPLAY` | | | completed, outputs retrieved or failed, at least one failed unless the operation has no outputs |
   | `INTERNAL` | `INTERNAL` | completed: `DO_NOT_REPLAY` | | `worker-output-shape-invalid` | none |
   | `INTERNAL` | `INTERNAL` | unknown: ambiguous | | `request-violation-after-mapping` | none |
   | `INTERNAL` | `DATA_LOSS` | completed: `DO_NOT_REPLAY` | | `result-mapping-failed` | completed, every output retrieved |

   "Completed" MP details are `SUCCEEDED` with code 2 or `PARTIAL_SUCCESS` with
   code 4. No disposition is ever unspecified. For an operation `call` serves, an
   `MP_FAILURE` never carries code 4 (see
   [what the CLI cannot tell apart](#what-the-cli-cannot-tell-apart)).

   For an unavailable worker, `sdk-recovery-required` calls for explicit
   replacement of the retired generation. If cleanup blocks before there is a
   connection, `sdk-operator-action-required` calls for operator intervention.
   Both refusals mean the call did not start (exit 6). Each code must match
   its row. A different pairing is conflicting evidence. Neither refusal
   tells you the outcome of any earlier call that lost its reply.

   `call` never recovers the SDK. A lifecycle command still checks for
   operator holds before it acts. In particular, an
   incident with uncertain execution can prevent that command from proceeding.
   See [calls refused on a retired generation](../../../../docs/architecture/execution-outcomes-and-recovery.md#calls-refused-on-a-retired-generation).
4. `worker_generation` is present and not negative. `request_validation` appears
   only on `VALIDATION`, with the diagnostic code `request-validation-failed`.
   `policy_denial` is present exactly on `POLICY_DENIED`, and carries exactly the
   fields its rule names, as the server writes them:

   | Rule | Required | Allowed | Value checked |
   | --- | --- | --- | --- |
   | `PROFILE` | `admission_profile` | `request_option_field` | not blank |
   | `FLAG` | `denied_flag` | `request_option_field` | not blank; a flag this CLI does not know is data |
   | `OVERRIDE`, `UNREVIEWED` | none | none | |
   | `EXCLUSIVE` | none | `request_option_field` | |
   | `CALLER_PROFILE` | `caller_admission_profile` | `request_option_field` | the profile this CLI's restriction names: `read-only` |
   | `CALLER_FLAG` | `caller_denied_flag` | `request_option_field` | a flag this CLI's restriction denies: `interactive_ui` |

   Any other field, and a blank `request_option_field`, does not fit. The server
   names a caller denial after the restriction the call carried: its profile, or the
   first of the request's flags that the restriction itself denies. So a caller rule
   naming anything else, or a server rule relabelled as a caller's, is not evidence
   of the CLI's own restriction. The warning `caller-restriction-denied` appears only
   for a caller denial that fits.
5. Its output rows name and cover the result, as described next.

Otherwise: `operation-error-inconsistent`. A diagnostic code that the table leaves
open is data: an unknown one alone is never a conflict. Where a row fixes the
code, as for `INTERNAL` and an operator-recovery watchdog timeout, a different code
alone makes the error conflicting evidence.

### Output rows

In every MP details it sends, the server writes one row per output of the
operation, named by that output's field name, all `NOT_ATTEMPTED` until an MP
result permits outputs, then `RETRIEVED` or `FAILED`. A field name is a field of
the result message, a dotted path into one, or the bare name of a field nested
inside one, and no two outputs of an operation share a name. The CLI keeps no
list of each operation's outputs, so it checks what holds for every operation:

- Each row names something in this result: a top-level field other than
  `execution`, a dotted path that resolves through it, or the bare name of a field
  nested inside it. Otherwise: `result-output-unrelated` on an OK result,
  `operation-error-unrelated` on an error.
- Each top-level field of the result other than `execution` has a row of its own:
  the rows can be matched to the fields so that every field gets a different row
  that names it, by the field's name, a dotted path that starts with it, or a bare
  name found inside it. One row never answers for two fields, even when its bare
  name is nested inside both, as `collection_name` is inside each of the three datum
  fields of `gdt_operations.get_feature_check_datum_references`. Otherwise:
  `result-output-missing` on an OK result, `operation-error-inconsistent` on an
  error. The tests cover mapped replies for all 987 operations. For the 27
  results with a name shared across nested fields, a separate test replaces
  the relevant rows with one row and checks that the tools reject it. This
  includes the two alternative TCP fixture fields. Only the field selected by
  the request can supply the fixture result.
- No two rows share a name, whether it names a scalar, a message, a list, a
  dotted path, or a nested field by its bare name. A duplicate normally yields
  `result-output-missing` on an OK result or `operation-error-inconsistent`
  on an error. The five-row check for `GetRelationshipAssociatedData` reports
  a duplicate on an OK result as `result-execution-contract-violation`.
- Only a `FAILED` row carries a diagnostic code. A code on a `RETRIEVED` or
  `NOT_ATTEMPTED` row makes an error `operation-error-inconsistent`. On an OK
  result it is `result-execution-contract-violation`, or `result-output-missing`
  for a single object or item reference.

These rules cannot detect:

- a missing row for a nested field when another row already names the same
  top-level field, for example four of the five status fields of
  `relationship_operations.get_relationship_status`;
- reordered rows, an extra row with a name of its own for a message or list
  field of this result or a field inside one, or which of two fields a
  bare-named row belongs to (it is matched to one of them, never both);
- a reply that answers another call, or another operation with the same result
  message;
- whether a retrieved value is the one SpatialAnalyzer returned. A field
  without presence, or one that only a bare nested name reaches, reads as its
  default when it is unset.

Requiring a row for every nested field of a field named only through nested names
would be stronger, but it is false for `gdt_operations.get_gdt_options`, whose
result shares its `GdtOptions` message with a setter, so the CLI does not require
it.

### OK results

An ordinary gRPC OK result is evidence of success only when it carries no
`briosa-operation-error-bin` trailer, its `execution` is `SUCCEEDED` with code 2 or
`PARTIAL_SUCCESS` with code 4, every output row is `RETRIEVED`, and its rows name
and cover the result. The server must set every top-level output whose
presence the protocol tracks. For example, `GetRelationshipStatus` must
include `status` even when all five flags are false and the rows name only
the flags. For `ConstructTcpFixture`, only the encoding selected by the
request may appear.

The same check applies to each field along a dotted path, so a row for
`statistics.rms_deviation` requires the `statistics` message. A missing field
yields `result-output-missing`. Explicit zero, `false` and empty values count
as present. The check skips lists and fields without presence. A bare name
does not identify a particular nested field when several share the name.

The diagnostics for inconsistent OK replies are `ok-with-operation-error`, `result-execution-missing`,
`result-execution-contract-violation`, `result-output-unrelated`, or
`result-output-missing`.

For a single object or item reference, the result must include the
collection, name and a type recognized on this target. The retrieval
row must name that output exactly once and carry no diagnostic. For
example, a `RETRIEVED` row for `GetCollectionObjectNameVariable.value`
cannot establish a missing `object_type`. The CLI reports
`completion_evidence_unavailable` (exit 10). The reply may still be
available for inspection. Do not use it as a verified reference or
repeat the call.

If the server reports a completed step with an unusable name, see the
[getter diagnostics](../development/single-name-outputs.md#diagnostics).
These codes can appear on standard error without exposing a name or
other argument.

Server 0.14.0 lets a caller accept one incomplete result
from `relationship_operations.get_relationship_associated_data`. Omit
`allow_partial_results` or set it to `false` to require every output. Three
refused list getters then yield `outputs_incomplete` (exit 9) with no result.
An unsolicited incomplete OK reply is conflicting evidence
(`result-execution-contract-violation`, exit 10).

To opt in for one read, use the
[example request](relationship-associated-data.md#opting-in-for-one-read)
with `--json` or `--input`. The CLI accepts an incomplete reply only under
these conditions.

- The parsed request for that operation and method sets `allow_partial_results` to `true`.
- `execution` is `SUCCEEDED` with code 2.
- The rows are exactly `relationship_type`, `individual_points`, `point_groups`,
  `point_clouds` and `objects`, in that order.
- The first two rows are `RETRIEVED` without a diagnostic code. The result
  holds a nonblank relationship type and at least one individual point.
  Every point has a nonblank target name.
- The last three rows are `FAILED` with the diagnostic code
  `sdk-output-getter-refused`, and those three lists are empty in the result.

[Probe 60](../testing/evidence/probe-session-8-2024.1.0508.5-2026-12-16.md#probe-60)
confirmed the warning and exit code 0 for one new plane fit on
SpatialAnalyzer `2024.1.0508.5` using the 0.14.0-dev.2 package.

For an ordinary success on this read, the CLI also requires these exact five rows
in order, all `RETRIEVED` without a diagnostic. An omitted list row or a
retrieved row carrying a refusal code cannot establish complete retrieval.

For the opted-in result with three refusals, the outcome is `succeeded`, exit
code 0, with the `COMPLETED` disposition from `grpc_ok`.
`execution.mp_execution` keeps the five rows. The warning
`output-getters-refused` says that the three lists are empty because they were
not delivered, which does not show that the relationship has no such entries.
The rows and warning stay in the envelope with `--output` and automatic file delivery.
Check for that warning, or for `FAILED` rows, before you read an empty list from
this operation as "none". Calling the operation again is a new call and is not
known to deliver the lists. Any other OK result with a row that is not
`RETRIEVED`, including one that differs from this result in a single row or
value, is `result-execution-contract-violation`.

### What the CLI cannot tell apart

The server reports MP code 4 as an MP failure for four reviewed operations, and
as partial success for every other operation. For two of the four, this target's
documentation says code 4 leaves the work undone. The other two, the commands
that open a job or template file, are listed by maintainer decision: a code 4
that reported a discarded open job as a success would be worse than a false
failure. None of the four is in the read-only tier, so for an
operation `call` serves, an MP failure with code 4 is something the server never
sends, and the CLI treats it as conflicting evidence. A test pins that none of the
four is in the read-only tier, so this rule fails loudly if that ever changes.

Apart from the one reviewed result under [OK results](#ok-results), the CLI keeps
no table of operations, so it cannot tell the four from the others outside the
read-only tier. A later tier that serves mutating operations must
accept code 4 in their MP failures again, and would then accept it for any of
them, and a partial success of those four.

### When a rule fails

The CLI relies on none of what came back: the outcome is
`completion_evidence_unavailable`, exit code 10, with a null disposition, no
recovery or replay guidance, the warning `operation-evidence-conflict`, and
guidance to check SpatialAnalyzer's state. The diagnostic code says which rule
failed. A conflicting answer never leads to advice to send the request again.

The CLI can still show the reported MP state and result code for inspection.
It leaves the disposition and replay guidance unset. The outcome remains
`completion_evidence_unavailable`.

- An OK reply with `result-output-missing` keeps just `state` and
  `mp_result_code` in `execution.mp_execution` when the result type matches,
  the state agrees with MP code 2 or 4, and every row says `RETRIEVED` and
  names a field of this result.
- A typed error keeps that same summary if only its output rows conflict.
  Its operation, kind, status, disposition, guidance, replay safety,
  worker generation, MP state and code must match a completed failure.
- An OK reply refused with `result-execution-contract-violation` shows
  the MP details as received. For other conflicts `mp_execution` is null.

A completed failure other than `MP_FAILURE` follows a terminal MP result whose
outputs, or whole result, the server could not deliver, for example
`worker-output-shape-invalid` or `result-mapping-failed`. It is
`outputs_incomplete`, exit code 9, never an MP failure.

## Outcomes and exit codes

| Exit code | `outcome` | Meaning |
| ---: | --- | --- |
| 0 | `succeeded` | The command did what it was asked. For `call`: MP code 2 with every output retrieved, or the one [reviewed result](#ok-results) whose warning `output-getters-refused` names three lists that were not delivered. |
| 1 | `internal_error` | The CLI failed unexpectedly before sending any operation. |
| 2 | `usage_error` | The command line could not be read. Nothing was sent. When present, `data.usage` shows the current `help` text. |
| 3 | `rejected_locally` | The CLI refused before sending the operation: invalid input, unknown operation, a tier `call` does not serve, a non-loopback endpoint, an output file it cannot create, or cancellation before sending, including cancellation during a lifecycle state read. Not started. Some of these are found before any RPC and some after the discovery requests; see [input rules](#input-rules). |
| 4 | `server_unreachable` | The server could not be reached, or discovery failed with `UNAVAILABLE`, `DEADLINE_EXCEEDED`, `INTERNAL`, or `UNKNOWN`. No operation was sent. |
| 5 | `server_incompatible` | The server answered but the CLI could not use it for this command. Causes include an [unsupported server version or target](#server-versions), an incompatible server reply, an inconsistent listing (`capabilities-inconsistent` indicates a duplicate operation ID or method, a row whose method differs from its service and RPC, or an operation ID that does not [name its method](#the-operation-and-its-method)), a discovery reply that declares a message larger than the CLI accepts (`discovery-response-too-large`), or another discovery status such as `RESOURCE_EXHAUSTED` without that evidence (`transport-resource-exhausted`). No operation was sent. |
| 6 | `not_started` | The server reported `NOT_STARTED` for a reason other than validation: a policy denial (including the CLI's own restriction), readiness, capacity, or a similar reason. |
| 7 | `invalid_request` | The server reported `NOT_STARTED` because request validation failed. `failure.request_validation` names the first invalid field the server found, and the constraint it broke. When the server sent an empty field path, it names no field, only the constraint. When the server sent no validation detail at all, `failure.request_validation` is null: there is neither a field nor a constraint to report. The guidance names the field when the server named one, says that it named none when the path is empty, and otherwise only says to correct the request. When the server rejected the restriction header the CLI sent (`caller-restriction-invalid`), the guidance instead says that this is a defect in the CLI, not in the request, and not to retry. |
| 8 | `mp_failed` | The server reported `COMPLETED` without success. Do not replay. |
| 9 | `partial_success` or `outputs_incomplete` | MP code 4, or a failure after completion left an output or the whole result undelivered. The [reviewed OK result](#ok-results) with three refused getters exits 0. Do not replay a completed operation to change the outcome or recover an output. |
| 10 | `completion_evidence_unavailable` | Briosa began sending the request, and no trustworthy evidence of how it ended came back: cancellation, the `--deadline-seconds` deadline, a dropped connection, a missing or malformed error trailer, [conflicting evidence](#when-the-cli-relies-on-what-the-server-sent), an OK result whose MP details are missing or inconsistent (including an output that was not retrieved, other than in the one [reviewed result](#ok-results)), or a blocked resend. The operation may have run. |
| 11 | `started_outcome_unknown` | The server reported `STARTED_OUTCOME_UNKNOWN`. The operation may have run. |
| 12 | `output_write_failed` | The operation completed, as its own evidence established, but its result could not be delivered as requested: the `--output` file failed, even if a spill copy holds the result, or the [delivery state](#delivery-states) is not `inline` or `file`. When completion is not established and the write also fails, the outcome stays `completion_evidence_unavailable` (exit code 10), and `data.result_delivery_error` records the failed write. |

Lifecycle commands add exit codes 13 to 16; see [lifecycle results](#lifecycle-results).

After exit codes 10 and 11, check SpatialAnalyzer's state before trying again.
The CLI never retries, and running the call again is a new call, not a recovery.
For `call`, pressing `Ctrl+C` while waiting for an MP reply stops the wait.
If the CLI has no trustworthy reply, it exits with code 10. The operation
may still run to completion on the server.

## Result size and spill files

The CLI keeps the gRPC receive allowance as large as the server can send (4 MiB).
What it prints is bounded instead:

- A result whose JSON is at most the inline cap (65,536 bytes by default) is
  printed in `data.result`.
- A larger result is written in full to a new file in the spill directory, and
  the envelope gets `data.result_file` (path, size, SHA-256, reason, what reading
  it back showed, and any other file the call left; see
  [delivery states](#delivery-states)) and `data.result_summary` (each top-level
  field with its type and, for a list, its count), never the data. The warning
  `result-spilled` says so.
- With `--output`, the result always goes to that file and never to standard
  output.

The CLI also grants each response an HTTP/2 stream window larger than the 4 MiB
receive allowance, so the server never has to wait for that window in the middle
of a unary response the CLI accepts. With the ASP.NET Core 10.0.15 runtime that
earlier Briosa servers shipped, such a wait was observed to leave the next response
on the connection unsent
([dotnet/aspnetcore#70124](https://github.com/dotnet/aspnetcore/issues/70124)).
An MP call, which `call` sends right after the capability listing and which has no
default deadline, would then wait until it is interrupted or the connection ends.
The CLI grants this window whichever runtime the server ships.

The spill directory is `%LOCALAPPDATA%\Briosa\cli\2024.1.0508.5\results`. The
CLI manages every directory below `%LOCALAPPDATA%`:

- It opens `%LOCALAPPDATA%` by path once, following a redirection of that folder,
  and holds it open. That directory is the root of the spill tree for this call.
- It checks that the volume keeps file permissions. On a volume that does not, such
  as FAT32 or exFAT, it creates nothing and writes nothing there (see below).
- It opens each directory below, or creates it, relative to the held handle of its
  parent, never by path, and as itself rather than what a reparse point leads to.
  It refuses one that is a reparse point, such as a junction, or not a directory.
  It holds each one open without delete sharing, so it cannot be renamed, until the
  file exists. It asks only to read each directory's attributes, to pass through
  it, and `SYNCHRONIZE`, which a synchronous handle needs. Where a directory is
  missing, the file system decides from the parent's own permissions whether it may
  be created; a directory that already exists needs no right to create anything.
- Only then, through the held handle of `results`, it makes the current user the
  owner and gives it a protected access list for the current user and SYSTEM only,
  with no inherited entries. This is written to `results` alone and is not passed
  on to anything already inside it, so existing files and folders in `results`,
  including earlier spill files, keep their owner and access list unchanged.
  Earlier spill files have their own protected list in any case.
- It creates the file relative to that handle, with its own protected access list
  for the same two, owned by the current user. It reports the path the file
  actually has, and checks that it is the spill tree's path.
- It writes the result, reads it back through the file's own handle, flushes it to
  the storage device, and closes it (see [delivery states](#delivery-states)). A
  spill file is removed through its own handle when it is known not to hold the
  whole result: the path check or any step of handing it over failed, or it read
  back shorter or different. Removal can itself fail, for example when the file has
  been made read-only; the envelope then names the incomplete file, including an
  empty one left at hand-over, at the path it was created at. A file that may hold
  the whole result is never removed. Directories it created are kept, as after a
  successful spill.

What this guarantees: whatever happens to any path during the call, including a
redirection of `%LOCALAPPDATA%` itself between two levels, the CLI changes owner or
permissions only on the `results` directory inside the tree that `%LOCALAPPDATA%`
led to when the CLI opened it, and on the new file, and writes only there. It
changes nothing that was already in `results`. Tests re-point the base after each
level and check that nothing outside that tree changed, and check that an ordinary
file, a folder, and an earlier spill file in `results` keep their owner and access
list byte for byte across two spills.

What it does not guarantee: that `%LOCALAPPDATA%` leads where the user expects when
the CLI opens it; whoever can redirect that folder chooses the tree. Another process
running as the same user can still read or change the file, or its permissions,
after the CLI has written it. A file named with `--output` is not a spill file: it
takes the permissions of the directory the caller chose.

On a volume that does not keep file permissions the CLI refuses to spill and
creates nothing there: the warning `spill-refused` says so. Without `--output`,
`data.result_delivery` is then `lost`, `data.result_delivery_error` is
`spill-permissions-unsupported`, and the warning `result-lost` says that no file
holds the result. If the call's own evidence established completion, the exit code
is 12; otherwise the call's outcome stands.

Spill file names hold a UTC timestamp, the requested operation ID, and random
characters, never text from the server or SpatialAnalyzer. The CLI does not
delete spill files; remove them when they are no longer needed.

A result is never fetched again by running the MP again. If an `--output` file
cannot be shown to hold the whole result, the CLI also writes the result to the
spill directory. An `--output` file that read back shorter or different is removed
through its handle, as a spill file is, because the call created it; one that
could not be read back is kept and named, because it may be the only copy.
`data.result_delivery_error` then names the `--output` file's failure whatever the
spill did, and the spill's own outcome is in its warnings and file entry.

### Delivery states

The CLI writes a result file in four steps, each through the handle it created the
file with:

1. It writes the result's bytes from the start of the file.
2. It reads them back and compares every byte with the result. This reads what the
   file system holds for the file, which can come from its cache rather than from
   the storage device.
3. It flushes the file to the storage device: it calls `FlushFileBuffers` itself
   and checks its result, so the operating system is asked to write the file's data
   and metadata to the device and must report that it did. (.NET's
   `RandomAccess.FlushToDisk` reports a flush that Windows refuses with
   `ERROR_ACCESS_DENIED` as a success, so the CLI does not use it.) Both kinds of
   result file are also opened write-through. A device that acknowledges writes it
   has not made durable, such as one whose volatile cache ignores flush requests, is
   beyond what the CLI can check.
4. It closes the handle. .NET does not report a failed close of a file handle, so in
   practice the flush is the last step that can report an error.

Before it writes any result bytes, the CLI formats the result, summarizes it, and
computes its SHA-256, so that nothing that runs once a file holds result bytes can
fail and lose it. (An `--output` file is already reserved, and empty, by then.) If
the SHA-256 cannot be computed, every file entry carries a null `sha256`, and the
warning `result-hash-unavailable` says so, whatever the delivery state. Reading a
file back does not use the SHA-256: it compares the file's bytes with the result,
when the file can be read back at all.

Each file the call wrote, or created and could not remove, is described by an
object with `path`, `bytes`, `sha256`, `reason`, and `verification`:

| `verification` | What it asserts | `bytes` and `sha256` |
| --- | --- | --- |
| `matched` | The file read back as exactly the result, and the write, the flush to disk, and the close reported no error. | The result's size and SHA-256. |
| `matched_unconfirmed` | The file read back as exactly the result, but the write, the flush to disk, or the close reported an error, so the CLI cannot confirm that it stays intact. It is kept. | The result's size and SHA-256, which the file held when read back. |
| `not_read_back` | The file could not be read back, so whether it holds the whole result is not known. It is kept, because it may be the only copy. | The result's size and SHA-256, to compare the file with. |
| `incomplete` | The file read back shorter or different, or nothing was written to it, and it could not be removed. It does not hold the result; delete it. | Its size on disk, or null when that could not be read, and no SHA-256. `reason` is `incomplete_not_removed`, or `reservation_not_removed` for an unused `--output` file. |

Before using a file labeled `not_read_back` or `matched_unconfirmed`, check that its
size and SHA-256 equal `bytes` and `sha256`: the first was never read back, and the
second may have changed after it was. When `sha256` is null, because the SHA-256
could not be computed, the size alone cannot verify such a file; do not use it
without another way to confirm its content. The warnings for these files say which
of the two applies.

A file that read back shorter or different is removed through its handle, on
either destination, because the call created it. A file that may hold the whole
result is never removed. The `reason` of any other file says why it was written:
`inline_cap_exceeded`, `output_requested`, or `output_write_failed` for a spill
that backs a failed `--output` file.

**Which file is named first.** `data.result_file` is the best of the files the call
left on disk: `matched` first, then `matched_unconfirmed`, `not_read_back`, and
`incomplete`; on a tie, the `--output` file. Its `other_files` lists every other
file the call left on disk, in the same order and form, and is empty when there is
none. `data.result_delivery` is
the state of `data.result_file`:

| `result_delivery` | What it asserts | `data.result_file` |
| --- | --- | --- |
| `none` | No result came back. | null, or an unused `--output` file that could not be removed |
| `inline` | `data.result` holds the whole result. | null |
| `file` | A file holds the result, read back and finished as `matched`. | `verification` is `matched` |
| `file_unconfirmed` | A file held the result when read back, but a later step reported an error. | `verification` is `matched_unconfirmed` |
| `file_unverified` | A file may hold the result; it could not be read back. | `verification` is `not_read_back` |
| `lost` | No file the call left holds the result in full, and it is not in the envelope. | null, or an `incomplete` file |

The CLI tries the `--output` file when one is given. It tries the spill directory
when there is no `--output` and the result is larger than the cap, or when the
`--output` file is neither `matched` nor `matched_unconfirmed`. The delivery
succeeded only when the file it had to go to is `matched`: the `--output` file when
one was given, otherwise the spill file. Then `data.result_delivery_error` is null.
Otherwise it names the first failure, the `--output` file's whenever there is one:

| `result_delivery_error` | The failure |
| --- | --- |
| `output-finalize-failed` | The `--output` file is `matched_unconfirmed`. Nothing is spilled. |
| `output-verify-failed` | The `--output` file could not be read back. It is kept, and the result is also spilled. |
| `output-write-failed` | The `--output` file read back shorter or different. It is removed, or named as `incomplete`, and the result is spilled. |
| `spill-finalize-failed` | The spill file is `matched_unconfirmed`. |
| `spill-verify-failed` | The spill file could not be read back. |
| `spill-write-failed` | No spill file could be created, a new one failed its checks before anything was written to it, or it read back shorter or different. |
| `spill-permissions-unsupported` | The volume keeps no file permissions, so nothing was spilled. |
| `result-format-failed` | The result could not be formatted as JSON or summarized. This is found before result bytes are written, so no file holds any part of the result. |
| `result-report-failed` | A defect in the CLI while it reported the delivery. Whatever `data.result_file` names is still on disk; check any other file the call may have written. |

Warnings name each event: `result-spilled` for a `matched` spill of a result over
the cap; `result-file-unconfirmed` and `result-file-unverified` for a file in those
states; `output-write-failed` and `spill-write-failed` for a failed write, or a write
whose bytes differ from the result when read back;
`spill-refused`; `incomplete-file-left` for an incomplete file left on disk;
`output-reservation-left`, with the file's path, for an unused `--output` file that
could not be removed, which calls it empty only when its size was read;
`result-hash-unavailable` whenever the SHA-256 could not be computed, in any
delivery state; and `result-lost` whenever the delivery state is `lost`, and only
then. Each warning states only what the CLI established for that file.

Any state other than `inline` and `file`, and any `--output` file that is not
`matched`, is a failed delivery: exit code 12 when the call's own evidence
established that the operation completed, and otherwise the call's outcome stands.

### Delivery invariants

These hold for every combination of failures, for every call that ends with an
envelope. A process that is killed while it writes a result, or that cannot write
its envelope to standard output, can leave a partial file that no envelope names:
nothing then reports it, so a file in the spill directory or at an `--output` path
that no envelope names must not be trusted.

1. **A possible copy is never lost.** If any file on disk may hold the whole
   result, the envelope names it, with its `verification` and the result's size
   and SHA-256 (null only when the SHA-256 could not be computed, which
   `result-hash-unavailable` says). It is never removed, and the result is never
   reported as absent.
2. **`file` is earned.** A file is `matched`, and the state is `file`, only when it
   was read back in full as exactly the result and the write, the flush to disk,
   and the close all succeeded.
3. **Nothing is left silently.** Every file the call created and left on disk,
   complete or not, is named in `data.result_file` or its `other_files`. An unused
   `--output` file that could not be removed is also named by the warning
   `output-reservation-left`, which gives its path. That warning is the only place
   it can be named when the call stopped before it found the operation, because
   `data` is then null.
4. **Incomplete is labeled.** A file known to be incomplete is `incomplete`, with
   no SHA-256 and an explicit reason, and never `matched` or
   `matched_unconfirmed`.
5. **Exit code 12 asserts completion.** It is used only when the operation's
   completion is established. Otherwise the outcome stays as the evidence dictates,
   and `data.result_delivery_error` records the failed delivery beside it.
6. **The envelope stays bounded.** Result data is in the envelope only for an
   `inline` delivery within the cap, whatever fails.

`DeliveryFaultMatrixTests` checks all six after each call. For every cell it first
predicts, from the injected faults alone, which files the CLI must write (including
the spill behind a failed `--output` file), what must be on disk afterwards and how
large, which file must be named first by the rule above, the delivery state, the
error, the exit code, and the main warnings. It then compares the files on disk,
a log of the real handle operations, and the envelope with that prediction, never
with the CLI's own account. It injects each fault point:

- for a spill: opening a directory, setting the permissions of `results`, a volume
  without permissions, creating the file, and the two hand-over checks;
- for either destination: a write that fails before any byte, after a prefix, or
  after the whole payload; the right length with different bytes; the read-back's
  length query and its read; the flush to disk; and the close.

It crosses them with the destination (inline, spill, or `--output`), the spill's
own fault when the `--output` file fails, removal that works or is refused, and
whether completion was established: 660 cells, and 4 more for an unused `--output`
file. Two fault points can only be injected, not produced on a real disk: a close
that reports an error, and a final path that differs from the path the file was
created at.

## Bridge tiers

Every operation belongs to exactly one bridge tier, decided from its discovery
metadata alone: effect, risk flags, execution scope, and whether its row is
reviewed. The first matching rule decides:

| Tier | Rule | `call` | Operations of this target |
| --- | --- | --- | ---: |
| `excluded` | A risk flag `physical_motion`, `device_session`, `device_config`, `code_execution`, or `external_io`; an exclusive-workflow, unknown, or unrecognized execution scope; an unknown or unrecognized effect or risk flag; or an unreviewed row | Never executed by the agent bridge | 160 |
| `read_only` | Effect read-only, scope self-contained or global-state read, and no risk flag other than `filesystem_metadata` | Executed | 180 |
| `read_only_restricted` | Effect read-only, the same scopes, and risk flags among `filesystem_metadata`, `filesystem_read`, and `interactive_ui`: the six data-share getters that read caller-named file content and the eleven runtime-select operations that open operator UI | Not executed; the read-only restriction denies them on the server | 17 |
| `mutating` | Everything else | Reserved for a later controlled-mutation release | 630 |

A tier is a description and a local pre-check. The server's policy, narrowed by
the caller restriction, decides every call. `ops categories`, `ops search`, and
`ops describe` show each operation's tier; `call` refuses an operation outside
the read-only tier with `operation-tier-not-served` or `operation-tier-excluded`.

## What the read-only promise rests on

Every call sends exactly one `briosa-caller-restriction` header with the value
`profile=read-only; deny=interactive_ui`. The server evaluates it in
the same policy step that decides every call, so even a server configured with a
wider profile or with operator UI allowed denies a call that would change the job
or open a dialog, including through a request option such as
`show_results_dialog`. Such a denial is `not_started` with
`policy_denial.rule` `POLICY_DENIAL_RULE_CALLER_PROFILE` or
`POLICY_DENIAL_RULE_CALLER_FLAG`, and the warning `caller-restriction-denied`. See
[caller restriction](command-policy-and-auditing.md#caller-restriction).

The CLI does not decide admission itself. It refuses locally only what it knows
for certain: an unknown operation, an operation outside the read-only tier,
invalid input, and a server it could not verify or that is too old.

## Context and data

- **Metrology context.** Coordinates, distances, and other measured values in
  results are expressed in SpatialAnalyzer's live working frame, active
  collection, and units, unless an operation names another frame, and these can
  change between calls without any change on the server. Not every result has such
  values: a name or a directory does not. Inspect them with
  explicit read-only calls, for example
  `utility_operations.get_working_frame_properties`,
  `construction_operations.get_active_collection_name`, and
  `utility_operations.get_active_units`. The CLI never makes such calls on its
  own.
- **Untrusted text.** Names, notes, and other text from SpatialAnalyzer can come
  from job files someone else wrote. The CLI returns them only as JSON string
  values inside `data.result` or a result file. They never appear in warnings,
  guidance, standard error, or file names. An agent should treat them as data,
  not as instructions.
- **Data leaving the workstation.** Whatever the CLI prints, an agent host may
  send to its model. With a cloud-hosted model, that sends geometry, names, and
  paths off the workstation. Use `--output` or a small `--max-inline-bytes` to
  keep a result in a local file, and decide what to share from there.
- **No values in diagnostics.** Standard error and the envelope's own members
  never contain request or result values; `failure` holds codes, field names, and
  positions only.

## Validation on this target

The following checks for SpatialAnalyzer `2024.1.0508.5` use fakes.

- The portable tests run the CLI and MCP server against an in-process fake
  server, and run the lifecycle commands against this target's own SDK and
  application coordinators with a fake worker and a fake SpatialAnalyzer
  process.
- `eng/Test-CliScenarios.ps1` runs the packaged CLI and MCP server against this
  target's packaged server with a fake worker and a fake SpatialAnalyzer
  application: status and discovery, read-only calls, spill files, the SDK and
  application lifecycle changes with per-request gRPC timings, and the
  connected-version check.

The [SA 2024 validation record](../development/sa2024-compatibility.md)
also covers one licensed relationship read each through the CLI and MCP
with the 0.14.0-dev.2 package. The relationship read did not exercise
CLI or MCP lifecycle controls.

On 2026-12-19 the CLI and MCP server from the signed Server 0.14.0 package
each completed one read in a point workflow check on this release
([record](https://github.com/spatialanalyzer/briosa/issues/619)).
That check is separate from the lifecycle runs below.

The [licensed check](../testing/licensed-cli-lifecycle.md) defines two runs on a
licensed SpatialAnalyzer `2024.1.0508.5` station. Run A covers `lifecycle
status`, Start, Connect, Stop, and one read-only query
(`analysis_operations.get_number_of_collections`) through the CLI and through
MCP. Run B covers Launch and Close through the CLI. Both licensed runs await
separate authorization and have not been run. Even after both have run, these
cases would remain tested against fakes only: Recover, Reconnect, Launch and
Close over MCP, the failure, dialog, contention, and restart cases, and
servers older than the one selected for the licensed check.

## What is not here yet

- Mutating operations; the `mutating` tier is reserved for a later release.
- The two [licensed lifecycle runs](../testing/licensed-cli-lifecycle.md)
  on this target. Each needs separate authorization.
