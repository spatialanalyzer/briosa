# Packaged CLI lifecycle check on licensed SpatialAnalyzer — 2026-12-04

This record documents the licensed CLI and MCP lifecycle check of
[#497](https://github.com/spatialanalyzer/briosa/issues/497) on SpatialAnalyzer
`2026.1.0529.7`, following the
[licensed CLI lifecycle procedure](../licensed-cli-lifecycle.md).

**Result: both runs passed.** Run A exercised `lifecycle status`, Start,
Connect, one read-only MP operation
(`analysis_operations.get_number_of_collections`), and Stop against an already
running external SpatialAnalyzer `2026.1.0529.7` instance over the CLI and then
over a local stdio MCP session. The CLI phase had nine steps and the MCP phase
eleven; all 83 checks passed across Run A, 40 on the CLI and 43 on MCP. Run B
exercised `lifecycle status`, Launch (minimized), Start, Connect, Stop, and
Close over the CLI starting with no SpatialAnalyzer running (`8` steps, `37` of
`37` recorded checks passed). In both runs the server verified both the
activated SDK and the connected SpatialAnalyzer as `2026.1.0529.7` at runtime
with no operator attestation configured.

Both runs' raw JSON records and progress logs are committed unchanged beside
this summary:

- Run A record: [`briosa-cli-lifecycle-licensed-5cced98f98054a4290b3ff5cdf645828.json`](briosa-cli-lifecycle-licensed-5cced98f98054a4290b3ff5cdf645828.json)
- Run A progress log: [`briosa-cli-lifecycle-licensed-5cced98f98054a4290b3ff5cdf645828.progress.jsonl`](briosa-cli-lifecycle-licensed-5cced98f98054a4290b3ff5cdf645828.progress.jsonl)
- Run B record: [`briosa-cli-lifecycle-licensed-5fe2cfaa4a424165ad795a7ab428c84d.json`](briosa-cli-lifecycle-licensed-5fe2cfaa4a424165ad795a7ab428c84d.json)
- Run B progress log: [`briosa-cli-lifecycle-licensed-5fe2cfaa4a424165ad795a7ab428c84d.progress.jsonl`](briosa-cli-lifecycle-licensed-5fe2cfaa4a424165ad795a7ab428c84d.progress.jsonl)

The records omit MP values, file paths, job names, endpoints, and raw server
text. No user name, machine name, license detail, or station folder path is
recorded.

## Authorization, build, and session

Both runs took place on 2026-12-04 on one licensed SpatialAnalyzer
`2026.1.0529.7` installation on the maintainer's Windows x64 desktop.

- **Recorded in the evidence files:** Each run's first step is a read-only
  `lifecycle status`. Run A began with an external SpatialAnalyzer already
  running and the SDK stopped; Run B began with no SpatialAnalyzer running and
  the SDK stopped. Each phase recorded all four `operator_confirmations` flags
  as `true`: `package_serves_port`,
  `connected_spatial_analyzer_attestation_omitted`, `no_other_sdk_client`, and
  `exclusive_station`.
- **Operator account, not recorded in the evidence files:** Before Run A, the
  maintainer opened SpatialAnalyzer `2026.1.0529.7` and stopped the SDK,
  started the Run A script at an interactive console, and typed `CONFIRM` at
  the midpoint. For Run B, the maintainer authorized the run and confirmed the
  station preconditions, and the script was started non-interactively by the
  orchestrating agent on that authorization, as the procedure's Run B command
  allows. Before each run, the orchestrating agent made one read-only
  `lifecycle status` read to check the starting state. Other Briosa work on the
  machine was asked to start no server, worker, or SDK client during the runs
  and reported that it had not.

| Item | Value |
| --- | --- |
| Package | Signed Briosa `0.12.0` Windows x64 package for SpatialAnalyzer `2026.1.0529.7`, the same build as the published `v0.12.0` release asset; server and CLI from the same extracted package |
| Server and package identity (`server`, `package`) | `briosa_version` `0.12.0`, `spatial_analyzer_target` `2026.1.0529.7`, `source_revision` `4e443becb0a5db2d510d198d5b6a902e76a6699a`, `interop_fingerprint` `sha256:E2CDB8A2AA53B55CC96C94D91D537CA1C1F25A39402CF91ABF11B053464B9F42` |
| Package file fingerprints (`package_files`) | `Briosa.Cli.exe` `7F5E317D0508AD49900B6D2C41FB3C866B78E36C2BBBF2E6832161FFEFC41DC8`; `Briosa.Server.exe` `453F2BB39E5749159A8F39F33E7DE1E158CAD3B9175C761F356D339D6773D6EE`; `manifest.json` `68C342698BB26B0F5236BCC866C71A64981346BC3B679CC7B19B152263A97797`; `files.sha256` `8EE1CB3E54713F1FFF7579768BAE9A7603F54DA8B7DB37EE590AB7ED933B0A10` |
| Check script (`script_commit`, `script_sha256`) | `eng/Test-LicensedCliLifecycle.ps1` checked out at `4e443becb0a5db2d510d198d5b6a902e76a6699a`: `Test-LicensedCliLifecycle.ps1` `4567CDB6A18AAE53A76CB27D1EA0F46DA414FC414D24668FA792053F4D7A87D4`; `Invoke-CliLifecycle.ps1` `45982F67C29595385907987A224C1C92C8A21673600FF87A2F9E4B2D6EBFCF1E`; `Invoke-CliSmoke.ps1` `E5C0A8053C90B2FEAEA710C25015E54F3D443EFF772886BDFC524E205BD21DCF` |

### Recorded operator confirmations

Each phase recorded all four station-precondition flags in
`operator_confirmations`:

| Run | Phase (`surface`) | `package_serves_port` | `connected_spatial_analyzer_attestation_omitted` | `no_other_sdk_client` | `exclusive_station` |
| --- | --- | --- | --- | --- | --- |
| A | `CLI` | `true` | `true` | `true` | `true` |
| A | `MCP` | `true` | `true` | `true` | `true` |
| B | `CLI` | `true` | `true` | `true` | `true` |

## Run A: external SpatialAnalyzer, CLI then MCP (`--allow sdk-lifecycle`)

In the tables below, whole-command duration is `calls[].duration_ms` (in
milliseconds): CLI commands include process exit; MCP requests include receipt
of the response; the MCP process-launch row measures start-up, and the
`notifications/initialized` row measures sending and flushing the notification.
Changing gRPC request duration is
`calls[].grpc_requests[].elapsed_milliseconds` (in milliseconds, measured by the
CLI's monotonic clock) for the entry matching `calls[].transport.method` on steps
that sent a changing lifecycle RPC (`calls[].request` non-null). All durations
are reported in milliseconds (`ms`), and `duration_to_abandonment` was `false`
for every step.

| Step | Surface | Command or tool | Outcome | CLI exit code | Whole command (ms) | Changing gRPC request (ms) |
| ---: | --- | --- | --- | ---: | ---: | ---: |
| 1 | CLI | `lifecycle status` | `succeeded` | `0` | 427 | — |
| 2 | CLI | `ops describe` (`analysis_operations.get_number_of_collections`) | `succeeded` | `0` | 1187 | — |
| 3 | CLI | `lifecycle start-spatial-analyzer-sdk` | `succeeded` | `0` | 1861 | 1474.573 |
| 4 | CLI | `lifecycle connect-to-spatial-analyzer` (`expected_sdk_generation`: `1`) | `succeeded` | `0` | 487 | 76.3875 |
| 5 | CLI | `lifecycle status` | `succeeded` | `0` | 391 | — |
| 6 | CLI | `call` (`analysis_operations.get_number_of_collections`) | `succeeded` | `0` | 1236 | — |
| 7 | CLI | `lifecycle stop-spatial-analyzer-sdk` (`expected_sdk_generation`: `1`) | `succeeded` | `0` | 420 | 32.7318 |
| 8 | CLI | `lifecycle status` | `succeeded` | `0` | 394 | — |
| 9 | CLI | `lifecycle status` (after midpoint `CONFIRM`) | `succeeded` | `0` | 384 | — |
| 10 | MCP | `mcp` (stdio server start) | `launched` | — | 9 | — |
| 11 | MCP | `initialize` | `succeeded` | — | 218 | — |
| 12 | MCP | `notifications/initialized` | `sent` | — | 0 | — |
| 13 | MCP | `briosa_lifecycle_status` | `succeeded` | — | 330 | — |
| 14 | MCP | `briosa_describe_operation` (`analysis_operations.get_number_of_collections`) | `succeeded` | — | 833 | — |
| 15 | MCP | `briosa_start_spatial_analyzer_sdk` | `succeeded` | — | 658 | 637.6931 |
| 16 | MCP | `briosa_connect_to_spatial_analyzer` (`expected_sdk_generation`: `2`) | `succeeded` | — | 90 | 55.6917 |
| 17 | MCP | `briosa_lifecycle_status` | `succeeded` | — | 21 | — |
| 18 | MCP | `briosa_query` (`analysis_operations.get_number_of_collections`) | `succeeded` | — | 379 | — |
| 19 | MCP | `briosa_stop_spatial_analyzer_sdk` (`expected_sdk_generation`: `2`) | `succeeded` | — | 36 | 21.5667 |
| 20 | MCP | `briosa_lifecycle_status` | `succeeded` | — | 17 | — |

### Run A observed states

- **Preflight (step 1):** SDK state was `SPATIAL_ANALYZER_SDK_STATE_STOPPED`
  (`state_revision` `"1"`, `SPATIAL_ANALYZER_CONNECTION_STATE_DISCONNECTED`,
  `ready_for_mp` `false`, `sdk_generation` `null`). The external application was
  `SPATIAL_ANALYZER_APPLICATION_STATE_RUNNING` with ownership
  `SPATIAL_ANALYZER_OWNERSHIP_EXTERNAL`, `application_generation` `1`, and
  `state_revision` `"2"`. Both `activated_sdk_identity` and
  `connected_spatial_analyzer_identity` reported
  `RUNTIME_IDENTITY_EVIDENCE_SOURCE_UNAVAILABLE` and
  `RUNTIME_IDENTITY_MATCH_STATE_UNAVAILABLE`. Step 2 (`ops describe`) confirmed
  `analysis_operations.get_number_of_collections` was admitted.
- **Start SDK (steps 3 and 15):** CLI Start brought the SDK to
  `SPATIAL_ANALYZER_SDK_STATE_RUNNING`, `sdk_generation` `1`, `state_revision`
  `"4"`, `DISCONNECTED`, `ready_for_mp` `false`; MCP Start brought it to
  `RUNNING`, `sdk_generation` `2`, `state_revision` `"12"`, `DISCONNECTED`,
  `ready_for_mp` `false`. In both phases `activated_sdk_identity` reported
  `2026.1.0529.7` with `RUNTIME_IDENTITY_EVIDENCE_SOURCE_RUNTIME_VERIFICATION`
  and `RUNTIME_IDENTITY_MATCH_STATE_EXACT_MATCH`, while
  `connected_spatial_analyzer_identity` remained `UNAVAILABLE`.
- **Readiness and association after Connect (steps 4–5 and 16–17):** Connect
  reached `SPATIAL_ANALYZER_SDK_STATE_READY`,
  `SPATIAL_ANALYZER_CONNECTION_STATE_CONNECTED`, and `ready_for_mp` `true` for
  `sdk_generation` `1` (`state_revision` `"7"`) over CLI and `sdk_generation` `2`
  (`state_revision` `"15"`) over MCP. In both phases `sdk_state.application_generation`
  was `1`, matching the external application's `application_generation` `1`
  (`SPATIAL_ANALYZER_OWNERSHIP_EXTERNAL`, `state_revision` `"2"`). Both
  `activated_sdk_identity` and `connected_spatial_analyzer_identity` reported
  `2026.1.0529.7` with `RUNTIME_IDENTITY_EVIDENCE_SOURCE_RUNTIME_VERIFICATION`
  and `RUNTIME_IDENTITY_MATCH_STATE_EXACT_MATCH`. The follow-up status reads
  before each query (steps 5 and 17) confirmed the same ready state and
  association.
- **Read-only query on both surfaces (steps 6 and 18):**
  `analysis_operations.get_number_of_collections`
  (`/briosa.AnalysisOperations/GetNumberOfCollections`) returned gRPC `OK`,
  `outcome` `succeeded`, `mp_code` `2`, and `disposition` `completed` on both
  CLI (`exit_code` `0`, `1236 ms`) and MCP (`379 ms`).
- **Stopped SDK and unchanged application at the end (steps 7–9 and 19–20):**
  Stop SDK returned `SPATIAL_ANALYZER_SDK_STATE_STOPPED`, `DISCONNECTED`,
  `ready_for_mp` `false`, `sdk_generation` `null`, `application_generation`
  `null`, and `UNAVAILABLE` for both identity claims (`state_revision` `"9"`
  after CLI Stop, `"17"` after MCP Stop). The status reads after CLI Stop
  (step 8), after midpoint `CONFIRM` (step 9), at MCP preflight (step 13), and
  after MCP Stop (step 20) all confirmed the stopped SDK and the unchanged
  external application (`RUNNING`, `EXTERNAL`, `application_generation` `1`,
  `state_revision` `"2"`).
- **Completion and cleanup:** All `83` checks passed (`passed` `true`,
  `failed_check` `null`, `failed_step` `null`, `handoff` `null`,
  `secondary_cleanup_diagnostic_codes` empty), and the MCP process exited with
  `mcp_process_exit_code` `0` after stdin closed.

## Run B: server-launched SpatialAnalyzer over CLI (`--allow sdk-lifecycle` and `--allow application-lifecycle`)

Units and JSON sources match Run A (`calls[].duration_ms` for whole command;
`calls[].grpc_requests[].elapsed_milliseconds` for the changing RPC matching
`calls[].transport.method`). `duration_to_abandonment` was `false` for every
step.

| Step | Surface | Command or tool | Outcome | CLI exit code | Whole command (ms) | Changing gRPC request (ms) |
| ---: | --- | --- | --- | ---: | ---: | ---: |
| 1 | CLI | `lifecycle status` | `succeeded` | `0` | 451 | — |
| 2 | CLI | `lifecycle launch-spatial-analyzer` (minimized) | `succeeded` | `0` | 7004 | 6596.2424 |
| 3 | CLI | `lifecycle start-spatial-analyzer-sdk` | `succeeded` | `0` | 1561 | 1121.2295 |
| 4 | CLI | `lifecycle connect-to-spatial-analyzer` (`expected_sdk_generation`: `1`) | `succeeded` | `0` | 492 | 80.8316 |
| 5 | CLI | `lifecycle stop-spatial-analyzer-sdk` (`expected_sdk_generation`: `1`) | `succeeded` | `0` | 442 | 37.3869 |
| 6 | CLI | `lifecycle status` | `succeeded` | `0` | 395 | — |
| 7 | CLI | `lifecycle close-owned-spatial-analyzer` (`expected_application_generation`: `1`) | `succeeded` | `0` | 683 | 288.7182 |
| 8 | CLI | `lifecycle status` | `succeeded` | `0` | 417 | — |

### Run B observed states

- **Preflight (step 1):** SDK was `SPATIAL_ANALYZER_SDK_STATE_STOPPED`
  (`state_revision` `"1"`, `DISCONNECTED`, `ready_for_mp` `false`). Application
  state was `SPATIAL_ANALYZER_APPLICATION_STATE_NOT_RUNNING` with ownership
  `SPATIAL_ANALYZER_OWNERSHIP_NONE`, `application_generation` `null`, and
  `state_revision` `"1"`. Both identity claims were `UNAVAILABLE`.
- **Launched generation and ownership (step 2):**
  `lifecycle launch-spatial-analyzer` reported
  `SPATIAL_ANALYZER_APPLICATION_STATE_RUNNING`, ownership
  `SPATIAL_ANALYZER_OWNERSHIP_SERVER_LAUNCHED`, `application_generation` `1`,
  and `state_revision` `"4"`. Both identity claims remained `UNAVAILABLE` and
  `ready_for_mp` remained `false`.
- **Start SDK and readiness after Connect (steps 3–4):** Start SDK brought the
  SDK to `SPATIAL_ANALYZER_SDK_STATE_RUNNING`, `sdk_generation` `1`,
  `state_revision` `"4"`, `DISCONNECTED`, with `activated_sdk_identity`
  `2026.1.0529.7` (`RUNTIME_VERIFICATION`, `EXACT_MATCH`) and
  `connected_spatial_analyzer_identity` `UNAVAILABLE`. Connect
  (`expected_sdk_generation` `1`) reached `SPATIAL_ANALYZER_SDK_STATE_READY`,
  `sdk_generation` `1`, `state_revision` `"7"`, `application_generation` `1`,
  `CONNECTED`, and `ready_for_mp` `true`. Both `activated_sdk_identity` and
  `connected_spatial_analyzer_identity` reported `2026.1.0529.7` with
  `RUNTIME_IDENTITY_EVIDENCE_SOURCE_RUNTIME_VERIFICATION` and
  `RUNTIME_IDENTITY_MATCH_STATE_EXACT_MATCH`, while the application remained
  `RUNNING`, `SERVER_LAUNCHED`, `application_generation` `1`, `state_revision`
  `"4"`.
- **Stopped SDK before Close (steps 5–6):** Stop SDK
  (`expected_sdk_generation` `1`) brought the SDK to
  `SPATIAL_ANALYZER_SDK_STATE_STOPPED`, `state_revision` `"9"`, `DISCONNECTED`,
  `ready_for_mp` `false`, `sdk_generation` `null`, `application_generation`
  `null`, and `UNAVAILABLE` identities. The pre-Close status read (step 6)
  confirmed the SDK remained `STOPPED` (`state_revision` `"9"`) and the server
  still owned `application_generation` `1` (`RUNNING`, `SERVER_LAUNCHED`,
  `state_revision` `"4"`).
- **Absent application at the end (steps 7–8):**
  `lifecycle close-owned-spatial-analyzer` (`expected_application_generation`
  `1`) returned `SPATIAL_ANALYZER_APPLICATION_STATE_NOT_RUNNING`,
  `SPATIAL_ANALYZER_OWNERSHIP_NONE`, `application_generation` `null`, and
  `state_revision` `"6"`. The final `lifecycle status` read (step 8) confirmed
  SDK `STOPPED` (`state_revision` `"9"`) and application `NOT_RUNNING`
  (`OWNERSHIP_NONE`, `application_generation` `null`, `state_revision` `"6"`).
- **Completion and cleanup:** All `37` checks passed (`passed` `true`,
  `failed_check` `null`, `failed_step` `null`, `handoff` `null`,
  `secondary_cleanup_diagnostic_codes` empty).

## What these runs do not establish

These are observations from one desktop station on one SpatialAnalyzer release,
not vendor guarantees and not protected-runner validation. They establish
nothing for SpatialAnalyzer `2024.1.0508.5`, and they do not replace the
licensed gates tracked in
[#482](https://github.com/spatialanalyzer/briosa/issues/482).

- **Sample size and environment:** one station, one licensed SpatialAnalyzer
  `2026.1.0529.7` installation, one run of Run A and one run of Run B. License
  edition and locale were not recorded.
- **No failure outcomes observed:** every CLI command and MCP tool call recorded
  `outcome` `succeeded` (with exit code `0` on the CLI; MCP session startup
  entries recorded `launched` and `sent`). Lifecycle exit codes `13` to `16`
  (`lifecycle_refused`, `lifecycle_failed`, `lifecycle_continuing`,
  `lifecycle_outcome_unknown`) and read-only handoff after failure were not
  observed on a licensed station.
- **Commands and surfaces not run:** Reconnect
  (`lifecycle reconnect-to-spatial-analyzer` /
  `briosa_reconnect_to_spatial_analyzer`) and Recover
  (`lifecycle recover-spatial-analyzer-sdk` /
  `briosa_recover_spatial_analyzer_sdk`) were not run; Launch and Close were not
  run over MCP (`briosa_launch_spatial_analyzer`,
  `briosa_close_owned_spatial_analyzer`).
- **Recorded at-risk gaps (validated against fakes only):**
  - Recover after an induced worker fault;
  - Reconnect after a failed Connect;
  - Close while SpatialAnalyzer shows a save prompt;
  - Stop while another client's call is in flight;
  - recovery after a dialog held a call;
  - the loss of the SDK process;
  - SpatialAnalyzer closed while connected;
  - a competing SDK client;
  - a second SpatialAnalyzer beside one the server launched;
  - Launch and Close over MCP;
  - a server restart between a read and a change;
  - servers older than the one the runs used (Server `0.12.0`).
