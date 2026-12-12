# SA 2026.1.0529.7 licensed probe session 5 — 2026-12-11

This record summarizes licensed probe session 5 ([#546](https://github.com/spatialanalyzer/briosa/issues/546)) on 2026-12-11 local time (2026-12-12 UTC), with a fresh licensed SpatialAnalyzer `2026.1.0529.7` instance for each run on this target, following the [session 5 runbook](../licensed-probe-session.md#licensed-session-5-546). Only this reviewed summary is committed; the raw harness records stay with the operator. It records step ids, outcomes, MP codes, counts, comparison flags, durations, enum names, listed diagnostic codes, and closed checkpoint words only—no returned values, raw arguments, fixture-manifest values, file or registry paths, process ids, job/collection/object names beyond the harness's own fixed fixture names, license details, or dialog text.

Nothing here is transferred from the SA `2024.1.0508.5` record.

## Session

| Field | Value |
| --- | --- |
| Date (UTC) and runs | 2026-12-12 UTC (2026-12-11 local date): `P1-local` (public API, probes 38, 39, 40, 41, 43, 44, 45, 46; completed) and `W1-local` (worker, probes 47, 48, 49; completed). `P2` (probe 42) was not run (`robot_link` fixture missing). |
| Authorization | Per-run authorizations for `P1-local` and `W1-local`: not recorded in the local run records. The maintainer approved the UAC prompt that registered the SA `2026.1.0529.7` SDK on 2026-12-11 local date before `P1-local`. `P2` was not run (`robot_link` fixture missing). |
| Agreed rules | Whether and when decisions E1 to E11 were agreed on `#546`: not recorded. Observed departures from the runbook defaults: SA `2026.1.0529.7` ran after SA `2024.1.0508.5` (E1); `P1-local` used the harness default 120 s step timeout rather than 150 s (E4); `projection_surface` was supplied in `P1-local` without a `construct` key (the locally modified harness constructed the surface whenever `projection_surface` was present, before the explicit `"construct": true` opt-in was added in [PR #570](https://github.com/spatialanalyzer/briosa/pull/570)); and `W1-local` ran 7 of probe 47's 15 cases, leaving the 8 single-omission and empty-list cases not run on this target. |
| Exclusive-use reservation (session 4's D2) | Not recorded. |
| Merge SHA and harness revision | Packages and base harness built from `06ef2fda3b05350b7f573e92c5b661139dd7948c` ([PR #547](https://github.com/spatialanalyzer/briosa/pull/547), Server 0.13.0 code); probe build `0.13.0-probe-s5`. Both runs (`P1-local` and `W1-local`) used a locally modified harness whose changes were reviewed and merged afterwards as [PR #570](https://github.com/spatialanalyzer/briosa/pull/570) (`afee6929b7456af2957a53cf5702f725e913461c`); details are given under [Harness provenance](#harness-provenance). |
| Package and SHA-256 | `briosa-0.13.0-probe-s5-sa-2026.1.0529.7-win-x64.zip`, SHA-256 `3118C6019DFED6ED0302CD04A57DE6FF8AAFE26D962013AE832A4E70507E04EA`. Extracted file-hash verification against `files.sha256` (875 entries): not recorded. |
| Activated SDK and connected SA identity | Public run (`P1-local`): the server command supplied operator attestation alias `sdk-file-version` for the activated SDK, the server log recorded `ActivatedSdkIdentitySource = RuntimeVerification` (`ExactMatch`) and `ConnectedSaIdentitySource = RuntimeVerification` (`ExactMatch`) at `worker-execution-ready`, the lifecycle record reported `ready_for_mp = true` and `connected_spatial_analyzer_identity.source = RUNTIME_VERIFICATION`, and the probe record reported `connected_sa_runtime_version = 2026.1.0529.7` (`RuntimeVerification`; public-API harness records leave activated-SDK fields null). Worker run (`W1-local`): the probe record reported `activated_sdk_version = 2026.1.0529.7` (`runtime-verified`, no attestation reference) and `connected_sa_runtime_version = 2026.1.0529.7` (`RuntimeVerification`, no attestation reference). |
| Session 5 manifest keys | `P1-local`: `projection_surface` given (without `construct`, which triggered surface construction in the locally modified harness), `robot_link` missing, `picture_callout` missing, `feature_check` missing. `W1-local`: `projection_surface` missing, `robot_link` missing, `picture_callout` missing, `feature_check` missing. |
| Operator | Automated operator scripts drove SpatialAnalyzer, dialog dismissal, checkpoint responses, and close-prompt handling while the maintainer approved the UAC prompt for SDK registration; full operator delegation details are not recorded. |

### Harness provenance

The probe package (`0.13.0-probe-s5`) and base harness were built from `06ef2fda` (Server 0.13.0 code). Both runs on this target (`P1-local` and `W1-local`) used a locally modified harness.

The local modification made three changes: probes 47 and 49 build a plane-fit geometry relationship instead of a points-to-points relationship; probe 47 removes the control step and can skip several list setters in one step; and the harness makes the projection surface of probes 38 and 46 itself (`s-plane-PS38` and `s-surface-S38`). For every probe the modification does not touch (probes 39, 40, 41, 43, 44, 45, 48, and the non-surface steps of probes 38 and 46), the locally modified harness sends the merged `06ef2fda` sequences unchanged.

The modification was reviewed and merged afterwards as [PR #570](https://github.com/spatialanalyzer/briosa/pull/570) (`afee6929`). The post-run review matched all 135 steps dispatched on this target to the merged plan by step id, RPC, and full sequence (`P1-local`: 78 of 78; `W1-local`: 57 of 57), out of 315 of 316 matched across all six locally modified runs of session 5.

## Runs

| Run | Started–ended (UTC) | Result | Record |
| --- | --- | --- | --- |
| `P1-local` public 38, 39, 40, 41, 43, 44, 45, 46 (locally modified) | Preflight obs 02:24:32Z; server log 02:25:12Z–02:27:13Z; harness 02:25:25Z–02:27:08Z; postflight obs settled 02:27:37Z | **Completed** (exit code `0`, `completed: true`, `stop_reason: null`). 37 of 37 shared setup steps succeeded; 78 of 82 planned steps observed; 4 steps `fixture-missing` (`picture_callout`). | `probe-277-public-api-2026.1.0529.7` |
| `W1-local` worker 47, 48, 49 (locally modified) | Preflight obs 02:27:47Z; harness 02:27:57Z–02:28:13Z; postflight obs settled 02:28:50Z | **Completed** (exit code `0`, `completed: true`, `stop_reason: null`). 26 of 26 shared setup steps succeeded; 57 of 59 planned steps observed; 2 steps `fixture-missing` (`feature_check`). | `probe-277-worker-2026.1.0529.7` |
| `P2` public 42 | not run | **Not run** (`robot_link` fixture missing). | none |

**Server settings for `P1-local`:** `--Briosa:Security:Operations:Profile=device` (no per-operation admission overrides), `--Briosa:SpatialAnalyzer:InteractionMode=Unchanged`, `--Briosa:Worker:ExecutionWatchdogTimeout=00:02:00`, `--Briosa:Desktop:Mode=Disabled`, loopback port `50051`, and activated-SDK operator attestation alias `sdk-file-version`. The lifecycle client (`external-connect`) succeeded with `ready_for_mp = true`, and the probe record confirmed `server_interaction_mode_setting = Unchanged`. `P1-local` used the harness's default 120 s step timeout (no `--step-timeout-seconds` override was passed) and passed `--restore-sa-interaction-mode manual`. `P2` did not run.

Neither started run stopped early (session 4's F1).

## Results

Every run used a scratch copy of the fixture job that was never saved. Shared guard and fixture setup steps succeeded with MP code `2` in both runs (37 of 37 in `P1-local`; 26 of 26 in `W1-local`).

| Probe | Step | Run | Outcome and MP code | Observations |
| --- | --- | --- | --- | --- |
| 38 | `p38-frame` | `P1-local` | `Succeeded`, MP code `2` (`grpc:OK`, 19 ms) | setup frame created |
| 38 | `p38-copy-y` | `P1-local` | `MpFailed`, MP code `3` (`grpc:FailedPrecondition`, `mp-command-failed`, 30 ms) | copy creation was not verified |
| 38 | `c38-frame` | `P1-local` | `Succeeded`, MP code `2` (`grpc:OK`, 14 ms) | `transform_captured = true` (`transform` retrieved) |
| 38 | `c38-copy` | `P1-local` | `MpFailed`, MP code `3` (`grpc:FailedPrecondition`, `mp-command-failed`, 3,288 ms; warning dialog dismissed) | `transform` not retrieved; `reversed_axis` and `origin_unchanged` not recorded (step failed) |
| 38 | `s-plane-PS38`, `s-surface-S38` | `P1-local` | `Succeeded`, MP code `2` (`grpc:OK`, 11 ms and 33 ms) | projection surface created |
| 38 | `p38-active-collection` | `P1-local` | `Succeeded`, MP code `2` (`grpc:OK`, 22 ms) | active collection set to `B277` |
| 38 | `p38-project-y` | `P1-local` | `Succeeded`, MP code `2` (`grpc:OK`, 81 ms) | projection succeeded |
| 38 | `c38-project-names` | `P1-local` | `Succeeded`, MP code `2` (`grpc:OK`, 48 ms) | `match_count = 1`, `source_name_kept = true` |
| 38 | `c38-project-point` | `P1-local` | `Succeeded`, MP code `2` (`grpc:OK`, 13 ms) | `moved_along = y` |
| 39 | `p39-grid`, `p39-cloud` | `P1-local` | `Succeeded`, MP code `2` (`grpc:OK`, 17 ms and 6 ms) | harness grid and cloud created |
| 39 | `c39-cloud` | `P1-local` | `Succeeded`, MP code `2` (`grpc:OK`, 39 ms) | `points_count = 2601` (4 of 4 outputs retrieved) |
| 39 | `p39-sizes-absent`, `c39-sizes-absent` | `P1-local` | `Succeeded`, MP code `2` each (`grpc:OK`, 32,812 ms and 19 ms) | `match_count = 1` |
| 39 | `p39-sizes-given`, `c39-sizes-given` | `P1-local` | `Succeeded`, MP code `2` each (`grpc:OK`, 776 ms and 7 ms) | `match_count = 1` |
| 40 | `p40-grid`, `p40-cloud`, `c40-cloud` | `P1-local` | `Succeeded`, MP code `2` each (`grpc:OK`, 18 ms, 7 ms, 4 ms) | `points_count = 2601` |
| 40 | `p40-file-absent` | `P1-local` | `MpFailed`, MP code `3` (`grpc:FailedPrecondition`, `mp-command-failed`, 70 ms; `harness_writes_before = false`) | `json_file_exists_after = false`, `json_file_created_or_changed = false` |
| 40 | `p40-file-existing` | `P1-local` | `MpFailed`, MP code `3` (`grpc:FailedPrecondition`, `mp-command-failed`, 641 ms; `harness_writes_before = true`) | `json_file_exists_after = true`, `json_file_created_or_changed = false` |
| 41 | `p41-zxz` | `P1-local` | `Succeeded`, MP code `2` (`grpc:OK`, 19 ms; 6 of 6 outputs retrieved) | `angles_readable = true`, `first_rz_matches = true`, `middle_matches = true`, `second_rz_matches = false`, `rz_outputs_equal = true`, `reconstructs_input = no`, `translation_zero = true` |
| 41 | `p41-zyz` | `P1-local` | `Succeeded`, MP code `2` (`grpc:OK`, 10 ms; 6 of 6 outputs retrieved) | `angles_readable = true`, `first_rz_matches = true`, `middle_matches = true`, `second_rz_matches = false`, `rz_outputs_equal = true`, `reconstructs_input = no`, `translation_zero = true` |
| 42 | `p42-link-get` | none | not run (`fixture-missing`: `robot_link`) | not run |
| 43 | `c43-active-collection` | `P1-local` | `Succeeded`, MP code `2` (`grpc:OK`, 8 ms) | `active_collection_matches_fixture = true` |
| 43 | `p43-last-index` | `P1-local` | `Succeeded`, MP code `2` (`grpc:OK`, 177 ms; 2 of 2 outputs retrieved) | `index_is_last = true`, `index_is_other = false`, `instrument_is_last = true`, `instrument_is_other = false`, `outputs_equal = true` |
| 44 | `p44-objects-highlight` | `P1-local` | `Succeeded`, MP code `2` (`grpc:OK`, 53 ms) | checkpoint `after`: `none highlight-shown` |
| 44 | `p44-objects-clear` | `P1-local` | `ArgumentRejected`, no MP code (`grpc:FailedPrecondition`, `sdk-argument-rejected`, `SdkArgumentRejected`, disposition `NotStarted`, 31 ms) | checkpoint `after`: `none highlight-shown` |
| 44 | `p44-relationships-highlight` | `P1-local` | `Succeeded`, MP code `2` (`grpc:OK`, 993 ms) | checkpoint `after`: `none highlight-shown` |
| 44 | `p44-relationships-clear` | `P1-local` | `ArgumentRejected`, no MP code (`grpc:FailedPrecondition`, `sdk-argument-rejected`, `SdkArgumentRejected`, disposition `NotStarted`, 2 ms) | checkpoint `after`: `none highlight-shown` |
| 45 | `p45-relationship` | `P1-local` | `Succeeded`, MP code `2` (`grpc:OK`, 9 ms) | relationship `R45` created with auto-vectors group updated |
| 45 | `c45-auto-vectors` | `P1-local` | `Succeeded`, MP code `2` (`grpc:OK`, 17 ms) | `match_count = 1`, `prefix_then_space = true`, `prefix_then_name = false` |
| 46 | `p46-vg46a`, `p46-vg46b` | `P1-local` | `Succeeded`, MP code `2` each (`grpc:OK`, 853 ms and 1,180 ms) | source vector groups created |
| 46 | `p46-suffix-absent` | `P1-local` | `Succeeded`, MP code `2` (`grpc:OK`, 606 ms) | `group_count = 1`, `names_start_with_source = true` |
| 46 | `p46-suffix-default` | `P1-local` | `Succeeded`, MP code `2` (`grpc:OK`, 6 ms) | `group_count = 1`, `names_start_with_source = true`, `equals_skipped_setter_result = true` |
| 46 | `p46-line` | `P1-local` | `Succeeded`, MP code `2` (`grpc:OK`, 8 ms) | harness line `L46` created |
| 46 | `p46-point-suffix-absent`, `c46-point-suffix-absent` | `P1-local` | `Succeeded`, MP code `2` each (`grpc:OK`, 582 ms and 601 ms) | `element_count = 1` |
| 46 | `p46-point-suffix-default`, `c46-point-suffix-default` | `P1-local` | `Succeeded`, MP code `2` each (`grpc:OK`, 578 ms and 604 ms) | `element_count = 1`, `equals_skipped_setter_result = true` |
| 46 | `c46-callouts-before`, `p46-scale-absent`, `p46-scale-default`, `c46-callouts-after` | `P1-local` | `fixture-missing` (`picture_callout`) | not run |
| 47 | `p47-cloud`, `p47-relationship` | `W1-local` | `Succeeded`, MP code `2` each (42 ms and 19 ms) | `C47` and plane-fit geometry relationship `R47` created |
| 47 | `c47-initial` | `W1-local` | `OutputRetrievalFailed`, MP code `2` (`sdk-output-retrieval-failed`, 27 ms) | no counts or flags recorded; outputs retrieved: `Relationship Type = true`, `Individual Points = true`, `Point Groups = false`, `Point Clouds = false`, `Objects = false` |
| 47 | `p47-shipped`, `c47-shipped` | `W1-local` | Set: `MpFailed`, MP code `3` (`mp-command-failed`, 3,667 ms; warning dialog dismissed); Get: `OutputRetrievalFailed`, MP code `2` (`sdk-output-retrieval-failed`, 9 ms) | no counts or flags recorded; Get outputs: `Relationship Type = true`, `Individual Points = true`, `Point Groups = false`, `Point Clouds = false`, `Objects = false` |
| 47 | `p47-omit-individual-points-ignore`, `c47-omit-individual-points-ignore` | none | not run on this target | not included in the `W1-local` plan |
| 47 | `p47-empty-individual-points-ignore`, `c47-empty-individual-points-ignore` | none | not run on this target | not included in the `W1-local` plan |
| 47 | `p47-omit-individual-points-keep`, `c47-omit-individual-points-keep` | none | not run on this target | not included in the `W1-local` plan |
| 47 | `p47-empty-individual-points-keep`, `c47-empty-individual-points-keep` | none | not run on this target | not included in the `W1-local` plan |
| 47 | `p47-omit-point-groups-ignore`, `c47-omit-point-groups-ignore` | none | not run on this target | not included in the `W1-local` plan |
| 47 | `p47-empty-point-groups-ignore`, `c47-empty-point-groups-ignore` | none | not run on this target | not included in the `W1-local` plan |
| 47 | `p47-omit-point-groups-keep`, `c47-omit-point-groups-keep` | none | not run on this target | not included in the `W1-local` plan |
| 47 | `p47-empty-point-groups-keep`, `c47-empty-point-groups-keep` | none | not run on this target | not included in the `W1-local` plan |
| 47 | `p47-only-point-groups`, `c47-only-point-groups` | `W1-local` | Set: `Succeeded`, MP code `2` (10 ms); Get: `OutputRetrievalFailed`, MP code `2` (`sdk-output-retrieval-failed`, 47 ms) | no counts or flags recorded; Get outputs: `Relationship Type = true`, `Individual Points = false`, `Point Groups = true`, `Point Clouds = false`, `Objects = false` |
| 47 | `p47-only-individual-points`, `c47-only-individual-points` | `W1-local` | Set: `Succeeded`, MP code `2` (4 ms); Get: `OutputRetrievalFailed`, MP code `2` (`sdk-output-retrieval-failed`, 19 ms) | no counts or flags recorded; Get outputs: `Relationship Type = true`, `Individual Points = true`, `Point Groups = false`, `Point Clouds = false`, `Objects = false` |
| 47 | `p47-only-point-clouds`, `c47-only-point-clouds` | `W1-local` | Set: `Succeeded`, MP code `2` (4 ms); Get: `OutputRetrievalFailed`, MP code `2` (`sdk-output-retrieval-failed`, 20 ms) | no counts or flags recorded; Get outputs: `Relationship Type = true`, `Individual Points = false`, `Point Groups = false`, `Point Clouds = true`, `Objects = false` |
| 47 | `p47-only-objects`, `c47-only-objects` | `W1-local` | Set: `MpFailed`, MP code `3` (`mp-command-failed`, 1,221 ms; warning dialog dismissed); Get: `OutputRetrievalFailed`, MP code `2` (`sdk-output-retrieval-failed`, 8 ms) | no counts or flags recorded; Get outputs: `Relationship Type = true`, `Individual Points = false`, `Point Groups = false`, `Point Clouds = true`, `Objects = false` |
| 47 | `p47-only-point-groups-objects`, `c47-only-point-groups-objects` | `W1-local` | Set: `MpFailed`, MP code `3` (`mp-command-failed`, 1,290 ms; warning dialog dismissed); Get: `OutputRetrievalFailed`, MP code `2` (`sdk-output-retrieval-failed`, 9 ms) | no counts or flags recorded; Get outputs: `Relationship Type = true`, `Individual Points = false`, `Point Groups = false`, `Point Clouds = true`, `Objects = false` |
| 47 | `p47-only-point-groups-again`, `c47-only-point-groups-again` | `W1-local` | Set: `Succeeded`, MP code `2` (13 ms); Get: `OutputRetrievalFailed`, MP code `2` (`sdk-output-retrieval-failed`, 20 ms) | no counts or flags recorded; Get outputs: `Relationship Type = true`, `Individual Points = false`, `Point Groups = true`, `Point Clouds = false`, `Objects = false` |
| 48 | `p48-grid`, `p48-cloud`, `p48-seed` | `W1-local` | `Succeeded`, MP code `2` each (11 ms, 5 ms, 2 ms) | harness grid `G48`, cloud `C48`, and seed `G48S::S1` created |
| 48 | `p48-shipped`, `c48-shipped` | `W1-local` | `Succeeded`, MP code `2` each (242 ms and 79 ms) | `match_count = 1` |
| 48 | `p48-omit-bounding`, `c48-omit-bounding` | `W1-local` | `Succeeded`, MP code `2` each (210 ms and 79 ms) | `match_count = 1` |
| 48 | `p48-omit-seed`, `c48-omit-seed` | `W1-local` | `MpFailed`, MP code `3` each (`mp-command-failed`, 101 ms and 7,316 ms; warning dialog dismissed during `c48-omit-seed`) | `match_count` not recorded (check step returned MP code `3`) |
| 48 | `p48-omit-type`, `c48-omit-type` | `W1-local` | Extract: `Succeeded`, MP code `2` (179 ms); Check: `MpFailed`, MP code `3` (`mp-command-failed`, 192 ms) | `match_count` not recorded (check step returned MP code `3`) |
| 49 | `p49-geometry` | `W1-local` | `Succeeded`, MP code `2` (13 ms) | plane-fit geometry relationship `R49` created |
| 49 | `p49-shipped` | `W1-local` | `Succeeded`, MP code `2` (46 ms) | summary command succeeded with the entry typed `Any`; table creation was not checked |
| 49 | `p49-relationship` | `W1-local` | `Succeeded`, MP code `2` (4 ms) | summary command succeeded with the entry typed `Relationship`; table creation was not checked |
| 49 | `p49-feature-shipped` | `W1-local` | `fixture-missing` (`feature_check`) | not run |
| 49 | `p49-feature-typed` | `W1-local` | `fixture-missing` (`feature_check`) | not run |

Every probe 47 read-back in `W1-local` ended in `OutputRetrievalFailed` with MP code `2`, so no read-back supplied `<list>_count`, `<list>_match_control`, or `variation_succeeded`. Per-output retrieval statuses are listed above, and whether each Set succeeded is read from the preceding `p47-<case>` outcome.

Any value the records give as `withheld`: none across all probe and process-observation records for this target.

## Answers

- Probe 38: The signed Y copy step (`p38-copy-y`, `Construct Frame - Copy And Make Left Handed`) and the copy transform check (`c38-copy`) both failed with MP code `3`. The check returned no transform, so whether a copy exists, `reversed_axis` and `origin_unchanged` remain unknown. `Construct Points at Projection on Surfaces - Parallel to WCF Axis` with the signed Y choice succeeded with MP code `2` (`p38-project-y`): `match_count = 1`, `source_name_kept = true`, and `moved_along = y`.
- Probe 39: `Generate General Mesh` succeeded with MP code `2` and created one mesh (`match_count = 1`) both with both sizes absent (`p39-sizes-absent`, 32,812 ms) and with explicit sizes 0.05 and 0.25 (`p39-sizes-given`, 776 ms).
- Probe 40: `Generate General Mesh` naming a JSON file failed with MP code `3` for both a non-existent file (`p40-file-absent`, `json_file_exists_after = false`, `json_file_created_or_changed = false`) and a pre-existing file (`p40-file-existing`, `json_file_exists_after = true`, `json_file_created_or_changed = false`). After the calls the absent file was still absent and the pre-existing file had the same content hash. The checks did not monitor reads or intermediate writes.
- Probe 41: Both decompositions (`p41-zxz`, `p41-zyz`) succeeded with MP code `2`. Within the harness tolerances, translation was zero, the first Rz and the middle angle matched the input, and the two Rz outputs matched each other (`rz_outputs_equal = true`). The second Rz missed its expected angle (`second_rz_matches = false`), and neither decomposition reconstructed the input (`reconstructs_input = no`).
- Probe 42: Not run (`robot_link` fixture missing).
- Probe 43: The active collection matched the fixture (`c43-active-collection`, `active_collection_matches_fixture = true`), and both outputs of `Get Last Instrument Index` (`p43-last-index`, MP code `2`) matched the higher-ID fixture instrument, which decision E6 assumes was added last; no step verifies the order of addition (`index_is_last = true`, `instrument_is_last = true`, `index_is_other = false`, `instrument_is_other = false`, `outputs_equal = true`).
- Probe 44: Both highlight steps succeeded with MP code `2` and showed the highlight (`none highlight-shown` for `p44-objects-highlight` and `p44-relationships-highlight`). Both clear steps with an empty list and highlight false were rejected before execution (`ArgumentRejected`, `sdk-argument-rejected`, `NotStarted`), and the highlight remained shown (`none highlight-shown` for `p44-objects-clear` and `p44-relationships-clear`).
- Probe 45: `p45-relationship` created `R45` with its auto-vectors group updated (`Succeeded`, MP code `2`), and `c45-auto-vectors` found one matching vector group whose name started with `Auto Vectors:` followed by a space (`match_count = 1`, `prefix_then_space = true`, `prefix_then_name = false`).
- Probe 46: Both `Construct Point Groups from Vector Groups` calls, with the suffix setter skipped (`p46-suffix-absent`) and with the documented empty-string default sent (`p46-suffix-default`), succeeded with MP code `2` and returned one group each (`group_count = 1`). The two calls used different source groups, and the names matched after removing their respective source prefixes (`equals_skipped_setter_result = true`). Both `Construct Points at Intersection of Principle Object Axes and Surfaces` calls, with the point suffix setter skipped (`p46-point-suffix-absent`) and with the default sent (`p46-point-suffix-default`), succeeded with MP code `2`, and the two checks found one point each, in different groups, with matching point names (`element_count = 1`, `equals_skipped_setter_result = true`). Neither comparison establishes identical full names. The picture callout steps were not run (`picture_callout` fixture missing).
- Probe 47: On the plane-fit geometry relationship `R47`, `Set Relationship Associated Data` failed with MP code `3` when all four lists were sent (`p47-shipped`), when only `Objects` was sent (`p47-only-objects`), and when `Point Groups` and `Objects` were sent together (`p47-only-point-groups-objects`). Sending a single list with the other three setters skipped succeeded with MP code `2` for `Point Groups` (`p47-only-point-groups`, `p47-only-point-groups-again`), `Individual Points` (`p47-only-individual-points`), and `Point Clouds` (`p47-only-point-clouds`). Every `Get Relationship Associated Data` read-back returned MP code `2` with `OutputRetrievalFailed` (`sdk-output-retrieval-failed`). The harness retrieved `Relationship Type` and exactly one list output, initially `Individual Points`. After each successful single-list Set it retrieved the named list output, and after each failed or rejected Set the same list getter succeeded as before. The records establish neither list contents nor whether any data was replaced or retained. The eight single-omission and empty-list cases (`omit-*` and `empty-*` for `Individual Points` and `Point Groups` with the ignore-empty flag true and false) did not run on this target.
- Probe 48: `Extract Geometry from Point Clouds` succeeded with MP code `2` and created one matching relationship (`match_count = 1`) both with the shipped sequence (`p48-shipped`, `c48-shipped`) and with the `Bounding Points` setter skipped (`p48-omit-bounding`, `c48-omit-bounding`). Skipping the `Seed Points` setter failed with MP code `3` (`p48-omit-seed`, and `c48-omit-seed` returned MP code `3` with no count recorded). Skipping the `Geometry Type` setter returned MP code `2` (`p48-omit-type`), while the relationship check under the expected name returned MP code `3` with no count recorded (`c48-omit-type`).
- Probe 49: On the plane-fit geometry relationship `R49`, `Generate Geometry Relationship Summary` succeeded with MP code `2` both with the list entry typed `Any` (`p49-shipped`) and with the list entry typed `Relationship` (`p49-relationship`). The feature check steps were not run (`feature_check` fixture missing).

## Postflight and process observations

Before `P1-local`, the SA `2026.1.0529.7` SDK was registered after the maintainer approved the UAC prompt. After both runs, SpatialAnalyzer was closed without saving (close prompt answered No in the session notes). The preflight and postflight `Test-LicensedRunnerState.ps1` JSON and status lines were not saved to files in the run folders and are **not recorded**. Whether the `briosa-probe-40-*` temporary folder created during `P1-local` was deleted unopened (E7) is **not recorded**.

- **`P1-local` (public):** The server logged a graceful worker stop (`worker-stopped`) at `02:27:13Z`. Postflight found no residual process, and the server exit code is not recorded. Preflight observation (`02:24:32Z`, 0 s window): `settled`, final snapshot `complete` (1 complete), `spatial_analyzer_listed_in_final_snapshot = 1`, `residual_known = true`, `residual = none`. Postflight 300 s observation (`02:27:37Z`): `settled`, final snapshot `complete` (1 complete), `spatial_analyzer_listed_in_final_snapshot = 0`, `residual_known = true`, `residual = none`.
- **`W1-local` (worker):** Postflight stopped nothing (no server ran). Preflight observation (`02:27:47Z`, 0 s window): `settled`, final snapshot `complete` (1 complete), `spatial_analyzer_listed_in_final_snapshot = 1`, `residual_known = true`, `residual = none`. Postflight 300 s observation (`02:28:50Z`): `settled`, final snapshot `complete` (1 complete), `spatial_analyzer_listed_in_final_snapshot = 0`, `residual_known = true`, `residual = none`.

- **License prompt:** None appeared in any run or step. `superseded_stop_reason` was null in both runs.
- **Every residual:** None in any run on this target.
- **At the end:** No Briosa or SDK process remained (`W1-local` postflight observation settled with `residual = none`), and no residual process was stopped.

## Not run

- **Probe 42 (`p42-link-get`, run `P2`):** Not run (`robot_link` fixture missing).
- **Probe 46 picture callout steps (`c46-callouts-before`, `p46-scale-absent`, `p46-scale-default`, `c46-callouts-after`):** Not run (`picture_callout` fixture missing).
- **Probe 47 single-omission and empty-list cases (8 pairs, 16 steps):** Not run on this target (not included in the `W1-local` plan): `p47-omit-individual-points-ignore` / `c47-omit-individual-points-ignore`, `p47-empty-individual-points-ignore` / `c47-empty-individual-points-ignore`, `p47-omit-individual-points-keep` / `c47-omit-individual-points-keep`, `p47-empty-individual-points-keep` / `c47-empty-individual-points-keep`, `p47-omit-point-groups-ignore` / `c47-omit-point-groups-ignore`, `p47-empty-point-groups-ignore` / `c47-empty-point-groups-ignore`, `p47-omit-point-groups-keep` / `c47-omit-point-groups-keep`, and `p47-empty-point-groups-keep` / `c47-empty-point-groups-keep`.
- **Probe 49 feature check steps (`p49-feature-shipped`, `p49-feature-typed`):** Not run (`feature_check` fixture missing).
- **Not prepared in session 5:**
  - **Probe 50 (`Delete Event` with type `Any`):** Not prepared; the harness refuses `--probe 50`.
  - **Probe 42 set-back step:** Not prepared (the harness builds every request before the run starts).
  - **Probe 46 picture scale comparison:** Not prepared (no shipped getter reads a callout's scale).

## Follow-up

- [#546](https://github.com/spatialanalyzer/briosa/issues/546): Evidence recorded for probes 38, 39, 40, 41, 43, 44, 45, 46 (suffix and point-suffix steps), 47 (7 of 15 geometry-relationship cases), 48, and 49 (geometry-relationship summary steps) on SA `2026.1.0529.7`. Probe 42, probe 46's picture steps, probe 47's eight single-omission and empty-list cases, probe 49's feature check steps, and probe 50 remain unexecuted on this target.

These are observations of one bounded session on one machine, not vendor guarantees.
