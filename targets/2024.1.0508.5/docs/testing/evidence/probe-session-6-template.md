# SA 2024.1.0508.5 licensed probe session 6 — TEMPLATE

**This is a template, not evidence.** Copy it to
`probe-session-6-2024.1.0508.5-<yyyy-mm-dd>.md`, fill in every field from the
harness records and the session notes, and delete this paragraph. Follow the
[session 6 runbook](../licensed-probe-session.md#licensed-session-6-573).

Never write a returned value, a fixture name or value from the manifest, a file
path or file content, a process id, a user or machine name, license data, or any
text copied from a dialog. Write counts, flags, enum names, MP codes, times, listed
diagnostic codes (`withheld` where the record says so) and the closed checkpoint
words. Write "not run" with its reason for anything that did not run. A step
recorded as `prerequisite-not-met` was never sent: write that, never a pass and
never an answer. Nothing here is transferred from the SA 2026.1.0529.7 record.

## Session

| Field | Value |
| --- | --- |
| Date (UTC) and runs | |
| Authorization | the maintainer's go-ahead for S6-P1, S6-W1 and S6-P2, each as given, or which was not given |
| Agreed rules | the date the proposed rules and decisions G1 to G8 were agreed on #573, and any that differ from the runbook |
| Exclusive-use reservation (session 4's D2) | the date the maintainer confirmed it for this session |
| Merge SHA and harness revision | |
| Package and SHA-256 | `briosa-<label>-sa-2024.1.0508.5-win-x64.zip`, with the label agreed in G2 |
| Activated SDK and connected SA identity | runtime-verified version; operator attestation alias (`sa-title-bar`, `sa-about-dialog`, `sa-installed-programs`, `sdk-file-version` or `installer-record`) |
| Axis name the build ships (probe 51) | for the frame copy and for the radial projection: signed or unsigned, from the S6-W1 dry run and record (the step with `variant.kind` `shipped`) |
| Operator | |

## Runs

| Run | Started–ended (UTC) | Result | Record |
| --- | --- | --- | --- |
| S6-P1 public 52, 54 | | completed / stopped (reason) / not run (reason) | `probe-277-public-api` |
| S6-W1 worker 51, 53 | | | `probe-277-worker` |
| S6-P2 public 55 | | | `probe-277-public-api` |

Server settings for S6-P1 and S6-P2: the admission arguments, the `InteractionMode`
setting and the execution watchdog each ran with.

A run that stopped is over (session 4's F1): list the probes it left not run.
Nothing from it was run again under the same authorization.

## Results

For each step, keep three things apart: whether it executed (outcome kind and
disposition), what was retrieved (MP code, outputs retrieved), and what the record
gives as observed afterwards. Write `prerequisite-not-met` for a step that was
never sent.

| Probe | Step | Outcome and MP code | Observations |
| --- | --- | --- | --- |
| 51 | `p51-frame`, `c51-frame` | | each must succeed, or the run stopped; `transform_captured` |
| 51 | `p51-copy-signed-x`, `c51-copy-signed-x` | | shipped or varied (`variant.kind`); `reversed_axis`, `origin_unchanged`, or `prerequisite-not-met` |
| 51 | `p51-copy-unsigned-x`, `c51-copy-unsigned-x` | | as above |
| 51 | `p51-copy-signed-y`, `c51-copy-signed-y` | | as above |
| 51 | `p51-copy-unsigned-y`, `c51-copy-unsigned-y` | | as above |
| 51 | `p51-copy-signed-z`, `c51-copy-signed-z` | | as above |
| 51 | `p51-copy-unsigned-z`, `c51-copy-unsigned-z` | | as above |
| 51 | `s-plane-PS51`, `s-surface-S51`, `p51-active-collection` | | each must succeed, or the run stopped |
| 51 | `p51-parallel-y`, `c51-parallel-y` | | `projection` must be `parallel-y`, or the run stopped |
| 51 | `p51-radial-signed-x`, `c51-radial-signed-x` | | shipped or varied (`variant.kind`); `projection`, or `prerequisite-not-met` |
| 51 | `p51-radial-unsigned-x`, `c51-radial-unsigned-x` | | as above |
| 51 | `p51-radial-signed-y`, `c51-radial-signed-y` | | as above |
| 51 | `p51-radial-unsigned-y`, `c51-radial-unsigned-y` | | as above |
| 51 | `p51-radial-signed-z`, `c51-radial-signed-z` | | as above |
| 51 | `p51-radial-unsigned-z`, `c51-radial-unsigned-z` | | as above |
| 52 | `p52-zxz-first` | | `angles_readable`, `rotation_discriminates`, `convention`, `first_rz_matches`, `middle_matches`, `second_rz_matches`, `rz_outputs_equal`, `shipped_outputs_rebuild_input`, `translation_zero`, `second_rz_retrieval`, `matrix_candidate`, `matrix_second_matches_sent` |
| 52 | `p52-zxz-first-inverse` | | `complement_candidate`, `complement_rule`, `complement_agrees_with_matrix`, `rz_outputs_equal` |
| 52 | `p52-zxz-second`, `p52-zxz-second-inverse` | | as for the `first` rotation |
| 52 | `p52-zyz-first`, `p52-zyz-first-inverse` | | as above |
| 52 | `p52-zyz-second`, `p52-zyz-second-inverse` | | as above |
| 53 | `p53-relationship` | | must be MP code 2, or the run stopped |
| 53 | `p53-objects-highlight` | | checkpoint answer, as recorded; must be `highlights-2`, or the run stopped |
| 53 | `p53-objects-omit-clear` | | checkpoint answer and `operator_highlights_shown` |
| 53 | `p53-objects-rehighlight` | | checkpoint answer; must be `highlights-2`, or the run stopped |
| 53 | `p53-objects-named-clear-one` | | checkpoint answer and `operator_highlights_shown` |
| 53 | `p53-objects-empty-clear` | | checkpoint answer and `operator_highlights_shown` |
| 53 | `p53-objects-named-clear-all` | | checkpoint answer and `operator_highlights_shown` |
| 53 | the six `p53-relationships-*` steps, in the same order | | as for the object steps |
| 54 | `p54-import-harness-frames`, `c54-harness-frames` | | MP code 2 and `frame_count` 3, or the run stopped |
| 54 | `p54-export-frame-layout` | | `data_file_exists_after`, `data_file_created_or_changed`, `data_file_content_lines`; it must have written its file, or the run stopped |
| 54 | `p54-export-other-layout` | | the three file flags and `data_file_equals_control`; checkpoint answer |
| 54 | `p54-reimport-frame-layout`, `c54-reimport-frame-layout` | | `frame_count`, or `prerequisite-not-met` |
| 54 | `p54-import-frames-as-other`, `c54-import-frames-as-other` | | `frame_count`, or `prerequisite-not-met`; checkpoint answers |
| 54 | `p54-import-harness-other`, `c54-import-harness-other` | | as above |
| 54 | `p54-reimport-other-layout`, `c54-reimport-other-layout` | | as above |
| 55 | `p55-import-harness-frames`, `c55-harness-frames` | | MP code 2 and `frame_count` 3, or the run stopped |

Probe 55, one row per layout, by its number `<nn>` (never a file name):

| Layout | `p55-export-<nn>` | File flags and `data_file_equals_control` | `p55-import-<nn>` | `c55-count-<nn>` | `p55-import-frames-as-<nn>` | `c55-frames-as-<nn>` |
| --- | --- | --- | --- | --- | --- | --- |
| 36 (frame layout) | | | | | not planned | not planned |

Add the rows for 37 to 43 (frame layouts; the last two columns are not planned for
them) and for 01 to 35 and 44. Write `prerequisite-not-met` in a cell whose step
was never sent, and "not run" for every layout after a stop.

Any value the records give as `withheld` (a code, field name or enum value this
build does not list or define), with its step:

## Answers

One line per probe, in plain words, from the observations above. Say what the
records show and what they do not. `inconclusive`, `no-control`,
`invalid-comparison`, `other` and `prerequisite-not-met` are not answers, and a
failed step alone does not show that an operation cannot work.

- Probe 51, frame copy (which name the build shipped; signed and unsigned, per axis):
- Probe 51, radial projection (which name the build shipped; signed and unsigned, per axis):
- Probe 52 (shipped retrieval; matrix candidate; complement candidate):
- Probe 53 (objects; relationships):
- Probe 54:
- Probe 55 (frame layouts; other layouts, export and import separately):

## Postflight and process observations

As in the session 4 template: per run, what postflight stopped (after S6-P1 and
S6-P2, the server that run started; after S6-W1, nothing), each state check's
lines, the follow-up recording after a failed state check, and the
`process-observation` record's final snapshot status,
`spatial_analyzer_listed_in_final_snapshot` and residual. After each public run,
whether its `briosa-probe-54-*` folder was deleted unopened (G6).

- Whether a license prompt appeared, in which run and step, and the record's
  `superseded_stop_reason`, if any:
- Every residual: unresolved, or stopped by the maintainer's decision between runs
  (label, time, decision):
- At the end: no Briosa or SDK process, or the list of unresolved residuals and of
  what was stopped:

## Not run

Every planned item that did not run, with its reason (declined, not authorized,
stopped, abandoned, license prompt), and every probe left not run when its run
stopped (F1). Always list what the runbook's
[Not answered by session 6](../licensed-probe-session.md#not-answered-by-session-6)
table names.

## Follow-up

- #551:
- #554:
- #555:
- #558:
- #573:

These are observations of one bounded session on one machine, not vendor guarantees.
