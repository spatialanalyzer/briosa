using Google.Protobuf.Reflection;

namespace Briosa.Server.Tests;

/// <summary>
/// The 4.0 and 4.1 alternatives in public requests. Tests select one encoding
/// when they populate unrelated arguments. The production mappers do not read
/// this table. Pin both tag numbers as well as the MP labels.
/// </summary>
internal static class ItemReferenceInputs
{
    internal sealed record Pair(
        string Legacy, int LegacyTag, string Item, int ItemTag, string Label,
        bool Repeated = false, bool Optional = false);

    internal static readonly IReadOnlyDictionary<string, Pair[]> ByRpc =
        new Dictionary<string, Pair[]>(StringComparer.Ordinal)
        {
            ["ConstructTcpFixture"] =
                [new("requested_tcp_fixture", 1, "requested_tcp_fixture_item", 4, "Requested TCP Fixture")],
            ["AddNominalPointToTcpFixture"] = [Fixture(10)],
            ["CalculateTcpFixtureUncertainties"] = [Fixture(4)],
            ["GetLastSolvedTcpFixtureUncertaintyCovarianceMatrix"] = [Fixture(2)],

            ["DeleteDimension"] = [new("dimension_name", 1, "dimension_item", 2, "Dimension Name")],
            ["GetDimensionValue"] = [new("dimension_name", 1, "dimension_item", 2, "Dimension Name")],
            ["DeleteEvent"] = [new("event_name", 1, "event_item", 2, "Event Name")],
            ["RenameEvent"] =
            [
                new("original_event_name", 1, "original_event_item", 4, "Original Event Name"),
                new("new_event_name", 2, "new_event_item", 5, "New Event Name")
            ],
            ["DeleteScaleBar"] = [new("scale_bar_name", 1, "scale_bar_item", 2, "Scale Bar Name")],
            ["GetScaleBarStats"] = [new("scale_bar_name", 1, "scale_bar_item", 2, "Scale Bar Name")],

            ["AddCalibrationApplianceNode"] =
            [
                new("calibration_appliance_node_to_add", 1, "calibration_appliance_node_to_add_item", 2,
                    "Calibration Appliance Node to Add")
            ],
            ["DeleteCalibrationApplianceNode"] =
            [
                new("calibration_appliance_node_to_delete", 1, "calibration_appliance_node_to_delete_item", 2,
                    "Calibration Appliance Node to Delete")
            ],
            ["ClearCalibrationApplianceNodeTrapManagerRequests"] = [Node(2)],
            ["ConnectDisconnectCalibrationApplianceNode"] = [Node(3)],
            ["EnableDisableCalibrationApplianceNodeInstrumentAutoPoint"] = [Node(3)],
            ["EnableDisableCalibrationApplianceNodeTrapManager"] = [Node(3)],
            ["GetCalibrationApplianceNodeIntegerValue"] = [Node(3)],
            ["GetCalibrationApplianceNodeRealValue"] = [Node(3)],
            ["GetCalibrationApplianceNodeStatus"] = [Node(2)],
            ["SetCalibrationApplianceNodeCalibrationApplianceIpAddress"] = [Node(3)],
            ["SetCalibrationApplianceNodeDisplayRobot"] = [Node(3)],
            ["SetCalibrationApplianceNodeInstrument"] = [Node(3)],
            ["SetCalibrationApplianceNodeInstrumentDwellTime"] = [Node(3)],
            ["SetCalibrationApplianceNodeIntegerValue"] = [Node(4)],
            ["SetCalibrationApplianceNodeMeasurementFrame"] = [Node(3)],
            ["SetCalibrationApplianceNodeMeasurementOffsetTransform"] = [Node(3)],
            ["SetCalibrationApplianceNodeMeasurementPointGroup"] = [Node(3)],
            ["SetCalibrationApplianceNodeMeasurementProfile"] = [Node(3)],
            ["SetCalibrationApplianceNodeMeasurementTarget"] = [Node(3)],
            ["SetCalibrationApplianceNodeRealValue"] = [Node(4)],
            ["SetCalibrationApplianceNodeTrappingNodeId"] = [Node(3)],
            ["SkipCalibrationApplianceNodeMeasurement"] = [Node(2)],
            ["UpdateCalibrationApplianceNodeDisplayRobotJoints"] = [Node(3)],

            ["LocateInstrumentBestFitNominalGeometry"] =
            [
                new("geometry_relationships", 2, "geometry_relationship_items", 16,
                    "Geometry Relationships", Repeated: true)
            ],
            ["AddItemToSaReportAtLocation"] = [Report(7), new("item_name", 2, "item", 8, "Item Name")],
            ["AppendItemsToSaReport"] =
            [
                Report(5),
                new("items_to_report", 2, "report_items", 6, "Items To Report", Repeated: true)
            ],
            ["CombineSaReports"] =
                [new("output_sa_report_name", 2, "output_sa_report_item", 4, "Output SA Report Name")],
            ["DeleteChart"] = [new("chart_name", 1, "chart_item", 2, "Chart Name")],
            ["DeleteSaReport"] = [Report(2)],
            ["DeleteSaReportTemplate"] =
                [new("report_template_name", 1, "report_template_item", 2, "Report Template Name")],
            ["GenerateUpdateTemplatedReport"] =
                [new("report_template", 1, "report_template_item", 2, "Report Template")],
            ["MakeNewSaReport"] =
            [
                new("new_sa_report_name", 1, "new_sa_report_item", 3, "New SA Report Name"),
                new("sa_report_template", 2, "sa_report_template_item", 4, "SA Report Template (optional)", Optional: true)
            ],
            ["OutputSaReportToExcel"] = [Report(4)],
            ["OutputSaReportToPdf"] = [Report(4)],
            ["QuickReport"] = [new("item_name", 1, "item", 4, "Item Name")],
            ["ShowHideRelationshipWatch"] =
            [
                Relationship(8),
                new("relationship_watch_window_properties", 3, "relationship_watch_window_properties_item", 9,
                    "Relationship Watch Window Properties")
            ],

            ["GeomRelationshipReuseIgnoredInputPoints"] = [Relationship(2)],
            ["GetGeomRelationshipAutoVectors"] = [Relationship(2)],
            ["GetGeomRelationshipCardinalPoints"] = [Relationship(2)],
            ["GetGeomRelationshipCriteria"] = [Relationship(3)],
            ["GetGeomRelationshipMeasuredAvgPoint"] = [Relationship(2)],
            ["GetGeomRelationshipMeasuredGeometry"] = [Relationship(2)],
            ["GetGeomRelationshipNominalAvgPoint"] = [Relationship(2)],
            ["GetGeomRelationshipNominalGeometry"] = [Relationship(2)],
            ["GetGeomRelationshipPointList"] = [Relationship(2)],
            ["GetGeomRelationshipProjectionPlane"] = [Relationship(2)],
            ["GetPipeRelationshipCutStatus"] = [Relationship(2)],
            ["GetPipeRelationshipProperties"] = [Relationship(2)],
            ["GetPipeRelationshipWeights"] = [Relationship(2)],
            ["GetRelationshipProjectionOptions"] = [Relationship(2)],
            ["GetRelationshipReportingFrame"] = [Relationship(2)],
            ["GetRelationshipSubSamplingOptions"] = [Relationship(2)],
            ["GetRelationshipToleranceScalarType"] = [Relationship(2)],
            ["GetRelationshipToleranceVectorType"] = [Relationship(2)],
            ["GetRelationshipType"] = [Relationship(2)],
            ["GetRelationshipWeighting"] = [Relationship(2)],
            ["MakePipeFittingRelationship"] = [Relationship(4)],
            ["MakePipeRelationshipCut"] = [Relationship(8)],
            ["PipeRelationshipForceCutToFrame"] = [Relationship(6)],
            ["SetGeomRelationshipAutoVectorsNominalAvn"] = [Relationship(6)],
            ["SetGeomRelationshipCardinalPoints"] = [Relationship(5)],
            ["SetGeomRelationshipCriteria"] = [Relationship(7)],
            ["SetGeomRelationshipMeasuredGeometry"] = [Relationship(3)],
            ["SetGeomRelationshipNominalGeometry"] = [Relationship(4)],
            ["SetGeomRelationshipProjectionPlane"] = [Relationship(4)],
            ["SetObjectToObjectDirectionRelationshipFitConstraints"] = [Relationship(4)],
            ["SetPipeRelationshipSegmentProperties"] = [Relationship(10)],
            ["SetRelationshipAutoVectorsFitAvf"] = [Relationship(5)],
            ["SetRelationshipDesiredMeasCount"] = [Relationship(3)],
            ["SetRelationshipFitConstraintsScalarType"] = [Relationship(3)],
            ["SetRelationshipOrientationFitConstraintsVectorType"] = [Relationship(3)],
            ["SetRelationshipPositionFitConstraintsVectorType"] = [Relationship(3)],
            ["SetRelationshipProjectionOptions"] = [Relationship(3)],
            ["SetRelationshipReportOptions"] = [Relationship(3)],
            ["SetRelationshipReportingFrame"] = [Relationship(3)],
            ["SetRelationshipSubSamplingOptions"] = [Relationship(6)],
            ["SetRelationshipToleranceScalarType"] = [Relationship(3)],
            ["SetRelationshipToleranceVectorType"] = [Relationship(3)],
            ["SetRelationshipVoxelCloudDisplay"] = [Relationship(9)],
            ["SetRelationshipWeighting"] = [Relationship(3)]
        };

    private static Pair Fixture(int tag) =>
        new("tcp_fixture", 1, "tcp_fixture_item", tag, "TCP Fixture");

    private static Pair Node(int tag) =>
        new("calibration_appliance_node", 1, "calibration_appliance_node_item", tag, "Calibration Appliance Node");

    private static Pair Report(int tag) => new("report_name", 1, "report_item", tag, "Report Name");

    private static Pair Relationship(int tag) =>
        new("relationship_name", 1, "relationship_item", tag, "Relationship Name");

    internal static bool SkipEncoding(FieldDescriptor field, bool useItem)
    {
        const string suffix = "Request";
        var name = field.ContainingType.Name;
        return name.EndsWith(suffix, StringComparison.Ordinal) &&
            ByRpc.TryGetValue(name[..^suffix.Length], out var pairs) &&
            pairs.Any(pair => (useItem ? pair.Legacy : pair.Item) == field.Name);
    }
}
