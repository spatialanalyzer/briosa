# Connected SA version on a matching station, packaged build — 2026-12-02

This record answers the SA 2024 licensed check of
[#476](https://github.com/spatialanalyzer/briosa/issues/476), tracked in
[#483](https://github.com/spatialanalyzer/briosa/issues/483): does a packaged
build of this target become ready for MP work against a matching
SpatialAnalyzer `2024.1.0508.5` with no operator attestation, and does runtime
evidence still take precedence when a matching attestation is configured?

**Result: yes to both.** With no attestation configured, the packaged server
verified the activated SDK and the connected application as `2024.1.0508.5` at
runtime, reported `ready_for_mp` true, and completed six read-only MP
operations. With matching attestation configured for both versions, the
server reported `RUNTIME_VERIFICATION` for both once the readiness probe had
finished, and completed the same six operations. The packaged Control Center
reached **Ready for commands** with no saved **Connection setup**.

The release number is the only value retained from an MP output argument. No
job data, path, host name, process id, or license detail is retained.
Attestation references are withheld apart from the public `sdk-file-version`
alias.

## Authorization and session

The maintainer authorized the SA 2024 check for #483 at the start of the
session and reported that the station was set up for it. The check did not
start, stop, or otherwise control SpatialAnalyzer, did not change any COM
registration, and ran its own licensed servers, workers, and SDK clients
sequentially.

The session had two parts on the same running SpatialAnalyzer application. The
scripted and captured checks ran between 03:23 and 03:30 UTC. About eight and
a half hours later, the Control Center server recorded readiness at 11:55 UTC
and a graceful worker stop at 22:08 UTC. Its log recorded no intervening
disconnect or public MP operation.

| Item | Value |
| --- | --- |
| Package | `briosa-0.1.0-ci-sa-2024.1.0508.5-win-x64.zip`, built on the workstation with `eng/New-WindowsPackage.ps1` from `main` at `0e038d9e7ec1404ae5281cd39b3e3dc80cf367e8`, which includes #503. SHA-256 `B021B5092C4617C0A792205A8AE230FCB836E62B991EA67E0FD378EAB99D6242`. It is an unsigned build with the `0.1.0-ci` version, not a release package |
| Build identity at runtime | Every saved `GetServerInfo` reply reported `briosaVersion` `0.1.0-ci`, target `2024.1.0508.5`, and that source revision |
| Station | One SpatialAnalyzer application from the `2024.1.0508.5` installation was already running at preflight. The same process was still the only SpatialAnalyzer application in every listing through the end of the session. The saved listing before the first run showed no Briosa server, worker, or SDK process and no listener on the loopback port |
| Registered SDK | The saved read before the first run shows the SDK application class pointing at the `2024.1.0508.5` installation |
| Inherited settings | The saved preflight found no user- or machine-scope environment variables matching `Briosa__`, `ASPNETCORE_`, `DOTNET_ENVIRONMENT`, or `DOTNET_CONTENTROOT`. The captured runs removed the one such variable in the operator's shell (`Briosa__Desktop__Mode`) before starting the server |
| Server settings | Default loopback endpoint, `Briosa:Desktop:Mode=Disabled` for the scripted and captured runs, and the packaged `standard` admission profile (778 admitted operations in every server log) |
| Server logs | The packaged server kept its own structured log for each of the five server instances. The captured runs also saved the server's console output. Each of the five logs recorded `external-spatial-analyzer-running` before attachment, and none recorded event `1204` (`ConnectedSaVersionUnrecognized`). Copies are kept with the session notes, in a Git-ignored handoff directory |
| Process observations | Read-only listings before and after each scripted run, and for each captured run before the server started, after Connect, about two seconds after Stop, and after the server stopped. Two more were taken during the Control Center flow. They are kept with the session notes |

Times below are UTC on 2026-12-02. The scripted and captured runs fell on the
evening of 2026-12-01 in the workstation's local time.

## Scripted runs

`eng/Test-LicensedSpatialAnalyzer.ps1` ran twice against the package with
`-NoBuild`. It extracts the package, runs the packaged offline diagnostics,
starts the packaged server, and drives it with the lifecycle client
(`external-connect`), the smoke client (`ready`), and the lifecycle client
again (`stop-sdk`). The harness read the client reports in memory and removed
its temporary server console logs. The session transcripts preserve its pass
lines, and the packaged server retained a separate structured log for each
run.

In run 1 the script passes only when the lifecycle client confirms that no
connected-SA attestation is configured, both clients report `ready_for_mp`
true, and both report the connected-SA evidence source as
`RUNTIME_VERIFICATION`. In run 2 the script accepts either
`RUNTIME_VERIFICATION` or `OPERATOR_ATTESTATION`, so its pass line does not
show which source the server reported. The retained server log for scripted
run 2 and the separate captured run both show runtime verification for both
claims at readiness.

The operator reported that an earlier attempt at 03:23 stopped at preflight.
The 03:23:37 listing showed another checkout's test host and worker, with no
SDK process or listener. The refusal duration was not retained. See
[Limits](#limits).

Probe intervals in this record come from the structured server logs.

| Observation | Scripted run 1 | Scripted run 2 |
| --- | --- | --- |
| Attestation passed to the script | Activated SDK only (`sdk-file-version`) | Activated SDK (`sdk-file-version`) and a matching connected-SA pair with a placeholder reference |
| Script time and result | 03:25:42 to 03:25:56, passed | 03:25:59 to 03:26:17, passed |
| Server log while the worker started | Activated SDK `OperatorAttestation`, `ExactMatch`; connected SA `Unavailable` | Both claims `OperatorAttestation`, `ExactMatch` |
| `StartSpatialAnalyzerSdk` | OK in 1,215 ms | OK in 2,229 ms |
| Server log once the worker was ready | Activated SDK `RuntimeVerification`, `ExactMatch`; connected SA `Unavailable` | Activated SDK `RuntimeVerification`, `ExactMatch`; connected SA `OperatorAttestation`, `ExactMatch` |
| `ConnectToSpatialAnalyzer` | OK in 100 ms; `ConnectEx` status code `0` | OK in 349 ms; `ConnectEx` status code `0` |
| Readiness probe (bracketing log transitions) | 55 ms | 191 ms |
| Server log at `worker-execution-ready` | Both claims `RuntimeVerification`, `ExactMatch` (03:25:51) | Both claims `RuntimeVerification`, `ExactMatch` (03:26:09) |
| MP operations | The six read-only operations named below, each completed with MP code `2` and outputs retrieved | The same six, each completed with MP code `2` and outputs retrieved |
| `StopSpatialAnalyzerSdk` | OK in 31 ms, graceful worker exit | OK in 117 ms, graceful worker exit |
| Afterwards | Only the SpatialAnalyzer application in the listing; no listener | The SpatialAnalyzer application and one command-line client process from another checkout's test run; no server, worker, or SDK process and no listener |

## Captured run with no attestation

The packaged server was started from the extracted package directory with no
identity setting of any kind. The capture saved the direct state replies and
the lifecycle and smoke clients' summary reports.

| Step | Observation |
| --- | --- |
| Server start (03:29:21) | Listening after 799 ms |
| `GetServerInfo` before the SDK started | Worker `STOPPED`; both identity claims `UNAVAILABLE` with no version |
| `StartSpatialAnalyzerSdk` (03:29:23) | OK in 1,054 ms; SDK generation `1` |
| Activated SDK identity | `RuntimeVerification`, `ExactMatch` in the server log once the worker was ready. The SDK process ran from the `2024.1.0508.5` installation. The connected-SA claim was still `Unavailable` |
| `ConnectToSpatialAnalyzer` (03:29:24) | OK in 67 ms; `ConnectEx` status code `0` |
| Readiness probe | 27 ms between the server log transitions that bracket it (`execution-readiness-probe-started`, then `worker-execution-ready`). The interval includes the worker exchange, so it is an upper bound on the MP step |
| Lifecycle client | `external-connect` with `--require-no-connected-sa-attestation`: success, `ready_for_mp` true, connected-SA source `RUNTIME_VERIFICATION` |
| `GetServerInfo` after Connect | Worker `READY`, `CONNECTED`, `readyForMp` true, execution readiness `EXECUTION_READY`. Connected SA version `2024.1.0508.5`, state `VERIFIED_MATCH`. Both identity claims `2024.1.0508.5`, `RUNTIME_VERIFICATION`, `EXACT_MATCH` |
| SDK state | `READY`, generation `1`, diagnostic `worker-execution-ready` |
| Smoke client `ready` | The smoke client reported success. The server log recorded six completed operations, each with MP code `2` and outputs retrieved: `get_working_directory`, `get_number_of_collections`, `get_ith_collection_name`, `get_active_collection_name`, `get_active_units`, and `get_working_frame_properties`. Returned values were omitted |
| `GetServerInfo` after the operations | Identical to the reply after Connect |
| `StopSpatialAnalyzerSdk` (03:29:26) | OK in 26 ms, graceful worker exit |
| `GetServerInfo` after Stop | Worker `STOPPED`; both identity claims `UNAVAILABLE` |
| Server standard error | Empty |
| Afterwards | The listing after Stop showed no worker or SDK process. After the server stopped, only the SpatialAnalyzer application remained |

## Captured run with both versions attested

The same packaged server was started with a matching attestation for the
activated SDK (`sdk-file-version`) and for the connected SA (a placeholder
reference), both naming `2024.1.0508.5`. This run came first of the two
captured runs.

| Step | Observation |
| --- | --- |
| Server start (03:29:00) | Listening after 2,413 ms |
| `GetServerInfo` before the SDK started | Worker `STOPPED`; both identity claims `UNAVAILABLE` with no version |
| `StartSpatialAnalyzerSdk` (03:29:03) | OK in 1,153 ms; SDK generation `1` |
| Server log while the worker started | Both claims `OperatorAttestation`, `ExactMatch` |
| Server log once the worker was ready | Activated SDK `RuntimeVerification`, `ExactMatch`; connected SA still `OperatorAttestation`, `ExactMatch`. The SDK process ran from the `2024.1.0508.5` installation |
| `ConnectToSpatialAnalyzer` (03:29:04) | OK in 70 ms; `ConnectEx` status code `0` |
| Readiness probe | 28 ms between the bracketing log transitions. At `worker-execution-ready` the connected-SA claim changed to `RuntimeVerification`, `ExactMatch` |
| Lifecycle client | `external-connect`: success, `ready_for_mp` true, connected-SA source `RUNTIME_VERIFICATION` |
| `GetServerInfo` after Connect | Worker `READY`, `CONNECTED`, `readyForMp` true, execution readiness `EXECUTION_READY`. Connected SA version `2024.1.0508.5`, state `VERIFIED_MATCH`. Both identity claims `2024.1.0508.5`, `RUNTIME_VERIFICATION`, `EXACT_MATCH` |
| SDK state | `READY`, generation `1`, diagnostic `worker-execution-ready` |
| Smoke client `ready` | The smoke client reported success. The server log recorded the same six completed operations, each with MP code `2` and outputs retrieved. Returned values were omitted |
| `GetServerInfo` after the operations | Identical to the reply after Connect |
| `StopSpatialAnalyzerSdk` (03:29:07) | OK in 32 ms, graceful worker exit |
| `GetServerInfo` after Stop | Worker `STOPPED`. Connected SA version `2024.1.0508.5`, state `OPERATOR_ATTESTED_MATCH`. Both identity claims `OPERATOR_ATTESTATION`, `EXACT_MATCH` |
| Server standard error | Empty |
| Afterwards | The listing after Stop showed no worker or SDK process. After the server stopped, only the SpatialAnalyzer application remained |

## Control Center flow

The operator asked the maintainer to open the packaged Control Center, leave
**Connection setup** unchanged, select **Start server**, **Start SDK**, and
**Connect**, and report the headline. The maintainer confirmed the initial
field contents and dialog visibility in later replies.

| Item | Observation |
| --- | --- |
| Headline | The maintainer reported that the flow worked as expected and that Control Center showed **Ready for commands** |
| Server log | While the worker started (11:55:34), both claims were `Unavailable`: the server Control Center started had no attestation configured. Once the worker was ready (11:55:35) the activated SDK was `RuntimeVerification`, `ExactMatch`. Connect began at 11:55:38 with `ConnectEx` status code `0`, the probe took at most 25 ms, and at `worker-execution-ready` both claims were `RuntimeVerification`, `ExactMatch`. The log shows the packaged `standard` profile with 778 admitted operations |
| `GetServerInfo`, read by the operator at 11:59 while connected | `briosaVersion` `0.1.0-ci` at the source revision above. Worker `READY`, `CONNECTED`, `readyForMp` true, execution readiness `EXECUTION_READY`. Connected SA version `2024.1.0508.5`, state `VERIFIED_MATCH`. Both identity claims `2024.1.0508.5`, `RUNTIME_VERIFICATION`, `EXACT_MATCH` |
| SDK state | `READY`, generation `1`, diagnostic `worker-execution-ready` |
| Saved Connection setup | None. The maintainer confirmed that both **Connection setup** groups were empty when Control Center opened. Control Center keeps saved evidence in one file per package directory. No such file existed for this package directory before the flow, while connected, or after the server stopped |
| Dialog | The maintainer confirmed that no dialog appeared in the SpatialAnalyzer window during **Start SDK** or **Connect** |
| MP operations | None requested. The server log records no operation between readiness and Stop, so the readiness probe was the only MP step this server sent |
| Stop | The maintainer reported selecting **Stop server** and exiting the tray application. The server log shows a graceful worker exit at 22:08:48, after about ten hours connected. The listing at 22:09 showed only the SpatialAnalyzer application: no Control Center, server, worker, or SDK process and no listener |

## Determination

- **Zero-attestation readiness: pass.** With no identity setting, the packaged
  2024 server read both versions at runtime, reported `VERIFIED_MATCH` and
  `ready_for_mp` true, and ran read-only MP operations. Scripted run 1 passed
  with no connected-SA attestation.
- **Runtime precedence over attestation: pass.** In the captured run and in
  scripted run 2, both claims were operator-attested at worker start. The
  activated-SDK source changed when the worker became ready, and the
  connected-SA source changed when the probe finished. The captured run's
  discovery reply after Connect reported both as `RUNTIME_VERIFICATION`.
  Scripted run 2 showed both runtime matches in its server log.
- **Control Center zero-setup readiness: pass.** The packaged Control Center
  reached **Ready for commands** with nothing saved in **Connection setup**.
  The server it started had no attestation configured and reported both
  claims as runtime-verified.

## Limits

- One station, one installation, one matching pair. The license edition and
  locale were not recorded.
- The package was built on the workstation from `main` and is unsigned. It is
  not the published Server `0.12.0` package, and this is not protected
  licensed validation.
- Another checkout ran 2026 portable tests on the workstation. The listing
  immediately after scripted run 2 showed its command-line client. The
  sequence then declined to start the both-attested capture because that
  client was present. Both captured runs subsequently passed their preflight
  and ran in a separate invocation. Process listings were snapshots, with
  none taken during either scripted run. Concurrent load was not measured.
  The licensed server's own log identifies its readiness transitions and six
  successful operations in each scripted run.
- For the scripted runs, the transcripts record the commands, times and pass
  lines. The process listings record what remained afterwards. The retained
  server logs record identity transitions and MP outcomes. The harness did not
  save individual client reports. Scripted run 1 attested the activated SDK,
  so only the captured run and the Control Center flow ran with no attestation
  at all.
- Every probe in this session returned a recognized version. The fallback
  for unrecognized text has portable test coverage only.
- No mismatch was provoked on this target. The 2024 server was not run against
  an application of another release.
- The connected process listing contained no executable paths for the
  Control Center processes and did not record their command lines. The
  server's discovery reply identified the build. The maintainer reported
  **Ready for commands** while connected. In later replies, they confirmed
  that both **Connection setup** groups were empty when Control Center opened
  and that no dialog appeared during **Start SDK** or **Connect**. The
  package-specific file checks establish that no setup was saved.
- Dialogs were not asked about for the scripted and captured runs.
- The raw probe text is discarded inside the worker by design, so only the
  recognized release is recorded.
- With attestation configured, `GetServerInfo` reported both claims
  `UNAVAILABLE` before the first SDK start and `OPERATOR_ATTESTATION` after
  Stop. The server's initial snapshot carries no evaluated identity. The Stop
  transition evaluates the configured attestation after the runtime evidence
  is cleared. Neither stopped state admits MP work.
- These are observations of one SpatialAnalyzer release, not a vendor
  guarantee. The readiness probe stays **Provisional** until the vendor
  confirms the format and its meaning.
