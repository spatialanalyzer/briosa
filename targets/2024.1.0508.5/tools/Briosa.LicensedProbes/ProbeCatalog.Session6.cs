using System.Globalization;
using Google.Protobuf;
using Api = global::Briosa;

namespace Briosa.LicensedProbes;

/// <summary>
/// Licensed session 6 (#573): probes 51 to 55. All are opt-in, and each creates every object
/// and file it uses in its own steps, in the harness-owned collection of a disposable job or
/// in a directory the harness makes for the run. Records hold flags and counts only.
///
/// Probe 51 (worker) sends the left-handed frame copy and the radial projection with the
/// signed axis name and with the unsigned name of the same axis. One of the two is the shipped
/// sequence and the other the variation; which is which is read from each operation's shipped
/// command, so the labels stay right when a target ships the other name. Probe 52 (public)
/// measures what the two Euler decompositions return for their second Z rotation and checks
/// two ways to derive it. Probe 53 (worker) clears highlights with the list setter skipped.
/// Probes 54 and 55 (public) export and import a frame set in frame layouts and in the other
/// layouts of the same value domain.
/// </summary>
internal static partial class ProbeCatalog
{
    // Probe 51: the axis labels of the two operations whose shipped positive axis a step may
    // send in the other family of axis names.
    public const string FrameCopyAxisLabel = "Axis to reverse";
    public const string RadialProjectionAxisLabel = "Axis";

    // Probe 51: the oblique plane the harness surface is made from. Its normal has no zero
    // component, so a projection along or away from each of the three axes meets it at a
    // different place.
    public static (double X, double Y, double Z) ObliquePlaneCenter => (100, 100, 100);

    public static (double X, double Y, double Z) ObliquePlaneNormal { get; } = (1 / Math.Sqrt(3), 1 / Math.Sqrt(3), 1 / Math.Sqrt(3));

    public const double ObliquePlaneEdge = 1000;

    // Probe 51: the places the projected source point can land on that plane.
    public static IReadOnlyList<(string Name, double X, double Y, double Z)> ObliqueProjectionPlaces { get; } =
        SessionSixGeometry.ProjectionPlaces(
            (ProjectionSource.X, ProjectionSource.Y, ProjectionSource.Z), ObliquePlaneNormal,
            (ObliquePlaneNormal.X * ObliquePlaneCenter.X) + (ObliquePlaneNormal.Y * ObliquePlaneCenter.Y) + (ObliquePlaneNormal.Z * ObliquePlaneCenter.Z));

    public static IReadOnlyList<(string Name, Api.FrameAxis Frame, Api.WcfAxis Wcf)> SessionSixAxes { get; } =
    [
        ("x", Api.FrameAxis.X, Api.WcfAxis.X), ("y", Api.FrameAxis.Y, Api.WcfAxis.Y), ("z", Api.FrameAxis.Z, Api.WcfAxis.Z)
    ];

    // Probe 52: two rotations per sequence, as first Z, middle and second Z angles in degrees.
    // In each the two Z angles differ and the middle angle is far from 0 and 180, so a repeated
    // first angle cannot rebuild the rotation; the second also has a negative first angle and a
    // middle angle beyond 90.
    public static IReadOnlyList<(string Name, IReadOnlyList<double> Degrees)> EulerSecondRotations { get; } =
    [
        ("first", [33, 47, 112]), ("second", [-140, 110, 25])
    ];

    // Probe 53: the list setters of the two list highlight operations, and the probe's number.
    public const string HighlightObjectsListLabel = "Object Names (Empty to clear all)";
    public const string HighlightRelationshipsListLabel = "Relationships (Empty to clear all)";
    public const string HighlightCountProbe = "53";

    /// <summary>
    /// Probe 53: a step after which the operator reports how many of its two harness items show
    /// a highlight. No shipped getter reads highlight state, so this count is the measurement.
    /// </summary>
    public static bool AsksHighlightCount(ProbeStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return string.Equals(step.Probe, HighlightCountProbe, StringComparison.Ordinal) &&
            step.Request is Api.HighlightObjectsRequest or Api.HighlightRelationshipsRequest;
    }

    // Probes 54 and 55: the frames of the harness's own frame-set file, in the first frame
    // layout (frame name, position, three fixed angles; the optional timestamp left out).
    public const int HarnessFrameCount = 3;

    public static IReadOnlyList<string> HarnessFrameLines(string prefix) =>
    [
        $"{prefix}A 10.0 20.0 30.0 0.0 0.0 0.0",
        $"{prefix}B 40.0 50.0 60.0 0.0 0.0 90.0",
        $"{prefix}C 70.0 80.0 90.0 0.0 0.0 0.0"
    ];

    // Probe 54: three positions in the plainest layout that is not a frame layout.
    public static IReadOnlyList<string> HarnessPointLines { get; } = ["10.0 20.0 30.0", "40.0 50.0 60.0", "70.0 80.0 90.0"];

