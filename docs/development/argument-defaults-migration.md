# Argument defaults migration

For the additional presence checks in Server 0.14.0, see
[required request members](contract-major-4.md#send-every-required-member).
For Server 0.14.0, use the clients in the [upgrade guide](contract-major-4.md).
The .NET and JavaScript/TypeScript 0.5.x and 0.6.0 and Python 0.5.x clients
named below work with Servers through 0.13.1.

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

Servers 0.10.0 through 0.13.0 require all four lists on
`SetRelationshipAssociatedData`. They also require `bounding_points` on
the 2026-only `ExtractGeometryFromPointClouds`. The following changes
apply from
[Server 0.13.1](https://github.com/spatialanalyzer/briosa/releases/tag/v0.13.1).
Calls that supply all four nonempty lists still pass this list check. To omit a list,
use .NET 0.5.2 or 0.6.0, Python 0.5.2 or 0.5.3, or JavaScript/TypeScript
0.6.0. JavaScript/TypeScript 0.5.x requires all four relationship lists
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

SpatialAnalyzer can still reject the update. In licensed checks on a
plane-fit relationship on each target, individual points, point groups
and point clouds each succeeded alone. Objects alone returned MP code 3.
See probe 47 for [SA 2024](../../targets/2024.1.0508.5/docs/testing/evidence/probe-session-5-2024.1.0508.5-2026-12-11.md) and
[SA 2026](../../targets/2026.1.0529.7/docs/testing/evidence/probe-session-5-2026.1.0529.7-2026-12-11.md).

## Optional scalars and the report template

On both targets, Servers 0.10.0 through 0.14.0 skip the SDK setter for
each absent field below. The client release determines which fields you
can omit. Python 0.5.2 and 0.5.3 support all six omissions.

| Operation | Field | Server versions | .NET and JavaScript/TypeScript changes |
| --- | --- | --- | --- |
| `MakeNewSaReport` | `sa_report_template` | 0.10.0 through 0.14.0 | .NET from 0.5.2. JavaScript/TypeScript from 0.6.0 |
| `ConstructPointGroupsFromVectorGroups` | `optional_group_name_suffix` | 0.10.0 through 0.14.0 | .NET from 0.6.0. Client 0.5.2 sent `""` |
| `ConstructPointsAtIntersectionOfPrincipalObjectAxesAndSurfaces` | `point_suffix` | 0.10.0 through 0.14.0 | .NET from 0.6.0. Client 0.5.2 sent `""` |
| `CreatePictureCallout` | `scale_image_percent` | 0.10.0 through 0.14.0 | .NET from 0.6.0. Client 0.5.2 sent `100` |
| `LrApdisActivateMcmCalibration` | `calibration_name`, `calibration_id` | 0.10.0 through 0.14.0 | .NET from 0.6.0. Client 0.5.2 sent `""` and `-1` |

For the five scalar fields, the server sends a supplied value as given,
including an empty string, 0 and -1. JavaScript/TypeScript 0.5.3 and
0.6.0 already leave them out when the caller omits the property. Rebuild direct
.NET calls against 0.6.0 to leave omitted arguments unset. A custom
delegate uses its own defaults. Set those to `null` to omit the fields. The
[.NET 0.6.0 upgrade notes](https://github.com/spatialanalyzer/briosa-dotnet/blob/c9235668a67d69c56d00354a42ef2e5ba141b0ce/README.md#breaking-changes-in-060)
cover the two changed method signatures and the required `Vector`
coordinates.

In probe 46 on each target, both suffix operations returned MP code 2
when the setter was skipped and when it received an empty string. The
comparison did not establish identical full names. See the records for
[SA 2024](../../targets/2024.1.0508.5/docs/testing/evidence/probe-session-5-2024.1.0508.5-2026-12-11.md) and
[SA 2026](../../targets/2026.1.0529.7/docs/testing/evidence/probe-session-5-2026.1.0529.7-2026-12-11.md).
The picture scale and both calibration selectors remain unverified on
each target. A calibration check needs Nikon Metrology Laser Radar hardware.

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
