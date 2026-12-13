# SA 2024.1.0508.5 licensed probe session 6, 2026-12-13

[Session 6 procedure](../licensed-probe-session.md#licensed-session-6-573) · [Tracking issue](https://github.com/spatialanalyzer/briosa/issues/573)

The single-object selector returned the same plane and its type under both
filters. In the worker check, omitting the list setter cleared the visible
object and relationship highlights. Four forward Euler decompositions
repeated the first Z angle.
The relationship read returned individual points. Three other getters refused.
Frame handedness, radial projections and the proposed frame-file restrictions
remain unresolved.

## Session

All times below are UTC on 13 December 2026. These observations apply only to
SpatialAnalyzer 2024.1.0508.5 on this machine. The evidence comes from this
target's own public and worker records, checkpoints and process observations.

| Field | Record |
| --- | --- |
| Authorization and exclusive use | The maintainer approved checks on both exact releases on 13 December, including the separate read and two-filter selection. They reserved the desktop on that date. They renewed the reservation for this release and delegated both selections and all highlight observations to the operator. |
| Rules | G1–G9 were the proposed rules. The maintainer approved the scope and operating changes on 13 December. The record below gives the settings used and any departures from the plan. One fresh scratch job at a time. The maintainer handled elevation. |
| Server and harness | [`224ba9b084dd7d2db66ab1b6edde8c94c72ce2cb`](https://github.com/spatialanalyzer/briosa/commit/224ba9b084dd7d2db66ab1b6edde8c94c72ce2cb), build `0.13.0-probe-s6` |
| Package | `briosa-0.13.0-probe-s6-sa-2024.1.0508.5-win-x64.zip` |
| Package SHA-256 | `E7D0B115585F5A6C19F4C8C031E8573F519662F14B49A9B1E09CEF6111D5650F` |
| Identity | Connected SA 2024.1.0508.5 was runtime-verified in every run. Each worker record also reports the runtime-verified activated SDK 2024.1.0508.5. Public runs reached readiness with an activated SDK attestation configured for 2024.1.0508.5 (`sdk-file-version`). Their harness records do not independently report the activated SDK version or which evidence established it. No connected SA attestation was used. |
| SDK registration | The original registration was 2026.1.0529.7 at 18:05:21. The maintainer approved elevation to register 2024.1.0508.5 for this target. After the 2024 runs it was **restored and verified** as 2026.1.0529.7 at 20:39:43. |
| Axis labels in this build | Unsigned for the frame copy, signed for radial projection. These are the shipped variants in the dry plan and worker record. |
| Temporary space | Each public attempt had its own new, empty working folder. No public run used a frame file or created a frame folder. |

## Runs

The table gives harness times. Public runs use the `probe-277-public-api`
record and worker runs use `probe-277-worker`. The stopped selection
attempt opened the session. The completed selection closed it. The table includes
separately approved subsets of the original plans. Each stopped job was
discarded. No call with unknown completion was repeated.

The monitor was a local check of process and window state for this
session. It could raise the operator stop file. A monitor stop alone
does not identify a dialog or establish the outcome of an MP step.

| Run | Phase and probes | Start–end | Outcome |
| --- | --- | --- | --- |
| S6-P3 first | Public 57 | 20:18:24–20:23:26 | Stopped, `operator-checkpoint-not-confirmed` |
| S6-P4 | Public 52 | 20:26:46–20:26:48 | Completed, 37 setup and 8 probe steps |
| S6-W2 | Worker 56 | 20:28:08–20:28:11 | Completed, 26 setup and 2 probe steps |
| S6-W1 | Worker 51, 53 | 20:29:28–20:29:32 | Stopped, `operator-stop-signal` |
| S6-W3 | Worker 53 | 20:31:54–20:34:58 | Completed, 26 setup and 15 probe steps |
| S6-P3 second | Public 57 | 20:36:58–20:39:02 | Completed, 37 setup and 2 probe steps |

Every public run used loopback, `InteractionMode=Unchanged`, a 120 s quick
watchdog and a 150 s step deadline. S6-P3 used the `standard` profile with
only `construction_operations:make_collection_object_name_runtime_select=allow`,
a 30 min interactive watchdog and 300 s operator deadline. S6-P4 used
`device` with no override. Worker runs used no server.

By agreement, the operator ran probe 52 separately as S6-P4, without
frame imports. S6-W2 was independent. The first S6-P3 ended when the
before-checkpoint for `p57-select-concrete` expired. The harness refused
the call and did not reach `p57-select-any`. The operator stop file
appeared after that record. The recorded reason remained
`operator-checkpoint-not-confirmed`.

After S6-W1 stopped, the maintainer authorized two fresh jobs. S6-W3
contained only the highlight check and its setup. The second S6-P3 paired
both filters on a new job. All shared setup calls from the stopped jobs
had completed. The only stop files were for the first S6-P3 and S6-W1.
There was no superseded reason.

When an MP code appears below, both `ExecuteStep` and result retrieval
returned true. Worker successes have disposition `Completed`. Successful
public replies have gRPC OK and no disposition field.

Each public run had 37 guard and setup steps. All worker runs shared 26.
S6-W1 also set up the plane and surface for probe 51, for a total of
28 guard and setup steps in that run. All of these returned MP code 2.
No diagnostic, field or enum value was recorded as `withheld`.

## Single-object selection (57)

The S6-P3 dry plan showed `GetObjectNameArg` for the single output.
In the completed run the designated operator selected the same plane
once per filter by double-clicking its tree entry while the requested
selection was pending.

| Attempt and step | Before | Outcome | After | `selected_identity_matches` | `returned_type_matches` |
| --- | --- | --- | --- | --- | --- |
| First · `p57-select-concrete` |  | Refused by harness, unsent |  |  |  |
| First · `p57-select-any` |  | Not run |  |  |  |
| Second · `p57-select-concrete` | `none` | Succeeded, MP 2, output retrieved | `none` | true | true |
| Second · `p57-select-any` | `none` | Succeeded, MP 2, output retrieved | `none` | true | true |

The second run passed all four checkpoints and both calls. The actual
type matched the concrete plane type even with the any-type filter.
This checks one plane. It provides no result for a different object,
another type or the list selector.

## Euler rotations (52)

Each of the eight public calls succeeded with MP 2 and all six outputs
retrieved. The tested revision returned the SDK's second Z reading
directly. The matrix and inverse columns describe checks by the harness.

| Forward and inverse step pair | Convention | Second Z retrieval | Shipped angles rebuild input | Matrix candidate | Inverse complement candidate |
| --- | --- | --- | --- | --- | --- |
| `p52-zxz-first`, `p52-zxz-first-inverse` | `as-sent` | `repeats-first` | `no` | `verified` | `verified` |
| `p52-zyz-first`, `p52-zyz-first-inverse` | `as-sent` | `repeats-first` | `no` | `verified` | `verified` |
| `p52-zxz-second`, `p52-zxz-second-inverse` | `as-sent` | `repeats-first` | `no` | `verified` | `verified` |
| `p52-zyz-second`, `p52-zyz-second-inverse` | `as-sent` | `repeats-first` | `no` | `verified` | `verified` |

On all four forward calls, `angles_readable`, `rotation_discriminates`,
`first_rz_matches`, `middle_matches`, `rz_outputs_equal`, `translation_zero`
and `matrix_second_matches_sent` were true. `second_rz_matches` was false.
Only the as-sent convention matched. The calculated second angle rebuilt
the rotation.

For each inverse, `angles_readable`, `translation_zero`, `rz_outputs_equal`,
`inverse_angles_rebuild_inverse` and `complement_agrees_with_matrix` were
true. The complement rule was `supplement-of-first`. This revision checked
the inverse first and middle angles with a calculated final angle. It did
not record a check of the three returned inverse angles together. The
calculation agreed with the inverse controls. Returning a calculated
second Z angle from the public operations remains a candidate fix.
This session did not test that mapping.

There was no positional lookup or search for another SDK getter. Equal Z
angles and middle angles of 0° or 180° were outside this experiment.

## Frame copies and projections (51)

S6-W1 sent 41 calls. All 41 completed. Of these, 38 succeeded with MP 2
and three failed with MP 3 (`MpFailed`, `mp-command-failed`).
`p51-frame` and `c51-frame` succeeded and the reference transform was
retrieved with `transform_captured=true`.

| Axis | Shipped unsigned copy and read | `origin_unchanged` | `reversed_axis` | Signed comparison | Read of signed copy |
| --- | --- | --- | --- | --- | --- |
| X | `p51-copy-unsigned-x` MP 2, `c51-copy-unsigned-x` MP 2 | true | `other` | `p51-copy-signed-x` MP 3 | `c51-copy-signed-x` `prerequisite-not-met` |
| Y | `p51-copy-unsigned-y` MP 2, `c51-copy-unsigned-y` MP 2 | true | `none` | `p51-copy-signed-y` MP 3 | `c51-copy-signed-y` `prerequisite-not-met` |
| Z | `p51-copy-unsigned-z` MP 2, `c51-copy-unsigned-z` MP 2 | true | `other` | `p51-copy-signed-z` MP 3 | `c51-copy-signed-z` `prerequisite-not-met` |

The unsigned operations accepted each label. No read identified the
requested single-axis reversal in the working transform. `other` and
`none` do not establish what happened to handedness. None of the three
reads marked `prerequisite-not-met` was sent.

The plane, surface and active-collection steps and `p51-parallel-y`
succeeded with MP 2. While the parallel call was pending, the monitor
reported `attention-required` and raised the stop file. The precise
trigger was not recorded. The harness kept the completed result.
The record has `operator-stop-signal`
with no superseded reason. The following 28 steps were not run.

- `c51-parallel-y` was never sent, so the control point was not verified.
- No signed or unsigned radial request or point read ran on X, Y or Z.
- All 15 probe 53 steps were unsent in this job. The maintainer approved
  an independent highlight-only run. It repeated no axis or projection call.

This leaves the shipped signed radial binding unverified. The probe also
cannot distinguish a missing point from one with a different name after
a failed read, locate a point classified as `other`, establish what a
failed step left behind or answer for negative axes or different builds.

## Highlight controls (53)

S6-W3 ran `--phase worker --probe 53` alone. On the new job
`p53-relationship` succeeded
with MP 2. Each row gives the recorded visual checkpoint and the flags
for the indicated step. `Succeeded` means MP 2 and `Completed`.
`ArgumentRejected` means `sdk-argument-rejected` at the list setter,
`NotStarted`, with no MP code.

| Step | Outcome | `highlights_before` | Checkpoint | `operator_highlights_shown` | `clear_effect` |
| --- | --- | --- | --- | --- | --- |
| `p53-objects-highlight-first` | `Succeeded` |  | `none highlights-1-first` | `1-first` |  |
| `p53-objects-highlight-second` | `Succeeded` | `1-first` | `none highlights-2` | `2` |  |
| `p53-objects-omit-clear` | `Succeeded` | `2` | `none highlights-0` | `0` | `cleared-all-shown` |
| `p53-objects-rehighlight` | `Succeeded` | `0` | `none highlights-2` | `2` |  |
| `p53-objects-named-clear-one` | `Succeeded` | `2` | `none highlights-1-second` | `1-second` | `cleared-first-kept-second` |
| `p53-objects-empty-clear` | `ArgumentRejected` | `1-second` | `none highlights-1-second` | `1-second` | `not-evaluated` |
| `p53-objects-named-clear-all` | `Succeeded` | `1-second` | `none highlights-0` | `0` | `cleared-all-shown` |
| `p53-relationships-highlight-first` | `Succeeded` |  | `none highlights-1-first` | `1-first` |  |
| `p53-relationships-highlight-second` | `Succeeded` | `1-first` | `none highlights-2` | `2` |  |
| `p53-relationships-omit-clear` | `Succeeded` | `2` | `none highlights-0` | `0` | `cleared-all-shown` |
| `p53-relationships-rehighlight` | `Succeeded` | `0` | `none highlights-2` | `2` |  |
| `p53-relationships-named-clear-one` | `Succeeded` | `2` | `none highlights-1-second` | `1-second` | `cleared-first-kept-second` |
| `p53-relationships-empty-clear` | `ArgumentRejected` | `1-second` | `none highlights-1-second` | `1-second` | `not-evaluated` |
| `p53-relationships-named-clear-all` | `Succeeded` | `1-second` | `none highlights-0` | `0` | `cleared-all-shown` |

With the highlight flag false, omitting the setter cleared both visible
highlights in each group. The named controls left only the second and then
cleared it. For both explicit empty setters, `clear_not_evaluated_because`
was `step-did-not-succeed` and `fixture_comparison` was `inconclusive`.
The observer still saw the second highlight. No effect is attributed to
the rejected request.

There is no independent highlight getter. These comparisons do not
establish what clears when nothing is visible, whether an older or
different list is retained, or what happens with the flag true and no
list. They do not cover Highlight Point. The omitted-setter sequence
was a worker variation. This session did not test a public operation
that omits the list setter.

## Relationship read on a fresh fit (56)

In S6-W2, `p56-plane` succeeded with MP 2. `p56-read` also completed
with MP 2. It recorded `OutputRetrievalFailed`, `Completed` and
`sdk-output-retrieval-failed`.

| Relationship type | Individual points | Point groups | Point clouds | Objects |
| --- | --- | --- | --- | --- |
| `retrieved` | `retrieved-nonempty` | `getter-refused` | `getter-refused` | `getter-refused` |

There was no empty or malformed reply in this read. The three refusals
leave the corresponding contents unknown. Even an empty decoded list
would not establish that the SDK replaced its initial buffer. The read
set the relationship name. No association update ran. The probe cannot
establish behavior after an update or when another list is populated.
No revised read mapping was tested.

## Frame files (54 and 55)

S6-P1 was not run. The maintainer excluded the import after a control
on 2026.1.0529.7 earlier that day stopped with unknown completion.
That event supplies no result on this target. S6-P4 ran
`--phase public-api --probe 52` alone.
No step of probe 54 was sent here.

No control established a frame count or a pair of ordered transforms.
There was no export or reimport of either the frame or comparison layout.
S6-P2 was not run because S6-P1 was excluded (decision G3).
For all layouts 01–44, export, import, counts and both
frame reads in that sweep are untested. There is no basis here to narrow
the layout domain in either direction.

The procedure also leaves open cross-layout reads, length units, other
rotations, contents beyond the file flags, and imports with no matching
export. It has no independent field check outside layouts 36 and 01.
Other delimiters, headers and appending are outside the plan.

## Postflight

Each of the six preflights passed with one exact SA instance, zero Briosa
processes and zero SDK processes. Each initial process snapshot was
complete with one SA and no residual. Public postflight stopped only the
server for that run. Worker runs had no server. Checks after a stop began
with observation only. The maintainer had delegated routine scratch cleanup. Both stopped
jobs had no outstanding call.

In the table, **clear** means the state check passed with one SA, zero
Briosa processes and zero SDK processes. A **settled** final observation
had a complete snapshot with `spatial_analyzer_listed_in_final_snapshot`
equal to 0 and no residual.

| Run | Postflight while SA was open | After exit |
| --- | --- | --- |
| S6-P3 first | clear | settled 20:25:27 |
| S6-P4 | clear | settled 20:27:14 |
| S6-W2 | clear | settled 20:28:38 |
| S6-W1 | clear | settled 20:30:21 |
| S6-W3 | clear | settled 20:35:25 |
| S6-P3 second | clear | settled 20:39:30 |

At the first S6-P3 stop the observation showed one SA plus the server,
worker and SDK. After stopping the owned server the state check was clear.
At the S6-W1 stop the observation showed one SA and no residual. All
after-exit observations settled on the first complete snapshot.
There was no frame folder to remove.

No license prompt was reported. No dialog was dismissed during a run.
The scratch jobs were discarded without saving. The final session check
found no SpatialAnalyzer, Briosa or SDK process.

## Decisions and remaining gaps

- [Single-object selection](https://github.com/spatialanalyzer/briosa/issues/543) passed for the plane with both filters.
- [Axis mapping](https://github.com/spatialanalyzer/briosa/issues/551) has MP evidence for the unsigned copies. Keep the parallel and radial bindings unchanged. Handedness and the radial comparison remain open.
- [Euler angles](https://github.com/spatialanalyzer/briosa/issues/554) have a reconstruction candidate for ZXZ and ZYZ. Require the returned angles to rebuild the input.
- [Highlight clearing](https://github.com/spatialanalyzer/briosa/issues/555) supports the tested worker sequence for clearing all highlights with the flag set to `false`.
- [Relationship data](https://github.com/spatialanalyzer/briosa/issues/556) needs separate treatment of populated and refused outputs. Preserve the refusals.
- [Frame layouts](https://github.com/spatialanalyzer/briosa/issues/558) remain unrestricted by this experiment.
- [Session 6](https://github.com/spatialanalyzer/briosa/issues/573) ended with the gaps above. The records confer no authority to repeat a stopped call.
