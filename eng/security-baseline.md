# GitHub security and CI baseline

The public `spatialanalyzer/briosa` repository uses GitHub's included security
features and existing build tools. No third-party scanning subscription, coverage
service, paid GitHub security upgrade, or metered AI feature is required.

## Repository settings

Enable dependency alerts, Dependabot security updates, secret scanning and secret
push protection. Leave GitHub-managed automatic dependency submission disabled:
its current .NET discovery stops after 20 files and does not support this
repository's complete two-product layout. The checked-in dependency workflows
submit all projects instead, using the existing .NET restore output and GitHub's
dependency submission API. No additional scanner or package is installed.
NuGet Audit also checks resolved direct and transitive dependencies
at restore time, with warnings treated as errors. Repository settings live in
GitHub rather than this checkout.

`global.json` pins SDK 10.0.402, including runtime 10.0.13 from Microsoft's
October 2026 .NET 10 servicing release
([release notes](https://github.com/dotnet/core/blob/main/release-notes/10.0/10.0.13/10.0.13.md)).
This replaces SDK 10.0.401 and its 10.0.12 runtime, which the dependency graph
reported as affected by that release's .NET, ASP.NET Core and Windows Desktop
runtime advisories. Self-contained publishing bundles the runtime packs of the
pinned SDK, so the SDK pin decides the shipped runtime. Dependabot proposes
later SDK servicing releases as `global.json` update PRs.
Install the pinned SDK when updating a development or licensed-validation host.
Previously published self-contained packages need rebuilding and republishing
before they contain the patched runtime; changing this repository does not patch
already installed distributions.

The repository-specific ruleset requires the validated ordinary CI jobs,
dependency review, both dependency capture jobs and all four CodeQL jobs. Code scanning additionally blocks new
high/critical security findings. It supplements the inherited organization rule;
it does not modify protection for other repositories.

## Pull requests and default branch

- `ci.yml` builds and tests each exact-SA product independently. On pull requests,
  Buf compares that target's protocol against the PR base commit. Main-branch
  runs still format, lint and build the protocol.
- The existing Coverlet collector emits Cobertura XML alongside TRX results.
  The job summary unions measured source lines across test assemblies per target,
  and the `test-results-sa-<release>` artifact retains reports for seven days.
  The summary fails if Desktop, Server, Worker or Worker.Control has no measured
  lines, catching silent collector failures without imposing a percentage target.
  Generated protobuf code and test helpers are excluded. Coverage measures code
  loaded in test processes: it does not measure child-worker execution, desktop
  smoke processes or licensed SA integration. Unreported assemblies are not
  assumed to be covered. There is no arbitrary percentage gate.
- Every `dotnet test` that `ci.yml` or `release.yml` runs, directly or through a
  target's `eng` script, reports a hung test host (`--blame-hang-timeout 3m`).
  The three minutes are VSTest's host inactivity timer: test starts and finishes
  reset it, so tests running in parallel can extend the time to detection, and
  more than one test can be unfinished when it fires. The log and the sequence
  file then name candidates, not necessarily one culprit. The host is ended and
  the step fails inside the job limit, unless a hang begins too close to it.
  `Verify-CiWorkflow.ps1` rejects each `dotnet test` invocation, in a workflow
  step or an `eng` script, that does not carry these settings itself; it does
  not see an invocation built from variables elsewhere.
- In `ci.yml` each test invocation writes its own subdirectory of
  `artifacts/test-results`, and that directory is uploaded after the last test
  step. A hang's sequence file holds each test's fully qualified name, display
  name, the absolute path of its assembly on the runner, and whether it
  completed. Theory display names include argument values. In a review of all
  474 theories in both targets (2026-11-28), 415 take only compile-time
  constants. The member data of the other 59 is built from literals,
  enumerations, sizes and the committed operation registry. A scan of those
  sources, with each one it flagged checked by hand, found none that reads a
  path, the environment, the user, the clock, a GUID or random data, so the names
  hold fixed test data. A new theory should keep to that. No hang dump is
  collected (`--blame-hang-dump-type none`),
  because a test host's memory is not shown to hold no secrets, and the upload
  excludes any `*.dmp` file in case one is ever written.
- `codeql.yml` manually builds each target's C# solution and separately analyzes
  Python and Actions. Analysis runs on PRs, main pushes and a weekly schedule.
  Distinct C# categories preserve results for both independently shipped targets.
- `dependency-review.yml` rejects dependency changes with known high/critical
  vulnerabilities. It requires no repository checkout or PR comment permission.
  A license allowlist is not imposed; adopting one requires a project decision.
- `dependency-snapshots.yml` restores each target on Windows with a read-only
  token and captures every solution project's direct/transitive NuGet packages,
  dependency edges and runtime packs from `project.assets.json`. It checks out
  the exact PR head, matching the commit used by dependency review.
- `publish-dependency-snapshots.yml` runs from the default branch after capture
  succeeds. It verifies artifact commit/ref/target identity and submits JSON to
  GitHub. It never checks out or executes PR code, including on fork PRs. Its
  write permission is isolated from restore. It combines both targets into one
  complete snapshot. Dependency review waits up to ten minutes for snapshots,
  then fails if GitHub still reports an incomplete comparison. Resolve submission
  failures and rerun dependency review before merging.
- Dependabot checks weekly for Actions, each target's NuGet packages, the
  `global.json` .NET SDK pin and the Python publishing requirements. Routine
  minor/patch updates are grouped; NuGet security fixes have separate groups.
  SDK major versions are ignored, so moving to a new .NET major stays a
  deliberate change. Two package ignores record their reason in
  `dependabot.yml`: `Serilog.Extensions.Logging` 11.x, whose major follows
  .NET 11, and `python-dateutil` 3.0.0 or later, which the pinned `botocore`
  rejects. Maintainers review and merge updates.
- Third-party Actions are pinned to immutable commit SHAs, enforced by the existing
  workflow policy check. Dependabot maintains these pins.

PR checks run only on standard GitHub-hosted runners. CodeQL's scoped
`security-events: write` permission uploads analysis; ordinary CI and dependency
review retain read-only contents access. Do not use `pull_request_target` to build
untrusted contributions or expose credentials to fork code. Existing manually
dispatched licensed-SA workflows and protected environments remain separate.

## Local checks

Run from either `targets/<exact-sa-release>` directory:

```powershell
dotnet restore Briosa.slnx --locked-mode
dotnet build Briosa.slnx -c Release --no-restore
dotnet test Briosa.slnx -c Release --no-build --no-restore --collect:"XPlat Code Coverage" --settings ../../eng/coverage.runsettings --results-directory artifacts/test-results --logger trx
../../eng/Write-CoverageSummary.ps1 -ResultsDirectory artifacts/test-results
./eng/Verify-Protocol.ps1 -AgainstRef origin/main
```

Treat security findings as issues to investigate, not proof of exploitability or
proof of safety. Static scans do not establish SDK semantics, COM ownership,
execution recovery correctness or licensed validation status. Those remain covered
by the existing focused tests, exact-target evidence and maintainer review.
