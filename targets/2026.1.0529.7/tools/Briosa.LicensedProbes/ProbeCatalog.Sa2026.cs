using Api = global::Briosa;
using Ops = Briosa.Server.Operations;

namespace Briosa.LicensedProbes;

/// <summary>
/// The session 5 (#546) probes that use operations only the 2026 target ships: probe 45
/// (SpatialAnalyzer's own auto-vectors group prefix) and probe 48 (Extract Geometry from
/// Point Clouds with one input skipped). The 2024 target has no such file and refuses both
/// numbers (<see cref="ProbeTarget.UnavailableProbes"/>).
/// </summary>
internal static partial class ProbeCatalog
{
    // The documented default of the non-geometry relationship auto-vectors prefix, without the
    // trailing space whose presence probe 45 asks about.
    public const string AutoVectorsPrefix = "Auto Vectors:";

    static partial void AddTargetSessionFivePublicProbes(StepList steps, FixtureManifest manifest) => AddAutoVectorsPrefixProbe(steps);

    static partial void AddTargetSessionFiveWorkerProbes(StepList steps, FixtureManifest manifest) => AddExtractGeometryProbe(steps);

    // Probe 45: SpatialAnalyzer's own auto-vectors group prefix. A points-to-points relationship
    // that updates its auto-vectors group creates one with SA's default name. The creation must
    // succeed with MP code 2 or the run stops, so the prefix is classified only after it. Only
    // vector groups in the harness collection, which the session proved new, whose names contain
    // the relationship's name are read and compared with the prefix in memory. No step sets the
    // prefix (the plan refuses one before this probe).
    private static void AddAutoVectorsPrefixProbe(StepList steps)
    {
        var relationship = new Api.MakePointsToPointsRelationshipRequest
        {
            RelationshipName = new Api.CollectionItemName
            {
                CollectionName = FixtureNames.Collection,
                ItemName = SessionFiveNames.AutoVectorsRelationship,
                ItemType = Api.ItemType.Relationship
            },
            AutoUpdateAVectorGroup = true,
            Tolerance = MagnitudeTolerance(),
            Constraint = new Api.ToleranceVectorOptions()
        };
        relationship.NominalPoints.AddRange(MeasuredPoints.Select(static point => Point(FixtureNames.GroupOne, point.Name)));
        relationship.MeasuredPoints.AddRange(MeasuredPoints.Select(static point => Point(FixtureNames.GroupMeasured, point.Name)));
        steps.Add(RequiresMpCodeTwo(steps.NewProbe("p45-relationship", "45",
            "Relate two harness point groups with the auto-vectors group updated (SA names the group)",
            ProbeOperations.MakePointsToPointsRelationship, relationship)));
        steps.Add(CountCheck(steps, "c45-auto-vectors", "Vector groups in the harness collection named after the relationship: prefix followed by a space, or directly by the name",
            ProbeOperations.ObjectNamesWithPrefixObserved(AutoVectorsPrefix),
            ObjectsNamed(FixtureNames.Collection, "*" + SessionFiveNames.AutoVectorsRelationship + "*", Api.ObjectType.VectorGroup)) with
        {
            Hypotheses = [new ProbeHypothesis("one auto-vectors group was created", "match_count", "1")],
            Prerequisites = ["p45-relationship"]
        });
    }