    // The eight frame layouts of the shared file format domain, and the other 36 layouts of it.
    // The shipped mappings of both frame-set operations send any of the 44.
    public static IReadOnlyList<Api.AsciiFileFormat> FrameLayouts { get; } =
        [.. Enumerable.Range(36, 8).Select(static number => (Api.AsciiFileFormat)number)];

    public static IReadOnlyList<Api.AsciiFileFormat> OtherLayouts { get; } =
        [.. Enumerable.Range(1, 35).Append(44).Select(static number => (Api.AsciiFileFormat)number)];

    // Probe 54's pair, by their numbers in the public enum: the first frame layout (frame name,
    // position, three fixed angles, optional timestamp) and the plainest other layout (X Y Z).
    public const Api.AsciiFileFormat ControlFrameLayout = (Api.AsciiFileFormat)36;
    public const Api.AsciiFileFormat ComparedOtherLayout = (Api.AsciiFileFormat)1;

    private static void AddSessionSixPublicProbes(StepList steps)
    {
        AddSecondRotationProbe(steps);

        // One directory for every frame-set file of the plan; nothing is created until a step needs it.
        var area = ProbeFileArea.CreateForFrameSets();
        AddFrameSetLayoutProbe(steps, area);
        AddFrameSetLayoutSweepProbe(steps, area);
    }

    private static void AddSessionSixWorkerProbes(StepList steps)
    {
        AddAxisNameProbe(steps, ProbeOperations.ConstructFrameCopyAndMakeLeftHanded,
            ProbeOperations.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxis);
        AddHighlightOmitProbe(steps);
    }

    /// <summary>
    /// Probe 51's steps for the two given operations, in plan order. The catalog passes the
    /// shipped operations; portable tests pass operations that send the other family of axis
    /// names, so both orientations of each pair are built and checked.
    /// </summary>
    internal static IReadOnlyList<ProbeStep> AxisNameProbeSteps(ProbeOperation frameCopy, ProbeOperation radialProjection)
    {
        ArgumentNullException.ThrowIfNull(frameCopy);
        ArgumentNullException.ThrowIfNull(radialProjection);
        var steps = new StepList(ProbePhase.Worker);
        AddAxisNameProbe(steps, frameCopy, radialProjection);
        return steps.ToList();
    }

    /// <summary>The word a probe 51 step id and purpose use for a family of axis names.</summary>
    public static string AxisNameFamilyWord(AxisNameFamily family) => family switch
    {
        AxisNameFamily.Signed => "signed",
        AxisNameFamily.Unsigned => "unsigned",
        _ => throw new ArgumentOutOfRangeException(nameof(family))
    };

    // Probe 51: the family of axis name the operation's shipped sequence sends for this request.
    // It must be a positive signed or an unsigned name of the step's own axis through the axis
    // name setter; with anything else no step can be labeled, so no plan is built.
    private static AxisNameFamily ShippedAxisNameFamily(ProbeOperation operation, IMessage request, string label, int axis) =>
        CommandVariant.AxisNameOf(operation.Build(request), label) is { } shipped && shipped.Axis == axis
            ? shipped.Family
            : throw new InvalidOperationException(
                $"Probe 51 needs a shipped sequence that sends '{label}' as a positive signed or an unsigned name of the step's axis.");

    // Probe 51: the two steps of one operation and axis, each followed by its read. A step id
    // names the family of axis name the step really sends. The step that sends the family the
    // shipped sequence sends is the shipped sequence, unchanged, and comes first as the control;
    // the other is that sequence with the same axis named in the other family.
    private static void AddAxisNamePair(
        StepList steps, ProbeOperation operation, string label, int axis, string doing, string fixture,
        Func<AxisNameFamily, string> id, Func<AxisNameFamily, IMessage> request, Action<AxisNameFamily, string> addRead)
    {
        ProbeHypothesis mp2 = new("MP code 2", ProbeOutcome.FactPrefix + "mp_result_code", "2");
        var shipped = ShippedAxisNameFamily(operation, request(AxisNameFamily.Signed), label, axis);
        var varied = shipped == AxisNameFamily.Signed ? AxisNameFamily.Unsigned : AxisNameFamily.Signed;

        steps.Add(steps.NewProbe(id(shipped), "51",
            $"{doing}, with the {AxisNameFamilyWord(shipped)} axis name (the shipped sequence)", operation, request(shipped)) with
        {
            Hypotheses = [mp2],
            Prerequisites = [fixture]
        });
        addRead(shipped, id(shipped));

        steps.Add(steps.NewVariant(id(varied), "51",
            $"{doing}, with the {AxisNameFamilyWord(varied)} axis name (varied: the shipped sequence sends the {AxisNameFamilyWord(shipped)} name)",
            operation, request(varied), CommandVariant.AxisName(label, varied)) with
        {
            Hypotheses = [mp2],
            Prerequisites = [fixture, id(shipped)]
        });
        addRead(varied, id(varied));
    }

