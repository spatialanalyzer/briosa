namespace Briosa.Server.Tests;

// The runtime-selected object is the one output read with GetObjectNameArg (#543). The other
// single-name outputs that were read with GetCollectionObjectNameArg before that change are
// still read with it: 20 outputs of 18 operations.
public sealed partial class ExactTargetEvidenceCrossCheckTests
{
    private const string TypedObjectGetter = "GetObjectNameArg";

    private const string TwoStringObjectGetter = "GetCollectionObjectNameArg";

    private static readonly (string OperationId, string Label)[] TwoStringObjectOutputs =
    [
        ("analysis_operations.get_object_reporting_frame", "Reporting Frame"),
        ("analysis_operations.query_point_to_objects", "Resultant Object"),
        ("construction_operations.make_collection_object_name_ensure_unique", "Collection Object Name"),
        ("event_operations.get_ith_event_from_event_ref_list", "Resultant Item"),
        ("gdt_operations.get_feature_check_reporting_frame", "Reporting Frame"),
        ("instrument_operations.construct_mirror_from_two_points", "Mirror Plane"),
        ("instrument_operations.construct_tcp_fixture", "Resulting TCP Fixture"),
        ("instrument_operations.get_current_trapping_status", "Relationship / Feature Check Name"),
        ("relationship_operations.get_geom_relationship_auto_vectors", "Auto Vectors Fit (AVF) - Name"),
        ("relationship_operations.get_geom_relationship_auto_vectors", "Auto Vectors Nominal (AVN) - Name"),
        ("relationship_operations.get_geom_relationship_measured_geometry", "Measured Geometry"),
        ("relationship_operations.get_geom_relationship_nominal_geometry", "Nominal Geometry"),
        ("relationship_operations.get_geom_relationship_projection_plane", "Projection Plane Name"),
        ("relationship_operations.get_pipe_relationship_properties", "Pipe 1 - Object Name"),
        ("relationship_operations.get_pipe_relationship_properties", "Pipe 2 - Object Name"),
        ("relationship_operations.get_point_to_point_relationship_statistics", "Reference Frame"),
        ("relationship_operations.get_relationship_reporting_frame", "Reporting Frame"),
        ("utility_operations.get_working_frame_properties", "Working Frame"),
        ("variables.get_collection_object_name_variable", "Value"),
        ("vector_operations.get_ith_vector_from_vector_name_ref_list", "Vector Group Name")
    ];

    [Fact]
    public void OnlyTheRuntimeSelectedObjectIsReadWithTheTypedObjectGetter()
    {
        Assert.Equal(
            [("construction_operations.make_collection_object_name_runtime_select", "Resultant Collection Object Name")],
            OutputsReadWith(TypedObjectGetter));
    }

    [Fact]
    public void TheOtherSingleNameOutputsAreStillReadWithTheTwoStringGetter()
    {
        var read = OutputsReadWith(TwoStringObjectGetter);

        Assert.Empty(TwoStringObjectOutputs.Except(read));
        Assert.Equal(20, TwoStringObjectOutputs.Distinct().Count());
        Assert.Equal(18, TwoStringObjectOutputs.Select(static output => output.OperationId).Distinct(StringComparer.Ordinal).Count());
    }

    private static (string OperationId, string Label)[] OutputsReadWith(string getter) =>
    [
        .. Result.Value.Observed
            .SelectMany(static operation => operation.Value.Outputs.Select(output => (operation.Key, output.Label, output.SdkBinding)))
            .Where(output => string.Equals(output.SdkBinding, getter, StringComparison.Ordinal))
            .Select(static output => (output.Key, output.Label))
            .Order()
    ];
}