    // Probe 48 (worker): Extract Geometry from Point Clouds on a harness cloud that is one plane
    // (a 51 by 51 grid on z = 0 spanning G1's corners). A shipped control first; then one step
    // each with the bounding points, the seed points, or the geometry type setter skipped. Each
    // step names its own relationship, and a check counts it.
    private static void AddExtractGeometryProbe(StepList steps)
    {
        steps.Add(steps.NewProbe("p48-grid", "48", "Lay out the harness point grid for the extraction",
            ProbeOperations.ConstructPointsLayoutOnGrid, Grid(SessionFiveNames.ExtractGroup, "E", 100)));
        steps.Add(steps.NewProbe("p48-cloud", "48", "Construct the harness cloud from the grid",
            ProbeOperations.ConstructCloudFromGroup, new Api.ConstructPointCloudsFromExistingPointGroupRequest
            {
                PointGroupName = Object(SessionFiveNames.ExtractGroup, Api.ObjectType.PointGroup),
                CloudName = Object(SessionFiveNames.ExtractCloud, Api.ObjectType.Cloud)
            }) with
        {
            Prerequisites = ["p48-grid"]
        });
        steps.Add(steps.NewProbe("p48-seed", "48", "Construct the harness seed point",
            ProbeOperations.ConstructPoint, new Api.ConstructPointInWorkingCoordinatesRequest
            {
                PointName = Point(SessionFiveNames.ExtractSeedGroup, "S1"),
                WorkingCoordinates = Vector(50, 50, 0)
            }));

        steps.Add(steps.NewControl("p48-shipped", "48", "Extract geometry from the harness cloud (shipped sequence, the control)",
            ProbeOperations.ExtractGeometryFromPointClouds, Extract("R48C")) with
        {
            Prerequisites = ["p48-cloud", "p48-seed"]
        });
        steps.Add(ExtractedCount(steps, "c48-shipped", "R48C", "p48-shipped"));
        foreach (var (label, suffix, name) in new[]
        {
            ("Bounding Points", "bounding", "R48B"), ("Seed Points", "seed", "R48S"), ("Geometry Type", "type", "R48G")
        })
        {
            steps.Add(steps.NewVariant($"p48-omit-{suffix}", "48", $"Extract geometry from the harness cloud with the {label} setter skipped",
                ProbeOperations.ExtractGeometryFromPointClouds, Extract(name), CommandVariant.Omit(label)) with
            {
                Prerequisites = ["p48-shipped"]
            });
            steps.Add(ExtractedCount(steps, $"c48-omit-{suffix}", name, $"p48-omit-{suffix}"));
        }
    }

    private static ProbeStep ExtractedCount(StepList steps, string id, string relationship, string prerequisite) =>
        CountCheck(steps, id, "Count the extracted relationship by its name in the harness collection",
            ProbeOperations.RelationshipWildcardSelection, new Api.MakeRelationshipRefListWildcardSelectionRequest
            {
                CollectionWildcardCriteria = FixtureNames.Collection,
                RelationshipWildcardCriteria = relationship
            }) with
        {
            Hypotheses = [new ProbeHypothesis("the relationship was created", "match_count", "1")],
            Prerequisites = [prerequisite]
        };

    // G1's four corners bound the plane, in order around it; the seed is its centre.
    private static Api.ExtractGeometryFromPointCloudsRequest Extract(string relationship)
    {
        var request = new Api.ExtractGeometryFromPointCloudsRequest
        {
            RelationshipName = new Api.CollectionItemName
            {
                CollectionName = FixtureNames.Collection,
                ItemName = relationship,
                ItemType = Api.ItemType.Relationship
            },
            GeometryType = Api.GeometryType.Plane,
            CloudName = Object(SessionFiveNames.ExtractCloud, Api.ObjectType.Cloud),
            BoundingPoints = new Api.PointNameList()
        };
        request.BoundingPoints.Values.AddRange(ResultSizeCurvePoints.Select(static name => Point(FixtureNames.GroupOne, name)));
        request.SeedPoints.Add(Point(SessionFiveNames.ExtractSeedGroup, "S1"));
        return request;
    }
}

/// <summary>The 2026-only operation bindings of session 5.</summary>
internal static partial class ProbeOperations
{
    public static ProbeOperation ExtractGeometryFromPointClouds { get; } = Op<Api.ExtractGeometryFromPointCloudsRequest, Api.ExtractGeometryFromPointCloudsResult>(
        Ops.RelationshipOperations.ExtractGeometryFromPointCloudsOperation.Descriptor,
        Ops.RelationshipOperations.ExtractGeometryFromPointCloudsOperation.CreateCommand,
        static (invoker, request, options) => Relationship(invoker).ExtractGeometryFromPointCloudsAsync(request, options),
        static result => result.Execution);
}
