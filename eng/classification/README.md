# Operation classification seed

This directory records where the per-target D1 operation classification tables
came from and how to reproduce that seed. The D1 decision is on
[#242](https://github.com/spatialanalyzer/briosa/issues/242); the implementation
is [#293](https://github.com/spatialanalyzer/briosa/issues/293).

**The tables are the source of truth**, in each target's
`src/Briosa.Server/Security/OperationClassification.cs`. Each one holds one
hand-reviewed row per registered operation: risk flags, duration class,
validation status, and intended isolation class. Change a classification by
editing the table, and add a row with every new operation. The target's
`OperationClassificationTests` fail when a row is missing, extra, or incomplete.
The classification seed files here are review artifacts and are not read by any
build or test. The argument defaults table and the generated F7 files are
checked in CI; see their rows below.

`OperationPolicy` admits operations from these tables (#293 steps 2 and 3).
A row's risk flags decide which profiles admit the operation, and an
`exclusive_workflow` row becomes the operation's effective execution scope, which
no setting can admit. The descriptors still supply effect, replay safety, and
the MP binding. The profile definitions in `classify.py` match
`OperationAdmissionProfile` in each target. Each request is also read against
the guards of the conditional option lists; see [Request guard](#request-guard).

## Files

| File | Purpose |
|---|---|
| `operation-classification-<target>.csv` | The reviewed seed, one row per operation. The tables were transcribed from these files. |
| `classify.py` | The rules used for the decision, plus the corrections made in review. It writes the CSVs from a descriptor dump. |
| `Export-OperationDescriptors.ps1` | Dumps a built target's compiled registry (`SpatialAnalyzerApi.Operations`) as `descriptors-<target>.json`, the input of `classify.py`. |
| `target-differences.json` | Reviewed shared operations whose rows may differ between targets. It is read by `eng/Test-OperationClassificationTwins.ps1`. |
| `conditional-ui.json` | Reviewed caller-reachable operator UI that does not make an operation `interactive_ui`, with the machine-readable guard each target's request classifier enforces. See [Conditional behavior](#conditional-behavior) and [Request guard](#request-guard). `eng/Test-OperationClassificationTwins.ps1` checks its operation IDs. |
| `conditional-background.json` | Reviewed caller options that let an admissible operation return while device work keeps running, with their guards. See [Ongoing device workflows considered](#ongoing-device-workflows-considered) and [Request guard](#request-guard). `eng/Test-OperationClassificationTwins.ps1` checks its operation IDs and that each operation is admissible. |
| `argument-defaults-<target>.csv` | The reviewed D2 defaults table ([#243](https://github.com/spatialanalyzer/briosa/issues/243)): one row per decided or F6 argument, with its contract 2.0 and major-3 behavior when absent, explicitly empty, and set, and its evidence and client impact. Each target's `tests/Briosa.Server.Tests/ArgumentDefaultsTable.cs` transcribes it, `ArgumentDefaultsTests` checks the mappings against it, and `eng/Test-ArgumentDefaults.ps1` requires the CSV and the transcription to agree, in CI. See [argument-defaults.md](argument-defaults.md). |
| `scalar-presence-<target>.csv`, `audit_scalar_presence.py` | The F7 appendix: optional scalar request fields whose absent value is sent as the protobuf zero value or an empty string, with a shortlist of risky defaults, and the audit tool that writes it. CI runs `audit_scalar_presence.py --check`. See [argument-defaults.md](argument-defaults.md#f7-appendix-presence-insensitive-optional-scalars). |
| `optional-inputs-<target>.csv` | Every optional MP input in the target's evidence, matched to its registered operation and argument entry, with what the server does when it is absent. Written by `audit_scalar_presence.py`. See [argument-defaults.md](argument-defaults.md#optional-input-coverage). |

The CSV columns are the operation id, its registered effect, a primary family
(a review aid only), the snake_case risk flags, the duration class, the
validation status, the intended isolation class, the legacy descriptor flags,
and admission under each D1 profile. Admission is computed from the proposal's
profile definitions as amended by the decision. A profile admits an operation
when all of its flags are in the profile's set and its effect filter passes.
`interactive_ui` is in no profile's set, and `exclusive_workflow` is never
admitted.

## Provenance

The decision classified the registries of `origin/main` at `5d2c2cb` (Server
0.9.1 line). `classify.py` uses those name, service and per-operation rules,
which were checked against the registry but not against licensed SA runs. The
#242 decision then changed two things, and both are applied here:

- The interactive operations (47 per target at the decision) are not exclusive. They carry
  `interactive_ui` and the `interactive` duration class, and their intended
  isolation is `admissible`.
- Only the multi-call session lifecycles are `exclusive_workflow`: 43 on 2026
  and 46 on 2024. Review later found four of them to be single calls and three
  single calls that start an ongoing device workflow (see below), giving 42 and
  45.

The existing descriptor flags map as decided. `fixture_validation_pending` and
the 2024 `at-risk-no-runtime-validation` become validation statuses
(`fixture_pending`, `at_risk_unvalidated`). The 2024 `long-running` becomes the
`long_running` duration class. The 2024 `instrument-control` becomes
`device_session`. `destructive` and `filesystem_metadata` stay flags.

These corrections were made while reviewing the seed for #293 step 1, most of
them against each target's installed MP command reference. They are encoded in
the review section of `classify.py`. The `REVIEW_*` rule sets add an operation
to, or remove it from, the matching decision rule, so its family, flags,
duration and isolation follow that rule. `REVIEW_ADD_FLAGS` and
`REVIEW_REMOVE_FLAGS` change flags only. Each correction applies to every target
that registers the operation, and `OperationClassificationEvidenceTests` in each
target pins the corrected rows, including the absence of removed flags.

A corrected operation that requires a live device session also takes the
`long_running` duration, like every other `device_session` row, unless it is
interactive. Three session lifecycles that are also operator-guided
(`auto_correspond_closest_point`, `initiate_servo_guide` and
`guide_objects_in_6d_based_on_point_measurements`) carry `interactive_ui` and
stay `exclusive_workflow`: exclusivity follows from the multi-call session, not
from the operator UI.

The Doc column gives the page of the 2024.1.0508.5 `Documentation/MP Command
Reference.pdf` (printed page numbers) and the 2026.1.0529.7 topic under
`Documentation/Content/Topics/Scripting/MPCommandListing`. Unless a row says
otherwise, both releases document the operation the same way.

| Operation | Change | Reason | Doc (2024 page; 2026 topic) |
|---|---|---|---|
| `relationship_operations.edit_geometry_relationship_point_list` | + `interactive_ui`, → `interactive` | Opens the selected point-list dialog and pauses the MP until the operator closes it. | p. 731; `RelationshipOperations/EditGeometryRelationshipPointList.htm` |
| `construction_operations.construct_surface_by_dissecting_surfaces` | + `interactive_ui`, → `interactive` | A runtime-select step that prompts the operator to pick surfaces or faces. | p. 389; `ConstructionOperations/Surfaces/ConstructSurfaceByDissecting.htm` |
| `reporting_operations.set_report_options_for_object` | + `interactive_ui`, → `interactive` | Opens the report options dialog for the object. | p. 910; `ReportingOperations/SetReportOptionsForObject.htm` |
| `instrument_operations.align_two_targets_with_axis_wcf_x` | + `device_session`, `interactive_ui`, → `interactive` | Guides the operator through aligning two points; the instrument interface must be running. | p. 1156; `InstrumentOperations/AlignTwoTargetsWithAxis.htm` |
| `instrument_operations.drift_check` | + `interactive_ui`, → `interactive` | Always measures through the Drift Check dialog, which the operator finishes or cancels. | p. 1141; `InstrumentOperations/DriftCheck.htm` |
| `instrument_operations.build_target` | + `device_session`, `interactive_ui`, → `interactive` | Guides the operator through measuring a point while showing live deviations. | p. 1025; `InstrumentOperations/BuildTarget.htm` |
| `instrument_operations.locate_instrument_ref_tie_in` | + `device_session`, `interactive_ui`, → `interactive` | Guides the operator through measuring the reference points. Auto Survey adds `physical_motion`; see [Conditional behavior](#conditional-behavior). | p. 1059; `InstrumentOperations/LocateInstrumentRefTie.htm` |
| `instrument_operations.auto_correspond_closest_point` | + `interactive_ui`, → `interactive` (stays `exclusive_workflow`) | Measures inside the Auto-Correspond dialog. | p. 1136; `InstrumentOperations/AutoCorrespondClosestPoint.htm` |
| `instrument_operations.initiate_servo_guide` | + `interactive_ui`, → `interactive` (stays `exclusive_workflow`) | Guides the operator through the points; the operator starts each measurement. | p. 1040; `InstrumentOperations/InitiateServoGuide.htm` |
| `instrument_operations.auto_measure_points` | + `interactive_ui`, → `interactive` | Always shows the full or the abbreviated auto-measure dialog. | p. 1131; `InstrumentOperations/AutoMeasurePoints.htm` |
| `instrument_operations.guide_objects_in_6d_based_on_point_measurements` | + `interactive_ui`, → `interactive` (stays `exclusive_workflow`) | Starts the operator-guided 6D build routine with a running instrument. | p. 1153; `InstrumentOperations/GuideObjectsIn6Dbased.htm` |
| `instrument_operations.synchronized_measurement_master_slave` | + `interactive_ui`, → `interactive` | Its documented success status is that the measurement window opens, so it always opens operator UI. | p. 1173; `InstrumentOperations/SynchronizedMeasurementMaster.htm` |
| `robot_operations.get_robot_machine_parameter` | + `device_session`, → `long_running` | The robot/machine interface must be active. | p. 1203; `RobotOperations/Get Robot Machine Parameter.htm` |
| `robot_operations.set_robot_machine_parameter` | + `device_session`, `device_config`, → `long_running` | Sets a machine-specific parameter; the robot/machine interface must be active. | p. 1202; `RobotOperations/Set Robot Machine Parameter.htm` |
| `instrument_operations.set_probe_offset_frame_online` | + `device_session`, → `long_running` | Triggers a raw-frame measurement and waits up to a timeout for it. | p. 1030; `InstrumentOperations/SetProbeOffsetFrameOnline.htm` |
| `instrument_operations.lr_set_red_laser_intensity` | + `device_config` | Sets the intensity of the laser radar's red laser. | p. 1186; `InstrumentOperations/NikonMetrologyLaserRadar/LRSetRedLaserIntensity.htm` |
| `instrument_operations.configure_and_measure` | + `device_config` | Sets the instrument's target name and measurement mode, then measures. | p. 1053; `InstrumentOperations/ConfigureAndMeasure.htm` |
| `instrument_operations.instrument_operational_check` | + `device_config`, `physical_motion` | Check strings set target, auto-measure, AutoLock and beam-break modes, and include Home, Jog, Change Face, Motors On/Off and ADM Drive. | p. 1091 ff.; `InstrumentOperations/InstrOpCheck-LaserTrackers.htm` |
| `instrument_operations.set_instrument_axes` | + `device_session`, → `long_running` | Sets joint values; the instrument's interface must be active. The documentation describes animating the model and does not say the live robot moves, so `physical_motion` is not added. | p. 1181; `InstrumentOperations/AdvancedInstrumentOperations/SetInstrumentAxes.htm` |
| `instrument_operations.set_remeasure_failed_checks_only` | + `device_session`, `destructive`, → `long_running`, `admissible` → `exclusive_workflow` | Clears the points of failed feature checks and starts trapping; success means the inspection routine was initiated and keeps running, like the other trapping and inspection starters. | p. 1167; `InstrumentOperations/SetRemeasureFailedChecks.htm` |
| `robot_operations.compute_robot_machine_adjusted_goal_frame` | + `device_session`, → `long_running` | The robot/machine interface must be active. | p. 1209; `RobotOperations/Compute Robot Machine Adjusted.htm` |
| `instrument_operations.construct_mirror_from_plane` | + `device_session`, `device_config`, → `long_running` | Creates the mirror in the laser radar interface. | p. 1139; `InstrumentOperations/ConstructMirrorFromPlane.htm` |
| `instrument_operations.construct_mirror_from_two_points` | + `device_session`, `device_config`, → `long_running` | Sends the mirror plane to the instrument when Send Mirror to Instrument? is true, which is Briosa's default. | p. 1140; no 2026 topic |
| `instrument_operations.create_new_dynamic_reference` | + `device_session`, `device_config`, → `long_running` | Passes the dynamic reference frame to the AICON MoveInspect system. | p. 1143; `InstrumentOperations/CreateNewDynamicReference.htm` |
| `view_control.show_hide_instrument_interface` | + `device_session`, → `long_running` | Fails when the instrument is not connected to an interface, like `dock_instrument_interface`. | p. 1057; `InstrumentOperations/ShowHideInstrumentInterface.htm` |
| `robot_operations.get_calibration_appliance_data`, `get_calibration_appliance_integer_value`, `get_calibration_appliance_real_value`, `set_calibration_appliance_data`, `set_calibration_appliance_integer_value`, `set_calibration_appliance_real_value` | + `device_session`, `external_io`, → `long_running` | Each exchanges packets with the appliance and fails on an invalid host or port, like the appliance IP-address setter. | pp. 1223–1228; `RobotOperations/` appliance topics |
| `relationship_operations.set_geom_relationship_auto_measure_nominal_feature` (2026 only) | + `device_config` | Sets the instrument and measurement mode in the relationship's trapping control settings. | `AnalysisOperations/RelationshipAttributes/SetGeomRelationshipAutoMeasureNom.htm` |
| `instrument_operations.lr_hardware_connect` | + `external_io` | Connects to the caller-supplied host and port. The 2024 PDF has no topic; the committed 2024 binding evidence (`targets/2024.1.0508.5/evidence/sa/2024.1.0508.5/bindings.json`) records the same Host and Port inputs. | 2024 bindings; `InstrumentOperations/NikonMetrologyLaserRadar/LRHardwareConnect.htm` |
| `instrument_operations.set_ladar_auto_meas_point`, `set_ladar_auto_meas_sphere`, `set_ladar_feature_meas_circle`, `set_ladar_feature_meas_cylinder`, `set_ladar_feature_meas_slot`, `set_ladar_feature_meas_sphere` (2026 only) | + `device_config` | Each adjusts an instrument measurement mode: sample time, sphere options, or scan settings. | `InstrumentOperations/APILadar/` |
| `instrument_operations.measure_existing_single_point`, `measure_existing_single_point_and_compare` | + `physical_motion` | Each points the instrument at the existing point before it locks on and measures, like `point_at_target`. | pp. 1026, 1028; `InstrumentOperations/MeasureExistingSinglePoint*.htm` |
| `instrument_operations.measure_existing_single_point_manual_guide` | + `device_session`, `physical_motion` | Points and measures with a live instrument; the operator may steer the head instead. | p. 1027; `InstrumentOperations/MeasureExistingSinglePointManual.htm` |
| `instrument_operations.measure_nominal_feature` | + `physical_motion` | Points the laser radar at the nominal feature and measures it. | p. 1152; `InstrumentOperations/MeasureNominalFeature.htm` |
| `instrument_operations.track_tape_measurement` | + `physical_motion` | Scans the instrument along a line of targets. | p. 1130; `InstrumentOperations/TrackTapeMeasurement.htm` |
| `instrument_operations.edge_scan_measurement` | + `physical_motion` | Scans the laser radar from a seed point toward a direction point to find an edge. | p. 1129; `InstrumentOperations/EdgeScanMeasurement.htm` |
| `instrument_operations.lr_apdis_perform_mcm_calibration` | + `physical_motion` | The laser radar measures the nominal points from both faces. | p. 1192; `InstrumentOperations/NikonMetrologyLaserRadar/LRAPDISPerformMCMCalibration.htm` |
| `instrument_operations.lr_self_test_flip_test` | + `physical_motion` | Measures front and back faces of the laser radar. | p. 1190; `InstrumentOperations/NikonMetrologyLaserRadar/LRSelfTestFlipTest.htm` |
| `instrument_operations.set_alignment_projector` | + `physical_motion`, `admissible` → `exclusive_workflow` | Initiates the projector's alignment routine, like `align_laser_projector`; success means only that the routine was initiated, so it keeps running after the call. | p. 1182; `InstrumentOperations/AdvancedInstrumentOperations/SetAlignmentProjector.htm` |
| `instrument_operations.jump_instrument_to_new_location` | `admissible` → `exclusive_workflow` | Stops the live instrument's interface, adds a new instrument and starts its interface, like `start_instrument_interface`. | p. 1161; `InstrumentOperations/JumpInstrumentToNewLocation.htm` |
| `instrument_operations.set_absolute_instrument_scale_factor`, `set_multiply_instrument_scale_factor` | + `device_config` | Sets, or multiplies, the scale factor the instrument applies to its later measurements; the documentation marks both "CAUTION!". Decided on [#243](https://github.com/spatialanalyzer/briosa/issues/243#issuecomment-6147618560) (question 7). | pp. 1085–1086; `InstrumentOperations/SetAbsoluteInstrumentScale.htm`, `SetmultiplyInstrumentScale.htm` |
| `robot_operations.set_robot_machine_model_link_parameters` | + `device_config` | Overwrites the DH, 6DOF, encoder and mass parameters of a robot/machine model link, which drive its kinematics. Decided on [#243](https://github.com/spatialanalyzer/briosa/issues/243#issuecomment-6147618560) (question 7). | p. 1204; `RobotOperations/Set Robot Machine Model Link.htm` |
| `robot_operations.set_active_robot_calibration`, `set_robot_calibration_tool_frame`, `set_robot_calibration_measurement_offset_in_tool_frame` | + `device_config` | Activates a robot calibration, the compensated kinematic model the robot then uses, or sets the tool and measurement frames of a calibration. Decided on [#243](https://github.com/spatialanalyzer/briosa/issues/243#issuecomment-6167068161) (question 7 extended). | pp. 1219–1221; `RobotOperations/Set Active Robot Calibration.htm`, `Set Robot Calibration Tool.htm`, `Set Robot Calibration Measurement.htm` |
| `instrument_operations.set_probe_offset_frame_offline` | + `device_config` | Defines a 6D probe's offset frame from previously measured frames; the probe's later measurements use it, as with `set_probe_offset_frame_online`. Decided on [#243](https://github.com/spatialanalyzer/briosa/issues/243#issuecomment-6167068161) (question 7 extended). | p. 1031; `InstrumentOperations/SetProbeOffsetFrameOffline.htm` |
| `file_operations.rename_general_file` | + `filesystem_read`, `filesystem_delete` | The source file's content moves to the destination and the source no longer exists, like `copy_general_file`'s read. | p. 34; `FileOperations/RenameGeneralFile.htm` |
| `file_operations.prepare_qdas_data_list` | − `filesystem_write` | Builds the QDAS data list in memory; it takes no file argument. | p. 91; `FileOperations/QDASFileExport/PrepareQDASDataList.htm` |
| `file_operations.get_qdas_catalog_entries` | − `filesystem_read` | Reads the catalog already loaded by Import QDAS Catalog File; it takes no path. | p. 88; `FileOperations/QDASFileExport/GetQDASCatalogEntries.htm` |
| `file_operations.load_html_form`, `file_operations.load_html_form_in_edge_browser` | + `filesystem_write` | The form writes its results to the caller-named output data-share file. | — |
| `file_operations.make_embedded_file_name_list` | − `filesystem_read` | `file_name_pattern` filters files embedded in the SA job; no filesystem path is read. | — |
| `relationship_operations.auto_filter_points_groups_clouds_to_surface_faces` | → `long_running` | Documented as able to take some time to process. | p. 785; `RelationshipOperations/AutoFilterPointsGroupsClouds.htm` |
| `instrument_operations.locate_instruments_usmn` | → `long_running` | Its uncertainty analysis runs up to a time limit given in minutes. | p. 1064; `InstrumentOperations/LocateInstrumentsUSMN.htm` |
| `relationship_operations.relationship_watch_window_template` | − `device_session`, → `quick`, `exclusive_workflow` → `admissible` | Only creates a watch-window template and always succeeds; it is not a session lifecycle. | p. 740; `RelationshipOperations/RelationshipWatchWindowTemplate.htm` |
| `instrument_operations.enable_disable_point_set_scan_mode`, `enable_disable_frame_set_scan_mode_all_instruments`, `enable_disable_frame_set_scan_mode_by_instrument` | `device_session` → `device_config`, → `quick`, `exclusive_workflow` → `admissible` | Each only sets how SA stores scan data; none is a session lifecycle. | pp. 1032–1034; `InstrumentOperations/EnableDisable*SetScan*.htm` |
| `reporting_operations.close_all_reports` | − `destructive` | Only closes report windows. | p. 920; `ReportingOperations/CloseAllReports.htm` |

## Reviewed counts

| | 2026.1.0529.7 | 2024.1.0508.5 |
|---|---:|---:|
| Operations | 1,018 | 987 |
| `exclusive_workflow` | 42 | 45 |
| `interactive_ui` | 57 | 57 |
| `read-only` / `standard` / `device` / `full` | 184 / 797 / 905 / 922 | 180 / 778 / 871 / 888 |

These counts follow the removal of nine operations per target in contract
major 3. Six went for
[#308](https://github.com/spatialanalyzer/briosa/issues/308),
[#310](https://github.com/spatialanalyzer/briosa/issues/310) and
[#307](https://github.com/spatialanalyzer/briosa/issues/307): all were admitted
by `standard`, and one also by `read-only`. Two more went for
[#309](https://github.com/spatialanalyzer/briosa/issues/309) and
[#350](https://github.com/spatialanalyzer/briosa/issues/350):
`construct_polygonized_surface_from_point_clouds`, admitted by `standard`, and
the `interactive_ui` operation
`make_collection_vector_group_name_ref_list_runtime_select`. After licensed
session 3, #350 also removed the `interactive_ui` operation
`make_vector_name_ref_list_runtime_select`. None of the nine was exclusive.
Before the first six were removed, the counts were 1,027 and 996 operations, and
185 / 811 / 912 / 929 (2026) and 181 / 792 / 878 / 895 (2024) admissions.

Before the review corrections, the decision's counts were 43 (2026) and 46
(2024) exclusive workflows, 47 interactive operations per target, and
185 / 831 / 927 / 937 (2026) and 181 / 805 / 893 / 903 (2024) admissions.

## Conditional behavior

Many operations change what they do according to request options. The
maintainer approved three rules for classifying them:

1. **Safety flags follow the worst reachable behavior.** `destructive`, the
   `filesystem_*` flags, `device_session`, `device_config`, `physical_motion`,
   `external_io` and `code_execution` are classified by the worst behavior a
   caller can reach through the request. Any option the caller can turn on
   counts, but only when Briosa passes it through; an option Briosa fixes off is
   not reachable.
2. **`interactive_ui` needs UI that always opens, or opens with the current
   defaults.** An operation is `interactive_ui` only when it always opens
   operator UI, or opens it with Briosa's current request defaults. UI that
   appears only when the caller turns an option on (Show Interface, Show Results
   Dialog, Report Deviations, Verify Results, Use Fit Dialog, Pause MP Until
   Closed, an HTML prompt file, a user prompt, and so on) does not set
   `interactive_ui`. The request guard (see [Request guard](#request-guard))
   treats a request that turns such an option on as `interactive_ui`, so it is
   denied unless the caller opted into interactive operations.
3. **`measure_immediately` and `auto_start` default to true.** The breaking
   release flipped both Briosa defaults to true, so `measure_single_point_here`,
   `configure_and_measure`, `measure_existing_single_point`,
   `measure_existing_single_point_and_compare` and the Auto Start option of
   `auto_measure_points` are classified by the immediate behavior: that option
   alone does not make them `interactive_ui`. A request that sends `false` is
   guarded like any other caller-enabled UI. `auto_measure_points` stays
   `interactive_ui` because its auto-measure dialog always opens.
   `measure_existing_single_point_manual_guide` also stays `interactive_ui`:
   manual guiding, where the operator releases the motors and steers the head,
   is operator-driven whatever its Measure Immediately option says. Since
   major 3 that option also defaults to true (#243).

Rule 1 changed these rows in both targets. Each option was checked in both
releases' documentation, and in each target's operation mapping, which passes
it through:

| Operation | Change | Reachable behavior | Doc (2024 page; 2026 topic) |
|---|---|---|---|
| `construction_operations.construct_surface_from_collection_of_surfaces` | + `destructive` | Delete Original Surfaces? deletes the source surfaces. | p. 387; `ConstructionOperations/Surfaces/ConstructSurfaceFromACollection.htm` |
| `relationship_operations.filter_geometry_relationship_outlier_cloud_points` | + `destructive` | Modify Existing Input Clouds deletes points from the associated clouds. | p. 732; `RelationshipOperations/FilterGeometryRelationshipOutlierCloudPoints.htm` |
| `instrument_operations.move_measurement_observation` | + `destructive` | Delete point if no measurements remain? deletes the source point. | p. 1039; `InstrumentOperations/MoveMeasurementObservation.htm` |
| `file_operations.import_hidden_point_bar_xml_file` | + `destructive` | Replace Existing Entries? replaces the hidden point bar definitions in the User Options. | p. 65; `FileOperations/FileImport/ImportHiddenPointBarXMLFile.htm` |
| `construction_operations.rename_object`, `rename_item`, `rename_point`, `rename_callout_view`, `copy_object`, `create_hidden_point`; `reporting_operations.rename_picture`; `event_operations.rename_event` | + `destructive` | Overwrite if exists? (Overwrite existing point? for `create_hidden_point`) replaces the existing object, item, point, callout view, picture or event. | pp. 261, 262, 258, 461, 253, 320, 916, 860; matching `RenameObject.htm`, `RenameItem.htm`, `RenamePoint.htm`, `Callouts/RenameCalloutView.htm`, `CopyObject.htm`, `PointsandGroups/CreateHiddenPoint.htm`, `ReportingOperations/RenamePicture.htm`, `Events/RenameEvent.htm` |
| `file_operations.import_file_as_embedded_file`, `import_mp_file_as_embedded_mp`, `import_file_as_picture` | + `destructive` | Replace Existing? replaces the embedded file, embedded MP or picture with the same name. | pp. 54–56; `FileOperations/FileImport/ImportFileAsEmbedded File.htm`, `ImportMPFileAsEmbeddedMP.htm`, `ImportFileAsPicture.htm` |
| `instrument_operations.construct_tcp_fixture` | + `destructive` | Replace Existing TCP Fixture replaces an existing fixture of the same name. | p. 1145; `InstrumentOperations/ConstructTCPFixture.htm` |
| `analysis_operations.import_geometry_fit_profiles` | + `destructive` | Overwrite Profiles with Same Name? overwrites the job's like-named geometry fit profiles. | p. 652; `AnalysisOperations/ImportGeometryFitProfiles.htm` |
| `gdt_operations.set_datum_measurements`, `set_feature_check_measurements` | + `destructive` | Replace Existing Measurements? clears the measurements already associated with the datum or feature check. | pp. 710, 712; `GDT/SetDatumMeasurements.htm`, `GDT/SetFeatureCheckMeasurements.htm` |
| `construction_operations.construct_cross_section_cloud`, `construct_cross_section_cloud_user_select` | + `destructive` | Update Existing Cloud rebuilds an existing cross section cloud instead of creating a new one. | pp. 331, 332; `ConstructionOperations/PointClouds/ConstructCrossSectionCloud.htm`, `ConstructCrossSectionCloud-UserSelect.htm` |
| `instrument_operations.edit_scan_perimeter_profile` (2026 only) | + `destructive` | Clear Profile? (Briosa default true) clears the regions saved in the measurement profile before adding the new perimeters. | `InstrumentOperations/EditScanPerimeterProfile.htm` |
| `reporting_operations.remove_report_tag` | + `destructive` | Removes a defined report tag from the job file. This is unconditional; the operation was found in the same sweep. | p. 909; `ReportingOperations/RemoveReportTag.htm` |
| `instrument_operations.locate_instrument_ref_tie_in` | + `physical_motion` | Auto Survey makes the instrument point at and measure each nominal point. | p. 1059; `InstrumentOperations/LocateInstrumentRefTie.htm` |
| `file_operations.import_e57_file` | + `filesystem_write` | Saved Converted File saves the file after conversion. | p. 48; `FileOperations/FileImport/ImportE57File.htm` |
| `instrument_operations.start_instrument_interface` | + `external_io` | The optional Device IP Address names the instrument host. Initialize at Startup runs the instrument's initialization routine, but neither release says that it moves the instrument, so `physical_motion` is not added. | p. 1049; `InstrumentOperations/StartInstrumentInterface.htm` |
| `instrument_operations.instrument_operational_check` | + `filesystem_read`, `filesystem_write` | Check strings take file paths: SaveVideoFrame and the iVision Teach XML path write files; Set Auto Align File and Send Scan to SA read them. | p. 1091 ff.; `InstrumentOperations/InstrOpCheck-*.htm` |

`conditional-ui.json` lists every caller-reachable operator UI that rule 2
leaves unflagged, one entry per operation and request field: the value that
opens the UI, Briosa's default, whether that default opens it, the guard, and
the documentation in each target. The request guard uses the `caller_option`
and `caller_option_default_flips` entries; the latter are the rule 3 fields and
the decided `direct_cad_access` flip described below. The
`job_or_file_state` entries have no enabling field and are listed for the
maintainer: `file_operations.save` opens Save As when the job has never been
named, `export_vector_container_to_ascii_file` asks before overwriting an
existing file, and `configure_and_measure` asks about a missing measurement
profile unless the SA interaction mode is Silent. Four more come from the
licensed probe sessions, not the documentation, and list their evidence records
([#313](https://github.com/spatialanalyzer/briosa/issues/313)). Each opens a
blocking dialog that holds the MP until the operator clicks OK, after which the
MP returns code 3:
`make_collection_object_name_ref_list_wildcard_selection` when nothing matches
("No objects matched specified criteria."), `create_chart_from_vector_group`
when the template chart names no chart ("Template Chart Not found"), and
`construct_planes_bounding_point_group` for a blank High or Low plane name
("Blank 'High' Plane Not Allowed!", "Blank 'Low' Plane Not Allowed!"). The public
API cannot send a blank plane name. Under SA interaction mode Silent each of the
four returned code 3 at once, without the dialog, on both targets; the server
setting `Briosa:SpatialAnalyzer:InteractionMode` can apply Silent after each
Connect. Operations that are already
`interactive_ui` are not listed, except for the rule 3 fields. Progress bars,
callout and report content, graphics display options, and operations whose
purpose is to show or hide a window are not operator UI and are not listed.
`eng/Test-OperationClassificationTwins.ps1` checks that each entry names exactly
the targets that register the operation.

### Replacement options considered

Every MP input argument that each target's operations send (all of
`src/Briosa.Server/Operations/**`) was searched for overwrite, replace, delete,
remove, clear, purge, discard, reset, keep, existing, merge, append, update and
modify wording, and so were operation names with the same wording. Only an option
the caller can reach was considered, and it was flagged `destructive` only when
it removes SA objects or discards or replaces job state: existing SA entities,
definitions, profiles or measurements. Overwriting a caller-named file is
`filesystem_write`. These candidates were considered and are not flagged:

| Operation(s) | Option | Reason not flagged |
|---|---|---|
| the eight `reporting_operations.add_*_to_report_bar` | Clear Existing? | Clears tabs from the Report Bar, a view of existing items; no SA object or job data is removed (2024 pp. 951–961). |
| `file_operations.direct_cad_access` | Remove Empty Folders | Deletes only the empty folders that the import itself created from the CAD hierarchy (2024 p. 57). |
| `view_control.set_view_clipping_plane` | Remove Clipping Plane? | Removes a view clipping plane; view state only (2024 p. 231). |
| `view_control.highlight_objects`, `highlight_relationships` | No names and a false or omitted highlight flag | Clears highlighting in the view. |
| `view_control.highlight_point` | Show Point? | Changes highlighting in the view. |
| `utility_operations.set_object_notes`, `set_point_notes`, `set_collection_notes`, `set_folder_notes` | Append? (FALSE = Overwrite) | Replaces the note text like any property setter; no object, entity or definition is removed. |
| the six `relationship_operations.make_*_relationship` operations with Auto Update a Vector Group? | Auto Update a Vector Group? | Creates an auto-updating vector group; nothing existing is replaced. |
| `construction_operations.construct_point_cloud_from_existing_clouds`, `construct_point_clouds_from_existing_clouds_uniform_spacing`, `construct_surface_by_offsetting_surface`, `construct_surface_from_collection_of_surfaces` | Hide Original ... | Hides the source objects; visibility only. (Delete Original Surfaces? is flagged above.) |
| `construction_operations.construct_b_splines_from_intersection_of_plane_and_mesh` | Delete closed / unclosed lines below a segment count | Filters the curves the operation creates; no existing object is affected. |
| `cloud_and_mesh_operations.subdivide_cloud_by_point_spacing` (2026 only) | Keep All Groups? | Chooses which new clouds to keep; the documentation does not say the source cloud is changed. |
| `instrument_operations.auto_measure_points` | Force use of existing group? | Adds measured points to an existing group; nothing is replaced. |
| `instrument_operations.watch_point_to_point_with_view_zooming` | Update (TRUE) / Close (FALSE) | Updates or closes the watch window. |
| `cloud_and_mesh_operations.consolidate_mesh` (2026 only), `instrument_operations.combine_point_groups`, `reporting_operations.combine_sa_reports` | (operation) | Combine into a new or consolidated object; the documentation describes no removal. `combine_sa_reports` makes a uniquely named report. |
| `cloud_and_mesh_operations.reset_cloud_bounding_box`, `view_control.reset_ribbon_bar_to_default` | (operation) | Reset display settings or the ribbon layout; no job data. |
| `file_operations.copy_general_file`, `export_embedded_file`, the `export_ascii_*`, `export_ptx_point_clouds`, `export_vector_container_to_ascii_file` and `event_operations.export_event_ref_list` | Overwrite / Replace Existing? / Append? | Overwrite or append to caller-named files, which `filesystem_write` already covers. |

### Ongoing device workflows considered

Each operation's documentation was searched for starting or initiating
trapping, an inspection or measurement routine, a scan, or a mode that keeps
running after the call returns. The trapping, inspection, watch, guidance,
interface and calibration starters were already `exclusive_workflow`.
`set_remeasure_failed_checks_only`, `set_alignment_projector` and
`jump_instrument_to_new_location` were not, and the table above corrects them.
`measure`, `measure_nominal_feature` and the other single measurements finish
before they return.

Some measurement, scan, wizard and robot-motion operations can return while
the device or operator work keeps running, but only when the caller asks them
not to wait. The maintainer approved this policy, recorded on #293:

- The rows stay `admissible` and are classified by their waiting behavior.
- The request guard rejects the non-waiting value with `NotStarted` as an
  exclusive workflow until a lease design exists.
- The breaking release flipped Briosa's default to waiting for
  `auto_measure_specified_geometry` (Wait for Complete) and for
  `move_robot_machine_to_frame` and `move_robot_machine_to_named_destination`
  (Acknowledge Arrival). Those three were the only options whose default did not
  wait.

`conditional-background.json` lists these options in the same shape as
`conditional-ui.json`: one entry per operation and request field, with the
targets, the trigger (`caller_option`, or `caller_option_default_flips` for the
three default flips), the MP argument, the value that leaves work running,
Briosa's default and whether it leaves work running, the guard, a short
behavior note, and the documentation in each target. Each option was checked in each
target's documentation and operation mapping, which passes it through. A sweep
of every request field for wait, acknowledge, return, immediate, hold, block and
continue wording found no other such option on an admissible operation:
`auto_correspond_closest_point` and `multi_measurement_initiate` have the same
kind of option but are already `exclusive_workflow`, the watch operations'
Pause MP Until Closed is operator UI (listed in `conditional-ui.json`), and
`move_robot_machine_to_joint_pose_six_dof` has no acknowledge option.
`scan_cad_faces` and `scan_within_perimeter` are registered only by the 2026
target. `eng/Test-OperationClassificationTwins.ps1` checks that each entry names
exactly the targets that register the operation and that every listed operation
is `admissible`.

One caller option opens UI with Briosa's default but is not `interactive_ui`.
It remains a candidate for a default flip, because the request guard rejects a
default request unless the caller opted into interactive operations:

- `view_control.set_point_of_view_from_instrument_updates`
  `display_view_control` (default true) displays the view Control dialog;
  neither release says the dialog waits for the operator. The operation is an
  `exclusive_workflow`, so no request is admitted today.

Decided flip (maintainer decision, 2026-10-05):
`file_operations.direct_cad_access` `prompt_on_missing_components` now defaults
to false. It notifies the operator only when the CAD model has missing
components, so the UI depends on the file as well as the option. Its entry in
`conditional-ui.json` is a `caller_option_default_flips` entry; a request that
sends true needs the interactive opt-in.

## Regenerate the seed

Run from the repository root with the .NET SDK from `global.json` and Python 3.12:

```powershell
foreach ($target in '2026.1.0529.7', '2024.1.0508.5') {
    dotnet build "targets/$target/src/Briosa.Server/Briosa.Server.csproj" -c Release
    ./eng/classification/Export-OperationDescriptors.ps1 -TargetDirectory "targets/$target" -OutputDirectory artifacts/classification
}
python eng/classification/classify.py --descriptors-dir artifacts/classification --output-dir artifacts/classification
```

Then compare the output with the committed CSVs and the tables. Once a table
has been edited, the CSV no longer has to match it. Regenerating is a review
aid for an SA-version migration or a broad reclassification, not a build step.
Do not generate table rows or operations from it.

## Request guard

Each `caller_option` and `caller_option_default_flips` entry in
`conditional-ui.json` and `conditional-background.json` has a `guard` object:

| Key | Values | Meaning |
|---|---|---|
| `condition` | `when_true`, `when_false`, `when_present`, `when_non_empty`, `when_one_of` | Which request value enables the option: a Boolean value, a message (such as a file reference) that is present, a string that is not empty, or one of the enum values in `values` (protobuf value names). |
| `values` | protobuf enum value names | Only for `when_one_of`. |
| `absent` | `sends_true`, `sends_false`, `sends_nothing`, `rejected` | What Briosa sends when the caller omits the field: a Boolean value, nothing (or an empty value) that does not enable the option, or a request-mapping rejection for a required field. |

`briosa_default_enables_ui` and `briosa_default_leaves_work_running` follow from
the guard. Each target's `src/Briosa.Server/Security/OperationConditionalOptions.cs`
transcribes the guards of the entries that name it, one row per line, with the
operation, request field, MP argument, effect, and trigger.
`eng/Test-OperationConditionalOptions.ps1` fails, in CI, when an entry and a row
differ in either direction, or when a default flag disagrees with its guard.

Before mapping, reservation, or dispatch, `OperationRequestClassifier` reads the
typed request against those rows. A request that enables a UI option gains
`interactive_ui` and the `interactive` duration class; a request that enables a
background option is an exclusive workflow. A field the request type does not
declare with presence fails closed. `OperationConditionalOptionTests` builds the
real MP command for an omitted, an enabling, and a non-enabling value of every
entry and requires the classifier's verdict to match the MP argument the
mapping sends, so the guard cannot drift from the mapping. That test corrected
the recorded MP argument of
`relationship_operations.make_group_to_nominal_group_relationship` to the
label the mapping sends, `Display Closest Point Watch Window?`.

`instrument_operational_check` takes a free-form Check Type, and the documented
UI check strings are examples, not a closed list. Its guard is `when_non_empty`,
so every explicit check type needs the interactive opt-in. The maintainer
approved keeping it fail-closed (2026-10-05). Loosening it needs a reviewed list
of check strings that open no operator UI, recorded in the seed and enforced by
the guard. The `job_or_file_state` entries have no request field and are not
guarded.