    // Probe 51 (worker): the left-handed frame copy and the radial projection, each with the
    // signed axis name and with the unsigned name of the same axis, for X, Y and Z; see
    // AddAxisNamePair for which of the two is the shipped sequence. Each copy and each projection
    // has a name of its own, and a read of what a step made is sent only after that step
    // succeeded, so no read names an object that was not made.
    private static void AddAxisNameProbe(StepList steps, ProbeOperation frameCopy, ProbeOperation radialProjection)
    {
        var frames = new FrameAxisComparison();
        var frame = new Api.ConstructFrameFromTransformInWorldRequest
        {
            NewFrameName = Object(SessionSixNames.Frame, Api.ObjectType.Frame),
            TransformInWorldCoordinates = new Api.Transform()
        };
        frame.TransformInWorldCoordinates.Values.AddRange(IdentityTransform);
        steps.Add(RequiresMpCodeTwo(steps.NewProbe("p51-frame", "51", "Construct the harness frame the copies are made from",
            ProbeOperations.ConstructFrameFromTransformInWorld, frame)));
        steps.Add(CountCheck(steps, "c51-frame", "Read the harness frame's working transform (kept in memory)",
            ProbeOperations.WorkingTransformRead(frames.Capture),
            new Api.GetWorkingTransformOfObjectFixedXyzRequest { ObjectName = Object(SessionSixNames.Frame, Api.ObjectType.Frame) }) with
        {
            Acceptable = ProbeOutcomes.Succeeded,
            Requirement = new ProbeRequirement("the harness frame's transform was read",
                static (_, outcome) => outcome.Observations.TryGetValue("transform_captured", out var captured) &&
                    string.Equals(captured, "true", StringComparison.Ordinal)),
            Prerequisites = ["p51-frame"]
        });

        for (var index = 0; index < SessionSixAxes.Count; index++)
        {
            var (axis, frameAxis, _) = SessionSixAxes[index];
            var upper = axis.ToUpperInvariant();
            string CopyName(AxisNameFamily family) =>
                family == AxisNameFamily.Signed ? SessionSixNames.SignedCopy(upper) : SessionSixNames.UnsignedCopy(upper);
            Api.ConstructFrameCopyAndMakeLeftHandedRequest Copy(string name) => new()
            {
                ReferenceFrame = Object(SessionSixNames.Frame, Api.ObjectType.Frame),
                FrameName = Object(name, Api.ObjectType.Frame),
                AxisToReverse = frameAxis
            };
            void ReadCopy(string id, string made, string name) =>
                steps.Add(CountCheck(steps, id, "Read that copy's working transform and name the axis it reverses relative to the harness frame",
                    ProbeOperations.WorkingTransformRead(frames.Classify),
                    new Api.GetWorkingTransformOfObjectFixedXyzRequest { ObjectName = Object(name, Api.ObjectType.Frame) }) with
                {
                    Hypotheses =
                    [
                        new ProbeHypothesis("the copy reversed the axis the choice names", "reversed_axis", axis),
                        new ProbeHypothesis("the origin did not move", "origin_unchanged", "true")
                    ],
                    Prerequisites = [made, "c51-frame"],
                    OnlyAfterSuccessOf = [made]
                });

            AddAxisNamePair(steps, frameCopy, FrameCopyAxisLabel, index,
                "Copy the harness frame left-handed about the step's axis", "p51-frame",
                family => $"p51-copy-{AxisNameFamilyWord(family)}-{axis}",
                family => Copy(CopyName(family)),
                (family, made) => ReadCopy($"c51-copy-{AxisNameFamilyWord(family)}-{axis}", made, CopyName(family)));
        }

        // The projection surface: an oblique plane converted to a surface, both in the harness
        // collection. The two setup steps stay only in plans that hold probe 51, and a setup step
        // that does not succeed stops the run.
        steps.Setup("s-plane-PS51", "Construct the oblique plane the projection surface is made from", ProbeOperations.ConstructPlane,
            new Api.ConstructPlaneRequest
            {
                PlaneName = Object(SessionSixNames.SurfacePlane, Api.ObjectType.Plane),
                PlaneCenter = Vector(ObliquePlaneCenter.X, ObliquePlaneCenter.Y, ObliquePlaneCenter.Z),
                PlaneNormal = Vector(ObliquePlaneNormal.X, ObliquePlaneNormal.Y, ObliquePlaneNormal.Z),
                PlaneEdgeDimension = ObliquePlaneEdge
            }, ["51"]);
        steps.Setup("s-surface-S51", "Construct the projection surface from that plane", ProbeOperations.ConstructSurfaceFromPlane,
            new Api.ConstructSurfaceFromPlaneRequest
            {
                ResultingSurfaceName = Object(SessionSixNames.Surface, Api.ObjectType.Surface),
                PlaneName = Object(SessionSixNames.SurfacePlane, Api.ObjectType.Plane)
            }, ["51"]);

        // The new group's collection is not part of a projection request: SA uses the active
        // collection. Anything but MP code 2 here stops the run.
        steps.Add(RequiresMpCodeTwo(steps.NewProbe("p51-active-collection", "51",
            "Make the harness collection the active collection, so each projection's new group is in it",
            ProbeOperations.SetOrConstructDefaultCollection, new Api.SetOrConstructDefaultCollectionRequest
            {
                CollectionName = new Api.CollectionName { Name = FixtureNames.Collection }
            })));

        var places = new ProjectionClassifier(ObliqueProjectionPlaces);
        Api.GetPointCoordinateRequest Projected(string group) => new()
        {
            PointName = new Api.PointName { CollectionName = FixtureNames.Collection, GroupName = group, TargetName = ProjectionSource.Name }
        };

        // The fixture's positive control: the parallel projection that licensed session 5 saw
        // work, unchanged, on this surface. Unless it lands where the harness computed, the
        // surface is not where the comparison assumes and the run stops.
        var parallel = new Api.ConstructPointsAtProjectionOnSurfacesParallelToWcfAxisRequest
        {
            GroupNameToContainNewPoints = SessionSixNames.ParallelGroup,
            Axis = Api.WcfAxis.Y
        };
        parallel.SurfaceList.Add(Object(SessionSixNames.Surface, Api.ObjectType.Surface));
        parallel.PointNames.Add(Point(FixtureNames.GroupOne, ProjectionSource.Name));
        steps.Add(steps.NewControl("p51-parallel-y", "51", "Project one harness point onto the harness surface along an axis (the shipped parallel projection, unchanged)",
            ProbeOperations.ConstructPointsAtProjectionOnSurfacesParallelToWcfAxis, parallel) with
        {
            Prerequisites = ["p51-active-collection"]
        });
        steps.Add(CountCheck(steps, "c51-parallel-y", "Where the parallel projection put the point, against the places the harness computed",
            ProbeOperations.PointCoordinateRead(places.Observe), Projected(SessionSixNames.ParallelGroup)) with
        {
            Acceptable = ProbeOutcomes.Succeeded,
            Requirement = new ProbeRequirement("the point is at the computed parallel-to-Y place",
                static (_, outcome) => outcome.Observations.TryGetValue("projection", out var place) &&
                    string.Equals(place, "parallel-y", StringComparison.Ordinal)),
            Prerequisites = ["p51-parallel-y"]
        });

        for (var index = 0; index < SessionSixAxes.Count; index++)
        {
            var (axis, _, wcfAxis) = SessionSixAxes[index];
            var upper = axis.ToUpperInvariant();
            string RadialGroup(AxisNameFamily family) =>
                family == AxisNameFamily.Signed ? SessionSixNames.SignedRadialGroup(upper) : SessionSixNames.UnsignedRadialGroup(upper);
            Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest Radial(string group)
            {
                var request = new Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest
                {
                    GroupNameToContainNewPoints = group,
                    Axis = wcfAxis
                };
                request.SurfaceList.Add(Object(SessionSixNames.Surface, Api.ObjectType.Surface));
                request.PointNames.Add(Point(FixtureNames.GroupOne, ProjectionSource.Name));
                return request;
            }

            void ReadProjection(string id, string made, string group) =>
                steps.Add(CountCheck(steps, id, "Where that projection put the point, against the places the harness computed",
                    ProbeOperations.PointCoordinateRead(places.Observe), Projected(group)) with
                {
                    Hypotheses = [new ProbeHypothesis("the point moved away from the chosen axis", "projection", "radial-" + axis)],
                    Prerequisites = [made],
                    OnlyAfterSuccessOf = [made]
                });

            AddAxisNamePair(steps, radialProjection, RadialProjectionAxisLabel, index,
                "Project the harness point radially from the step's axis", "c51-parallel-y",
                family => $"p51-radial-{AxisNameFamilyWord(family)}-{axis}",
                family => Radial(RadialGroup(family)),
                (family, made) => ReadProjection($"c51-radial-{AxisNameFamilyWord(family)}-{axis}", made, RadialGroup(family)));
        }
    }

