# Highlighting objects and relationships

To clear all object highlights, call `ViewControl/HighlightObjects` with
no `object_names` and omit `high_light_objects` or set it to `false`.
For `ViewControl/HighlightRelationships`, do the same with `relationships`
and `high_light_relationships`. The [view control contract](../../proto/briosa/view_control.proto)
defines both requests. Each changes view state and returns execution details.
Neither reports which items are highlighted.

| Names | Flag | SDK inputs and expected effect |
| --- | --- | --- |
| One or more | `true` | Send the list, then the flag to highlight those items. |
| One or more | `false` or absent | Send the list, then the flag to remove only the named highlights. |
| None | `false` or absent | Skip the list setter and send only `false` to clear all highlights of that kind. |
| None | `true` | Attempt an empty list first. A refused setter stops the call before the flag. This combination has no verified effect. |

`ViewControl/HighlightPoint` takes one point name and is outside this change.

## What the licensed checks showed

Server 0.13.0 called the list setter even when clearing all highlights.
On SpatialAnalyzer 2026.1.0529.7, [session 5](../testing/evidence/probe-session-5-2026.1.0529.7-2026-12-11.md)
probe 44 showed that both empty lists with the flag set to `false` were
refused before execution. The calls returned `FailedPrecondition`,
`sdk-argument-rejected` and `NotStarted`. Both highlights stayed visible.

[Session 6, probe 53](../testing/evidence/probe-session-6-2026.1.0529.7-2026-12-13.md#highlight-controls-53)
tested the SDK inputs through the worker. With two planes and then two
relationships, separate calls highlighted the first and second items.
Although the last list named only the second item, skipping the list
setter and sending `false` cleared both with MP code 2. After both were
highlighted again, clearing the first by name left the second highlighted.
Sending an explicit empty list was refused before execution and left the
second highlighted. A clear naming both items removed the remaining highlight.

Neither session tried an empty list with `true` or checked whether clearing
one kind of highlight affects the other. Portable tests use a generated
gRPC client and the production worker adapter with a managed SDK fake.
The fake refuses an empty list before the flag setter runs.

## Licensed check for the corrected public calls

The corrected public calls still need licensed validation on SpatialAnalyzer
2026.1.0529.7. With separate approval, use a fresh scratch job and the matching
server. Follow the [session 5 procedure](../testing/licensed-probe-session.md#session-5-probes)
with `--phase public-api --probe 44` alone. In the dry plan, check that
each clear step shows only the flag setter. The plan omits argument values.
The [probe tests](../../tests/Briosa.LicensedProbes.Tests/SessionFiveProbeTests.cs)
verify that both flags are `false`.

Require a completed run, successful setup and MP code 2 for all four highlight and
clear steps. For each kind, confirm `highlight-shown` after highlighting
and `highlight-not-shown` after clearing. Follow the runbook's stop rules
and leave any unconfirmed effect open.
