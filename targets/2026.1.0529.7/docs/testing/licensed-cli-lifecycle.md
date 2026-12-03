# Packaged CLI lifecycle check on licensed SpatialAnalyzer

The check is pending licensed validation. The intended station is Windows x64 with PowerShell 7 and licensed SpatialAnalyzer `2026.1.0529.7`. Use a reviewed Windows package at Server 0.12.0 or later containing the SDK and application lifecycle commands and the server-side connected-version probe from #479. Use the same package for the running server and the CLI. Review and authorize each run against its package. The CLI guide lists the earlier releases that support lifecycle commands. [Server versions](../operations/briosa-cli.md#server-versions)

## Before either run

Obtain separate maintainer authorization for each run and use the shared desktop for only one licensed run at a time. Coordinate with #482. These runs do not fulfill its licensed gates.

Review the launch configuration and package provenance. Start the packaged server in manual SDK startup mode and use the loopback HTTP address with its explicit port. Verify that the SDK is stopped. For run B, verify the server's launch configuration selects the exact licensed SpatialAnalyzer installation and can open it without a job or instrument. For run A, use an idle job and a policy that allows Get Number of Collections. See the [Windows package guide](../operations/windows-package.md).

`-ConfirmStationPreconditions` attests all four of the following for this run.

- The reviewed package serves the supplied port with its real worker.
- Effective launch settings contain no connected-SpatialAnalyzer version attestation. Check both the version and evidence reference, including inherited settings and overrides.
- No other SDK client is attached.
- No one else is using the station. Keep the server, settings, and desk exclusive for the entire run.

Use Git on PATH and provide the full reviewed `-ScriptCommit`. The check compares HEAD and the working script bytes as Git sees them. Keep the evidence directory outside the repository. Use a fresh local evidence destination for each run.

## Run A

Open exactly one SpatialAnalyzer instance and verify it owns the SDK communication ports. Leave it open for both parts. The check reads lifecycle state and confirms admission for Get Number of Collections with a discovery read. It starts the SDK, connects, verifies execution readiness and runtime version evidence, calls Get Number of Collections once, stops the SDK, and reads the stopped state. It does this through the CLI first and then through one local stdio MCP session with the SDK grant.

Run from the target directory. Set the three variables to the reviewed package directory, its loopback server address, and the authorized evidence destination.

```powershell
pwsh -NoProfile -File ./eng/Test-LicensedCliLifecycle.ps1 `
    -Run A -PackageDirectory $packageDirectory -ServerAddress $serverAddress `
    -EvidenceDirectory $evidenceDirectory -ScriptCommit '<reviewed-commit-sha>' `
    -ConfirmLicensedSpatialAnalyzerTest -ConfirmStationPreconditions
```

At the prompt after the CLI confirms the SDK stopped, verify the four station confirmations again and verify the same single application still owns the ports. Enter `CONFIRM` to begin MCP. Any other answer ends the run with partial evidence. Use an interactive console for this fresh confirmation.

## Run B

Verify no SpatialAnalyzer is running. The check reads lifecycle state, launches SpatialAnalyzer minimized, starts the SDK, connects, verifies execution readiness and runtime version evidence, and stops the SDK. It reads state again to verify that the SDK is stopped and the server still owns the application generation it launched. It then requests a normal close of that generation and reads lifecycle state to verify `NOT_RUNNING`. It uses the CLI with the SDK and application grants.

```powershell
pwsh -NoProfile -NonInteractive -File ./eng/Test-LicensedCliLifecycle.ps1 `
    -Run B -PackageDirectory $packageDirectory -ServerAddress $serverAddress `
    -EvidenceDirectory $evidenceDirectory -ScriptCommit '<reviewed-commit-sha>' `
    -ConfirmLicensedSpatialAnalyzerTest -ConfirmStationPreconditions
```

## Evidence and partial runs

Review the JSON record and its companion progress log before committing the authorized evidence under `docs/testing/evidence/`. The script records the package and server versions, operator confirmations, state and generation evidence, command outcomes, CLI exit codes, reviewed diagnostics, and elapsed whole-command times. MCP tool replies carry outcomes. The record includes the MCP process exit code after stdin closes. It omits MP values, paths, job names, and raw server text.

The record and progress log use the prefix `briosa-cli-lifecycle-licensed-`. A progress row with no duration marks a step about to be issued. The response row includes its elapsed time and whatever outcome evidence was available. Whole-command times cover CLI invocation through response and process exit, or MCP request send through its response. Each command can include discovery, precondition reads, a change, and refresh reads. The packaged CLI identifies the RPC that determined the command result and exposes a changing RPC's configured deadline. The script does not record per-request times yet. Use the final JSON as the run record. If publication fails, the last complete progress line and console output are available, and a remaining `.tmp` file is unpublished.

An unknown or continuing result leaves the station to the operator after a state read. For Launch, `application-lifecycle-request-withdrawn` gives an unknown outcome (exit 16), and `application-lifecycle-caller-stopped-waiting` gives an accepted, continuing outcome (exit 15). At the Close shutdown bound, the CLI reports exit 14 if the server saw the named generation exit. Other state snapshots give exit 15. A failed run can attempt a single cleanup Stop for an SDK generation it started and a single normal Close for the application generation it launched, when fresh checked state supports those actions. The script retains the original failure and records any cleanup failure. Read the last completed and started steps before taking over. Check any dialog and the current SDK and application state at the station. A read alone cannot establish that an interrupted change can be repeated. Run A leaves the externally opened application alone. Run B can leave a residual application or SDK for operator inspection.

The script checks server and package identity fields and compares the executables and manifest with the package checksum list. The reviewed provenance and your station confirmations establish which package was started and that the server stays in place. A restart between a read and change remains an at-risk gap. Discovery can omit configured attestation while the SDK is stopped. The check looks for available attestation before the first change, and requires the disconnected SDK's connected-SpatialAnalyzer identity to be unavailable before Connect.

## Offline verification

Run `./eng/Test-CliLifecycleOffline.ps1` from this target. It exercises the confirmation guard, checkout check, preflight and cleanup with no server. `Test-CliScenarios.ps1` also exercises both run sequences and generation-pinned cleanup after a version mismatch with the packaged fake server, worker and application. The fake lifecycle checks keep their records in memory.