    // Probe 52: for ZXZ and ZYZ, each of two known rotations is decomposed, then its inverse.
    // The forward step records what the shipped retrieval returned for the second Z rotation
    // and whether the matrix candidate rebuilds the input; the inverse step records whether the
    // complement candidate does. No step changes the job.
    private static void AddSecondRotationProbe(StepList steps)
    {
        foreach (var (name, degrees) in EulerSecondRotations)
        {
            foreach (var middleAxis in new[] { 'X', 'Y' })
            {
                var sequence = middleAxis == 'X' ? "zxz" : "zyz";
                var rotation = new EulerSecondRotation(middleAxis);
                var transform = SessionSixGeometry.EulerTransform(middleAxis, degrees);
                var inverse = SessionSixGeometry.InverseRotationTransform(transform);
                var forward = $"p52-{sequence}-{name}";
                ProbeHypothesis[] forwardHypotheses =
                [
                    new("the shipped retrieval returns the second Z rotation", "second_rz_retrieval", "distinct"),
                    new("the second Z rotation left in the input rebuilds it", "matrix_candidate", "verified"),
                    new("that rotation is the one the harness sent", "matrix_second_matches_sent", "true")
                ];
                ProbeHypothesis[] inverseHypotheses =
                [
                    new("the inverse's first Z rotation gives a second Z rotation that rebuilds the input", "complement_candidate", "verified"),
                    new("it is the same angle as the one left in the input", "complement_agrees_with_matrix", "true")
                ];
                if (middleAxis == 'X')
                {
                    steps.Add(steps.NewProbe(forward, "52", $"Decompose the {name} known rotation into ZXZ Euler angles (compared in memory)",
                        ProbeOperations.EulerZxzForward(degrees, rotation), Zxz(transform)) with { Hypotheses = forwardHypotheses });
                    steps.Add(steps.NewProbe(forward + "-inverse", "52", $"Decompose the inverse of the {name} known rotation into ZXZ Euler angles (compared in memory)",
                        ProbeOperations.EulerZxzInverse(rotation), Zxz(inverse)) with { Hypotheses = inverseHypotheses, Prerequisites = [forward] });
                }
                else
                {
                    steps.Add(steps.NewProbe(forward, "52", $"Decompose the {name} known rotation into ZYZ Euler angles (compared in memory)",
                        ProbeOperations.EulerZyzForward(degrees, rotation), Zyz(transform)) with { Hypotheses = forwardHypotheses });
                    steps.Add(steps.NewProbe(forward + "-inverse", "52", $"Decompose the inverse of the {name} known rotation into ZYZ Euler angles (compared in memory)",
                        ProbeOperations.EulerZyzInverse(rotation), Zyz(inverse)) with { Hypotheses = inverseHypotheses, Prerequisites = [forward] });
                }
            }
        }

        static Api.DecomposeTransformIntoDoublesEulerZxzRequest Zxz(IReadOnlyList<double> values)
        {
            var request = new Api.DecomposeTransformIntoDoublesEulerZxzRequest { InputTransform = new Api.Transform() };
            request.InputTransform.Values.AddRange(values);
            return request;
        }

        static Api.DecomposeTransformIntoDoublesEulerZyzRequest Zyz(IReadOnlyList<double> values)
        {
            var request = new Api.DecomposeTransformIntoDoublesEulerZyzRequest { InputTransform = new Api.Transform() };
            request.InputTransform.Values.AddRange(values);
            return request;
        }
    }

