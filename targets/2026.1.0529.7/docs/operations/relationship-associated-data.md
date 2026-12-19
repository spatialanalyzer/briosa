# Relationship associated data

`RelationshipOperations/GetRelationshipAssociatedData` runs the MP step `Get Relationship Associated Data`. It names one relationship and returns `associated_data`: the relationship type as text, and four lists, `individual_points`, `point_groups`, `point_clouds` and `objects`. Request and result fields are defined in the [relationship protobuf contract](../../proto/briosa/relationship_operations.proto). The operation only reads application state. It is in the read-only tier that the [CLI](briosa-cli.md) and the [MCP server](briosa-mcp.md) serve.

This guide describes the read in Server 0.14.0. Server 0.13.x still returns `DataLoss` if any of the list getters refuses the read. For `SetRelationshipAssociatedData`, see the [argument defaults migration](../../../../docs/development/argument-defaults-migration.md#relationship-lists).

## Opting in for one read

By default, the read requires all five outputs. Omitting `allow_partial_results` and setting it to `false` have the same effect. If the three object list getters refuse the read described below, the strict call returns `DataLoss` with `OutputRetrievalFailure`, `Completed`, `DoNotReplay` and no result. The error and each failed row carry `sdk-output-retrieval-failed`.

Set `allow_partial_results` to `true` only when you can use the type and points without knowing the other three lists. This optional Boolean is a Briosa result handling option for one call. It changes no MP argument, SDK call or admission rule. For example, the following JSON is the request for CLI `call relationship_operations.get_relationship_associated_data` or the value of `request` in MCP `briosa_query` for that operation.

```json
{
  "relationship_name": { "collection_name": "Relationships", "item_name": "R1" },
  "allow_partial_results": true
}
```

## How the result is read

When the MP step returns code 2 (success) or 4 (partial success), Briosa calls the five output getters once each, in MP order. `execution.output_retrievals` has one row per output: `relationship_type`, `individual_points`, `point_groups`, `point_clouds` and `objects`.

When all five getters return a value, the call returns `OK` and every row is `RETRIEVED` without a diagnostic, with or without opt-in. A list that SpatialAnalyzer returns without entries is an empty list, and its row is `RETRIEVED`.

A getter can also return false. That says that the SDK did not deliver the output. It does not say why, so it does not show that the relationship has no such entries.

## Individual points with three lists not delivered

Only an opted-in read can return an incomplete result. It must match the pattern [observed](#what-has-been-observed) for a new plane fit.

- The MP step returned code 2.
- The SDK returned a nonblank `relationship_type`.
- It returned at least one `individual_points` entry and every point has a nonblank target name.
- The getters of `point_groups`, `point_clouds` and `objects` each returned false.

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

The opted-in incomplete result produces audit event `2004` (completed, Information). The strict failure produces event `2005` (failed, Warning). Both audit entries record output retrieval as `failed`. The separate worker execution log still reports a warning.

## What still fails

Every other pattern in which a getter returns no usable value fails as before, with gRPC `DataLoss`, failure kind `OUTPUT_RETRIEVAL_FAILURE`, the diagnostic code `sdk-output-retrieval-failed`, the `Completed` disposition and `DoNotReplay`. Each failed row carries `sdk-output-retrieval-failed`. For example:

- `individual_points` was retrieved without entries, was not retrieved, or holds a point without a target name;
- `relationship_type` was not retrieved, or is empty or blank;
- one or two of the three other lists were retrieved, with or without entries, while a getter of another returned false;
- a getter returned a value that Briosa could not read as a list of this kind; or
- the MP step returned code 4 and a getter returned false.

A getter that throws stays an `SDK_CALL_FAULTED` failure. No other operation returns a result with a `FAILED` row.

## What has been observed

Servers 0.13.0 and 0.13.1 report `OPERATION_VALIDATION_STATUS_NO_RECORDED_GAP`.
Server 0.14.0 reports `OPERATION_VALIDATION_STATUS_FIXTURE_PENDING`.
The development observation below covers one fixture. CLI searches
with `--validated-only` and MCP searches with `validated_only` set to `true`
omit the whole operation. Admission is unchanged. The strict read still
requires all five getters to succeed.

On 2026-12-13, on a licensed SpatialAnalyzer 2026.1.0529.7 installation, a new relationship was read once ([record](https://github.com/spatialanalyzer/briosa/issues/556#issuecomment-7679254831)). `MakeGeometryFitOnlyRelationship` had created it in a fresh scratch job as a plane fit to one point group. The fit and the read each returned MP code 2. The type getter returned a value. The `Individual Points` getter returned a list with entries. The getters of `Point Groups`, `Point Clouds` and `Objects` each returned false. No setter of associated data ran. The record holds only these categories: no type text, names or counts were collected.

The fit named a point group, and the `Point Groups` getter still returned false. That is one more reason not to read a false answer as an empty list.

The first observation used a diagnostic build. On 2026-12-16,
[probe 60](../testing/evidence/probe-session-8-2026.1.0529.7-2026-12-16.md#probe-60) checked
the public read on SpatialAnalyzer `2026.1.0529.7` with Server 0.14.0-dev.2.
A generated gRPC client, the packaged CLI and MCP each read one new
plane fit once with the option enabled. All three returned MP code 2,
the type and a nonempty list of named points. The checks did not compare
the list’s membership or length with the fit inputs. The same three getters
refused retrieval. Both tools warned about the missing data.

This result applies to the development package. The licensed checks of the
signed Server 0.14.0 package on 2026-12-19 did not include this read.
Portable tests cover the generated client, worker
and SDK adapter with a managed fake, both tools and the other failure
patterns above.

Other relationship shapes are open. Earlier licensed reads of relationships that hold point groups, point clouds or objects did not record what each getter answered, so they do not show which getters return false for those shapes. The rule checks the five getter outcomes and the returned values. It does not check how the relationship was created. A different relationship that produces the same pattern qualifies for the same result. A different combination of refused getters still fails.

## Older CLI and MCP builds

Pair the CLI and MCP server with the matching Briosa Server release. The
0.13.x tools reject `allow_partial_results` as an unknown input, even
when the value is `false`. Omit the field with those tools. On the strict
refusal they report `outputs_incomplete` (CLI exit 9). A raw gRPC server
that predates the field can ignore it and return the same failure. The
matching clients and tools for Server 0.14.0 check compatibility before
sending an operation and cannot use a 0.13.x server. Never retry to recover the lists.

With the 0.14.0 tools, only an opted-in request can accept the incomplete result. The CLI and MCP server report `succeeded` (CLI exit 0) with `output-getters-refused`. MCP names the three undelivered lists and sets `do_not_retry` to `true`. Check the warning and rows even when the result goes to a file. An unexpected incomplete `OK` for a strict request conflicts with the call and gives `completion_evidence_unavailable` (CLI exit 10) with `result-execution-contract-violation`.

## Opt-in licensed scenario

[Probe 60](../testing/licensed-probe-session.md#public-relationship-read) prepares
the fixture and sends the generated request in steps 1 to 3. The two packaged
tool calls in step 4 are separate.

This check requires an authorized operator, a licensed SpatialAnalyzer 2026.1.0529.7 installation and a fresh scratch job. Run it only with a build that contains this change, for the server and for the CLI.

1. Start a single server for 2026.1.0529.7 with the standard profile and any admission that the creation steps below need. Verify that the activated SDK and the connected SpatialAnalyzer both match 2026.1.0529.7.
2. In the scratch job, create one point group. With `MakeGeometryFitOnlyRelationship`, create a relationship that fits a plane to that point group only. Confirm that the fit returns MP code 2.
3. Read the relationship once with `GetRelationshipAssociatedData` through a generated client with `allow_partial_results` set to `true`.
4. Read it once with the CLI `call` command and once with the MCP `briosa_query` tool. Opt in explicitly on each request.

Before each call, check that the scratch job is open. After each call, check that SpatialAnalyzer responds with no prompt or dialog open. Stop on a license prompt, an unexpected dialog, a hang or an unknown outcome. Do not repeat a read to change its result.

For a pass, each read must return `OK` with MP code 2, a type that is not blank, at least one individual point, three empty lists, and the five rows in the table above. The CLI must exit with code 0 and the warning `output-getters-refused`. MCP must set `do_not_retry` to `true` and name the three lists. Record the versions, the outcomes and the row states. Keep the type text, names and counts out of the record. If the getters answer differently, record what they returned. An ordinary five-getter success does not exercise the refused-getter case. Leave that case open.

This check covers one relationship shape.
