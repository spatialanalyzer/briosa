# Highlighting objects and relationships

`ViewControl/HighlightObjects` runs the MP step `Highlight Objects`, and `ViewControl/HighlightRelationships` runs `Highlight Relationships`. Each takes a list of names and a flag: `object_names` with `high_light_objects`, and `relationships` with `high_light_relationships`. Request and result fields are defined in the [view control protobuf contract](../../proto/briosa/view_control.proto). Both operations change view state only and return no value. No shipped operation reads which items are highlighted.

| Names | Flag | What Briosa sends | Effect |
| --- | --- | --- | --- |
| one or more | `true` | the list, then the flag | highlights the named items |
| one or more | `false` or absent | the list, then the flag | removes the highlight of the named items and leaves the others |
| none | `false` or absent | the flag alone | clears all highlights |
| none | `true` | the list with no items, then the flag | not supported; see below |

`ViewControl/HighlightPoint` takes one point name, not a list, and is not covered here.

## Clearing all highlights

Send no names and leave the flag `false` or absent. Briosa then does not call the list setter and sends only the flag. On SpatialAnalyzer 2026.1.0529.7 this cleared the highlights and returned MP code 2.

Until this correction, Server 0.13.0 included, Briosa called the list setter with a list of no items for this request. The SDK refuses such a list before the step runs, so the call failed with gRPC `FailedPrecondition`, `diagnostic_code` `sdk-argument-rejected` and execution disposition `NotStarted`, and the highlights stayed. Clients need no change: the same request now clears the highlights.

## No names with the flag true

This request has no observed meaning. Briosa does not turn it into a clear, and does not turn it into a highlight of everything. It still calls the list setter with no items, as before. In every licensed observation the SDK refused that setter call, which comes before the flag is sent, so expect `FailedPrecondition` with `sdk-argument-rejected` and `NotStarted`. The refusal was observed only with the flag `false`; with the flag `true` it is expected, not observed. To highlight items, name them.

## What has been observed

On SpatialAnalyzer 2026.1.0529.7, in licensed sessions on one installation:

- [Session 5](../testing/evidence/probe-session-5-2026.1.0529.7-2026-12-11.md), probe 44: one highlighted plane and one highlighted relationship. Both requests with no names and the flag `false` were rejected before execution (`sdk-argument-rejected`, `NotStarted`), and both highlights stayed.
- A later session for [#555](https://github.com/spatialanalyzer/briosa/issues/555), probe 53 of the [licensed probe runbook](../testing/licensed-probe-session.md#session-6-probes), with two planes and then with two relationships:
  - highlighting the first item and then the second, each in a call of its own, showed both;
  - the step with the list setter skipped and the flag `false` cleared both and returned MP code 2;
  - with both highlighted again, a clear that named the first item left the second highlighted;
  - the list setter called with no items and the flag `false` was refused before execution (`sdk-argument-rejected`, `NotStarted`), and the second item stayed highlighted;
  - a clear that named both items removed the remaining highlight.

These are observations, not a vendor statement. The first two steps of each kind were made so that the last list a call had named held one item only: the step with the list setter skipped then cleared both items, not only that one.

Portable tests cover the four request shapes above through a generated gRPC client, the production worker adapter and a managed SDK fake that receives each list in a `VariantWrapper` and refuses a list of no items without executing. They do not establish behavior in a licensed SpatialAnalyzer session. The corrected server build itself has not been run against a licensed SpatialAnalyzer 2026.1.0529.7 instance: the session for #555 sent the corrected sequence from the worker phase of the probe harness, not through the gRPC server.