    // Probe 53 (worker): does a highlight step with its list setter skipped and the flag false
    // clear the highlights? For objects and then for relationships: both harness items are
    // highlighted and the operator must report both (or the run stops); the varied step follows;
    // both are highlighted again; then the shipped named clear of one item, the shipped empty
    // list, and the shipped named clear of both. After every step the operator reports how many
    // of the two items show a highlight, and that count joins the step's observations.
    private static void AddHighlightOmitProbe(StepList steps)
    {
        // The relationship list needs two relationships. R1 is the fixture's; the second is a
        // plane fit of G1 that must succeed with MP code 2, or the run stops before a step names it.
        var fit = new Api.MakeGeometryFitOnlyRelationshipRequest
        {
            RelationshipName = Relationship(SessionSixNames.HighlightRelationship),
            GeometryType = Api.GeometryType.Plane
        };
        fit.PointGroupsToFit.Add(Object(FixtureNames.GroupOne, Api.ObjectType.PointGroup));
        steps.Add(RequiresMpCodeTwo(steps.NewProbe("p53-relationship", "53", "Construct the second harness relationship the highlight steps name",
            ProbeOperations.MakeGeometryFitOnlyRelationship, fit)));

        static string Asks(string items) =>
            $" (operator: add how many of the step's two {items} show a highlight, as highlights-<count>)";
        static ProbeHypothesis Shown(string label, int count) =>
            new(label, OperatorObservationText.HighlightCountKey, Observations.Count(count));

        void Sequence(
            string kind, string items, string listLabel, ProbeOperation operation, Func<bool, int, IMessage> request, params string[] first)
        {
            var asks = Asks(items);
            var highlight = $"p53-{kind}-highlight";
            var rehighlight = $"p53-{kind}-rehighlight";
            steps.Add(steps.NewControl(highlight, "53", $"Highlight both {items}; the run stops unless the operator reports both" + asks,
                operation, request(true, 2)) with
            {
                Checkpoints = OperatorCheckpoint.After,
                RequiredOperatorDetail = OperatorObservationText.HighlightCount(2),
                Prerequisites = first
            });
            steps.Add(steps.NewVariant($"p53-{kind}-omit-clear", "53", "The same operation with the list setter skipped and the flag false" + asks,
                operation, request(false, 0), CommandVariant.Omit(listLabel)) with
            {
                Checkpoints = OperatorCheckpoint.After,
                Hypotheses = [Shown("skipping the list setter cleared both highlights", 0)],
                Prerequisites = [highlight]
            });
            steps.Add(steps.NewControl(rehighlight, "53", $"Highlight both {items} again; the run stops unless the operator reports both" + asks,
                operation, request(true, 2)) with
            {
                Checkpoints = OperatorCheckpoint.After,
                RequiredOperatorDetail = OperatorObservationText.HighlightCount(2),
                Prerequisites = [$"p53-{kind}-omit-clear"]
            });
            steps.Add(steps.NewProbe($"p53-{kind}-named-clear-one", "53", "Clear the highlight of the first item by name (shipped sequence)" + asks,
                operation, request(false, 1)) with
            {
                Checkpoints = OperatorCheckpoint.After,
                Hypotheses = [Shown("the named clear removed one highlight and left the other", 1)],
                Prerequisites = [rehighlight]
            });
            steps.Add(steps.NewProbe($"p53-{kind}-empty-clear", "53", "The shipped request that clears all highlights: an empty list and the flag false" + asks,
                operation, request(false, 0)) with
            {
                Checkpoints = OperatorCheckpoint.After,
                Hypotheses = [Shown("the empty list cleared the remaining highlight", 0)],
                Prerequisites = [$"p53-{kind}-named-clear-one"]
            });
            steps.Add(steps.NewProbe($"p53-{kind}-named-clear-all", "53", "Clear the highlights of both items by name (shipped sequence)" + asks,
                operation, request(false, 2)) with
            {
                Checkpoints = OperatorCheckpoint.After,
                Hypotheses = [Shown("the named clear left no highlight", 0)],
                Prerequisites = [$"p53-{kind}-empty-clear"]
            });
        }

        Sequence("objects", "harness planes", HighlightObjectsListLabel, ProbeOperations.HighlightObjects, static (highlight, named) =>
        {
            var request = new Api.HighlightObjectsRequest { HighLightObjects = highlight };
            request.ObjectNames.AddRange(new[] { FixtureNames.PlaneA, FixtureNames.PlaneB }.Take(named)
                .Select(static name => Object(name, Api.ObjectType.Plane)));
            return request;
        });
        Sequence("relationships", "harness relationships", HighlightRelationshipsListLabel, ProbeOperations.HighlightRelationships, static (highlight, named) =>
        {
            var request = new Api.HighlightRelationshipsRequest { HighLightRelationships = highlight };
            request.Relationships.AddRange(new[] { FixtureNames.Relationship, SessionSixNames.HighlightRelationship }.Take(named)
                .Select(Relationship));
            return request;
        }, "p53-relationship", "p53-objects-named-clear-all");
    }

