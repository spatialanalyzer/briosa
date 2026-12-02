# Licensed SpatialAnalyzer runner operations

The protected workflow validates the packaged vertical slice against one separately licensed SpatialAnalyzer 2024.1.0508.5 x64 instance. It is not an ordinary pull-request check and must not run on a personal development workstation.

Read [security and observability](../../../../docs/architecture/security-and-observability.md) before provisioning or changing the runner. The trust boundary depends on the runner group, selected-workflow policy, environment, workflow triggers, and dedicated machine being configured together.

## Required GitHub configuration

An organization owner must create an organization runner group with these exact settings:

| Setting | Required value |
| --- | --- |
| Runner group | `briosa-licensed-sa` |
| Repository access | Selected repositories: `spatialanalyzer/briosa` only |
| Workflow access | Selected workflows: `spatialanalyzer/briosa/.github/workflows/licensed-sa-2024.yml@main` only |

A repository administrator must create an environment with these settings:

| Setting | Required value |
| --- | --- |
| Environment | `licensed-sa-2024-1-0508-5` |
| Deployment branches | Selected branch: `main` only |
| Required reviewers | The trusted maintainer; add a second reviewer when available |
| Prevent self-review | Enable when a second trusted maintainer exists |
| Administrator bypass | Disabled |
| Environment secrets | None |

`licensed-sa-2024-1-0508-5` was created with these settings on 2026-10-25, before any runner joined the group ([#353](https://github.com/spatialanalyzer/briosa/issues/353)). A job that names a missing environment creates it on its first run with no protection rules, so the environment must exist before a runner does. Don't delete it while the workflow can still be dispatched.

The workflow intentionally remains queued if the group has no matching online runner. Do not work around that state by adding a repository-level runner or broadening workflow access.

`main` is protected by the active organization `Default branch protection` ruleset and repository `Briosa CI requirements` ruleset. Together they require pull requests, resolved review threads, squash-only linear history, the Windows build/test and package-smoke checks against the current base, and rejection of force pushes and deletion. The organization ruleset currently requires zero approving reviews, so the pull-request requirement is not independent approval. Preserve both rulesets before bringing the licensed runner online. The environment must require explicit manual approval, and one approving code review plus prevent-self-review should be enabled when a second trusted maintainer is available.

## Dedicated machine

Use a dedicated Windows x64 machine or isolated VM containing no personal data, source-control credentials, signing keys, cloud credentials, or access to unrelated networks. Confirm with the Hexagon licensing focal that the selected hardware, virtualization, remote-session behavior, and automation pattern are permitted before activation.

Install SpatialAnalyzer 2024.1.0508.5 x64 and activate its separate license. Register the GitHub Actions runner at the organization level in `briosa-licensed-sa` with these labels:

```text
self-hosted,windows,x64,briosa-licensed,sa-2024-1-0508-5
```

Run the Actions runner interactively under the same dedicated Windows account and desktop session as SpatialAnalyzer. Do not configure it as a Windows service until an equivalent, supported SDK connection has been demonstrated. Keep the runner application offline except during licensed validation.

The runner requires outbound access to GitHub Actions and artifact endpoints. Briosa and the SDK use only the local SA instance during this test. Do not add repository or environment secrets; the generated `GITHUB_TOKEN` is read-only.

## Manual validation

1. Stop the Actions runner if it is online.
2. Close every SpatialAnalyzer instance, Briosa server or worker, and `SpatialAnalyzerSDK` process.
3. Start exactly one SpatialAnalyzer 2024.1.0508.5 x64 instance and wait until it is ready. This clean sequence lets the first eligible instance acquire the observed SDK ports.
4. Start the Actions runner interactively in the same dedicated session.
5. Retain reviewed evidence identifying the activated SDK registration and type-library release. Use short, non-sensitive change-record or validation-record identifiers.
6. In GitHub Actions, select **Licensed SpatialAnalyzer 2024 validation** and choose `main`. Enter the activated SDK version established by the evidence and its reference. Leave both connected SpatialAnalyzer inputs blank to require runtime verification. To allow an attestation fallback, enter both the independently established connected release and its evidence reference. Dispatch the workflow.
7. Review the resolved source commit and hosted `prepare` job before approving the `licensed-sa-2024-1-0508-5` environment.
8. Confirm that preflight, the generated-client smoke test, postflight, and temporary-payload cleanup all pass.
9. Stop the Actions runner when validation is complete.

The hosted job rejects a single connected SpatialAnalyzer input before building the exact-target package and self-contained clients. The protected job verifies the payload SHA-256 before executing it and runs the lifecycle and smoke client executables directly. With the connected inputs omitted, the smoke script requires both clients to report `RUNTIME_VERIFICATION` for the connected SpatialAnalyzer identity. A runtime-verified mismatch overrides any attestation and blocks readiness. GitHub may retain dispatch inputs in run metadata. Enter only non-sensitive references.

The current runner procedure is a fail-honest deployment gate, not proof of a vendor-supported runtime query. The SA 2024 readiness probe passed a [local licensed check](../testing/evidence/connected-sa-version-packaged-match-2026-12-02.md) on a matching station on 2026-12-02, outside this protected workflow, and stays **Provisional**. Issue [#70](https://github.com/spatialanalyzer/briosa/issues/70) remains open for Hexagon guidance and protected matching plus deliberately detectable mismatch evidence.

## State checks and diagnostics

The runner state script can be invoked from a trusted local checkout:

```powershell
./eng/Test-LicensedRunnerState.ps1 -Phase Preflight
./eng/Test-LicensedRunnerState.ps1 -Phase Postflight
```

Both phases require:

- 64-bit Windows;
- exactly one process from the expected SA 2024.1.0508.5 x64 installation;
- no `Briosa.Server` or `Briosa.Worker` process; and
- no `SpatialAnalyzerSDK` process.

Output contains counts, a success flag, and stable issue codes only. `EXACT_SA_INSTANCE_COUNT_INVALID`, `RESIDUAL_BRIOSA_PROCESS`, or `RESIDUAL_SDK_PROCESS` means the machine must not accept another licensed run.

## Recovery and quarantine

If preflight or postflight fails:

1. Stop the Actions runner first so it cannot accept another job.
2. Preserve the GitHub run URL and safe issue codes; do not copy local paths, license details, server logs, or returned values into a public issue.
3. Close residual Briosa and SDK processes.
4. Close every SpatialAnalyzer instance. Closing only the first instance does not transfer observed SDK port ownership to an already-open instance.
5. Start exactly one clean matching SA instance and rerun preflight locally.
6. Reboot the dedicated machine if any process, SDK connection, or port ownership remains uncertain.
7. Bring the runner online only after preflight passes.

The workflow deliberately does not kill or restart SpatialAnalyzer. Automatic recovery could destroy unsaved work or conceal an unhealthy licensed environment.

## Scheduling

No schedule is enabled for licensed validation. Before adding one, demonstrate supported unattended SA startup and license use, reliable session ownership, automatic quarantine, and operator notification on the dedicated machine. A schedule must continue to use trusted `main`, the same protected environment and selected-workflow runner group, and serialized exact-target execution.

## Bounded probe sessions

The opt-in probe harness for [#277](https://github.com/spatialanalyzer/briosa/issues/277) is not part of this workflow or its payload. It runs only after a separate session-time go-ahead, with one SDK client on a clean SA, following the [probe-session runbook](../testing/licensed-probe-session.md).
