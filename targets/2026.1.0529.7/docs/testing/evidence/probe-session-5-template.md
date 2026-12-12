# SA 2026.1.0529.7 licensed probe session 5 — TEMPLATE

**This is a template, not evidence.** Copy it to
`probe-session-5-2026.1.0529.7-<yyyy-mm-dd>.md`, fill in every field from the
harness records and the session notes, and delete this paragraph. Follow the
[session 5 runbook](../licensed-probe-session.md#licensed-session-5-546).

Never write a returned value, a fixture name or value from the manifest, a file
path, a process id, a user or machine name, license data, or any text copied from
a dialog. Write counts, flags, enum names, MP codes, times, listed diagnostic codes
(`withheld` where the record says so) and the closed checkpoint words. Write "not
run" with its reason for anything that did not run; a missing fixture is never a
pass. Nothing here is transferred from the SA 2024.1.0508.5 record.

## Session

| Field | Value |
| --- | --- |
| Date (UTC) and runs | |
| Authorization | the maintainer's go-ahead for P1, W1 and P2, each as given, or which was not given |
| Agreed rules | the date the proposed rules and decisions E1 to E11 were agreed on #546, and any that differ from the runbook |
| Exclusive-use reservation (session 4's D2) | the date the maintainer confirmed it for this session |
| Merge SHA and harness revision | |
| Package and SHA-256 | `briosa-<label>-sa-2026.1.0529.7-win-x64.zip`, with the label agreed in E2 |
| Activated SDK and connected SA identity | runtime-verified version; operator attestation alias (`sa-title-bar`, `sa-about-dialog`, `sa-installed-programs`, `sdk-file-version` or `installer-record`) |
| Session 5 manifest keys | `projection_surface` (given with `"construct": true`, so it names the surface the harness makes; given without `construct` or with `false`, so it names an existing surface; or missing), `robot_link`, `picture_callout`, `feature_check`: given or missing (never the values) |
| Operator | |

## Runs

| Run | Started–ended (UTC) | Result | Record |
| --- | --- | --- | --- |
| P1 public 38, 39, 40, 41, 43, 44, 45, 46 | | completed / stopped (reason) / not run (reason) | `probe-277-public-api` |
| W1 worker 47, 48, 49 | | | `probe-277-worker` |
| P2 public 42 | | | `probe-277-public-api` |

Server settings for P1 and P2: the admission arguments, the `InteractionMode`
setting and the execution watchdog each ran with.

A run that stopped is over (session 4's F1): list the probes it left not run.
Nothing from it was run again under the same authorization.

## Results

For each step, write the outcome kind and MP code, then the observations the
record gives. Write `fixture-missing` for a step whose fixture was not in the
manifest.

| Probe | Step | Outcome and MP code | Observations |
| --- | --- | --- | --- |
| 38 | `p38-copy-y` | |  |
| 38 | `c38-copy` | | `reversed_axis` (`ambiguous` when the two readings disagree), `origin_unchanged` |
| 38 | `s-plane-PS38`, `s-surface-S38` | | setup steps that make the projection surface, planned only with `"construct": true`; any outcome but success stopped the run |
| 38 | `p38-project-y` | |  |
| 38 | `c38-project-names` | | `match_count`, `source_name_kept` |
| 38 | `c38-project-point` | | `moved_along` |
| 39 | `c39-cloud` | | `points_count` |
| 39 | `p39-sizes-absent`, `c39-sizes-absent` | | `match_count` |
| 39 | `p39-sizes-given`, `c39-sizes-given` | | `match_count` |
| 40 | `p40-file-absent` | | `json_file_exists_after`, `json_file_created_or_changed` |
| 40 | `p40-file-existing` | | `json_file_exists_after`, `json_file_created_or_changed` |
| 41 | `p41-zxz` | | `first_rz_matches`, `middle_matches`, `second_rz_matches`, `rz_outputs_equal`, `reconstructs_input`, `translation_zero` |
| 41 | `p41-zyz` | | as for `p41-zxz` |
| 42 | `p42-link-get` | | outputs retrieved, or `result-mapping-failed` (an unknown outcome that stopped P2) |
| 43 | `c43-active-collection` | | `active_collection_matches_fixture` |
| 43 | `p43-last-index` | | `index_is_last`, `index_is_other`, `instrument_is_last`, `instrument_is_other`, `outputs_equal`; or, when the active collection was not confirmed, `fixture_comparison` = `inconclusive` and `outputs_equal`. A failed step has none of these, and its hypotheses are then not an answer |
| 44 | `p44-objects-highlight` | | checkpoint answer, as recorded |
| 44 | `p44-objects-clear` | | checkpoint answer, as recorded |
| 44 | `p44-relationships-highlight` | | checkpoint answer, as recorded |
| 44 | `p44-relationships-clear` | | checkpoint answer, as recorded |
| 45 | `p45-relationship` | |  |
| 45 | `c45-auto-vectors` | | `match_count`, `prefix_then_space`, `prefix_then_name` |
| 46 | `p46-suffix-absent` | | `group_count`, `names_start_with_source` |
| 46 | `p46-suffix-default` | | `group_count`, `names_start_with_source`, `equals_skipped_setter_result` |
| 46 | `c46-point-suffix-absent` | | `element_count` |
| 46 | `c46-point-suffix-default` | | `element_count`, `equals_skipped_setter_result` |
| 46 | `c46-callouts-before`, `p46-scale-absent`, `p46-scale-default`, `c46-callouts-after` | | callout counts and checkpoint answers; the scale itself is not read |
| 47 | `p47-cloud`, `p47-relationship` | | each must be MP code 2, or the run stopped |
| 47 | `c47-initial` | | if it succeeded: per list `<list>_count` and `<list>_match_control`, and `variation_succeeded`, which is false when present (no Set step precedes it); if not: the per-output retrieval statuses |
| 47 | each `p47-<case>` and `c47-<case>`, in the order below | | `c47-<case>`, if it succeeded: per list `<list>_count` and `<list>_match_control`, and `variation_succeeded`; if not: the per-output retrieval statuses, with whether the Set succeeded read from `p47-<case>`'s outcome |
| 48 | `p48-shipped`, `c48-shipped` | | `match_count` |
| 48 | `p48-omit-bounding`, `c48-omit-bounding` | | `match_count` |
| 48 | `p48-omit-seed`, `c48-omit-seed` | | `match_count` |
| 48 | `p48-omit-type`, `c48-omit-type` | | `match_count` |
| 49 | `p49-geometry` | | must be MP code 2, or the run stopped |
| 49 | `p49-shipped` | |  |
| 49 | `p49-relationship` | |  |
| 49 | `p49-feature-shipped` | |  |
| 49 | `p49-feature-typed` | |  |

Probe 47's 15 cases, in the order they run, all on the harness geometry
relationship `R47`:

1. `shipped`: all four lists, the shipped sequence, with the ignore-empty flag true.
2. `omit-individual-points-ignore`, `empty-individual-points-ignore`,
   `omit-individual-points-keep` and `empty-individual-points-keep`: the
   `Individual Points` setter skipped (`omit`) or sent with no items (`empty`), with
   the flag true (`ignore`) or false (`keep`).
3. `omit-point-groups-ignore`, `empty-point-groups-ignore`,
   `omit-point-groups-keep` and `empty-point-groups-keep`: the same for
   `Point Groups`.
4. `only-point-groups`, `only-individual-points`, `only-point-clouds`,
   `only-objects`, `only-point-groups-objects` and `only-point-groups-again`: only
   the named lists sent and the other list setters skipped in the same step, with
   the flag true.

Each case starts from what the cases before it left.

Only a read-back that succeeds supplies the per-list counts and flags and
`variation_succeeded`. A read-back that does not succeed (`MpFailed` or
`OutputRetrievalFailed`; the run went on) records neither: give its outcome and the retrieval status of each output it lists. For a case read-back, read whether the Set succeeded from the preceding `p47-<case>` step's outcome; `c47-initial` has no preceding Set step. Never fill in a count or flag that the
record does not give.

Any value the records give as `withheld` (a code, field name or enum value this
build does not list or define), with its step:

## Answers

One line per probe, in plain words, from the observations above. Say what the
records show and what they do not.

- Probe 38:
- Probe 39:
- Probe 40:
- Probe 41:
- Probe 42:
- Probe 43:
- Probe 44:
- Probe 45:
- Probe 46:
- Probe 47:
- Probe 48:
- Probe 49:

## Postflight and process observations

As in the session 4 template: per run, what postflight stopped (after P1 and P2,
the server that run started; after W1, nothing), each state check's lines, the
follow-up recording after a failed state check, and the `process-observation`
record's final snapshot status, `spatial_analyzer_listed_in_final_snapshot` and
residual. After P1, whether the `briosa-probe-40-*` folders were deleted unopened
(E7).

- Whether a license prompt appeared, in which run and step, and the record's
  `superseded_stop_reason`, if any:
- Every residual: unresolved, or stopped by the maintainer's decision between runs
  (label, time, decision):
- At the end: no Briosa or SDK process, or the list of unresolved residuals and of
  what was stopped:

## Not run

Every planned item that did not run, with its reason (fixture missing, declined,
not authorized, stopped, abandoned, license prompt), and every probe left not run
when its run stopped (F1). Always list the items the runbook does not prepare:
probe 50, probe 42's set-back step, and the picture scale comparison of probe 46.

## Follow-up

- #546:

These are observations of one bounded session on one machine, not vendor guarantees.
