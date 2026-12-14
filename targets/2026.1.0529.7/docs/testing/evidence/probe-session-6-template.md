# SA 2026.1.0529.7 licensed probe session 6 — TEMPLATE

**This is a template, not evidence.** Copy it to
`probe-session-6-2026.1.0529.7-<yyyy-mm-dd>.md`, fill in every field from the
harness records and the session notes, and delete this paragraph. Follow the
[session 6 runbook](../licensed-probe-session.md#licensed-session-6-573).

Never write a returned value, a fixture name or value from the manifest, a file
path, a folder or file name, file content or a hash of it, a process id, a user or
machine name, license data, or any text copied from a dialog. Write counts, flags,
enum names, MP codes, times, listed diagnostic codes (`withheld` where the record
says so) and the closed checkpoint words. Write "not run" with its reason for
anything that did not run. A step recorded as `prerequisite-not-met` was never
sent: write that, never a pass and never an answer. Nothing here is transferred
from the SA 2024.1.0508.5 record.

Only a measurement that succeeded and can tell the possible answers apart supports
a conclusion. Where a step failed, was rejected or was never sent, or a flag is
missing or says the observation is not usable, write what the record holds and
leave the question open.

## Session

| Field | Value |
| --- | --- |
| Date (UTC) and runs | |
| Authorization | date and scope of the maintainer's approval, including the targets, runs and operator |
| Agreed rules | date of agreement on the applicable rules and decisions G1 to G9, including any changes to the proposed procedure |
| Exclusive-use reservation (session 4's D2) | the date the maintainer confirmed it for this session |
| Merge SHA and harness revision | |
| Package and SHA-256 | `briosa-<label>-sa-2026.1.0529.7-win-x64.zip`, with the label agreed in G2 |
| Activated SDK and connected SA identity | runtime-verified version; operator attestation alias (`sa-title-bar`, `sa-about-dialog`, `sa-installed-programs`, `sdk-file-version` or `installer-record`) |
| SDK registration before the session | the release the SDK application class pointed at, and when it was read; never a path |
| SDK registration after the session | exactly one of: `unchanged` (read again, still that release, and the session did not change it); `restored and verified` (the session changed it, it was set back, and a new read shows the original release); `unresolved` (not read again, or it shows another release). With when it was read |
| Axis name the build ships (probe 51) | for the frame copy and for the radial projection: signed or unsigned, from the S6-W1 dry run and record (the step with `variant.kind` `shipped`) |
| Dedicated temporary folder | whether each public run used a new, empty folder of its own: yes or no, never where |
| Operator | |

## Runs

| Run | Started–ended (UTC) | Result | Record |
| --- | --- | --- | --- |
| S6-P1 public 52, 54 | | completed / stopped (reason) / not run (reason) | `probe-277-public-api` |
| S6-W1 worker 51, 53 | | | `probe-277-worker` |
| S6-W2 worker 56 | | | `probe-277-worker` |
| S6-P2 public 55 | | | `probe-277-public-api` |
| S6-P3 public 57 | | | `probe-277-public-api` |

Server settings for S6-P1, S6-P2 and S6-P3: the admission arguments, the `InteractionMode`
setting and the execution watchdog each ran with.

A stopped run is over (session 4's F1). List the probes left unrun. Before a
later run, record the maintainer's decision for each shared step with unknown completion.
The session approval alone never permits a repeat.

Operator stop, per run: whether the stop file was created. If it was: the record's
stop reason (`operator-stop-signal`), its `superseded_stop_reason` if any, the step
the run stopped at (or shutdown if no step was pending), and any affected step's
recorded disposition. Indicate whether it was never sent, completed with
its own outcome, or completion unknown (`operator-stop-while-pending`). Never what
was on screen. No dialog was dismissed during any run: yes, or the step where one
was and who decided it.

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
| 51 | `p51-radial-signed-x`, `c51-radial-signed-x` | | shipped or varied (`variant.kind`); `projection`, or `prerequisite-not-met`. When the projection succeeded and its read failed, write "read failed: made no point or made one under another name", never a place |
| 51 | `p51-radial-unsigned-x`, `c51-radial-unsigned-x` | | as above |
| 51 | `p51-radial-signed-y`, `c51-radial-signed-y` | | as above |
| 51 | `p51-radial-unsigned-y`, `c51-radial-unsigned-y` | | as above |
| 51 | `p51-radial-signed-z`, `c51-radial-signed-z` | | as above |
| 51 | `p51-radial-unsigned-z`, `c51-radial-unsigned-z` | | as above |
| 52 | `p52-zxz-first` | | `angles_readable`, `rotation_discriminates`, `convention`, `first_rz_matches`, `middle_matches`, `second_rz_matches`, `rz_outputs_equal`, `shipped_outputs_rebuild_input`, `translation_zero`, `second_rz_retrieval`, `matrix_candidate`, `matrix_second_matches_sent` |
| 52 | `p52-zxz-first-inverse` | | `angles_readable`, `translation_zero`, `rz_outputs_equal`, `shipped_outputs_rebuild_input`, `inverse_angles_rebuild_inverse`, `complement_candidate`, `complement_rule`, `complement_agrees_with_matrix` |
| 52 | `p52-zxz-second`, `p52-zxz-second-inverse` | | as for the `first` rotation |
| 52 | `p52-zyz-first`, `p52-zyz-first-inverse` | | as above |
| 52 | `p52-zyz-second`, `p52-zyz-second-inverse` | | as above |
| 53 | `p53-relationship` | | must be MP code 2, or the run stopped |
| 53 | `p53-objects-highlight-first` | | checkpoint answer, as recorded; must be `highlights-1-first`, or the run stopped |
| 53 | `p53-objects-highlight-second` | | checkpoint answer; must be `highlights-2`, or the run stopped; `highlights_before` |
| 53 | `p53-objects-omit-clear` | | `variant.kind` from this run, checkpoint answer, `operator_highlights_shown`, `highlights_before`, `clear_effect` and, when it is `not-evaluated`, `clear_not_evaluated_because` |
| 53 | `p53-objects-rehighlight` | | checkpoint answer; must be `highlights-2`, or the run stopped; `highlights_before` |
| 53 | `p53-objects-named-clear-one` | | as for `p53-objects-omit-clear` |
| 53 | `p53-objects-empty-clear` | | record its own `variant.kind` and the same observations as for `p53-objects-omit-clear` |
| 53 | `p53-objects-named-clear-all` | | as for `p53-objects-omit-clear` |
| 53 | the seven `p53-relationships-*` steps, in the same order | | as for the object steps |
| 54 | `p54-import-harness-frames`, `c54-harness-frames` | | MP code 2 and `frame_count` 3, or the run stopped |
| 54 | `c54-harness-frame-1`, `c54-harness-frame-2` | | `frame_reading`, `frame_is`, `frame_position`, `frame_rotation`, `frame_data` and `control_pair_verified`. Only first/second or second/third in order can enable later frame reads |
| 54 | `p54-export-frame-layout` | | `data_file_exists_after`, `data_file_created_or_changed`, `data_file_content_lines`, `data_file_written_by_step` (must be `true`, or the run stopped), `data_file_fields`, `data_file_positions`, `data_file_frame_names` |
| 54 | `p54-export-other-layout` | | the same file flags, without the frame names, and `data_file_equals_control`; checkpoint answer |
| 54 | `p54-reimport-frame-layout`, `c54-reimport-frame-layout` | | `frame_count`, or `prerequisite-not-met` |
| 54 | `c54-reimport-frame-layout-frame-1`, `c54-reimport-frame-layout-frame-2` | | the frame flags, or `prerequisite-not-met` |
| 54 | `p54-import-harness-other`, `c54-import-harness-other` | | `frame_count`, or `prerequisite-not-met`; checkpoint answers |
| 54 | `c54-import-harness-other-frame-1`, `c54-import-harness-other-frame-2` | | the frame flags, or `prerequisite-not-met` |
| 54 | `p54-reimport-other-layout`, `c54-reimport-other-layout` | | `frame_count`, or `prerequisite-not-met`; checkpoint answers |
| 54 | `c54-reimport-other-layout-frame-1`, `c54-reimport-other-layout-frame-2` | | the frame flags, or `prerequisite-not-met` |
| 55 | `p55-import-harness-frames`, `c55-harness-frames` | | MP code 2 and `frame_count` 3, or the run stopped |
| 55 | `c55-harness-frame-1`, `c55-harness-frame-2` | | the frame flags and `control_pair_verified`. Unless the pair passed, no later frame was read |

Probe 55, one row per layout, by its number `<nn>` (never a file name):

| Layout | `p55-export-<nn>` | `data_file_written_by_step`, `data_file_content_lines`, `data_file_equals_control` | `p55-import-<nn>` | `c55-count-<nn>` | `c55-frame-1-<nn>` | `c55-frame-2-<nn>` |
| --- | --- | --- | --- | --- | --- | --- |
| 36 (frame layout; also `data_file_fields`) | | | | | | |

Add the rows for 37 to 43 (frame layouts) and for 01 to 35 and 44 (`data_file_fields`
also for 01). In the two frame columns write `frame_is` and `frame_data`. Write
`prerequisite-not-met` in a cell whose step was never sent, and "not run" for every
layout after a stop. An export that failed or wrote no file has no import: its
import direction is unanswered, and when it is layout 36 the other rows have no
control to compare with (`no-control`).

Any value the records give as `withheld` (a code, field name or enum value this
build does not list or define), with its step:

### Probe 56 on the fresh plane

For `p56-plane` and `p56-read` record the dispositions and MP codes. For `p56-read` copy only the
getter categories. Leave missing or withheld observations unresolved. Do not
include a name, value, list size or sample entry. A `value-malformed` result is inconclusive
about list contents. A `retrieved-empty` result cannot show whether the SDK
replaced the initial empty array.

| Relationship type | Individual points | Point groups | Point clouds | Objects |
| --- | --- | --- | --- | --- |
| | | | | |

### Probe 57 on the harness plane

First write the getter the S6-P3 dry run printed for `Resultant Collection Object
Name`. For each step copy the outcome kind, MP code and disposition, the two
checkpoint answers and the two flags, as the record gives them. gRPC OK supplies no disposition.
Leave an unreported disposition blank. Do not include the
selected name, the prompt or anything else of the reply. A step that failed, was
not sent or did not return has no flags: leave them unresolved, and never answer
one filter from the other filter's step.

| Step | Before | Outcome, MP code and disposition | After | `selected_identity_matches` | `returned_type_matches` |
| --- | --- | --- | --- | --- | --- |
| `p57-select-concrete` | | | | | |
| `p57-select-any` | | | | | |

## Answers

One line per probe, in plain words, from the observations above. Say what the
records show and what they do not. `inconclusive`, `other-value`, `no-control`,
`invalid-comparison`, `other`, `not-evaluated`, `not-attributed`, `unverified`,
`not-compared` and `prerequisite-not-met` are not answers, and neither is
`not-as-expected` on a control. A failed step alone does not show that an operation
cannot work, and what was on disk or on screen after a failed step is not
attributed to it.

- Probe 51, frame copy (which name the build shipped; signed and unsigned, per axis):
- Probe 51, radial projection (which name the build shipped; signed and unsigned, per axis; a read that failed after a projection that succeeded is "no point, or a point under another name", not a place):
- Probe 52 (shipped retrieval; matrix candidate; complement candidate, with its rule; only from steps whose `convention` is one reading):
- Probe 53 (objects; relationships; per clearing step its `clear_effect`, and for each `not-evaluated` its reason):
- Probe 54 (frame layout; other layout; export and import separately, each only from a file its own layout wrote):
- Probe 55 (frame layouts; other layouts; export and import separately; which layouts have no import because their export wrote no file):
- Probe 56 (which lists were retrieved with no entries, populated, refused or unreadable after MP code 2, and which remain unresolved. A result of `retrieved-empty` does not establish whether the SDK wrote the list):
- Probe 57 (pass only when the run completed, all four checkpoints recorded `none` and both steps recorded MP code 2 and both flags `true`. On a stop, retain the results for each filter and explain what stays open):

## Postflight and process observations

As in the session 4 template: per run, what postflight stopped (after S6-P1, S6-P2
and S6-P3, the server that run started; after S6-W1 and S6-W2, no server), each state check's
lines, the follow-up recording after a failed state check, and the
`process-observation` record's final snapshot status,
`spatial_analyzer_listed_in_final_snapshot` and residual. After an operator stop
or a license prompt, postflight's license exception applied: nothing was stopped
or closed, and only read-only observations were taken.

- After each public run: whether the one folder the harness named when it ended
  was deleted, unopened, after SA was closed, and that nothing else was deleted
  (G6). Never its name. S6-P3 names no folder:
- Whether a license prompt appeared, in which run and step, and the record's
  `superseded_stop_reason`, if any:
- Every residual: unresolved, or stopped by the maintainer's decision between runs
  (label, time, decision):
- At the end: no Briosa or SDK process, or the list of unresolved residuals and of
  what was stopped:

## Not run

Every planned item that did not run, with its reason (declined, not authorized,
stopped, abandoned, license prompt, operator stop), and every probe left not run
when its run stopped (F1). Always list what the runbook's
[Not answered by session 6](../licensed-probe-session.md#not-answered-by-session-6)
table names.

## Follow-up

- #543:
- #551:
- #554:
- #555:
- #556:
- #558:
- #573:

These are observations of one bounded session on one machine, not vendor guarantees.
