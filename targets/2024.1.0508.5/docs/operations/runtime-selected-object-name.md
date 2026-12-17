# Runtime-selected object name

`ConstructionOperations/MakeCollectionObjectNameRuntimeSelect` runs the MP step `Make a Collection Object Name - Runtime Select`. An operator selects one object in SpatialAnalyzer, and the call returns it as a `CollectionObjectName`: its collection, its name, and its own object type. Request and result fields are defined in the [construction protobuf contract](../../proto/briosa/construction_operations.proto).

The request's `object_type` is the selection filter. With `OBJECT_TYPE_ANY` the operator may select an object of any type. The result carries the type of the object that was selected, never `OBJECT_TYPE_ANY`.

The operation opens operator UI. It is admitted only with the `interactive_ui` opt-in or a per-operation override; see [command policy](command-policy-and-auditing.md). The call waits for the operator, so set a deadline that allows for the selection.

## How the result is read

When the MP step returns code 2 (success) or 4 (partial success), Briosa reads the output once with the SDK getter `GetObjectNameArg`. It expects one string that holds the collection, the object name, and the object type, separated by commas. One comma after the type is accepted, and so is an answer without it. The type must be an exact object-type name of this release. Nothing is trimmed.

When the answer is not exactly one object with its type, the call fails with gRPC `DataLoss` and returns no object:

| Condition | `diagnostic_code` |
| --- | --- |
| The getter refuses the output | `sdk-output-getter-rejected` |
| The collection is empty | `sdk-output-collection-object-collection-missing` |
| The object name is missing or empty | `sdk-output-collection-object-name-missing` |
| The type is missing or empty | `sdk-output-collection-object-type-omitted` |
| The type is not an object type of this release, differs in case or spacing, is `Any`, or is an item-only type such as `Relationship` | `sdk-output-collection-object-type-unrecognized` |
| The answer has more than three fields, for example because a name contains a comma | `sdk-output-retrieval-failed` |

A failed read preserves the MP result and the `Completed` execution disposition. Code 2 retains `Succeeded`. Code 4 retains `PartialSuccess`. Managed tests cover code 4 for this selector. It has not been observed in a licensed session. Briosa does not use the requested filter as the type, does not try another getter, and does not run the step again. Do not replay the call automatically. A new call asks the operator to select again.

## What has been observed

Before this correction the output was read with `GetCollectionObjectNameArg`. The reported calls on SpatialAnalyzer 2024.1.0508.5 ([#543](https://github.com/spatialanalyzer/briosa/issues/543)) failed with `sdk-output-collection-object-type-omitted` for a specific filter and for `ANY`. Only the `ANY` run compared both getters on the same selection. `GetCollectionObjectNameArg` supplied the collection and name without a type. `GetObjectNameArg` supplied the collection, the name and `Vector Group`, each followed by a comma.

That diagnosis used a diagnostic build. The later check used the public server.

On SpatialAnalyzer 2024.1.0508.5, [session 6](../testing/evidence/probe-session-6-2024.1.0508.5-2026-12-13.md#single-object-selection-57) verified the corrected public call with a plane on build `0.13.0-probe-s6`. In the completed run, both `OBJECT_TYPE_PLANE` and `OBJECT_TYPE_ANY` returned the selected plane with its actual type and MP code 2. All four operator checkpoints were clear. The record keeps match flags only.

Other object types, names containing commas and partial success remain unverified on this release. Portable tests exercise the mapping and failures through the production worker adapter with a managed SDK fake.

The original correction covered just this selector. The [single-name review](../development/single-name-outputs.md) lists the other outputs and their separate evidence. `MakeCollectionObjectNameRefListRuntimeSelect` still uses the list getter.

## Opt-in licensed scenario

This check requires an authorized operator at the SpatialAnalyzer desktop and a fresh scratch job containing a known plane. Run it only with a build whose dry plan for this selection shows `GetObjectNameArg`.

1. Start a single server for 2024.1.0508.5 with the standard profile and an admission override for this operation. Verify that the activated SDK and connected SpatialAnalyzer both match 2024.1.0508.5.
2. With `object_type` set to `OBJECT_TYPE_PLANE`, select the known plane.
3. With `object_type` set to `OBJECT_TYPE_ANY`, select the same plane again.

Before each call, check that the correct scratch job is open, the plane is visible and the operator is ready. After each call, check that SpatialAnalyzer responds with no prompt or dialog open. Stop on a license prompt, unexpected dialog, hang or unknown outcome. Do not retry a selection.

For a pass, both calls must finish, all four checks must be confirmed and both results must have MP code 2, the expected collection and object name, and type `OBJECT_TYPE_PLANE`. Record the versions, outcomes and match flags for each filter. Keep the selected names out of the record. This check covers one concrete type.
