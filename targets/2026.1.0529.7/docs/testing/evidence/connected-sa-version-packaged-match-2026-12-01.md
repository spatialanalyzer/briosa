# Connected SA version on a matching station, packaged build — 2026-12-01

This record answers licensed Gate G3 of
[#476](https://github.com/spatialanalyzer/briosa/issues/476), tracked in
[#482](https://github.com/spatialanalyzer/briosa/issues/482): does a packaged
build become ready for MP work against a matching SpatialAnalyzer
`2026.1.0529.7` with no operator attestation, and does runtime evidence still
take precedence when a matching attestation is configured?

**Result: yes to both.** With no attestation configured, the packaged server
verified the activated SDK and the connected application as `2026.1.0529.7` at
runtime, reported `ready_for_mp` true, and completed six read-only MP
operations. With matching attestation configured for both versions, the
server reported `RUNTIME_VERIFICATION` for both once the readiness probe had
finished. The packaged Control Center reached **Ready for commands** with no
saved **Connection setup**.

The record is value-free except for the release number. No job data, returned
value, path, host name, process id, license detail, or identity reference is
retained.

## Authorization and session

The maintainer authorized Gate G3 for #482 on 2026-12-01 and reported one
SpatialAnalyzer `2026.1.0529.7` window open and no Briosa service running. The
check did not start, stop, or otherwise control SpatialAnalyzer, did not change
any COM registration, and ran one server, one worker, and one SDK client at a
time.

| Item | Value |
| --- | --- |
| Package | `briosa-0.1.0-ci-sa-2026.1.0529.7-win-x64.zip`, built on the workstation with `eng/New-WindowsPackage.ps1` from `main` at `b8f736c69a62fed10378161c1cc4cf79719535f8`, which includes #479, #480 and #481. SHA-256 `AAFB8B722BF66B68836ED621C8F477339203FA074729DBEF8690E7C6F36CD00E`. It is an unsigned build with the `0.1.0-ci` version, not a release package |
| Build identity at runtime | Every saved `GetServerInfo` reply reported `briosaVersion` `0.1.0-ci` and that source revision |
| Station | One SpatialAnalyzer `2026.1.0529.7` application was running before the session and remained running afterwards. The process listing before the first run showed no Briosa server, worker, or SDK process and no listener on the loopback port |
| Registered SDK | The operator reports that the SDK application class pointed at the `2026.1.0529.7` installation before the first run. This read was not saved |
| Inherited settings | The operator reports finding no Briosa or ASP.NET Core environment variable at user or machine scope. This read was not saved. The captured runs removed the one such variable in the operator's shell (`Briosa__Desktop__Mode`) before starting the server |
| Server settings | Default loopback endpoint, `Briosa:Desktop:Mode=Disabled` for the scripted and captured runs, and the packaged `standard` admission profile (797 admitted operations in every server log) |
| Server logs | The packaged server kept its own structured log for each of the five server instances. The captured runs also saved the server's console output. Copies are kept with the session notes, outside the repository |
| Process observations | Read-only listings before the first scripted run and after each one, and for each captured run before the server started, after Connect, about two seconds after Stop, and after the server stopped. They are kept with the session notes |

Times below are UTC on 2026-12-01 unless a date is given.

## Scripted runs

`eng/Test-LicensedSpatialAnalyzer.ps1` ran twice against the package with
`-NoBuild`. It extracts the package, runs the packaged offline diagnostics,
starts the packaged server, and drives it with the lifecycle client
(`external-connect`), the smoke client (`ready`), and the lifecycle client
again (`stop-sdk`). The harness read the client reports in memory and removed its
temporary server console logs. The session transcripts preserve its pass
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

| Observation | Scripted run 1 | Scripted run 2 |
| --- | --- | --- |
| Attestation passed to the script | Activated SDK only (`sdk-file-version`) | Activated SDK (`sdk-file-version`) and a matching connected-SA pair with a placeholder reference |
| Script time and result | 23:16:43 to 23:16:57, passed | 23:17:06 to 23:17:18, passed |
| Server log while the worker started | Activated SDK `OperatorAttestation`, `ExactMatch`; connected SA `Unavailable` | Both claims `OperatorAttestation`, `ExactMatch` |
| Server log once the worker was ready | Activated SDK `RuntimeVerification`, `ExactMatch`; connected SA `Unavailable` | Activated SDK `RuntimeVerification`, `ExactMatch`; connected SA `OperatorAttestation`, `ExactMatch` |
| `ConnectToSpatialAnalyzer` | OK in 100 ms; `ConnectEx` status code `0` | OK in 65 ms; `ConnectEx` status code `0` |
| Readiness probe (bracketing log transitions) | 55 ms | 26 ms |
| Server log at `worker-execution-ready` | Both claims `RuntimeVerification`, `ExactMatch` (23:16:52) | Both claims `RuntimeVerification`, `ExactMatch` (23:17:13) |
| MP operations | The six read-only operations named below, each completed with MP code `2` and outputs retrieved | The same six, each completed with MP code `2` and outputs retrieved |
| `StopSpatialAnalyzerSdk` | OK in 28 ms | OK in 27 ms |
| Afterwards | Only the SpatialAnalyzer application in the listing; no listener | Only the SpatialAnalyzer application in the listing; no listener |

## Captured run with no attestation

The packaged server was started from the extracted package directory with no
identity setting of any kind. The capture saved the direct state replies and
the lifecycle and smoke clients' summary reports.

| Step | Observation |
| --- | --- |
| Server start (23:18:52) | Listening after 931 ms |
| `GetServerInfo` before the SDK started | Worker `STOPPED`; both identity claims `UNAVAILABLE` with no version |
| `StartSpatialAnalyzerSdk` (23:18:54) | OK in 1,051 ms; SDK generation `1` |
| Activated SDK identity | `RuntimeVerification`, `ExactMatch` in the server log once the worker was ready. The SDK process ran from the `2026.1.0529.7` installation. The connected-SA claim was still `Unavailable` |
| `ConnectToSpatialAnalyzer` (23:18:55) | OK in 65 ms; `ConnectEx` status code `0` |
| Readiness probe | 27 ms between the server log transitions that bracket it (`execution-readiness-probe-started`, then `worker-execution-ready`). The interval includes the worker exchange, so it is an upper bound on the MP step |
| Lifecycle client | `external-connect` with `--require-no-connected-sa-attestation`: success, `ready_for_mp` true, connected-SA source `RUNTIME_VERIFICATION` |
| `GetServerInfo` after Connect | Worker `READY`, `CONNECTED`, `readyForMp` true, execution readiness `EXECUTION_READY`. Connected SA version `2026.1.0529.7`, state `VERIFIED_MATCH`. Both identity claims `2026.1.0529.7`, `RUNTIME_VERIFICATION`, `EXACT_MATCH` |
| SDK state | Diagnostic `worker-execution-ready` |
| Smoke client `ready` | Success. Six read-only operations completed with MP code `2` and outputs retrieved: `get_working_directory`, `get_number_of_collections`, `get_ith_collection_name`, `get_active_collection_name`, `get_active_units`, `get_working_frame_properties`. Returned values were not logged |
| `GetServerInfo` after the operations | Unchanged from the reply after Connect |
| `StopSpatialAnalyzerSdk` (23:18:58) | OK in 27 ms, graceful worker exit |
| `GetServerInfo` after Stop | Worker `STOPPED`; both identity claims `UNAVAILABLE` |
| Server standard error | Empty |
| Afterwards | The listing after Stop showed no worker or SDK process. After the server stopped, only the SpatialAnalyzer application remained |

## Captured run with both versions attested

The same packaged server was started with a matching attestation for the
activated SDK (`sdk-file-version`) and for the connected SA (a placeholder
reference), both naming `2026.1.0529.7`. This run requested no MP operation;
the readiness probe was the only MP step sent to SpatialAnalyzer. A fault in
the operator's capture script skipped the smoke client. Scripted run 2
exercised MP operations with the same attestation.

| Step | Observation |
| --- | --- |
| Server start (23:18:06) | Listening after 2,485 ms |
| `GetServerInfo` before the SDK started | Worker `STOPPED`; both identity claims `UNAVAILABLE` with no version |
| `StartSpatialAnalyzerSdk` (23:18:09) | OK in 1,146 ms; SDK generation `1` |
| Server log while the worker started | Both claims `OperatorAttestation`, `ExactMatch` |
| Server log once the worker was ready | Activated SDK `RuntimeVerification`, `ExactMatch`; connected SA still `OperatorAttestation`, `ExactMatch` |
| `ConnectToSpatialAnalyzer` (23:18:11) | OK in 67 ms; `ConnectEx` status code `0` |
| Readiness probe | 26 ms between the bracketing log transitions. At `worker-execution-ready` the connected-SA claim changed to `RuntimeVerification`, `ExactMatch` |
| Lifecycle client | `external-connect`: success, `ready_for_mp` true, connected-SA source `RUNTIME_VERIFICATION` |
| `GetServerInfo` after Connect | Worker `READY`, `CONNECTED`, `readyForMp` true, execution readiness `EXECUTION_READY`. Connected SA version `2026.1.0529.7`, state `VERIFIED_MATCH`. Both identity claims `2026.1.0529.7`, `RUNTIME_VERIFICATION`, `EXACT_MATCH` |
| `StopSpatialAnalyzerSdk` (23:18:11) | OK in 27 ms, graceful worker exit |
| `GetServerInfo` after Stop | Worker `STOPPED`. Connected SA version `2026.1.0529.7`, state `OPERATOR_ATTESTED_MATCH`. Both identity claims `OPERATOR_ATTESTATION`, `EXACT_MATCH` |
| Server standard error | Empty |
| Afterwards | The listing after Stop showed no worker or SDK process. After the server stopped, only the SpatialAnalyzer application remained |

## Control Center flow

The maintainer opened the packaged Control Center and selected **Start
server**, **Start SDK**, then **Connect**. The operator had asked the
maintainer to leave **Connection setup** alone and report any populated group.

| Item | Observation |
| --- | --- |
| Headline | The maintainer confirmed that **Overview** read **Ready for commands** |
| Server log | While the worker started, both claims were `Unavailable`: the server Control Center started had no attestation configured. Once the worker was ready (23:23:07) the activated SDK was `RuntimeVerification`, `ExactMatch`. Connect began at 23:23:10 with `ConnectEx` status code `0`, the probe took at most 25 ms, and at `worker-execution-ready` both claims were `RuntimeVerification`, `ExactMatch` |
| `GetServerInfo`, read by the operator at 23:24:30 while connected | `briosaVersion` `0.1.0-ci` at the source revision above. Worker `READY`, `CONNECTED`, `readyForMp` true, execution readiness `EXECUTION_READY`. Connected SA version `2026.1.0529.7`, state `VERIFIED_MATCH`. Both identity claims `2026.1.0529.7`, `RUNTIME_VERIFICATION`, `EXACT_MATCH` |
| SDK state | `READY`, generation `1`, diagnostic `worker-execution-ready` |
| Saved Connection setup | None. Control Center keeps saved evidence in one file per package directory. No such file existed for this package directory before the flow, while connected, or after the server stopped |
| Dialog | The maintainer confirmed that no dialog appeared in the SpatialAnalyzer window during **Start SDK** or **Connect** |
| Stop | The maintainer selected **Stop server**. The server log shows the worker stopped at 01:43:25 on 2026-12-02. The listing at 01:45 showed no server, worker, or SDK process and no listener. The SpatialAnalyzer application and the Control Center tray process were still running |

## Determination

- **Zero-attestation readiness: pass.** With no identity setting, the packaged
  server read both versions at runtime, reported `VERIFIED_MATCH` and
  `ready_for_mp` true, and ran read-only MP operations. Scripted run 1 passed
  with no connected-SA attestation.
- **Runtime precedence over attestation: pass.** In the captured run and in
  scripted run 2, both claims were operator-attested at worker start. The
  activated-SDK source changed when the worker became ready, and the
  connected-SA source changed when the probe finished. The saved discovery
  reply after Connect reported both as `RUNTIME_VERIFICATION`.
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
- For the scripted runs, the transcripts record the commands, times and pass
  lines. The process listings record what remained afterwards. The retained
  server logs record identity transitions and MP outcomes. The harness did not
  save individual client reports. Scripted run 1 attested the activated SDK, so only the captured
  run and the Control Center flow ran with no attestation at all.
- The captured run with both versions attested skipped the smoke client and
  requested no MP operation. MP operations with both claims attested ran in
  scripted run 2.
- For the Control Center flow, the operator could not read the paths or
  command lines of the processes Control Center started. The build is
  identified by the server's own reply. The maintainer confirmed the headline
  and the absence of a dialog. No separate confirmation of the on-screen field
  contents was recorded. The package-specific file checks establish that no
  setup was saved.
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

## Later note on the 2026-11-30 mixed-release record

The [mixed-release record](connected-sa-version-mixed-release-2026-11-30.md)
gives dialog visibility in its run 2 as unknown. On 2026-12-01 the maintainer
reported seeing no dialog during that run. The earlier record is left as
written.
