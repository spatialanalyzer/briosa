# Single object and item outputs on SA 2026.1.0529.7

An MP step can finish successfully while its output is unusable.
On a missing type, inspect the execution details before doing anything
else. A new call can change the job again.

## Which getter each operation uses

The [original comparison](https://github.com/spatialanalyzer/briosa/issues/543#issuecomment-7525617713)
led to a correction for the [single-object selector](../operations/runtime-selected-object-name.md).
The review in [#626](https://github.com/spatialanalyzer/briosa/issues/626)
covers the remaining 20 outputs of 18 operations on this product.
The [interop surface](../../interop/SpatialAnalyzer/2026.1.0529.7/Briosa.SpatialAnalyzer.Interop.PublicApi.txt)
exposes both getters. The [inventory](../../inventory/sa/2026.1.0529.7/inventory.json)
identifies the steps and arguments. A captured split getter does not
establish that it returns a type. The [value catalog](../../values/sa/2026.1.0529.7/catalog.json)
gives a starting point for [reviewing each argument](exact-target-evidence.md#object-and-item-references).

**Fourteen outputs on thirteen operations now use `GetObjectNameArg`.**
One answer must supply collection, name and the exact type literal in
that order, separated by commas, with at most one trailing comma. Empty
or whitespace-only fields, unknown literals and extra components fail.
There is no escaping rule for embedded commas. The worker does not trim
the text, guess a type from the request, or try a second getter.

| Public operation | SDK output | Domain |
| --- | --- | --- |
| `GetObjectReportingFrame` | Reporting Frame | Object |
| `GetRelationshipReportingFrame` | Reporting Frame | Object |
| `GetFeatureCheckReportingFrame` | Reporting Frame | Object |
| `GetGeomRelationshipMeasuredGeometry` | Measured Geometry | Object |
| `GetGeomRelationshipNominalGeometry` | Nominal Geometry | Object |
| `GetPipeRelationshipProperties` | Pipe 1 - Object Name | Object |
| `GetPipeRelationshipProperties` | Pipe 2 - Object Name | Object |
| `GetPointToPointRelationshipStatistics` | Reference Frame | Object |
| `QueryPointToObjects` | Resultant Object | Object |
| `ConstructMirrorFromTwoPoints` | Mirror Plane | Object |
| `GetCollectionObjectNameVariable` | Value | Object, including an explicit `Any` |
| `GetCurrentTrappingStatus` | Relationship / Feature Check Name | Item, including an explicit `Any` |
| `GetIthEventFromEventRefList` | Resultant Item | Item, including an explicit `Any` |
| [`ConstructTcpFixture`](../operations/tcp-fixtures.md) | Resulting TCP Fixture | Item, including an explicit `Any` |

A stored `Any` is distinct from a missing type. The selector and the
other concrete object results reject `Any`. The type vocabulary has
26 object and 42 item choices, excluding `UNSPECIFIED`.
Enhanced Cloud is object 5 and item 10 on this release.
The type family belongs to the argument, even where the SDK method
name contains "Object". List getters keep their own representation.

**Six outputs on five operations retain `GetCollectionObjectNameArg`.**
It returns separate collection and name strings. A nonblank name alone
uses the existing default for just that output. A recognized type after
the name takes precedence. Empty or unrecognized suffixes and extra
components still fail. No other output inherits any of these defaults.

| Public operation | SDK output | Bare-name default |
| --- | --- | --- |
| [`GetWorkingFrameProperties`](../operations/active-context.md) | Working Frame | Frame |
| `GetGeomRelationshipAutoVectors` | Auto Vectors Nominal (AVN) - Name | Vector Group |
| `GetGeomRelationshipAutoVectors` | Auto Vectors Fit (AVF) - Name | Vector Group |
| `GetIthVectorFromVectorNameRefList` | Vector Group Name | Vector Group |
| `GetGeomRelationshipProjectionPlane` | Projection Plane Name | Plane |
| `MakeCollectionObjectNameEnsureUnique` | Collection Object Name | Any |

The last operation reads back an updated input.
[Probe 13](../testing/evidence/probe-277-2026.1.0529.7-2026-10-07.md)
retrieved a changed name. The check did not establish the raw type.
A [licensed working-frame read](../operations/active-context.md)
returned the collection and name without a type on this product.

## Diagnostics

For an unusable getter reply, check the failed output row and the
execution details. A successful MP code can accompany a failed read.
When the worker can deliver the retrieval rows, check each one.
If both pipe names are unusable, the operation reports the first failure
and the two rows describe their own getters. A getter exception takes
precedence at the operation level.

If the worker cannot encode a result and no getter threw, the
[bounded response](../operations/windows-package.md) reports
`worker-output-encoding-rejected`. For example, an unencodable diameter
can suppress the reason for a missing pipe type. All outputs are marked
failed without individual reasons. Completion, MP code and
`DO_NOT_REPLAY` still apply. A getter exception follows the separate
SDK fault rules in the same guide.

The CLI and MCP recognize these fixed diagnostic codes.

| Object reference | Item reference | What the worker observed |
| --- | --- | --- |
| `sdk-output-collection-object-collection-missing` | `sdk-output-collection-item-collection-missing` | Missing or blank collection |
| `sdk-output-collection-object-name-missing` | `sdk-output-collection-item-name-missing` | Missing or blank name |
| `sdk-output-collection-object-type-omitted` | `sdk-output-collection-item-type-omitted` | The typed getter returned no type or a blank type |
| `sdk-output-collection-object-type-unrecognized` | `sdk-output-collection-item-type-unrecognized` | Invalid type for this output, including a blank suffix from the split getter |

A bare split name such as `Plane1` takes the default in the table above.
A separator followed by a blank type, as in `Plane1,`, is an explicit
invalid suffix. It gives `sdk-output-collection-object-type-unrecognized`.

`sdk-output-getter-rejected` means the getter returned false.
`sdk-output-getter-faulted` records a getter exception. An unexpected
number of components can give `sdk-output-retrieval-failed`. A missing
value does not show that the MP step had no effect. Do not replay it.

## Evidence and further verification

The signed 0.14.0 candidate from [8fd7ee13](https://github.com/spatialanalyzer/briosa/commit/8fd7ee135134ed0d786adf1b92a176b59c76ff8e)
stopped at [step 57 of the Silent sweep](https://github.com/spatialanalyzer/briosa/issues/619)
on this release. The first 56 steps had passed. The variable read
completed with MP code 2. The split getter for `Value` returned true
and two nonblank strings without the type. The worker reported
`sdk-output-collection-object-type-omitted` and the RPC ended with
`DataLoss`. The call was not repeated. This observation does not
establish success with the new getter.

On 2026-12-19 the [signed Server 0.14.0 package](https://github.com/spatialanalyzer/briosa/issues/619)
passed all 57 steps of the Silent sweep on this release. The final
variable read returned the expected collection, name and `Plane` type.
This observation applies to the plane in that job.

The [binding test](../../tests/Briosa.Server.Tests/ExactTargetEvidenceCrossCheckTests.TypedObjectGetter.cs)
checks both sets of getters, including the separately corrected selector.
[Generated-client cases](../../tests/Briosa.Server.Tests/SingleNameOutputGrpcTests.cs)
and [fixture cases](../../tests/Briosa.Server.Tests/Operations/Instrument/TcpFixtureItemGrpcTests.cs)
use the server, private channel and production adapter with a managed SDK
substitute. They distinguish a successful split read with a bare name
from a typed reply. These tests do not establish which replies a licensed
installation will produce.

Keep the MP code and all available retrieval evidence. A completed MP
with an incomplete result can produce `DataLoss` even after code 2.
Code 4 means partial success. Never repeat a mutation or selection to
obtain a missing answer.

`GetCurrentTrappingStatus` reports the focused item and instrument
separately. An explicit instrument ID of zero differs from an absent ID.
The service preserves a reported blank instrument collection. Its meaning
on this release is unverified. A request requires a nonblank collection,
so do not reuse such a reply as an instrument input.

Each licensed scenario needs separate authorization, this exact target,
an operator at the desktop, a verified package, a fresh disposable job
and a known independent expected reference. Record identity, operation,
MP result, retrieval rows and match flags only. Stop at the first prompt,
hang, mismatch or uncertainty. Do not reconnect or replay.

- For the variable use the [Silent sweep](../testing/silent-regression.md)
  only under its own approval. For object and relationship frames see the
  [reporting-frame checks](../operations/reporting-frame-validation.md).
- For a feature check or relationship prepare known frames, measured
  and nominal geometry, two distinct pipes and the respective vector
  groups and plane. Check each requested output separately, including
  the two names in each paired read.
- For the query, event and vector reads use distinguishable entries.
  Check the returned reference against the expected member. For the
  working frame and unique name, verify the current frame and use an
  occupied scratch name. Do not treat a configured default as proof
  of the literal that the SDK supplied.
- For a mirror, a trapping target or a TCP fixture, require a separately
  approved setup for that operation. Check the resulting plane, item or
  fixture against the prepared target. Leave missing fixtures unverified.
