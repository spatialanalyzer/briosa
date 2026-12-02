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

The maintainer authorized Gate G3 for #482 on 2026-12-01, with one
SpatialAnalyzer `2026.1.0529.7` window open and no Briosa process running. The
check did not start, stop, or otherwise control SpatialAnalyzer, did not change
any COM registration, and ran one server, one worker, and one SDK client at a
time.

| Item | Value |
| --- | --- |
| Package | `briosa-0.1.0-ci-sa-2026.1.0529.7-win-x64.zip`, built on the workstation with `eng/New-WindowsPackage.ps1` from `main` at `b8f736c69a62fed10378161c1cc4cf79719535f8`, which includes #479, #480 and #481. SHA-256 `AAFB8B722BF66B68836ED621C8F477339203FA074729DBEF8690E7C6F36CD00E`. It is an unsigned build with the `0.1.0-ci` version, not a release package |
| Build identity at runtime | Every saved `GetServerInfo` reply reported `briosaVersion` `0.1.0-ci` and that source revision |
| Station | One SpatialAnalyzer `2026.1.0529.7` application, started by the maintainer before the session and still running after it. The process listing before the first run showed no Briosa server, worker, or SDK process and no listener on the loopback port |
| Registered SDK | Read before the first run: the SDK application class pointed at the `2026.1.0529.7` installation |
| Inherited settings | No Briosa or ASP.NET Core setting existed at user or machine scope. The captured runs removed the one such variable in the operator's shell (`Briosa__Desktop__Mode`) before starting the server |
| Server settings | Default loopback endpoint, `Briosa:Desktop:Mode=Disabled` for the scripted and captured runs, and the packaged `standard` admission profile (797 admitted operations in the captured logs) |
| Process observations | Read-only listings before each run, after each captured Connect, about two seconds after each captured Stop, and after each server stop. They are kept with the session notes, outside the repository |

Times below are UTC on 2026-12-01 unless a date is given.

## Scripted runs

`eng/Test-LicensedSpatialAnalyzer.ps1` ran twice against the package with
`-NoBuild`. It extracts the package, runs the packaged offline diagnostics,
starts the packaged server, and drives it with the lifecycle client
(`external-connect`), the smoke client (`ready`), and the lifecycle client
again (`stop-sdk`). It deletes its working directory, so the client reports
and server logs of these two runs were not retained. The pass line is the
evidence.

| Run | Attestation passed to the script | Time | Result |
| --- | --- | --- | --- |
| Scripted run 1 | Activated SDK only (`sdk-file-version`). No connected-SA pair | 23:16:43 to 23:16:57 | Passed |
| Scripted run 2 | Activated SDK, plus a matching connected-SA pair with a placeholder reference | 23:17:06 to 23:17:18 | Passed |

In run 1 the script passes only when the lifecycle client confirms that no
connected-SA attestation is configured, both clients report `ready_for_mp`
true, and both report the connected-SA evidence source as
`RUNTIME_VERIFICATION`. In run 2 the script accepts either
`RUNTIME_VERIFICATION` or `OPERATOR_ATTESTATION`, so its pass does not show
which source the server reported. The captured run with both versions attested
answers that.

After each scripted run the process listing showed only the SpatialAnalyzer
application and no listener.

## Captured run with no attestation

The packaged server was started from the extracted package directory with no
identity setting of any kind, and every reply was saved.

| Step | Observation |
| --- | --- |
| Server start (23:18:52) | Listening after 931 ms |
| `GetServerInfo` before the SDK started | Worker `STOPPED`; both identity claims `UNAVAILABLE` with no version |
| `StartSpatialAnalyzerSdk` (23:18:54) | OK in 1,051 ms; SDK generation `1` |
| Activated SDK identity | `2026.1.0529.7`, `RUNTIME_VERIFICATION`, `EXACT_MATCH`. The SDK process ran from the `2026.1.0529.7` installation. The connected-SA claim was still `UNAVAILABLE` |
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

The maintainer opened the packaged `Briosa.ControlCenter.exe --show` from the
extracted package, left **Connection setup** alone, and selected **Start
server**, **Start SDK**, then **Connect** in **Overview**.

| Item | Observation |
| --- | --- |
| Headline | The maintainer reports that **Overview** read **Ready for commands** |
| `GetServerInfo`, read by the operator at 23:24:30 while connected | `briosaVersion` `0.1.0-ci` at the source revision above. Worker `READY`, `CONNECTED`, `readyForMp` true, execution readiness `EXECUTION_READY`. Connected SA version `2026.1.0529.7`, state `VERIFIED_MATCH`. Both identity claims `2026.1.0529.7`, `RUNTIME_VERIFICATION`, `EXACT_MATCH` |
| SDK state | `READY`, generation `1`, diagnostic `worker-execution-ready` |
| Saved Connection setup | None. Control Center keeps saved evidence in one file per package directory. No such file existed for this package directory before the flow, while connected, or after the server stopped |
| Dialog | The maintainer reports that no dialog appeared in the SpatialAnalyzer window during **Start SDK** or **Connect** |
| Stop | The maintainer selected **Stop server**. The server's exit record is dated 2026-12-02 01:43. The listing at 01:45 showed no server, worker, or SDK process and no listener. The SpatialAnalyzer application and the Control Center tray process were still running |

## Determination

- **Zero-attestation readiness: pass.** With no identity setting, the packaged
  server read both versions at runtime, reported `VERIFIED_MATCH` and
  `ready_for_mp` true, and ran read-only MP operations. Scripted run 1 passed
  under the same condition for the connected-SA claim.
- **Runtime precedence over attestation: pass.** With matching attestation
  configured for both claims, each claim was reported as operator-attested
  until its runtime evidence arrived: the activated SDK when the worker became
  ready, the connected SA when the probe finished. From then until Stop,
  discovery reported `RUNTIME_VERIFICATION` for both.
- **Control Center zero-setup readiness: pass.** The packaged Control Center
  reached **Ready for commands** with nothing saved in **Connection setup**,
  and the server it started reported both claims as runtime-verified.

## Limits

- One station, one installation, one matching pair. The license edition and
  locale were not recorded.
- The package was built on the workstation from `main` and is unsigned. It is
  not the published Server `0.12.0` package, and this is not protected
  licensed validation.
- The two scripted runs left no client reports or server logs. Their pass
  lines stand alone.
- The captured run with both versions attested requested no MP operation. MP
  operations with attestation configured ran only in scripted run 2.
- For the Control Center flow, the operator could not read the paths or
  command lines of the processes Control Center started. The build is
  identified by the server's own reply. The headline, the untouched
  **Connection setup**, and the absence of a dialog are the maintainer's
  report. Whether the **Connection setup** fields were empty on screen was not
  reported separately; the absence of a saved file is the recorded basis.
- Dialogs were not asked about for the scripted and captured runs.
- The raw probe text is discarded inside the worker by design, so only the
  recognized release is recorded.
- With attestation configured, `GetServerInfo` reported both claims
  `UNAVAILABLE` before the first SDK start and `OPERATOR_ATTESTATION` after
  Stop. The two stopped states differ. Whether that is intended was not
  examined here.
- These are observations of one SpatialAnalyzer release, not a vendor
  guarantee. The readiness probe stays **Provisional** until the vendor
  confirms the format and its meaning.

## Later note on the 2026-11-30 mixed-release record

The [mixed-release record](connected-sa-version-mixed-release-2026-11-30.md)
gives dialog visibility in its run 2 as unknown. On 2026-12-01 the maintainer
reported seeing no dialog during that run. The earlier record is left as
written.
