# Upgrading to Server 0.14.0

Server [0.14.0](https://github.com/spatialanalyzer/briosa/releases/tag/v0.14.0)
was published on 2026-12-19. It changes request validation and recovery
advice. The table lists the matching clients for both
SpatialAnalyzer releases. If you use **Server 0.13.1**, keep the client
versions in its row until you can upgrade the server and client together.

| Server | Compatibility | .NET | JavaScript and TypeScript | Python |
| --- | --- | --- | --- | --- |
| 0.13.1, published | 3.3 | 0.6.0 | 0.6.0 | 0.5.3 |
| 0.14.0-dev.2 | 4.0 | 0.7.0 | 0.7.0 | 0.6.0 |
| 0.14.0 with object inputs, published | 4.1 | 0.7.0 | 0.7.0 | 0.6.0 |
| 0.14.0 with typed item inputs, published | 4.1 | 0.8.0 | 0.8.0 | 0.7.0 |

For Server 0.14.0, prefer the clients with typed item inputs.
Install the published packages for your exact SpatialAnalyzer release.
Verify each server ZIP against its checksum on the
[release page](https://github.com/spatialanalyzer/briosa/releases/tag/v0.14.0).
Briosa Installer 0.4.2 offers both Server 0.14.0 and 0.13.1 through the
[signed download catalog](https://briosa.dev/downloads/). For a portable
installation, extract the complete ZIP.
A version pin alone will not make a folder such as `C:\Briosa` discoverable.
If your client starts the server, set the absolute path to the extracted
`Briosa.Server.exe` in its server selection. Use `ExecutablePath` in .NET,
`executablePath` in JavaScript or TypeScript, or `executable_path` in Python.
Clear any installation ID. If you restrict allowed scopes, include
`portable`. Check that version pins match and any worker path points to the
same package.
If you start the server separately, point the matching CLI at the running
server's loopback address with `--endpoint`.

These clients send item references.

| SpatialAnalyzer | Server 0.14.0 | .NET 0.8.0 | JavaScript and TypeScript 0.8.0 | Python 0.7.0 |
| --- | --- | --- | --- | --- |
| 2024.1.0508.5 | [ZIP](https://github.com/spatialanalyzer/briosa/releases/download/v0.14.0/briosa-0.14.0-sa-2024.1.0508.5-win-x64.zip) | [NuGet](https://www.nuget.org/packages/Briosa.2024.1.0508.5/0.8.0) | [npm](https://www.npmjs.com/package/@spatialanalyzer/briosa-2024.1.0508.5/v/0.8.0) | [PyPI](https://pypi.org/project/briosa-2024-1-0508-5/0.7.0/) |
| 2026.1.0529.7 | [ZIP](https://github.com/spatialanalyzer/briosa/releases/download/v0.14.0/briosa-0.14.0-sa-2026.1.0529.7-win-x64.zip) | [NuGet](https://www.nuget.org/packages/Briosa.2026.1.0529.7/0.8.0) | [npm](https://www.npmjs.com/package/@spatialanalyzer/briosa-2026.1.0529.7/v/0.8.0) | [PyPI](https://pypi.org/project/briosa-2026-1-0529-7/0.7.0/) |

These clients send object references.

| SpatialAnalyzer | Server 0.14.0 | .NET 0.7.0 | JavaScript and TypeScript 0.7.0 | Python 0.6.0 |
| --- | --- | --- | --- | --- |
| 2024.1.0508.5 | [ZIP](https://github.com/spatialanalyzer/briosa/releases/download/v0.14.0/briosa-0.14.0-sa-2024.1.0508.5-win-x64.zip) | [NuGet](https://www.nuget.org/packages/Briosa.2024.1.0508.5/0.7.0) | [npm](https://www.npmjs.com/package/@spatialanalyzer/briosa-2024.1.0508.5/v/0.7.0) | [PyPI](https://pypi.org/project/briosa-2024-1-0508-5/0.6.0/) |
| 2026.1.0529.7 | [ZIP](https://github.com/spatialanalyzer/briosa/releases/download/v0.14.0/briosa-0.14.0-sa-2026.1.0529.7-win-x64.zip) | [NuGet](https://www.nuget.org/packages/Briosa.2026.1.0529.7/0.7.0) | [npm](https://www.npmjs.com/package/@spatialanalyzer/briosa-2026.1.0529.7/v/0.7.0) | [PyPI](https://pypi.org/project/briosa-2026-1-0529-7/0.6.0/) |

The .NET 0.7.0, JavaScript and TypeScript 0.7.0 and Python 0.6.0
clients accept compatibility 4.0 or a later revision of 4. With Server
0.14.0 they can use every value their object fields can express. Their
object fields cannot express item-only types such as Event or TCP Fixture.

The .NET 0.8.0, JavaScript and TypeScript 0.8.0 and Python 0.7.0
clients add the item fields and require compatibility 4.1 or a later
revision of 4. They check the server at installation selection and
again at live discovery. They refuse a server that declares compatibility
4.0, such as `0.14.0-dev.2`, before launch. Use the CLI and MCP tools from
the server package. The Server 0.14.0 tools also require compatibility 4.1.

For source builds, use the complete `0.14.0-dev.4` protocol checkpoint
or its successor. An intermediate local `0.14.0-dev.3` checkpoint also
declared 4.1 but included only the TCP fixture changes. A revision
check cannot distinguish that snapshot from the full contract.

For development builds such as `0.14.0-dev.2`, opt in to prerelease
selection even when pinning an installation. Use the CLI and MCP
executable from the same package as the server. The 0.13.1 tools also
reject Server 0.14.0 at discovery.

## Change the server and client together

A package targets either `2024.1.0508.5` or `2026.1.0529.7`. Keep the target
fixed through installation selection, discovery and execution. You can
install both server lines side by side. Automatic selection filters for the
right contract before choosing a version. An explicit version pin cannot
override that check. Installation selection rejects a mismatched major
before launch. When attaching to an existing endpoint, check its identity
and compatibility before submitting an operation.

The protobuf package remains `briosa`. The two numbers in the compatibility
field are a major and a revision. Major 4 starts at revision zero with the
features available in 3.3, including caller restrictions, typed policy denial
details and lifecycle bounds. A higher revision on another major does not
qualify. The new CLI stops at `GetServerInfo` on an older server and exits
with code 5. A tool call against that server leaves a new MCP session
unattached.

## Revision 1

A collection item can represent a dimension, event, relationship,
report, calibration appliance node or scale bar. The 95 inputs on 90
operations include four TCP fixture inputs. For the other 91 inputs on
86 operations, replace the object field with its item alternative.
A reference to a relationship, for example, now uses
`relationship_item` with `item_name` and `ITEM_TYPE_RELATIONSHIP`.
The field map for [SA 2024](../../targets/2024.1.0508.5/docs/operations/typed-item-inputs.md)
or [SA 2026](../../targets/2026.1.0529.7/docs/operations/typed-item-inputs.md)
also covers lists and optional report templates. Earlier callers can
keep sending their object fields. Send one encoding per input.

Use item references for TCP fixtures. Send only the item field and
read the item result. Do not cast object type numbers to item type
numbers. For each target see the field table and example for
[SA 2024](../../targets/2024.1.0508.5/docs/operations/tcp-fixtures.md)
or [SA 2026](../../targets/2026.1.0529.7/docs/operations/tcp-fixtures.md).

Revision 1 retains the original fields for existing callers. If a
`ConstructTcpFixture` call using the old field completes and the SDK returns
`TCP Fixture`, the object field cannot carry that answer. Expect
`DataLoss` with completion evidence. Inspect the job. Never replay
the construction to recover the answer.

Several single-name reads now use one typed getter. This includes
`GetCollectionObjectNameVariable`, which lost the type during a
licensed SA 2026 check. See the separate coverage and verification
limits for [SA 2024](../../targets/2024.1.0508.5/docs/development/single-name-outputs.md)
and [SA 2026](../../targets/2026.1.0529.7/docs/development/single-name-outputs.md).
On 2026-12-19 this read returned the stored plane with its type from each
signed Server 0.14.0 package ([record](https://github.com/spatialanalyzer/briosa/issues/619)).

## Move to the item reference clients

In .NET 0.8.0, JavaScript and TypeScript 0.8.0 and Python 0.7.0, 95 inputs
on 90 methods take an item reference. Method and parameter names stay the
same. Update these calls and rebuild compiled applications. Choose each
item type by name.

- `AppendItemsToSaReport` and `LocateInstrumentBestFitNominalGeometry` take
  lists of items and keep your order.
- The report template of `MakeNewSaReport` remains optional.
- `DefineReportTemplate` still takes object references, including its list
  of report items.
- `ConstructTcpFixture` also returns an item reference. Pass it to later
  calls, because its name can differ from the one you requested.

Each guide lists the changed methods.

| Client | Item references | TCP fixtures |
| --- | --- | --- |
| .NET 0.8.0 | [Both releases](https://github.com/spatialanalyzer/briosa-dotnet/blob/3426e6da7375b2e4f86589fc024fb7a4249a8869/docs/item-reference-migration.md) | [Both releases](https://github.com/spatialanalyzer/briosa-dotnet/blob/3426e6da7375b2e4f86589fc024fb7a4249a8869/docs/tcp-fixture-item-migration.md) |
| JavaScript and TypeScript 0.8.0 | [Both releases](https://github.com/spatialanalyzer/briosa-js/blob/c48177846a5ec07eb559d2f5d53d8567de04ee6b/docs/item-reference-migration.md) | [Both releases](https://github.com/spatialanalyzer/briosa-js/blob/c48177846a5ec07eb559d2f5d53d8567de04ee6b/docs/tcp-fixture-item-migration.md) |
| Python 0.7.0 | [SA 2024](https://github.com/spatialanalyzer/briosa-py/blob/e3ea43f4def6ffa010ceeed99aa78ab9f68588e3/targets/2024.1.0508.5/README.md#item-references-after-client-060) and [SA 2026](https://github.com/spatialanalyzer/briosa-py/blob/e3ea43f4def6ffa010ceeed99aa78ab9f68588e3/targets/2026.1.0529.7/README.md#item-references-after-client-060) | [SA 2024](https://github.com/spatialanalyzer/briosa-py/blob/e3ea43f4def6ffa010ceeed99aa78ab9f68588e3/targets/2024.1.0508.5/README.md#tcp-fixtures) and [SA 2026](https://github.com/spatialanalyzer/briosa-py/blob/e3ea43f4def6ffa010ceeed99aa78ab9f68588e3/targets/2026.1.0529.7/README.md#tcp-fixtures) |

`ConstructTcpFixture` can still fail in these clients after the command
completes. This happens when SpatialAnalyzer returns no fixture type or
when the reply is incomplete. The fixture may already exist. Inspect the
job and never repeat the construction, even after changing versions. The
client does not retry it.

To return to object references, reinstall .NET 0.7.0, JavaScript and
TypeScript 0.7.0 or Python 0.6.0 with the application build made for it.
Keep Server 0.14.0. Earlier calls keep their effects in the job.

## Send every required member

Older servers could substitute zero, false or unit scale for missing members.
On Server 0.14.0 a missing required member produces `InvalidArgument`,
`REQUIRED` and `NotStarted` before worker dispatch. Read the dotted
`request_validation.field_path` to find the member. A repeated field uses
its schema path, for example `instruments.instrument_id`. Check each entry
in the list.

| Supplied value | What to check before sending |
| --- | --- |
| `Vector` | Set `x`, `y` and `z`, including zero coordinates. This includes the robot link's `segment_cg_in_segment`. |
| `CollectionInstrumentId` or `CollectionMachineId` | Supply a nonblank `collection_name` and the numeric `instrument_id` or `machine_id` on every entry. An explicit ID of zero is present. |
| `FilterProximitySettings` | Supply all six distances, all three supported modes and both flags. Set a false flag explicitly. |
| `WorldTransform` | Supply the transform and `scale_factor`. Send `1.0` for unit scale. |

For example, a vector at the origin has all three fields.

```json
{ "x": 0, "y": 0, "z": 0 }
```

A supplied blank instrument or machine collection name fails with
`NOT_BLANK`. An explicitly unspecified proximity mode fails with
`SUPPORTED_CHOICE`. Other constraints on the operation still apply.
Optional outer arguments remain optional. Object, item, point, group,
vector group and vector name references keep their optional collection
names. Rebuild .NET callers with an explicit `CollectionMachineId.MachineId`
and include that member in serialized input.

## Decide whether a relationship read can use incomplete data

Keep the usual strict call if you need all five outputs. On
`GetRelationshipAssociatedData`, omitting `allow_partial_results` or setting
it to `false` keeps a getter refusal after MP success as `DataLoss`, with
no partial result. Setting the field to `true` applies to one read only.

The only accepted incomplete result has MP code 2, a nonblank relationship
type, one or more individual points with nonblank target names, and refusals
from the point group, point cloud and object getters. Inspect all five
retrieval rows. Each refused list is unavailable. A retrieved empty list
is known to be empty. A getter fault still fails the call. Loss of the
worker before its reply can leave completion unknown.

On each target, [probe 60](https://github.com/spatialanalyzer/briosa/issues/616)
confirmed this incomplete result through generated gRPC, CLI and MCP
with one new plane fit on Server 0.14.0-dev.2. That development check
leaves other fixtures open. The licensed checks of the signed packages
on 2026-12-19 did not include this read. Server 0.14.0 reports
`OPERATION_VALIDATION_STATUS_FIXTURE_PENDING` for the whole operation.
Validated-only searches omit both modes. Admission is unchanged. See the examples
for [SA 2024](../../targets/2024.1.0508.5/docs/operations/relationship-associated-data.md)
and [SA 2026](../../targets/2026.1.0529.7/docs/operations/relationship-associated-data.md).

## Check the job after an interrupted radial projection

`ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxis` keeps the
same X, Y and Z request choices. Server 0.14.0 passes unsigned axis
names to the SDK for this operation. Parallel projection is unchanged.
No new field or client change is needed for the axis correction.

Earlier signed X trials used the worker from the 0.13.1 package directly.
Both stopped with unknown outcomes. Inspect the job for effects. Never
repeat a projection to recover its result, even after upgrading.
Separate worker trials with unsigned names
verified the three destinations on [SA 2024](../../targets/2024.1.0508.5/docs/testing/evidence/probe-session-8-2024.1.0508.5-2026-12-16.md#probe-61)
and [SA 2026](../../targets/2026.1.0529.7/docs/testing/evidence/probe-session-8-2026.1.0529.7-2026-12-16.md#probe-61).
The corrected public RPC still needs its own licensed check.

## Recover without replaying an interrupted call

Read `GetSpatialAnalyzerSdkState` for the affected generation. Each admitted call
refused by the supervisor before dispatch has its own disposition and
replay guidance.

| State | Later refusal | Next action |
| --- | --- | --- |
| `RECOVERY_AVAILABLE` | `WORKER_UNAVAILABLE`, `sdk-recovery-required`, `WORKER_REPLACEMENT` | The lifecycle owner can request generation-checked recovery without replay, then reconnect. |
| `OPERATOR_ACTION_REQUIRED` | `OPERATOR_INTERVENTION_REQUIRED` | Inspect the station. A cleanup hold before the first connection carries `sdk-operator-action-required`. |
| Never started, stopped or disconnected | `WAIT_FOR_READINESS` | Have the lifecycle owner start or connect the SDK as needed. |

The refused call's `NOT_STARTED` and `MAY_REPLAY` apply only to that call.
Preserve the earlier interrupted call's own evidence, including any
`STARTED_OUTCOME_UNKNOWN`. Never repeat it automatically. The CLI can
decline a recovery request when an incident requires operator attention.
During a cleanup hold, the CLI and MCP refuse both stop and recovery with
`lifecycle-operator-action-required`. After inspecting the station, the
lifecycle owner can retry cleanup through the server's `StopSpatialAnalyzerSdk`
or `RecoverSpatialAnalyzerSdk` RPC using the observed generation. See
[process ownership](../architecture/runtime-boundary-and-lifecycle.md#process-and-com-ownership)
and [the recovery rules](../architecture/execution-outcomes-and-recovery.md#calls-refused-on-a-retired-generation).

## Roll back to Server 0.13.1

Restore the 0.13.1 server together with its worker, CLI and MCP tools.
Use .NET or JavaScript and TypeScript 0.6.0 or Python 0.5.3 and the
application build made for that client. Update every pinned version and
path to match. Direct gRPC callers must restore the earlier request
fields. Stop any workflow that needs an item-only type such as Event or
TCP Fixture.

A rollback leaves the effects of earlier calls in the job. Never repeat a
call to recover its result. This includes a `ConstructTcpFixture` call that
completed with `DataLoss`.

## Evidence and release status

The [release checks](../../compatibility/README.md#server-0140-release-checks)
ran the six published packages of the object input row against the
Server 0.14.0 simulator for their SpatialAnalyzer release. All six passed.
The 26 earlier packages refused the server before launch. That run
predates .NET 0.8.0, JavaScript 0.8.0 and Python 0.7.0. These clients have
no tested pair in the [compatibility matrix](../../compatibility/matrix.json),
which records tested pairs only when they have their own evidence. The
[current inventory](../../compatibility/README.md#current-inventory-after-server-0140)
lists them for later checks.
The [development checks](../../compatibility/README.md#development-checks-for-server-0140)
used the earlier `0.14.0-dev.2` simulator.

On 2026-12-19 each signed Windows package passed the 57-step Silent sweep
on its exact SpatialAnalyzer release. In a separate scratch job, the
published .NET 0.7.0, JavaScript 0.7.0 and Python 0.6.0 clients and the
bundled CLI and MCP server passed point workflow checks. The activated SDK
and the connected application matched the exact release each time
([record](https://github.com/spatialanalyzer/briosa/issues/619)).
These results do not cover .NET 0.8.0, JavaScript 0.8.0, Python 0.7.0,
the corrected radial projection call, every item input or every typed
output.
