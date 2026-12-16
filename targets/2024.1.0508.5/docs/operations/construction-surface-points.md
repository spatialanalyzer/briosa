# Points from surfaces and planes

The typed `ConstructionOperations` RPCs can intersect principal object axes with surfaces,
project named points onto surfaces and create points from a cylinder or a selected
surface face. Other operations create a UV grid, click points on surfaces or shift
a plane.

## Projection choices

Choose parallel or radial projection for a working coordinate frame (WCF)
axis, or spherical projection from the WCF origin. Supply at least one surface
and one source point. The destination group name, point prefix and suffix
default to empty strings. Both axis-based operations require an explicit
`WcfAxis` value. Omitting it or sending an unspecified or unknown value
fails validation before dispatch.

| Request value | Radial SDK name in Server 0.14.0 | Parallel SDK name, unchanged |
| --- | --- | --- |
| `WCF_AXIS_X` | `X Axis` | `+X Axis` |
| `WCF_AXIS_Y` | `Y Axis` | `+Y Axis` |
| `WCF_AXIS_Z` | `Z Axis` | `+Z Axis` |

## Radial projection

`ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxis` uses the selected
axis as the line from which the points project. Server 0.14.0 corrects
the name passed to `SetAxisNameArg` for `Axis`. Server 0.13.1 and the
0.14.0-dev.2 server use the signed names in the parallel column. The
request, public axis values and result are unchanged. The operation
returns execution details. Read the destination point to verify its position.

On SpatialAnalyzer `2024.1.0508.5`, [probe 61](../testing/evidence/probe-session-8-2024.1.0508.5-2026-12-16.md#probe-61)
used a development worker with the unsigned names. Each trial returned
MP code 2 and the next read found the expected landing. This covers one
fixture. The earlier signed X trial has an unknown outcome. Signed Y
and Z were not tested in that comparison.

All these operations change the job and are unsafe to replay. After an
interruption, inspect the job before deciding what to do. Upgrading does
not make it safe to repeat the call.

### Verification

Portable tests check each radial choice through the generated client and
a recording SDK. Discovery still reports `NO_RECORDED_GAP` for radial
projection. The binding has been reviewed and probe 61 exercised the
fixture. Under the [verification policy](../../../../docs/architecture/verification-strategy.md),
this status describes static review and fixture coverage. The corrected
public RPC still needs its own licensed check.

Any live check needs separate approval, a matching server and
a new disposable job on this exact release. Use the
[radial controls](../testing/licensed-probe-session.md#unsigned-radial-check)
with the public RPC and no worker substitution. Verify the source and
surface first. Use distinct destinations and check each landing by name
after MP code 2. Stop at the first failed check, prompt, hang or uncertain
outcome. Do not repeat the earlier signed trial.

## Other defaults and coverage

UV-grid construction defaults to five grids in each direction and base
name `UV Points`. An edge-point mode is required. The attended selector
has no input arguments. Clicking defaults the first point name to `p0`.
Plane shift and bound-growth values default to zero.

Portable tests cover argument order, bindings, defaults, invalid inputs
and registration. Further protected checks should cover the other
projection geometries, each edge mode, attended selection, clicking and
plane shifting on disposable fixtures. Record exact SA and SDK versions
and MP outcomes separately.