    // Probe 54: one frame layout against one other layout, in each direction. The harness
    // writes a small frame-set file and imports it; that frame set must hold its three frames,
    // or the run stops. It is exported in the frame layout (the control, which must write its
    // file) and in the other layout. Then four imports, each into a frame set of its own: the
    // control export in the frame layout, the control export read with the other layout, a
    // harness file of positions in the other layout, and the other layout's own export. Each
    // import's frame set is counted only after that import succeeded.
    private static void AddFrameSetLayoutProbe(StepList steps, ProbeFileArea area)
    {
        const string source = SessionSixNames.FrameSet;
        var control = new ProbeDataFileControl();
        AddHarnessFrameSet(steps, area, "54", source, "p54-harness-frames.txt", "c54-harness-frames");

        var frameFile = ProbeDataFile.AbsentBefore(area, "p54-export-frame-layout.txt", captures: control);
        steps.Add(steps.NewControl("p54-export-frame-layout", "54", "Export the harness frame set in a frame layout (the control; it must write its file)",
            ProbeOperations.ExportAsciiFrameSet, Export(source, frameFile, ControlFrameLayout)) with
        {
            DataFile = frameFile,
            Requirement = WroteItsFile,
            Hypotheses = [new ProbeHypothesis("one line for each frame", "data_file_content_lines", Observations.Count(HarnessFrameCount))],
            Prerequisites = ["c54-harness-frames"]
        });
        var otherFile = ProbeDataFile.AbsentBefore(area, "p54-export-other-layout.txt", comparesWith: control);
        steps.Add(steps.NewProbe("p54-export-other-layout", "54", "Export the same frame set in a layout that is not a frame layout",
            ProbeOperations.ExportAsciiFrameSet, Export(source, otherFile, ComparedOtherLayout)) with
        {
            DataFile = otherFile,
            Checkpoints = OperatorCheckpoint.After,
            Hypotheses = [new ProbeHypothesis("the layout wrote a file", "data_file_exists_after", "true")],
            Prerequisites = ["p54-export-frame-layout"]
        });

        void Import(string suffix, string purpose, ProbeDataFile file, Api.AsciiFileFormat layout, string frameSet, bool watched, string? producer)
        {
            var id = $"p54-{suffix}";
            var checkpoint = watched ? OperatorCheckpoint.After : OperatorCheckpoint.None;
            steps.Add(steps.NewProbe(id, "54", purpose, ProbeOperations.ImportAsciiPredefinedFrameSetFormats, FrameSetImport(file, layout, frameSet)) with
            {
                DataFile = file,
                Checkpoints = checkpoint,
                Hypotheses = [new ProbeHypothesis("MP code 2", ProbeOutcome.FactPrefix + "mp_result_code", "2")],
                Prerequisites = producer is null ? ["c54-harness-frames"] : [producer],
                OnlyAfterSuccessOf = producer is null ? [] : [producer]
            });
            steps.Add(CountCheck(steps, $"c54-{suffix}", "Count the frames in the frame set that import named",
                ProbeOperations.GetNumberOfFramesInFrameSet, FrameCount(frameSet)) with
            {
                Checkpoints = checkpoint,
                Hypotheses = [new ProbeHypothesis("the import made every frame", "frame_count", Observations.Count(HarnessFrameCount))],
                Prerequisites = [id],
                OnlyAfterSuccessOf = [id]
            });
        }

        Import("reimport-frame-layout", "Import the control export in the frame layout it was written in",
            ProbeDataFile.ProducedBy(frameFile), ControlFrameLayout, SessionSixNames.ReimportedFrameSet, watched: false, "p54-export-frame-layout");
        Import("import-frames-as-other", "Import the control export, read with the layout that is not a frame layout",
            ProbeDataFile.ProducedBy(frameFile), ComparedOtherLayout, SessionSixNames.FramesAsOtherFrameSet, watched: true, "p54-export-frame-layout");
        Import("import-harness-other", "Import a harness file of three positions in the layout that is not a frame layout",
            ProbeDataFile.HarnessWritten(area, "p54-harness-positions.txt", HarnessPointLines), ComparedOtherLayout,
            SessionSixNames.HarnessOtherFrameSet, watched: true, producer: null);
        Import("reimport-other-layout", "Import the other layout's own export in that layout",
            ProbeDataFile.ProducedBy(otherFile), ComparedOtherLayout, SessionSixNames.ReimportedOtherFrameSet, watched: true, "p54-export-other-layout");
    }

