## Summary

<!-- Briefly describe what changed and why. Use `Closes #<n>` only when all issue acceptance criteria are met; otherwise use `Refs #<n>`. -->

Closes #

## Acceptance expectation

<!-- Required for behavior-changing PRs; mark N/A for docs-only or mechanical no-behavior-change PRs. See `docs/architecture/verification-strategy.md`. -->

- **Observable expectation:** <!-- What a caller should observe. -->
- **Independent source:** <!-- Exact-target evidence, live SA probe, architecture invariant, or client contract—not the implementation itself. -->
- **Falsifying test:** <!-- Which test fails if the behavior is wrong, at the cheapest layer that can catch it. -->

## Verification checklist

- [ ] Portable CI tests and repository policy checks pass (or N/A — explain).
- [ ] SDK call-sequence and cross-target (`2026.1.0529.7` / `2024.1.0508.5`) impact checked.
- [ ] Fresh-context post-test verification audit completed for runtime, lifecycle, admission, replay, protocol, or COM-codec changes (or N/A for docs-only / trivial mechanical PRs).
- [ ] Local licensed SpatialAnalyzer verification run and recorded (if applicable; otherwise N/A — explain why).
