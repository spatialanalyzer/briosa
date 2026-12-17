# TCP fixture references on SA 2024.1.0508.5

A TCP fixture is an item. Use `CollectionItemName` and
`ITEM_TYPE_TCP_FIXTURE` in the [instrument protocol](../../proto/briosa/instrument_operations.proto).
The type number is 40. No `ObjectType` represents it.

See the [item input map](typed-item-inputs.md) for other calls
that now take items, including events and relationships.

## Using contract 4.1

Check the installed server and live discovery for this exact target,
major 4 and revision 1 or later. Use the new fields together. For example,
the following protobuf JSON names an item for `ConstructTcpFixture`.

```json
{
  "requested_tcp_fixture_item": {
    "collection_name": "Fixtures",
    "item_name": "Tool",
    "item_type": "ITEM_TYPE_TCP_FIXTURE"
  },
  "point_match_threshold": 0.25,
  "replace_existing_tcp_fixture": false
}
```

The construct operation can change the job and has a destructive risk
flag. Check the admission policy before calling it. Do not send a second
request after an uncertain outcome.

| RPC | Item field on the request | Result |
| --- | --- | --- |
| `ConstructTcpFixture` | `requested_tcp_fixture_item` (4) | `resulting_tcp_fixture_item` (2) |
| `AddNominalPointToTcpFixture` | `tcp_fixture_item` (10) | Unchanged |
| `CalculateTcpFixtureUncertainties` | `tcp_fixture_item` (4) | Unchanged |
| `GetLastSolvedTcpFixtureUncertaintyCovarianceMatrix` | `tcp_fixture_item` (2) | Unchanged |

Use the returned reference in each subsequent request. The resulting
name can differ from the requested one. Omission of the item type uses
`Any`. An explicit `UNSPECIFIED` or undefined number fails validation.
Supply the other inputs of each operation as before.

## Compatibility with callers using objects

The original object fields keep tag 1, their message types and their
enum numbers. Each request must send exactly one encoding. Sending both
or neither fails before dispatch. Original callers send
`requested_tcp_fixture` or `tcp_fixture`. An omitted or zero object
type keeps its previous `Any` behavior.

Briosa converts a shared type by its meaning. For example, `Plane` is
object 17 and item 26. Item 17 is `Ellipse`. The worker passes the
chosen literal to `SetCollectionObjectNameArg2`. For construction it reads
`Resulting TCP Fixture` once with `GetObjectNameArg`.
The [single-name rules](../development/single-name-outputs.md) apply.

A legacy construct call receives `resulting_tcp_fixture` only when the
actual type has an object representation. An item-only reply such as
`TCP Fixture` after a completed step produces `DataLoss` with
`result-mapping-failed`. Its getter row is retrieved. A missing type
instead fails retrieval. In both cases inspect the job before taking
any further action. The fixture may already exist. Upgrading the client
does not make replay safe.

## Opt-in check

The corrected fixture path has portable coverage only. With separate
approval and an appropriate licensed fixture, create one new item in a
disposable job with replacement disabled. Check execution, the single
retrieval row and the returned collection, name and type independently.
Only after a verified result and permission for the next operation, use
that item with prepared nominal points and measurements. Compare the
uncertainty and covariance results with the fixture's control values.
Record only outcomes and match flags. Stop on a prompt, hang, unexpected
response or lost evidence. Do not retry.