    // Probe 55: every layout of the shared file format domain, the eight frame layouts first.
    // The harness frame set is exported in each layout to a file of its own; that file is then
    // imported in the same layout, only after its export succeeded and wrote it; and the
    // imported frame set is counted only after that import succeeded. A layout whose export
    // wrote no file has no import of its own file, so each layout that is not a frame layout
    // also reads a file that exists: the first frame layout's export, imported with that layout.
    private static void AddFrameSetLayoutSweepProbe(StepList steps, ProbeFileArea area)
    {
        const string source = SessionSixNames.SweepFrameSet;
        var control = new ProbeDataFileControl();
        AddHarnessFrameSet(steps, area, "55", source, "p55-harness-frames.txt", "c55-harness-frames");
        ProbeHypothesis mp2 = new("MP code 2", ProbeOutcome.FactPrefix + "mp_result_code", "2");
        ProbeHypothesis everyFrame = new("the import made every frame", "frame_count", Observations.Count(HarnessFrameCount));
        var controlExport = $"p55-export-{(int)ControlFrameLayout:00}";
        ProbeDataFile? controlFile = null;
        foreach (var layout in FrameLayouts.Concat(OtherLayouts))
        {
            var number = ((int)layout).ToString("00", CultureInfo.InvariantCulture);
            var isControl = layout == ControlFrameLayout;
            var file = isControl
                ? ProbeDataFile.AbsentBefore(area, $"p55-export-{number}.txt", captures: control)
                : ProbeDataFile.AbsentBefore(area, $"p55-export-{number}.txt", comparesWith: control);
            var isFrameLayout = FrameLayouts.Contains(layout);
            var kind = isFrameLayout ? "a frame layout" : "not a frame layout";
            controlFile ??= file;
            var export = $"p55-export-{number}";
            var import = $"p55-import-{number}";
            var frameSet = SessionSixNames.SweepImportedFrameSet(number);
            steps.Add(steps.NewProbe(export, "55", $"Export the harness frame set in the step's layout ({kind})",
                ProbeOperations.ExportAsciiFrameSet, Export(source, file, layout)) with
            {
                DataFile = file,
                Hypotheses = [new ProbeHypothesis("the layout wrote a file", "data_file_exists_after", "true")],
                Prerequisites = ["c55-harness-frames"]
            });
            var exported = ProbeDataFile.ProducedBy(file);
            steps.Add(steps.NewProbe(import, "55", "Import that file in the same layout",
                ProbeOperations.ImportAsciiPredefinedFrameSetFormats, FrameSetImport(exported, layout, frameSet)) with
            {
                DataFile = exported,
                Hypotheses = [mp2],
                Prerequisites = [export],
                OnlyAfterSuccessOf = [export]
            });
            steps.Add(CountCheck(steps, $"c55-count-{number}", "Count the frames in the frame set that import named",
                ProbeOperations.GetNumberOfFramesInFrameSet, FrameCount(frameSet)) with
            {
                Hypotheses = [everyFrame],
                Prerequisites = [import],
                OnlyAfterSuccessOf = [import]
            });
            if (isFrameLayout)
            {
                continue;
            }

            var framesAs = $"p55-import-frames-as-{number}";
            var controlExported = ProbeDataFile.ProducedBy(controlFile);
            var framesAsFrameSet = SessionSixNames.SweepFramesAsFrameSet(number);
            steps.Add(steps.NewProbe(framesAs, "55", "Import the first frame layout's export, read with the step's layout (not a frame layout)",
                ProbeOperations.ImportAsciiPredefinedFrameSetFormats, FrameSetImport(controlExported, layout, framesAsFrameSet)) with
            {
                DataFile = controlExported,
                Hypotheses = [mp2],
                Prerequisites = [controlExport],
                OnlyAfterSuccessOf = [controlExport]
            });
            steps.Add(CountCheck(steps, $"c55-frames-as-{number}", "Count the frames in the frame set that import named",
                ProbeOperations.GetNumberOfFramesInFrameSet, FrameCount(framesAsFrameSet)) with
            {
                Hypotheses = [everyFrame],
                Prerequisites = [framesAs],
                OnlyAfterSuccessOf = [framesAs]
            });
        }
    }

