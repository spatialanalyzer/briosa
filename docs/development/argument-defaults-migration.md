# Argument defaults migration

Contract major 3 changes what the server does when certain request fields are
absent or explicitly empty
([#243](https://github.com/spatialanalyzer/briosa/issues/243)). The reviewed
table, with evidence and per-target rows, is
[eng/classification/argument-defaults.md](../../eng/classification/argument-defaults.md).
This page lists what callers and client libraries change. Differences between
the two exact-SA targets are noted below.

## What changes for callers

A rejected request fails before dispatch with InvalidArgument, an
`OperationError` of kind Validation, diagnostic `request-validation-failed`, and
disposition NotStarted. Nothing reaches SpatialAnalyzer, so the request is safe
to correct and resend. Starting with Server 0.10.2, a single-field violation
also includes `request_validation` naming the field and the constraint, for
example `REQUIRED` for an absent required scalar
([#442](https://github.com/spatialanalyzer/briosa/issues/442)).

| Operation | Field | Contract 2.0 | Major 3 |
| --- | --- | --- | --- |
| `instrument_operations.locate_instruments_usmn` | `nominals_group` | Absent or empty name: rejected | Absent: setter omitted. Empty name: sent blank ("blank for none"). |
| `instrument_operations.locate_instruments_usmn` | `excluded_groups` | Empty list: rejected | Empty list: setter omitted, and SpatialAnalyzer runs USMN without it. |
| `reporting_operations.create_chart_from_vector_group` | `template_chart_name` | Absent or empty: rejected | Absent: setter omitted. Empty: rejected. |
| `utility_operations.set_user_interface_profile` | `profile_file_name` | Absent or empty: rejected | Absent: setter omitted. Empty: rejected. |
| `construction_operations.construct_planes_bounding_point_group` | `resulting_high_plane_name`, `resulting_low_plane_name` | Absent or empty: rejected | Absent: setter omitted, and SpatialAnalyzer uses its default plane name. Empty: rejected. |
| `analysis_operations.fit_geometry_to_point_group`, `fit_geometry_to_points`, `fit_geometry_to_point_group_projected_to_plane` | `starting_condition_geometry` | Absent or empty: rejected | Absent: setter omitted, and SpatialAnalyzer fits without a starting geometry. Empty: rejected. |
| `robot_operations.move_robot_machine_to_joint_pose_six_dof` | `joint_1` to `joint_6` | Absent: sent as 0 | Absent: rejected |
| `instrument_operations.set_instrument_weather_setting` | `set_automatically` | Absent: sent as false | Absent: rejected |
| `instrument_operations.set_instrument_weather_setting` | `temperature`, `pressure`, `relative_humidity` | Absent: sent as 0 | Absent: rejected when `set_automatically` is false; sent as 0 when it is true |
| `utility_operations.scale_objects` | `scale_factor` | Absent: sent as 0 | Absent: rejected |
| `instrument_operations.set_absolute_instrument_scale_factor`, `set_multiply_instrument_scale_factor` | `scale_factor` | Absent: sent as 0 | Absent: rejected |
| `robot_operations.set_robot_machine_model_link_parameters` | the 22 scalar parameters, `dh_alpha_component` through `segment_cg_mass_kg` | Absent: sent as 0 or false | Absent: rejected |
| `robot_operations.set_robot_machine_parameter` | `parameter_value` | Absent: sent as 0 | Absent: rejected |
| `instrument_operations.delete_measurement_observation`, `move_measurement_observation` | `observation_index` | Absent: sent as 0 | Absent: rejected |
| `vector_operations.delete_ith_vector_from_vector_group` | `vector_index` | Absent: sent as 0 | Absent: rejected |
| `utility_operations.delete_folder` | `folder_path` | Absent or empty: sent blank | Absent, empty or whitespace: rejected |
| `variables.delete_variable` | `name` | Absent or empty: sent blank | Absent, empty or whitespace: rejected |
| `variables.delete_variables_wildcard_match` | `variable_wildcard_criteria` | Absent or empty: sent blank | Absent, empty or whitespace: rejected |
| `vector_operations.delete_vector_by_name` | `vector_name` | Absent or empty: sent blank | Absent, empty or whitespace: rejected |
| `construction_operations.delete_collections_by_wildcard`, `delete_folders_by_wildcard` | `search_string` | Absent or empty: sent blank | Absent, empty or whitespace: rejected |
| `robot_operations.delete_robot_calibration` | `calibration_name` | Absent or empty: sent blank | Absent, empty or whitespace: rejected |
| `reporting_operations.remove_report_tag` | `tag_name` | Absent or empty: sent blank | Absent, empty or whitespace: rejected |
| `instrument_operations.measure_existing_single_point_manual_guide` | `measure_immediately` | Absent: sent as false | Absent: sent as true, as for the other measure operations |

An explicit 0 or false is still sent as given. A caller that relied on an old
zero, false or blank default sends that value explicitly.

## Relationship lists

Server 0.13.0 requires all four lists on `SetRelationshipAssociatedData`.
It also requires `bounding_points` on the 2026-only
`ExtractGeometryFromPointClouds`. The following changes apply from
[Server 0.13.1](https://github.com/spatialanalyzer/briosa/releases/tag/v0.13.1).
Calls that already supply all the lists keep working. To omit a list,
use the .NET 0.5.2 client or Python client 0.5.2 or 0.5.3.
JavaScript/TypeScript 0.5.3 still requires all four relationship lists
and, on SA 2026.1.0529.7, the bounding points.

- On both targets, supply one or more associated-data lists. For example,
  to send only point groups, supply the relationship name and a nonempty
  `point_groups` wrapper. Leave the other three wrappers unset. With no
  lists, the request fails before dispatch without a `request_validation`
  field detail because no particular list is required.
- On SA 2026.1.0529.7, leave `bounding_points` unset to extract without a
  boundary. Still supply the relationship and cloud names, geometry type
  and at least one seed point.

In either operation an empty wrapper fails with `NOT_EMPTY` on its
`values` field. The server skips the corresponding SDK setter only when
the wrapper is absent. Skipping a setter does not establish whether
SpatialAnalyzer preserves or clears existing data. See the
[client contract](../architecture/client-library-behavioral-contract.md#reviewed-fixed-defaults)
for how clients represent omitted lists.

## What does not change

- The relationship `tolerance` and `constraint` of the four `make_*_relationship`
  operations stay required. A caller that wants no limits passes an options
  value with every limit disabled.
- Ask for Point Name's `initial_value` and Import SA File's
  `selected_collections` stay required until licensed probes settle them.
- The quick fit's `other_objects_to_transform`
  (`instrument_operations.locate_instrument_group_to_surface_quick_fit`) and the
  four Feature Inspection Auto Filter lists (`point_names`, `group_names`,
  `cloud_names` and `feature_check_name_list`) stay required: an empty list is
  rejected. No licensed probe has shown that SpatialAnalyzer runs without them.
- Other optional strings that are sent blank when absent keep that behavior
  until a probe shows that omitting the setter is equivalent.

## Client libraries

All six first-party client products (dotnet, js and py, one package per exact-SA
target) change the same way:

- Make the template chart, the profile file and the fit seed
  (`starting_condition_geometry` of the three fit operations) optional, with no
  default value, and leave the field unset when the caller omits it. The USMN
  nominals group, the USMN `excluded_groups` list and the bounding plane names
  are already optional; an omitted list is sent empty.
- Make the quick fit's `other_objects_to_transform` and the four Feature
  Inspection Auto Filter lists required, matching the server.
- Make the relationship tolerance and constraint required. A client may offer a
  named all-disabled value, for example `ToleranceVectorOptions.NoLimits`, that
  the caller passes explicitly. It is never an implicit default.
- Make every field marked "Absent: rejected" above required, with no default.
  The weather values stay optional but lose their 0 default. Remove facade
  overloads and value-type member defaults that fill these fields in. For
  example, the dotnet model-link overload without a configuration goes.
- Default the manual-guide `measure_immediately` to true.
- Never send an empty value, 0, or false for an argument the caller left unset,
  and do not pre-validate empty strings; the server rejects them.
