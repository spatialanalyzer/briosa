using Briosa.Server.Operations.RelationshipOperations;
using Briosa.Worker.Control;

namespace Briosa.Server.Tests;

public sealed class RelationshipStringDefaultTests
{
    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("Empty", "Empty")]
    public void MapCreationAndLookupUseTheSameName(string? supplied, string expected)
    {
        var point = new PointName { CollectionName = "Points", GroupName = "Group", TargetName = "P1" };
        var create = new CreatePointsToObjectsMapRequest
        {
            Points = new() { Values = { point } },
            Groups = new() { Values = { new CollectionObjectName { CollectionName = "Points", ObjectName = "Group" } } },
            Objects = { new CollectionObjectName { CollectionName = "Objects", ObjectName = "Sphere" } }
        };
        var lookup = new GetObjectsFromPointsToObjectsMapPointListRequest { Points = { point } };
        if (supplied is not null)
        {
            create.PointsToObjectsMapName = supplied;
            lookup.PointsToObjectsMapName = supplied;
        }

        const string label = "Points to Objects Map Name";
        AssertSetter(CreatePointsToObjectsMapOperation.CreateCommand(create), label, expected);
        AssertSetter(GetObjectsFromPointsToObjectsMapPointListOperation.CreateCommand(lookup), label, expected);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("Empty", "Empty")]
    public void CriteriaArePreservedForReadAndWrite(string? supplied, string expected)
    {
        var relationship = new CollectionObjectName { CollectionName = "Relationships", ObjectName = "R" };
        var read = new GetGeomRelationshipCriteriaRequest { RelationshipName = relationship };
        var write = new SetGeomRelationshipCriteriaRequest { RelationshipName = relationship };
        if (supplied is not null)
        {
            read.Criteria = supplied;
            write.Criteria = supplied;
        }

        AssertSetter(GetGeomRelationshipCriteriaOperation.CreateCommand(read), "Criteria", expected);
        AssertSetter(SetGeomRelationshipCriteriaOperation.CreateCommand(write), "Criteria", expected);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("Empty", "Empty")]
    public void SwatchFaceListIsAlwaysSet(string? supplied, string expected)
    {
        var request = new MakeCloudToSwatchRelationshipRequest
        {
            RelationshipName = new() { CollectionName = "Relationships", ItemName = "R" },
            InputCloudName = new() { CollectionName = "Clouds", ObjectName = "Cloud" },
            ReferencePoint = new() { CollectionName = "Points", GroupName = "Group", TargetName = "P1" },
            CardinalPointGroupName = new() { CollectionName = "Groups", ObjectName = "Cardinal" }
        };
        if (supplied is not null) request.SurfaceFaceList = supplied;

        AssertSetter(MakeCloudToSwatchRelationshipOperation.CreateCommand(request), "Surface Face List", expected);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("Empty", "Empty")]
    public void AutoMeasureModeIsAlwaysSet(string? supplied, string expected)
    {
        var request = new SetGeomRelationshipAutoMeasureNominalFeatureRequest
        {
            RelationshipName = new() { CollectionName = "Relationships", ObjectName = "R" },
            InstrumentId = new() { CollectionName = "Instruments", InstrumentId = 7 }
        };
        if (supplied is not null) request.MeasurementMode = supplied;

        AssertSetter(SetGeomRelationshipAutoMeasureNominalFeatureOperation.CreateCommand(request),
            "Measurement Mode", expected);
    }

    [Theory]
    [InlineData(null, "Auto Vectors: ")]
    [InlineData("", "")]
    [InlineData("Auto Vectors:", "Auto Vectors:")]
    [InlineData("Other:  ", "Other:  ")]
    public void OnlyTheOmittedPrefixSuppliesTheDefaultSpace(string? supplied, string expected)
    {
        var request = new SetRelationshipAutoVectorsGroupDefaultPrefixRequest();
        if (supplied is not null) request.NonGeomRelVgDefaultPrefix = supplied;

        AssertSetter(SetRelationshipAutoVectorsGroupDefaultPrefixOperation.CreateCommand(request),
            "Non-Geom Rel VG Default Prefix", expected);
    }

    private static void AssertSetter(WorkerMpCommand command, string label, string expected)
    {
        var calls = ProductionWorkerAdapterRecorder.Record(command);
        Assert.Equal($"SetStringArg(\"{label}\", \"{expected}\")",
            Assert.Single(calls, call => call.StartsWith($"SetStringArg(\"{label}\",", StringComparison.Ordinal)));
    }
}