    // No shipped operation constructs a frame set, so the harness writes its own file in the
    // first frame layout and imports it. The import must succeed with MP code 2 and the frame
    // set must hold exactly the file's frames; anything else stops the run before a step names it.
    private static void AddHarnessFrameSet(StepList steps, ProbeFileArea area, string probe, string frameSet, string fileName, string countId)
    {
        var file = ProbeDataFile.HarnessWritten(area, fileName, HarnessFrameLines(frameSet));
        var import = $"p{probe}-import-harness-frames";
        steps.Add(RequiresMpCodeTwo(steps.NewProbe(import, probe, "Import the harness's own frame-set file, to make the frame set the probe exports",
            ProbeOperations.ImportAsciiPredefinedFrameSetFormats, FrameSetImport(file, ControlFrameLayout, frameSet))) with
        {
            DataFile = file
        });
        steps.Add(CountCheck(steps, countId, "Count the frames in the harness frame set; the run stops unless it holds every frame of the file",
            ProbeOperations.GetNumberOfFramesInFrameSet, FrameCount(frameSet)) with
        {
            Acceptable = ProbeOutcomes.Succeeded,
            Requirement = new ProbeRequirement("the harness frame set holds every frame of its file",
                static (_, outcome) => outcome.Observations.TryGetValue("frame_count", out var count) &&
                    string.Equals(count, Observations.Count(HarnessFrameCount), StringComparison.Ordinal)),
            Prerequisites = [import]
        });
    }

    private static ProbeRequirement WroteItsFile { get; } = new("the export wrote its file",
        static (_, outcome) => outcome.Observations.TryGetValue("data_file_exists_after", out var exists) &&
            string.Equals(exists, "true", StringComparison.Ordinal) &&
            outcome.Observations.TryGetValue("data_file_content_lines", out var lines) &&
            int.TryParse(lines, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 0);

    // Space separated, no format header, the documented default precision, never appended: the
    // file holds only what the layout writes for the three frames.
    private static Api.ExportAsciiFrameSetRequest Export(string frameSet, ProbeDataFile file, Api.AsciiFileFormat layout) => new()
    {
        AsciiFilePath = new Api.FileReference { Path = file.Path, EmbeddedFile = false },
        FrameSetContainer = Object(frameSet, Api.ObjectType.FrameSet),
        DataDelimiter = Api.ExportDataDelimeterType.Space,
        FileFormat = layout,
        IncludeExportFormatInfo = false,
        DecimalPrecision = 6,
        Append = false
    };

    // Units are left to the shipped defaults. The name is not made unique: every import names a
    // frame set no other step names, and its count reads exactly that name.
    private static Api.ImportAsciiPredefinedFrameSetFormatsRequest FrameSetImport(ProbeDataFile file, Api.AsciiFileFormat layout, string frameSet) => new()
    {
        AsciiFilePath = new Api.FileReference { Path = file.Path, EmbeddedFile = false },
        FileFormat = layout,
        FrameSetContainerName = Object(frameSet, Api.ObjectType.FrameSet),
        EnsureUniqueName = false
    };

    private static Api.GetNumberOfFramesInFrameSetRequest FrameCount(string frameSet) =>
        new() { FrameSetContainer = Object(frameSet, Api.ObjectType.FrameSet) };
}

/// <summary>The harness objects session 6 creates, all in the harness-owned collection.</summary>
internal static class SessionSixNames
{
    public const string Frame = "F51";
    public const string SurfacePlane = "PS51";
    public const string Surface = "S51";
    public const string ParallelGroup = "P51PY";
    public const string HighlightRelationship = "R53";
    public const string FrameSet = "FS54";
    public const string ReimportedFrameSet = "FS54R";
    public const string FramesAsOtherFrameSet = "FS54P";
    public const string HarnessOtherFrameSet = "FS54H";
    public const string ReimportedOtherFrameSet = "FS54Q";
    public const string SweepFrameSet = "FS55";

    public static string SignedCopy(string axis) => "F51S" + axis;

    public static string UnsignedCopy(string axis) => "F51U" + axis;

    public static string SignedRadialGroup(string axis) => "P51RS" + axis;

    public static string UnsignedRadialGroup(string axis) => "P51RU" + axis;

    public static string SweepImportedFrameSet(string layoutNumber) => "FS55I" + layoutNumber;

    public static string SweepFramesAsFrameSet(string layoutNumber) => "FS55F" + layoutNumber;
}
