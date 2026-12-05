# Packaged CLI lifecycle check on licensed SpatialAnalyzer

Both licensed runs await separate authorization and have not been run. Neither run has been made on SpatialAnalyzer `2024.1.0508.5`, and no licensed result from another SpatialAnalyzer release is recorded for this target. Each run needs the maintainer's separate authorization. The intended station is Windows x64 with PowerShell 7 and licensed SpatialAnalyzer `2024.1.0508.5`. Use a reviewed Windows package for this target at version 0.13.0 or later by semantic-version precedence, the first that ships `Briosa.Cli.exe`, with the connected-version probe from #483 and the CLI's lifecycle timing reports. Before a release tag exists, build the reviewed commit from the target directory with `./eng/New-WindowsPackage.ps1 -Version 0.13.0` and authorize the run for that artifact and source revision. See the [repository build requirements](../../../../README.md#build-a-target). Use the same package for the running server and the CLI. The CLI guide lists the earlier releases that support lifecycle commands. [Server versions](../operations/briosa-cli.md#server-versions)

## Before either run

Obtain separate maintainer authorization for each run and use the shared desktop for only one licensed run at a time.

Review the launch configuration and package provenance. Start the packaged server in manual SDK startup mode and use the loopback HTTP address with its explicit port. Verify that the SDK is stopped. For run B, verify the server's launch configuration selects the exact licensed SpatialAnalyzer installation and can open it without a job or instrument. For run A, use an idle job and a policy that allows Get Number of Collections. See the [Windows package guide](../operations/windows-package.md).

`-ConfirmStationPreconditions` attests all four of the following for this run.

- The reviewed package serves the supplied port with its real worker.
- Effective launch settings contain no connected-SpatialAnalyzer version attestation. Check both the version and evidence reference, including inherited settings and overrides.
- No other SDK client is attached.
- No one else is using the station. Keep the server, settings, and desk exclusive for the entire run.

Use Git on PATH and provide the full reviewed `-ScriptCommit`. The check compares HEAD and the working script bytes as Git sees them. Keep the evidence directory outside the repository. Use a fresh local evidence destination for each run.

After Start, the script requires an exact activated-SDK version match before sending Connect. If the claim is unavailable or reports a mismatch, the operator takes over. The SDK can remain running and disconnected, and in run B the application can remain open.

## Run A

Open exactly one SpatialAnalyzer instance and verify it owns the SDK communication ports. Leave it open for both parts. The check records the external application generation at preflight and confirms admission for Get Number of Collections. It starts the SDK, connects, verifies execution readiness, runtime version evidence, and the SDK's association with that application generation. It checks those conditions again before calling Get Number of Collections once. It stops the SDK and reads back the stopped state and same application generation. It does this through the CLI first and then through one local stdio MCP session with the SDK grant.

Run from the target directory. Set the three variables to the reviewed package directory, its loopback server address, and the authorized evidence destination.

```powershell
pwsh -NoProfile -File ./eng/Test-LicensedCliLifecycle.ps1 `
    -Run A -PackageDirectory $packageDirectory -ServerAddress $serverAddress `
    -EvidenceDirectory $evidenceDirectory -ScriptCommit '<reviewed-commit-sha>' `
    -ConfirmLicensedSpatialAnalyzerTest -ConfirmStationPreconditions
```

At the prompt after the CLI confirms the SDK stopped, verify the four station confirmations again and verify the same single application still owns the ports. Enter `CONFIRM` at that live interactive console to begin MCP. The script refuses redirected stdin, buffered keystrokes, and `-NonInteractive` before reading. EOF or any answer other than `CONFIRM` ends the run with partial evidence. After consent, the script checks the pinned external generation again before starting MCP, and MCP preflight checks it before making changes.

## Run B

Verify no SpatialAnalyzer is running. Run B accepts the server's empty state (`NOT_RUNNING`) or its coherent record of an exited application or failed launch with no application owner. The check launches SpatialAnalyzer minimized, starts the SDK, connects, verifies execution readiness and runtime version evidence, and stops the SDK. It reads state again to verify that the SDK is stopped and the server still owns the application generation it launched. It then requests a normal close of that generation and reads lifecycle state to verify `NOT_RUNNING`. It uses the CLI with the SDK and application grants.

```powershell
pwsh -NoProfile -NonInteractive -File ./eng/Test-LicensedCliLifecycle.ps1 `
    -Run B -PackageDirectory $packageDirectory -ServerAddress $serverAddress `
    -EvidenceDirectory $evidenceDirectory -ScriptCommit '<reviewed-commit-sha>' `
    -ConfirmLicensedSpatialAnalyzerTest -ConfirmStationPreconditions
```

## Evidence and partial runs

Review the JSON record and its companion progress log before committing the authorized evidence under `docs/testing/evidence/`. The script records the package and server versions, operator confirmations, state and generation evidence, command outcomes, CLI exit codes, reviewed diagnostics, and elapsed whole-command times. MCP tool replies carry outcomes. The record includes the MCP process exit code after stdin closes. It omits MP values, paths, job names, and raw server text.

The record and progress log use the prefix `briosa-cli-lifecycle-licensed-`. A progress row with no duration marks a step about to be issued. The response row includes its elapsed time and whatever outcome evidence was available. Whole-command times cover CLI invocation through response and process exit, or MCP request send through its response. When `duration_to_abandonment` is true, elapsed time ends at client abandonment, before the script attempts to reap the client. Use the final JSON as the run record. If publication fails, the last complete progress line and console output are available, and a remaining `.tmp` file is unpublished.

For each lifecycle CLI command and MCP tool call, `grpc_requests` records the validated gRPC calls in dispatch order. Each entry has the expected full `method` path, client-observed `status`, and `elapsed_milliseconds` measured by the CLI's monotonic clock through the reply or error. The list includes discovery, precondition reads, the change, and refresh reads when they ran. An empty list means the CLI reported no calls. A pending row or a reply without trustworthy timings has a null list. If a reply's timings are missing, malformed, or disagree with its transport or whether it sent the change, the script cannot use the reply to authorize another change. The existing read-only handoff applies.

On any failed check, the script stops sending changes. Once a phase has attempted a change, it can send one read-only CLI lifecycle status command with no grants for the handoff. It skips this read if it cannot confirm the exit of its own CLI or MCP client, or if the progress log failed. Failures before any changing command in the phase, including preflight and withheld MCP consent, need no extra read. Failures during local profile disposal or final evidence publication also need no extra read. On command abandonment or failed MCP shutdown, the script attempts to reap its own client.

For a failed check on a changing command, the final error reports the CLI's outcome when the reply contains a known outcome name. Otherwise it says the outcome is unresolved. Both messages direct the operator to avoid resending the command. Review the failed journal row for the request facts and use the final status read to see what is running.

For Launch, `application-lifecycle-request-withdrawn` gives an unknown outcome (exit 16), and `application-lifecycle-caller-stopped-waiting` gives an accepted, continuing outcome (exit 15). At the Close shutdown bound, the CLI reports exit 14 if the server saw the named generation exit. Other state snapshots give exit 15. The check requires Close's own successful reply to establish closure before accepting the final absent state.

The run stays failed. The evidence records zero changing commands in `handoff.changes_sent`. This value counts attempts to invoke a changing command after the failure, not changing gRPC requests that reached the server. An attempt counts before the CLI process is created or the MCP request is written, so it counts even if the client never sends its change. If the pending status row was written and dispatch was attempted, `handoff.step` points to that row and `handoff.passed` says whether the observation was trustworthy. The console reports the observed SDK and application states and whether they match the generations established by this run. If the read was skipped, failed, or cannot be trusted, the console says `Station state is unconfirmed.`

Run A can leave the SDK running or connected to its external application. Run B can leave both the SDK and the launched application running, including after a failure immediately after Launch. If the script reports that client exit is unconfirmed, establish that the run's own client process has exited before making a manual change.

Use the read-only command `Briosa.Cli.exe lifecycle status --endpoint <server-address>` to check the station. Compare the current SDK and application states, ownership, and generations with the journal before choosing a manual action. A new status read does not resolve an earlier ambiguous command. Check for dialogs. Stop the SDK or close the application by hand only after verifying current state and ownership. Leave a Run A application open unless its owner directs otherwise.

Before discovery, the script checks every extracted package file against the checksum list. The list comes with the package, so this establishes file agreement with the list. Verify the package's provenance separately. Keep the reviewed archive and extracted package unchanged during the run. Published evidence includes numeric release versions, the source revision, and fingerprints for the checksum list, manifest, and apphosts. Prerelease and build labels stay out of the published version fields. A restart between a read and change remains an at-risk gap. Discovery can omit configured attestation while the SDK is stopped. The check looks for available attestation before the first change, and requires the disconnected SDK's connected-SpatialAnalyzer identity to be unavailable before Connect.

## Offline verification

Run `./eng/Test-CliLifecycleOffline.ps1` from this target. It exercises the confirmation guards, checkout check, preflight, process abandonment, timing validation, and read-only handoff with no server. `Test-CliScenarios.ps1` exercises both run sequences and the read-only handoff after a connection failure with the packaged fake server, worker, and application. It verifies the timed request sequences and checks that corrupted CLI and MCP timing replies trigger a read-only handoff. It counts changing RPC arrivals at the fake server separately from the runner's journal. The fake lifecycle checks keep their records in memory.
