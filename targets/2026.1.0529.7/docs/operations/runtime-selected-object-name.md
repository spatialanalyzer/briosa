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

No licensed run on SpatialAnalyzer 2026.1.0529.7 has read this output, with `GetObjectNameArg` or with `GetCollectionObjectNameArg`, the getter used before this correction. It is therefore not known whether the call returned an object on this release before the correction, or whether it does now.

The correction follows a licensed diagnosis on SpatialAnalyzer 2024.1.0508.5 ([#543](https://github.com/spatialanalyzer/briosa/issues/543)). The reported calls failed with both a specific filter and `ANY`. Only the `ANY` run compared the getters for the same selection. `GetCollectionObjectNameArg` supplied the collection and name without a type. `GetObjectNameArg` also supplied the selected type, `Vector Group`. The committed interop for 2026.1.0529.7 exposes `GetObjectNameArg` with the same signature. That is the only exact-target evidence for this getter on this release. If this release answers in another shape, the call fails as described above.

The corrected operation has **not** been run against a licensed SpatialAnalyzer 2026.1.0529.7 instance, and it remains at-risk until the scenario below has been run. Portable tests cover the mapping with the answer observed on 2024.1.0508.5 and with each failure above, from a generated gRPC client through the production worker adapter to a managed SDK fake.

Only this output changed getter. `MakeCollectionObjectNameRefListRuntimeSelect` and the other operations that read a single name with `GetCollectionObjectNameArg` are unchanged.

## Opt-in licensed scenario (not run)

This check requires an authorized operator at the SpatialAnalyzer desktop and a fresh scratch job containing a known plane. Run it only with a build whose dry plan for this selection shows `GetObjectNameArg`.

1. Start a single server for 2026.1.0529.7 with the standard profile and an admission override for this operation. Verify that the activated SDK and connected SpatialAnalyzer both match 2026.1.0529.7.
2. With `object_type` set to `OBJECT_TYPE_PLANE`, select the known plane.
3. With `object_type` set to `OBJECT_TYPE_ANY`, select the same plane again.

Before each call, check that the correct scratch job is open, the plane is visible and the operator is ready. After each call, check that SpatialAnalyzer responds with no prompt or dialog open. Stop on a license prompt, unexpected dialog, hang or unknown outcome. Do not retry a selection.

For a pass, both calls must finish, all four checks must be confirmed and both results must have MP code 2, the expected collection and object name, and type `OBJECT_TYPE_PLANE`. Record the versions, outcomes and match flags for each filter. Keep the selected names out of the record. This check covers one concrete type.
