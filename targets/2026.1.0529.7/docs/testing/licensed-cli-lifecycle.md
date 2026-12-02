# Packaged CLI lifecycle check on licensed SpatialAnalyzer

The check is pending licensed validation. The intended station is Windows x64 with PowerShell 7 and licensed SpatialAnalyzer `2026.1.0529.7`. Use a reviewed Windows package containing the SDK and application lifecycle commands and the server-side connected-version probe from #479, planned for Server 0.12.0. Use the same package for the running server and the CLI. A later package needs its own review and run authorization. The lifecycle commands' earlier server support does not establish that those releases can pass this check.

## Before either run

Obtain separate maintainer authorization for each run and use the shared desktop for only one licensed run at a time. Coordinate with #482. These runs do not fulfill its licensed gates.

Review the launch configuration and package provenance. Start the packaged server in manual SDK startup mode and use the loopback HTTP address with its explicit port. Verify that the SDK is stopped. For run B, verify the server's launch configuration selects the exact licensed SpatialAnalyzer installation and can open it without a job or instrument. For run A, use an idle job and a policy that allows Get Number of Collections.

`-ConfirmStationPreconditions` attests all four of the following for this run.

- The reviewed package serves the supplied port with its real worker.
- Effective launch settings contain no connected-SpatialAnalyzer version attestation. Check both the version and evidence reference, including inherited settings and overrides.
- No other SDK client is attached.
- No one else is using the station. Keep the server, settings, and desk exclusive for the entire run.

Use Git on PATH and provide the full reviewed `-ScriptCommit`. The check compares HEAD and the working script bytes as Git sees them. Keep the evidence directory outside the repository. Use a fresh local evidence destination for each run.

## Run A

Open exactly one SpatialAnalyzer instance and verify it owns the SDK communication ports. Leave it open for both parts. The check reads lifecycle state, starts the SDK, connects, verifies execution readiness and runtime version evidence, calls Get Number of Collections once, stops the SDK, and reads the stopped state. It does this through the CLI first and then through one local stdio MCP session with the SDK grant.

Run from the target directory. Set the three variables to the reviewed package directory, its loopback server address, and the authorized evidence destination.

```powershell
pwsh -NoProfile -File ./eng/Test-LicensedCliLifecycle.ps1 `
    -Run A -PackageDirectory $packageDirectory -ServerAddress $serverAddress `
    -EvidenceDirectory $evidenceDirectory -ScriptCommit '<reviewed-commit-sha>' `
    -ConfirmLicensedSpatialAnalyzerTest -ConfirmStationPreconditions
```

At the prompt after the CLI confirms the SDK stopped, verify the four station confirmations again and verify the same single application still owns the ports. Enter `CONFIRM` to begin MCP. Any other answer ends the run with partial evidence. Use an interactive console for this fresh confirmation.

## Run B

Verify no SpatialAnalyzer is running. The check reads lifecycle state, launches SpatialAnalyzer minimized, starts the SDK, connects, verifies execution readiness and runtime version evidence, stops the SDK, normally closes the application generation it launched, and reads lifecycle state to verify `NOT_RUNNING`. It uses the CLI with the SDK and application grants.

```powershell
pwsh -NoProfile -NonInteractive -File ./eng/Test-LicensedCliLifecycle.ps1 `
    -Run B -PackageDirectory $packageDirectory -ServerAddress $serverAddress `
    -EvidenceDirectory $evidenceDirectory -ScriptCommit '<reviewed-commit-sha>' `
    -ConfirmLicensedSpatialAnalyzerTest -ConfirmStationPreconditions
```

## Evidence and partial runs

Review the JSON record and its companion progress log before retaining them. The script records the package and server versions, operator confirmations, state and generation evidence, command outcomes, numeric exit codes, reviewed diagnostics, and elapsed whole-command times. It omits MP values, paths, job names, and raw server text. The elapsed times cover CLI process invocation through response and exit, or MCP request send through its response. The packaged surfaces expose a changing RPC's deadline rather than measured elapsed time. The command elapsed time includes discovery, precondition reads, the change, and any refresh the CLI performs. Use the complete final JSON record for the authorized run and keep the last complete progress line available if publication fails.

An unknown or continuing result leaves the station to the operator after a state read. A failed run can attempt a single cleanup Stop for an SDK generation it started and a single normal Close for the application generation it launched, when fresh checked state supports those actions. The script retains the original failure and records any cleanup failure. Read the last completed and started steps before taking over. Check any dialog and the current SDK and application state at the station. A read alone cannot establish that an interrupted change can be repeated. Run A leaves the externally opened application alone. Run B can leave a residual application or SDK for operator inspection.
