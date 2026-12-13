# Relationship associated data

`RelationshipOperations/GetRelationshipAssociatedData` runs the MP step `Get Relationship Associated Data`. It names one relationship and returns `associated_data`: the relationship type as text, and four lists, `individual_points`, `point_groups`, `point_clouds` and `objects`. Request and result fields are defined in the [relationship protobuf contract](../../proto/briosa/relationship_operations.proto). The operation only reads application state. It is in the read-only tier that the [CLI](briosa-cli.md) and the [MCP server](briosa-mcp.md) serve.

This guide describes a proposed Server 0.14.0 change to the read. Server 0.13.x still returns `DataLoss` if any of the list getters refuses the read. For `SetRelationshipAssociatedData`, see the [argument defaults migration](../../../../docs/development/argument-defaults-migration.md#relationship-lists).

## How the result is read

When the MP step returns code 2 (success) or 4 (partial success), Briosa calls the five output getters once each, in MP order. `execution.output_retrievals` has one row per output: `relationship_type`, `individual_points`, `point_groups`, `point_clouds` and `objects`.

When all five getters return a value, the call returns `OK` and every row is `RETRIEVED`. A list that SpatialAnalyzer returns without entries is an empty list, and its row is `RETRIEVED`.

A getter can also return false. That says that the SDK did not deliver the output. It does not say why, so it does not show that the relationship has no such entries.

## Individual points with three lists not delivered

The proposed change returns a result for one pattern in which three getters returned false. It is the pattern [observed](#what-has-been-observed) for a new plane fit. All of these must hold:

- the MP step returned code 2;
- `relationship_type` was retrieved and is not blank;
- `individual_points` was retrieved with at least one point, and every point has a target name; and
- the getters of `point_groups`, `point_clouds` and `objects` each returned false.

The call then returns `OK`:

| Part of the result | Content |
| --- | --- |
| `associated_data.relationship_type`, `associated_data.individual_points` | As retrieved. |
| `associated_data.point_groups`, `associated_data.point_clouds`, `associated_data.objects` | Empty. These lists were not delivered. |
| `execution` | `MP_EXECUTION_STATE_SUCCEEDED` with code 2. |
| Rows `relationship_type`, `individual_points` | `RETRIEVED`. |
| Rows `point_groups`, `point_clouds`, `objects` | `FAILED`, each with the diagnostic code `sdk-output-getter-refused`. |

The result message has no field that separates an empty list from a list that was not delivered. Only the three `FAILED` rows do. A caller that needs to know whether the relationship has point groups, point clouds or objects must read the rows, and must treat those three lists as unknown when the rows are `FAILED`. The code `sdk-output-getter-refused` appears only on these rows of this result.

Briosa does not call a getter again and does not run the step again. A new call is a new read, and nothing shows that it delivers the three lists.

A request that returns this result now produces audit event `2004` (completed, Information). The earlier failure produced event `2005` (failed, Warning). The audit entry still records output retrieval as `failed`. The separate worker execution log still reports a warning.

## What still fails

Every other pattern in which a getter returns no usable value fails as before, with gRPC `DataLoss`, failure kind `OUTPUT_RETRIEVAL_FAILURE`, the diagnostic code `sdk-output-retrieval-failed`, the `Completed` disposition and `DoNotReplay`. Each failed row carries `sdk-output-retrieval-failed`. For example:

- `individual_points` was retrieved without entries, was not retrieved, or holds a point without a target name;
- `relationship_type` was not retrieved, or is empty or blank;
- one or two of the three other lists were retrieved, with or without entries, while a getter of another returned false;
- a getter returned a value that Briosa could not read as a list of this kind; or
- the MP step returned code 4 and a getter returned false.

A getter that throws stays an `SDK_CALL_FAULTED` failure. No other operation returns a result with a `FAILED` row.

## What has been observed

On 2026-12-13, on a licensed SpatialAnalyzer 2024.1.0508.5 installation, a new relationship was read once ([record](https://github.com/spatialanalyzer/briosa/issues/556#issuecomment-7680096093)). `MakeGeometryFitOnlyRelationship` had created it in a fresh scratch job as a plane fit to one point group. The fit and the read each returned MP code 2. The type getter returned a value. The `Individual Points` getter returned a list with entries. The getters of `Point Groups`, `Point Clouds` and `Objects` each returned false. No setter of associated data ran. The record holds only these categories: no type text, names or counts were collected.

The fit named a point group, and the `Point Groups` getter still returned false. That is one more reason not to read a false answer as an empty list.

That observation was made with a diagnostic build that reads each getter's answer. The corrected RPC, and the CLI and MCP handling of its result, have **not** been run against a licensed SpatialAnalyzer 2024.1.0508.5 installation. They remain at-risk until the scenario below has been run. Portable tests cover the result from a generated gRPC client through the private worker channel and the production worker adapter to a managed SDK fake, then through the CLI and the MCP server, and cover each neighbouring pattern above as a failure.

Other relationship shapes are open. Earlier licensed reads of relationships that hold point groups, point clouds or objects did not record what each getter answered, so they do not show which getters return false for those shapes. The rule checks the five getter outcomes and the returned values. It does not check how the relationship was created. A different relationship that produces the same pattern qualifies for the same result. A different combination of refused getters still fails.

## Older CLI and MCP builds

The CLI and MCP server shipped with Server 0.13.x for this target accept an `OK` result only when every row is `RETRIEVED`. Against a server with this change, they report this result as `completion_evidence_unavailable` (CLI exit code 10) with the diagnostic code `result-execution-contract-violation`, and do not treat it as evidence that the read completed. Against an earlier server, the same relationship gave `outputs_incomplete` (CLI exit code 9).

Use the CLI and MCP server from the same package as the server. They report the result as `succeeded` with the warning `output-getters-refused`, and the MCP notice names the three lists that were not delivered. MCP sets `do_not_retry` to `true` for this completed read. Check the warning before using the lists. An exit code of 0 alone does not establish that every getter succeeded.

## Opt-in licensed scenario (not run)

This check requires an authorized operator, a licensed SpatialAnalyzer 2024.1.0508.5 installation and a fresh scratch job. Run it only with a build that contains this change, for the server and for the CLI.

1. Start a single server for 2024.1.0508.5 with the standard profile and any admission that the creation steps below need. Verify that the activated SDK and the connected SpatialAnalyzer both match 2024.1.0508.5.
2. In the scratch job, create one point group. With `MakeGeometryFitOnlyRelationship`, create a relationship that fits a plane to that point group only. Confirm that the fit returns MP code 2.
3. Read the relationship once with `GetRelationshipAssociatedData` through a generated client.
4. Read it once with the CLI `call` command and once with the MCP `briosa_query` tool.

Before each call, check that the scratch job is open. After each call, check that SpatialAnalyzer responds with no prompt or dialog open. Stop on a license prompt, an unexpected dialog, a hang or an unknown outcome. Do not repeat a read to change its result.

For a pass, each read must return `OK` with MP code 2, a type that is not blank, at least one individual point, three empty lists, and the five rows in the table above. The CLI must exit with code 0 and the warning `output-getters-refused`. MCP must set `do_not_retry` to `true` and name the three lists. Record the versions, the outcomes and the row states. Keep the type text, names and counts out of the record. If the getters answer differently, record what they returned. An ordinary five-getter success does not exercise the refused-getter case. Leave that case open.

This check covers one relationship shape.
