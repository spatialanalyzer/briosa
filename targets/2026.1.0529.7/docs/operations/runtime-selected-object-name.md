# Runtime-selected object name

`ConstructionOperations/MakeCollectionObjectNameRuntimeSelect` runs the MP step `Make a Collection Object Name - Runtime Select`. An operator selects one object in SpatialAnalyzer, and the call returns it as a `CollectionObjectName`: its collection, its name, and its own object type. Request and result fields are defined in the [construction protobuf contract](../../proto/briosa/construction_operations.proto).

The request's `object_type` is the selection filter. With `OBJECT_TYPE_ANY` the operator may select an object of any type. The result carries the type of the object that was selected, never `OBJECT_TYPE_ANY`.

The operation opens operator UI. It is admitted only with the `interactive_ui` opt-in or a per-operation override; see [command policy](command-policy-and-auditing.md). The call waits for the operator, so set a deadline that allows for the selection.

## How the result is read

After the MP step succeeds, Briosa reads the output once with the SDK getter `GetObjectNameArg`. It expects one string that holds the collection, the object name, and the object type, separated by commas. One comma after the type is accepted, and so is an answer without it. The type must be an exact object-type name of this release. Nothing is trimmed.

When the answer is not exactly one object with its type, the call fails with gRPC `DataLoss` and returns no object:

| Condition | `diagnostic_code` |
| --- | --- |
| The getter refuses the output | `sdk-output-getter-rejected` |
| The collection is empty | `sdk-output-collection-object-collection-missing` |
| The object name is missing or empty | `sdk-output-collection-object-name-missing` |
| The type is missing or empty | `sdk-output-collection-object-type-omitted` |
| The type is not an object type of this release, differs in case or spacing, is `Any`, or is an item-only type such as `Relationship` | `sdk-output-collection-object-type-unrecognized` |
| The answer has more than three fields, for example because a name contains a comma | `sdk-output-retrieval-failed` |

In each of these cases the error reports the MP step as succeeded and the execution as completed: SpatialAnalyzer ran the step, and only the read failed. Briosa does not use the requested filter as the type, does not try another getter, and does not run the step again. Do not replay the call automatically. A new call asks the operator to select again.

## What has been observed

No licensed run on SpatialAnalyzer 2026.1.0529.7 has read this output, with `GetObjectNameArg` or with `GetCollectionObjectNameArg`, the getter used before this correction. It is therefore not known whether the call returned an object on this release before the correction, or whether it does now.

The correction follows a licensed diagnosis on SpatialAnalyzer 2024.1.0508.5 ([#543](https://github.com/spatialanalyzer/briosa/issues/543)). There, `GetCollectionObjectNameArg` returned the collection and the object name without a type, so the call always failed, and `GetObjectNameArg` returned the collection, the name, and the type for the same completed selection. The committed interop for 2026.1.0529.7 exposes `GetObjectNameArg` with the same signature. That is the only exact-target evidence for this getter on this release. If this release answers in another shape, the call fails as described above.

The corrected operation has **not** been run against a licensed SpatialAnalyzer 2026.1.0529.7 instance, and it remains at-risk until the scenario below has been run. Portable tests cover the mapping with the answer observed on 2024.1.0508.5 and with each failure above, from a generated gRPC client through the production worker adapter to a managed SDK fake.

Only this output changed getter. `MakeCollectionObjectNameRefListRuntimeSelect` and the other operations that read a single name with `GetCollectionObjectNameArg` are unchanged.

## Opt-in licensed scenario (not run)

This scenario has not been run. It needs explicit authorization for a licensed session, an operator at the SpatialAnalyzer desktop, and a scratch job with at least one vector group and one object of another type.

1. Start one Briosa server for 2026.1.0529.7 that admits the operation. Confirm that the activated SDK and the connected SpatialAnalyzer are both 2026.1.0529.7.
2. Specific filter: call the RPC with `object_type` set to `OBJECT_TYPE_VECTOR_GROUP`. The operator selects the vector group and confirms. Expect MP result code 2 and a result with the vector group's collection, its name, and `OBJECT_TYPE_VECTOR_GROUP`.
3. `ANY` filter: call the RPC with `object_type` set to `OBJECT_TYPE_ANY`. The operator selects the object of the other type and confirms. Expect MP result code 2 and a result with that object's collection, its name, and its own type.

Record the SpatialAnalyzer and activated SDK versions, the gRPC status, the MP result code, and whether each returned type matched the selected object. Do not record collection or object names. If a call fails, record its `diagnostic_code` and do not retry it: the code describes what the SDK answered on this release.
