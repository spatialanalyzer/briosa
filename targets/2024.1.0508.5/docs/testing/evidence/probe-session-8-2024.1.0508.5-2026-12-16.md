# SA 2024.1.0508.5 licensed probe session 8, 2026-12-16

[Relationship read](https://github.com/spatialanalyzer/briosa/issues/616) · [Radial projection](https://github.com/spatialanalyzer/briosa/issues/614)

The public read and both packaged tools reported the same three
unavailable lists for one plane fit. In a separate worker check, each
unsigned axis produced the expected radial landing. These results cover
only the fixtures and development package below.

## Scope and identity

Each attempt had separate maintainer approval, exclusive use of the
station, a fresh disposable job and a 30-minute limit. The two completed
checks verified both the activated SDK and the connected SpatialAnalyzer
at runtime as `2024.1.0508.5`. The operator confirmed the loaded job before
preflight and checked the job and responsiveness before and after each
step and tool call.

- [Server and worker source](https://github.com/spatialanalyzer/briosa/commit/52fa80ae90d438445c5a9d9b1d7e988d4055ec97) for `briosa-0.14.0-dev.2-sa-2024.1.0508.5-win-x64.zip`.
- ZIP SHA-256 `05442728890440eba9f306ec569d06b35f99709c1263a97589d63ba843bd330e`.
- The [probe harness](https://github.com/spatialanalyzer/briosa/tree/98fd14c90288c43406960a0fd9b3c1457dff3b2d/targets/2024.1.0508.5/tools/Briosa.LicensedProbes) was built separately.

The operator could not verify the foreground job during the first attempt at
probe 60 and stopped before preflight. There was no SDK connection, MP step
or tool read. After separate recovery approval the operator verified and
discarded only the reserved job without saving it. The station was idle.
The stopped attempt remains separate from the completed checks below.

The operator then ran probe 61 and, with new approval and a new job,
probe 60. The SDK registration was temporarily set to this release.

## Probe 60

The [public check](../licensed-probe-session.md#public-relationship-read)
used one server configured for `Unchanged` interaction mode. All nine
harness steps returned gRPC `OK`, successful execution, result retrieval
and MP code 2. The collection checks and plane fit passed. No association
setter ran.

Each interface read the same new fit once with `allow_partial_results`
set to `true`. All three returned `OK` with MP code 2 and the same five
ordered retrieval outcomes.

| Output | Result |
| --- | --- |
| `relationship_type` | Retrieved, nonblank |
| `individual_points` | Retrieved, nonempty list of named points |
| `point_groups` | Getter refused, no data |
| `point_clouds` | Getter refused, no data |
| `objects` | Getter refused, no data |

The checks required a name for each returned point. They did not compare
the list's membership or length with the fit inputs.

The CLI exited with code 0. Both packaged tools reported
`output-getters-refused`. MCP identified the three unavailable outputs
and set `do_not_retry` to `true`. No read was repeated. A refused getter
leaves the contents unknown. Other relationship shapes, the strict
failure and the final release package were outside this check.

## Probe 61

The [worker check](../licensed-probe-session.md#unsigned-radial-check)
used the packaged worker directly, with no public server. The harness at
the revision above replaced the signed axis argument with the unsigned
choice before dispatch. All 15 steps completed with `ExecuteStep` true,
successful result retrieval and MP code 2. The collection checks, source
point read and surface check against the expected perpendicular foot and
normal passed first.

| Name sent through `SetAxisNameArg` for `Axis` | Projection | Immediate destination read |
| --- | --- | --- |
| `Z Axis` | MP 2 | MP 2, matched the Z radial |
| `Y Axis` | MP 2 | MP 2, matched the Y radial |
| `X Axis` | MP 2 | MP 2, matched the X radial |

The projection declares no outputs. Each trial used a distinct destination
group. Its next step read the point by name and retrieved the vector and
all three scalar coordinates. Each matched the expected intersection
with the selected coordinate fixed. These observations establish each
landing at the time of its read. They do not test later persistence, other
geometries or the unmodified public RPC. No signed trial or parallel
projection ran in this check.

### Earlier signed trial

The harness recorded dispatch of positive X directly to the worker from
the 0.13.1 package. The monitor could not establish ownership or the
order of its stop relative to dispatch. The operator saw an axis error
dialog during recovery.
[Session 7](probe-session-7-2024.1.0508.5-2026-12-15.md) established no
execution result, MP code or destination effect for that trial. Signed Y
and Z were never sent. The build and fixture differed between sessions.
The new observations cannot explain the interruption or establish every
name the step accepts. Do not repeat an interrupted projection to find
out what happened.

### Binding decision

Use the three unsigned names for
[radial projection](../../operations/construction-surface-points.md#radial-projection)
in Server 0.14.0. The public X, Y and Z choices still denote the same
working-frame axes. The existing worker supports those names. The request,
validation, defaults, result and unsafe replay classification stay the same.
Parallel projection keeps its own binding.

## Station checks

Preflight and postflight passed for both completed checks with the
reserved job open. The operator then discarded only that job without
saving it. Both harness processes exited with code 0. The server and
shutdown helper for probe 60 also exited with code 0. Observed exits
do not establish graceful shutdown.

The first request to restore the original SDK registration timed out before
the registration program started. After a second request, a separate check
confirmed the original 2026 registration and found no remaining
SpatialAnalyzer, SDK or Briosa processes.
