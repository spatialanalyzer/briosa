# Software verification strategy

- Both [signed Server 0.14.0 packages](https://github.com/spatialanalyzer/briosa/issues/619) passed the 57-step `Silent` sweep on their matching licensed installations on 2026-12-19. The live-observation ledger and per-PR SDK call-sequence diff remain planned.

This document defines how changes across Briosa and its companion repositories
are verified during early `v0.x` development with a solo maintainer, a small
early-adopter base, and AI-assisted coding workflows. It complements
[Validation and distribution](validation-and-distribution.md), which specifies
the mechanical validation levels, packaging reproducibility, CI workflows, and
release orchestration.

## Core principle

Briosa separates verification into two non-overlapping jobs:

1. **Deterministic test suites** (unit, static oracle, process/client
   integration, and local licensed E2E) prove **known, formalizable assertions**
   with zero variance.
2. **Formal post-test AI verification** (run in a fresh, read-only context after
   deterministic suites pass) audits **intent alignment, completeness, blast
   radius, and test integrity**—the things a test suite cannot prove about
   itself.

Never use an AI agent to check something a deterministic test can prove, and
never assume a green deterministic suite proves a change has no hidden holes.
Whenever a post-test verification audit or a licensed SA run uncovers a real
gap, graduate that finding into a permanent deterministic test so the project
never relies on an agent or manual memory to catch the same bug class twice.

## Verification layers

### 1. Automated unit tests and static oracles (CI, every PR)

Runs in-process on hosted CI with no SpatialAnalyzer installation, license, or
child processes.

- **Pure logic and codec checks:** Request validation, requiredness, field and
  constraint error reporting, `OperationError` trailer mapping, log redaction,
  and `SdkReferenceListCodec` parsing.
- **Narrow property-based tests:** Applied strictly to serialization and value
  codecs (for example, Unicode, empty/whitespace strings, embedded or trailing
  commas, non-finite doubles, and boundary integers)—not to the ~1,000
  individual operation mapping classes.
- **Independent static oracles:** Automated checks against committed exact-target
  artifacts rather than author-written mirror tests:
  `ExactTargetEvidenceCrossCheckTests` (with explicit reviewed entries in
  `EvidenceDeviations.json`), `Test-ArgumentDefaults.ps1`,
  `Test-OperationClassificationTwins.ps1 -Strict`,
  `Test-OperationConditionalOptions.ps1`, `audit_scalar_presence.py --check`,
  `Test-CrossTargetProtocol.ps1`, and `Test-CrossTargetPropagation.ps1`.
- **Per-PR SDK call-sequence diff *(planned)*:** Compute at PR base and PR head
  the exact `(mp_step, argument_labels, setters, getters, representative_values)`
  sequence emitted per operation, without committing a generated catalog. This
  proves deterministically when a refactor changes nothing SpatialAnalyzer will
  receive, highlights exact COM-boundary changes for review, and marks affected
  live-observation ledger entries stale.
- **Frozen real-SA payload regressions:** Every unexpected payload observed from
  real SpatialAnalyzer (for example, `GetCollectionObjectNameArg` omitting a
  type suffix, or `GetObjectNameArg` returning a trailing comma) is locked into
  a permanent unit test and reflected in the fake SDK.

### 2. Automated process, fake-worker, and client-contract integration (CI, every PR)

Runs real packaged binaries and real IPC/gRPC boundaries on hosted CI with a
fake SDK, exercising failure modes that cannot be safely or reliably induced on
a licensed SpatialAnalyzer station.

- Real packaged `Briosa.Server.exe` ↔ named pipe ↔ fake worker ↔ loopback
  HTTP/2 gRPC ↔ packaged `Briosa.Cli.exe` / `Briosa.Cli mcp` and published
  retained `.NET`, JavaScript, and Python client packages
  (`retained-client-compatibility.yml`, `Test-ClientScenarios.ps1`,
  `conformance-soak.yml`).
- Concurrency and failure physics: worker hangs, watchdog expiry, worker crashes
  mid-dispatch, malformed pipe replies, cancellation before vs. after dispatch
  (`NotStarted` vs. `StartedOutcomeUnknown` with no automatic replay), queue
  overload, generation identity across server restarts, admission profile
  denials, and caller-restriction headers.
- Reproducible build-twice packaging, offline package diagnostics, and headless
  Control Center layout, contrast, accessibility, and state-gating checks.

### 3. Local licensed E2E suites against real SpatialAnalyzer (maintainer workstation)

Normal deterministic, repeatable test suites executed locally against the
**exact packaged server ZIP** and real installed SpatialAnalyzer `2026.1.0529.7`
and `2024.1.0508.5` instances. Organized into three tiers:

1. **Fast `Silent` regression sweep *(10–15 min target)*:** Runs in a clean
   disposable job using self-created `B277`-style scratch fixtures under
   `InteractionMode=Silent`, with zero intermediate operator checkpoints.
   The bounded Server 0.14.0 checks for
   [SA 2024.1.0508.5](../../targets/2024.1.0508.5/docs/testing/silent-regression.md)
   and [SA 2026.1.0529.7](../../targets/2026.1.0529.7/docs/testing/silent-regression.md)
   document the remaining codec gaps. A preview or portable pass supplies
   no licensed evidence.
   - **Primary coverage goal: 100% of distinct SDK adapter codecs without
     fallbacks.** Every input encoder and output decoder path in
     `SpatialAnalyzerSdkAdapter` must be exercised by at least one
     non-interactive representative operation whose raw SA payload is not masked
     by an omitted-type or default fallback.
   - **Semantic assertions over status codes:** Assert known numerical,
     geometric, or exact set outcomes (for example, a disposable two-collection
     fixture checking exact count and full name set, or known coplanar points
     producing an expected plane normal and near-zero RMS) rather than only
     `MpCode == 2` or `count > 0`. Compare values in memory and record only
     value-free pass/fail evidence.
2. **Private first-party client holdout scenarios *(~5 min, pre-release)*:**
   A small set of realistic multi-step metrology scripts driven through the
   actual `briosa-py`, `briosa-dotnet`, `briosa-js`, and `Briosa.Cli` / MCP
   surfaces against the packaged server and real SA. Store these scripts outside
   `spatialanalyzer/briosa`—ideally in a separate private repository distinct
   from `spatialanalyzer/briosa-evidence`—so coding agents working inside Briosa
   cannot read or overfit to them.
3. **Targeted interactive and exploratory probes *(on demand / every 4–6 weeks)*:**
   Reserved strictly for behavior a `Silent` sweep cannot automate: interactive
   UI prompts, modal dialog handling, SA launch/attach/ownership edge cases, and
   unprobed or suspicious operations. Keep the step-by-step runbook
   (`licensed-probe-session.md`) for this exploratory work.

### 4. Formal post-test AI verification step (fresh read-only context, after CI)

Runs **after** deterministic CI passes on non-trivial PRs, in a **separate,
read-only context** that did not write the code. Its mandate is an adversarial
audit, not style commentary:

1. **Spec and acceptance-criteria traceability:** Compare the linked GitHub
   issue, relevant `docs/architecture/*` invariants, and the PR diff. Flag any
   requirement dropped, only partially implemented, or missing a concrete test.
2. **Test integrity and anti-reward-hacking:** Inspect the *test and fake diff*
   separately from production code. Flag deleted, skipped, or weakened
   assertions; fakes loosened to mask real failures; or tautological tests that
   merely mirror the implementation and would not fail if the bug returned.
3. **Sibling and cross-target blast-radius audit:** Whenever a PR fixes a bug,
   adds a fallback/workaround, or edits a codec or shared helper, audit all
   sibling callers of that same codec or pattern across both `2026.1.0529.7` and
   `2024.1.0508.5`.
4. **Behavioral compatibility beyond wire checks:** Catch compatibility breaks
   `buf breaking` cannot see—such as additive enum values that trip fail-closed
   switches in shipped `Briosa.Cli` (`BridgeTier`) or client packages.
5. **Adversarial counterexamples:** Hunt for untested lifecycle/concurrency
   interleavings, partial MP success (`code 4`), replay-safety violations,
   unguarded UI options, or sensitive value/path leakage in diagnostics. Every
   finding must cite a concrete failure scenario, missing assertion, or
   source-backed invariant violation.
6. **Pre-release local E2E triage:** Before tagging a release, audit the commit
   range and SDK call-sequence diffs since the previous tag to produce a concise
   checklist of which local licensed sweeps and targeted probes must run.

## Verification cadence

| Trigger | Required verification | Notes |
|---|---|---|
| **Every behavior-changing PR** | Pre-implementation 3-line acceptance expectation in the issue/PR; full Layer 1 + Layer 2 CI; per-PR SDK call-sequence diff *(once enabled)*. | Bug fixes must demonstrate failing on the old code and passing on the fix. |
| **Non-trivial PRs** *(runtime core, lifecycle, admission, replay, protocol, COM codecs, or non-empty call-sequence diff)* | Layer 4 fresh-context post-test verification audit; extra review on at least one plausible wrong outcome. | Docs-only and zero-sequence-change mechanical PRs merge on CI alone. |
| **Minor release candidate** | Existing release gates + Layer 3 `Silent` regression sweep + private client holdouts on the exact packaged ZIPs for both SA `2026.1.0529.7` and SA `2024.1.0508.5`. | Record package SHA-256, exact SA release, observed result, and any fixture gap in the release issue. |
| **Patch release candidate** | Existing release gates; run Layer 3 licensed sweep only if the runtime core changed or the SDK call-sequence diff is non-empty. | Documentation-only or metadata-only releases need no licensed station run. |
| **Every 4–6 weeks** *(on demand)* | Targeted exploratory probe session to retire broken bindings and expand the `Silent` sweep; occasional narrow mutation audit of runtime core. | Use `conformance-soak.yml` on demand when investigating intermittent failures. |
| **Deferred until `v1.0` or a second maintainer** | Protected self-hosted licensed runner automation, hardware/robot/CAD fixture coverage, broad full-surface live sweeps, and remote-security/auth verification. | Tracked explicitly; never represented as passing. |

## Settled policy decisions

### Pre-implementation acceptance habit

Every behavior-changing issue or PR states three lines before implementation:

1. **Observable expectation:** What a caller should observe.
2. **Independent source:** Where that expected answer comes from (exact-target
   evidence, a live SA probe, an architecture invariant, or a client contract)—not
   the implementation itself.
3. **Falsifying test:** Which test fails if the behavior is wrong, placed at the
   cheapest layer that can catch the error.

### Codec-first live coverage and fake calibration

- **100% adapter codec coverage (without fallbacks):** Live coverage focuses on
  every distinct input encoder and output decoder path in
  `SpatialAnalyzerSdkAdapter` first, using non-interactive representative
  operations, before chasing operation counts across the ~1,000-command long
  tail.
- **Calibrate the fake, do not quarantine the codec:** Whenever a live SA probe
  reveals an unexpected payload shape (such as an omitted type suffix or a
  trailing comma), treat it as a **codec-level hypothesis** first—test a
  non-interactive sibling using the same getter/setter before adding an
  operation-specific fallback—and immediately update the portable fake SDK and
  fixtures to emit the real observed payload format.

### Licensed sweep authorization

`AGENTS.md` preserves the hard boundary that **agents must never control a
desktop SpatialAnalyzer process or run licensed tests without explicit
permission for the current task**. Blanket standing authorization for unprompted
agent runs is intentionally rejected to protect unsaved SA work and machine-wide
COM registration state.

Once a maintainer explicitly authorizes the exact release, package and
session, use the target-specific `--confirm-licensed-sa2024` or
`--confirm-licensed-sa2026` argument with the other confirmations in
the target runbook. The **fixed, reviewed, non-interactive `Silent`
regression sweep** runs end-to-end under that
single approval with no intermediate checkpoints, guarded by strict preflight
and postflight state verification (`Test-LicensedRunnerState.ps1`). Exploratory
or interactive probes keep the step-by-step runbook.

### Live-validation ledger and `discovery.proto` policy

- **Track live runs honestly in a repository ledger:** Maintain a lightweight
  per-operation live-observation ledger (exact target, package SHA-256, outcome,
  no returned SA values) seeded from existing probe and smoke records, paired
  with codec-level live-proof status so interactive operations that depend on an
  unproven codec stand out immediately.
- **Clarify `NO_RECORDED_GAP` / `validated_only`:** `NO_RECORDED_GAP` means no
  static review or fixture gap is recorded; it does not mean the operation has
  executed live against SpatialAnalyzer. CLI and MCP descriptions must state
  this clearly.
- **Do not add a new `OperationValidationStatus` enum value in contract major 3:**
  Shipped `Briosa.Cli` (`BridgeTier`) fails closed on unknown
  `OperationValidationStatus` enum values, so adding a fourth enum value is a
  behavioral breaking change. Do not bulk-reclassify unrun operations to
  `AT_RISK_UNVALIDATED` either, which would conflate static fixture/hardware
  risk with unexecuted sweep coverage and degrade `validated_only` before the
  sweep matures.
- **Additive exposure later:** Once the `Silent` sweep and ledger have real
  coverage, expose empirical runtime status over gRPC as a **separate, purely
  additive field** on `OperationCapability` in a minor `3.x` contract revision
  so existing `3.x` clients ignore it safely and static review gaps remain
  orthogonal to live runtime observations.

### Narrow mutation testing and stateful concurrency checks

- **Mutation testing:** Do not run repository-wide mutation testing or gate PRs
  on it. Run narrow, occasional (e.g., quarterly) mutation audits strictly on
  the runtime core (`Briosa.Worker`, `Briosa.Worker.Control`, and the server's
  supervisor, executor, and outcome mapper) once toolchain support for .NET 10
  and the repository layout is confirmed.
- **Supervisor state-machine checking:** Prefer C# stateful randomized
  (model-based) tests exercising random sequences of `Start`, `Stop`, `Execute`,
  `Cancel`, worker crashes, heartbeat timeouts, and server restarts against the
  real supervisor on the injected virtual `TimeProvider` rather than maintaining
  a separate formal model of the current single-tenant runtime.

## Explicit non-goals for `v0.x`

To protect solo-maintainer velocity, Briosa deliberately skips these patterns
during `v0.x`:

- **No SpatialAnalyzer behavioral digital twin:** SpatialAnalyzer is a
  proprietary 3D metrology desktop application whose runtime behavior is not
  predictable from its documentation. Emulating it would codify guesses rather
  than testing against reality. Keep fakes strictly for IPC, supervision, and
  fault injection.
- **No global line-coverage thresholds:** `Write-CoverageSummary.ps1` excludes
  child-process and licensed execution, and ~1,000 mapping classes distort global
  percentages.
- **No unattended or scheduled self-hosted licensed CI:** Interactive desktop
  session ownership and machine-wide COM switching across SA targets remain too
  fragile for unattended runs until a dedicated runner strategy is proven.
- **No exhaustive live sweep of all ~1,000+ operations:** Let codec coverage,
  risk, and real early-user demand dictate which operations graduate to direct
  live coverage.
- **No mandatory multi-agent approval on trivial PRs, no LLM-scored quality
  gates, and no telemetry-driven verification:** Outputs are deterministic,
  values are intentionally unlogged, and review effort belongs on high-risk
  diffs.
- **No TLA+ or TLAPS proofs in `v0.x`:** Reserve lightweight, design-time **TLC
  model checking** (not interactive TLAPS proofs) specifically for the future
  **exclusive multi-client lease/session protocol** (and any comparable
  multi-actor recovery redesign) before freezing its protobuf contract, then
  encode the resulting invariants and counterexamples directly as C# integration
  tests.

## Cross-repository adoption

`spatialanalyzer/briosa` is the single source of truth for this strategy.
Companion repositories must link here from their `AGENTS.md` (or
`CONTRIBUTING.md`) rather than duplicating or redefining shared verification
rules:

- **`spatialanalyzer/briosa`:** Owns this document, cross-links it from
  `AGENTS.md`, `docs/architecture/README.md`, and
  `docs/architecture/validation-and-distribution.md`, and reinforces the 3-line
  acceptance habit in `.github/pull_request_template.md`.
- **`briosa-dotnet`, `briosa-js`, `briosa-py`:** Link to this document from
  `AGENTS.md`; keep ordinary CI fake-server and conformance-only; apply the
  3-line expectation and fresh-context post-test verification audit on
  behavioral PRs; validate pre-release client packages via local licensed
  real-client holdout runs against packaged Briosa servers.
- **`briosa-installer`:** Link to this document from `AGENTS.md`; keep CI
  portable with inert packages and disposable keys; apply the post-test
  verification audit to installation-selection, catalog, upgrade, and SDK-setup
  changes.
- **`briosa-docs`, `briosa-examples`:** Link from `AGENTS.md`; documentation-only
  and example-only PRs merge on portable CI without licensed SA runs or heavy
  verification-agent audits unless runtime behavior changes.
- **`spatialanalyzer/governance`:** Link from `CONTRIBUTING.md` under review
  expectations as the canonical engineering verification reference.
