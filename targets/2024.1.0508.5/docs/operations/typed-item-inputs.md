# Typed item inputs on SA 2024.1.0508.5

Use `CollectionItemName` when an argument can name a SpatialAnalyzer
item. An event returned by `GetIthEventFromEventRefList`, for example,
can go directly into `RenameEvent.original_event_item`. An object
reference cannot identify an event by type.

Check the exact SA target and contract major 4, revision 1 or later,
before sending item fields. Older servers can ignore unknown fields.
Use this build's CLI or MCP server to inspect the request schema.
For the four TCP fixture calls and the changed construction result,
see [TCP fixtures](tcp-fixtures.md).

## Example

To read a relationship's type with `GetRelationshipType`, supply a
request like this in protobuf JSON.

```json
{
  "relationship_item": {
    "collection_name": "Inspection",
    "item_name": "PlaneFit",
    "item_type": "ITEM_TYPE_RELATIONSHIP"
  }
}
```

Omit `relationship_name` in that request. A caller using the old
`relationship_name` field can still supply an object reference.
Convert by the type's meaning. For example, object number 17 means
`Plane`, which is item 26. Item 17 means `Ellipse`.

## Rules for each input

- Supply one of the two fields in each row. For a single reference,
  use a nonblank `item_name`. Preserve the collection name and supply
  a type from the [target's item choices](../../proto/briosa/spatial_analyzer_values.proto)
  when known. Omission selects `Any`. Explicit `ITEM_TYPE_UNSPECIFIED`
  and unknown numbers fail validation. An omitted or zero legacy object
  type keeps its previous `Any` behavior.
- Each row is independent. For example, `RenameEvent` needs both a
  source and a destination. Supplying both encodings of its source is
  invalid, even when the two names agree.
- For `MakeNewSaReport`, omit both template fields to skip the template
  setter. The new report name is still required.
- For a list, supply entries in exactly one field. The other can be
  absent or empty. Entries keep their order and individual types.
  Empty name components remain allowed. A collection or item name in
  a list cannot start or end with `:` or contain `::`, because the
  SDK joins the components with that separator.
- A rejected request does not dispatch an MP step. An accepted request
  still depends on the target job and the operation's allowed inputs.
  A missing response after dispatch can leave the outcome unknown.
  Never switch encodings to repeat a call.

## Field map

These 91 inputs on 86 operations use the same MP arguments in either
encoding. The last column gives the new field number. Other arguments,
results, admission and replay rules keep their existing contracts.
The links lead to the exact request definitions.

### Dimensions

[Request definitions](../../proto/briosa/dimension_operations.proto)

| RPC | Original object field | Item field | Tag |
| --- | --- | --- | ---: |
| `DeleteDimension` | `dimension_name` | `dimension_item` | 2 |
| `GetDimensionValue` | `dimension_name` | `dimension_item` | 2 |

### Events

[Request definitions](../../proto/briosa/event_operations.proto)

| RPC | Original object field | Item field | Tag |
| --- | --- | --- | ---: |
| `DeleteEvent` | `event_name` | `event_item` | 2 |
| `RenameEvent` | `original_event_name` | `original_event_item` | 4 |
| `RenameEvent` | `new_event_name` | `new_event_item` | 5 |

### Instrument geometry relationships

[Request definitions](../../proto/briosa/instrument_operations.proto)

| RPC | Original object field | Item field | Tag |
| --- | --- | --- | ---: |
| `LocateInstrumentBestFitNominalGeometry` | `geometry_relationships` | `geometry_relationship_items` (list) | 16 |

### Relationships

[Request definitions](../../proto/briosa/relationship_operations.proto)

| RPC | Original object field | Item field | Tag |
| --- | --- | --- | ---: |
| `GeomRelationshipReuseIgnoredInputPoints` | `relationship_name` | `relationship_item` | 2 |
| `GetGeomRelationshipAutoVectors` | `relationship_name` | `relationship_item` | 2 |
| `GetGeomRelationshipCardinalPoints` | `relationship_name` | `relationship_item` | 2 |
| `GetGeomRelationshipCriteria` | `relationship_name` | `relationship_item` | 3 |
| `GetGeomRelationshipMeasuredAvgPoint` | `relationship_name` | `relationship_item` | 2 |
| `GetGeomRelationshipMeasuredGeometry` | `relationship_name` | `relationship_item` | 2 |
| `GetGeomRelationshipNominalAvgPoint` | `relationship_name` | `relationship_item` | 2 |
| `GetGeomRelationshipNominalGeometry` | `relationship_name` | `relationship_item` | 2 |
| `GetGeomRelationshipPointList` | `relationship_name` | `relationship_item` | 2 |
| `GetGeomRelationshipProjectionPlane` | `relationship_name` | `relationship_item` | 2 |
| `GetPipeRelationshipCutStatus` | `relationship_name` | `relationship_item` | 2 |
| `GetPipeRelationshipProperties` | `relationship_name` | `relationship_item` | 2 |
| `GetPipeRelationshipWeights` | `relationship_name` | `relationship_item` | 2 |
| `GetRelationshipProjectionOptions` | `relationship_name` | `relationship_item` | 2 |
| `GetRelationshipReportingFrame` | `relationship_name` | `relationship_item` | 2 |
| `GetRelationshipSubSamplingOptions` | `relationship_name` | `relationship_item` | 2 |
| `GetRelationshipToleranceScalarType` | `relationship_name` | `relationship_item` | 2 |
| `GetRelationshipToleranceVectorType` | `relationship_name` | `relationship_item` | 2 |
| `GetRelationshipType` | `relationship_name` | `relationship_item` | 2 |
| `GetRelationshipWeighting` | `relationship_name` | `relationship_item` | 2 |
| `MakePipeFittingRelationship` | `relationship_name` | `relationship_item` | 4 |
| `MakePipeRelationshipCut` | `relationship_name` | `relationship_item` | 8 |
| `PipeRelationshipForceCutToFrame` | `relationship_name` | `relationship_item` | 6 |
| `SetGeomRelationshipAutoVectorsNominalAvn` | `relationship_name` | `relationship_item` | 6 |
| `SetGeomRelationshipCardinalPoints` | `relationship_name` | `relationship_item` | 5 |
| `SetGeomRelationshipCriteria` | `relationship_name` | `relationship_item` | 7 |
| `SetGeomRelationshipMeasuredGeometry` | `relationship_name` | `relationship_item` | 3 |
| `SetGeomRelationshipNominalGeometry` | `relationship_name` | `relationship_item` | 4 |
| `SetGeomRelationshipProjectionPlane` | `relationship_name` | `relationship_item` | 4 |
| `SetObjectToObjectDirectionRelationshipFitConstraints` | `relationship_name` | `relationship_item` | 4 |
| `SetPipeRelationshipSegmentProperties` | `relationship_name` | `relationship_item` | 10 |
| `SetRelationshipAutoVectorsFitAvf` | `relationship_name` | `relationship_item` | 5 |
| `SetRelationshipDesiredMeasCount` | `relationship_name` | `relationship_item` | 3 |
| `SetRelationshipFitConstraintsScalarType` | `relationship_name` | `relationship_item` | 3 |
| `SetRelationshipOrientationFitConstraintsVectorType` | `relationship_name` | `relationship_item` | 3 |
| `SetRelationshipPositionFitConstraintsVectorType` | `relationship_name` | `relationship_item` | 3 |
| `SetRelationshipProjectionOptions` | `relationship_name` | `relationship_item` | 3 |
| `SetRelationshipReportingFrame` | `relationship_name` | `relationship_item` | 3 |
| `SetRelationshipSubSamplingOptions` | `relationship_name` | `relationship_item` | 6 |
| `SetRelationshipToleranceScalarType` | `relationship_name` | `relationship_item` | 3 |
| `SetRelationshipToleranceVectorType` | `relationship_name` | `relationship_item` | 3 |
| `SetRelationshipVoxelCloudDisplay` | `relationship_name` | `relationship_item` | 9 |
| `SetRelationshipWeighting` | `relationship_name` | `relationship_item` | 3 |

### Reports and charts

[Request definitions](../../proto/briosa/reporting_operations.proto)

| RPC | Original object field | Item field | Tag |
| --- | --- | --- | ---: |
| `AddItemToSaReportAtLocation` | `report_name` | `report_item` | 7 |
| `AddItemToSaReportAtLocation` | `item_name` | `item` | 8 |
| `AppendItemsToSaReport` | `report_name` | `report_item` | 5 |
| `AppendItemsToSaReport` | `items_to_report` | `report_items` (list) | 6 |
| `CombineSaReports` | `output_sa_report_name` | `output_sa_report_item` | 4 |
| `DeleteChart` | `chart_name` | `chart_item` | 2 |
| `DeleteSaReport` | `report_name` | `report_item` | 2 |
| `DeleteSaReportTemplate` | `report_template_name` | `report_template_item` | 2 |
| `GenerateUpdateTemplatedReport` | `report_template` | `report_template_item` | 2 |
| `MakeNewSaReport` | `new_sa_report_name` | `new_sa_report_item` | 3 |
| `MakeNewSaReport` | `sa_report_template` | `sa_report_template_item` (optional) | 4 |
| `OutputSaReportToExcel` | `report_name` | `report_item` | 4 |
| `OutputSaReportToPdf` | `report_name` | `report_item` | 4 |
| `QuickReport` | `item_name` | `item` | 4 |
| `SetRelationshipReportOptions` | `relationship_name` | `relationship_item` | 3 |

### Calibration appliance nodes

[Request definitions](../../proto/briosa/robot_calibration_appliance_node_operations.proto)

| RPC | Original object field | Item field | Tag |
| --- | --- | --- | ---: |
| `AddCalibrationApplianceNode` | `calibration_appliance_node_to_add` | `calibration_appliance_node_to_add_item` | 2 |
| `ClearCalibrationApplianceNodeTrapManagerRequests` | `calibration_appliance_node` | `calibration_appliance_node_item` | 2 |
| `ConnectDisconnectCalibrationApplianceNode` | `calibration_appliance_node` | `calibration_appliance_node_item` | 3 |
| `DeleteCalibrationApplianceNode` | `calibration_appliance_node_to_delete` | `calibration_appliance_node_to_delete_item` | 2 |
| `EnableDisableCalibrationApplianceNodeInstrumentAutoPoint` | `calibration_appliance_node` | `calibration_appliance_node_item` | 3 |
| `EnableDisableCalibrationApplianceNodeTrapManager` | `calibration_appliance_node` | `calibration_appliance_node_item` | 3 |
| `GetCalibrationApplianceNodeIntegerValue` | `calibration_appliance_node` | `calibration_appliance_node_item` | 3 |
| `GetCalibrationApplianceNodeRealValue` | `calibration_appliance_node` | `calibration_appliance_node_item` | 3 |
| `GetCalibrationApplianceNodeStatus` | `calibration_appliance_node` | `calibration_appliance_node_item` | 2 |
| `SetCalibrationApplianceNodeCalibrationApplianceIpAddress` | `calibration_appliance_node` | `calibration_appliance_node_item` | 3 |
| `SetCalibrationApplianceNodeDisplayRobot` | `calibration_appliance_node` | `calibration_appliance_node_item` | 3 |
| `SetCalibrationApplianceNodeInstrument` | `calibration_appliance_node` | `calibration_appliance_node_item` | 3 |
| `SetCalibrationApplianceNodeInstrumentDwellTime` | `calibration_appliance_node` | `calibration_appliance_node_item` | 3 |
| `SetCalibrationApplianceNodeIntegerValue` | `calibration_appliance_node` | `calibration_appliance_node_item` | 4 |
| `SetCalibrationApplianceNodeMeasurementFrame` | `calibration_appliance_node` | `calibration_appliance_node_item` | 3 |
| `SetCalibrationApplianceNodeMeasurementOffsetTransform` | `calibration_appliance_node` | `calibration_appliance_node_item` | 3 |
| `SetCalibrationApplianceNodeMeasurementPointGroup` | `calibration_appliance_node` | `calibration_appliance_node_item` | 3 |
| `SetCalibrationApplianceNodeMeasurementProfile` | `calibration_appliance_node` | `calibration_appliance_node_item` | 3 |
| `SetCalibrationApplianceNodeMeasurementTarget` | `calibration_appliance_node` | `calibration_appliance_node_item` | 3 |
| `SetCalibrationApplianceNodeRealValue` | `calibration_appliance_node` | `calibration_appliance_node_item` | 4 |
| `SetCalibrationApplianceNodeTrappingNodeId` | `calibration_appliance_node` | `calibration_appliance_node_item` | 3 |
| `SkipCalibrationApplianceNodeMeasurement` | `calibration_appliance_node` | `calibration_appliance_node_item` | 2 |
| `UpdateCalibrationApplianceNodeDisplayRobotJoints` | `calibration_appliance_node` | `calibration_appliance_node_item` | 3 |

### Scale bars

[Request definitions](../../proto/briosa/scale_bar_operations.proto)

| RPC | Original object field | Item field | Tag |
| --- | --- | --- | ---: |
| `DeleteScaleBar` | `scale_bar_name` | `scale_bar_item` | 2 |
| `GetScaleBarStats` | `scale_bar_name` | `scale_bar_item` | 2 |

### View control

[Request definitions](../../proto/briosa/view_control.proto)

| RPC | Original object field | Item field | Tag |
| --- | --- | --- | ---: |
| `ShowHideRelationshipWatch` | `relationship_name` | `relationship_item` | 8 |
| `ShowHideRelationshipWatch` | `relationship_watch_window_properties` | `relationship_watch_window_properties_item` | 9 |

## Evidence for this target

The [2024 bindings](../../evidence/sa/2024.1.0508.5/bindings.json)
identify each step, input label and SDK setter. The captured setters
use object terminology for both families. The [2024 interface](../../interop/SpatialAnalyzer/2024.1.0508.5/Briosa.SpatialAnalyzer.Interop.PublicApi.txt)
establishes the available signatures. Those signatures alone cannot
distinguish the families. The reviewed item alternatives use this
product's own item choices. This product reserves `Enhanced Cloud`
numbers 5 for objects and 10 for items. Neither can be supplied on
this target.

[Open evidence questions](https://github.com/spatialanalyzer/briosa/issues/628)
cover the remaining arguments without an agreed match on this product.

The [field review](https://github.com/spatialanalyzer/briosa/issues/627#issuecomment-7788670618)
matched each input by step, label and direction. Both list setters
match the binding records. For the 89 single inputs here and the four
[TCP fixture inputs](tcp-fixtures.md), the records name the three-argument
`SetCollectionObjectNameArg`. Briosa uses the four-argument
`SetCollectionObjectNameArg2` under the
[reviewed 2024 adapter rule](../../tests/Briosa.Server.Tests/EvidenceDeviations.json).
The fourth argument carries the type.

The corresponding argument in ObjectiveSA
`2024.1.5.1` at `324c73b8e172868b4ccb4a0121e3bd1cbc520c5c`
corroborates the item family. This comparison applies only to the
listed arguments. In particular, it does not change the node references
on `GetCalibrationApplianceNodeData` and `SetCalibrationApplianceNodeData`.

## Opt-in verification

Portable checks exercise the two encodings and capture SDK inputs.
Licensed behavior on this target remains unverified. For an approved
check, use a disposable job and the exact server and SDK for this
target. Choose an existing item with a known type and result. For
example, compare `GetDimensionValue` with a known dimension, or
`GetRelationshipType` with a known fit. For a separately approved
report, check both the destination and the order of unlike item types.
Node, instrument and other state changes require their own fixtures
and permission. Check execution, retrieval, MP code and observed effect
separately. Record match flags without names or geometry. Stop on a
prompt, hang, mismatch or uncertainty. Do not replay.
