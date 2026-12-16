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
/// command, so the labels stay right when a target ships the other name. The radial projection
/// is the exception: its steps keep the signed sequence that was shipped when the plan was
/// written, and the plan is dry-run only. Probe 52 (public)
/// measures what the two Euler decompositions return for their second Z rotation and checks
/// two ways to derive it. Probe 53 (worker) clears highlights with the list setter skipped and
/// with the list setter called with no items.
/// Probes 54 and 55 (public) export and import a frame set in frame layouts and in the other
/// layouts of the same value domain.
///
/// A step's flag supports a conclusion only when the step succeeded and its measurement can
/// tell the answers apart. A step that failed, a state nobody saw, a file that only exists and
/// a frame set that only has the right count are recorded as what they are, and none of them
/// matches a hypothesis.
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
    /// Session 6 (#573): a step of probes 51 to 57. At its checkpoints the operator is never asked
    /// to dismiss a dialog, and no answer can say that one was seen or dismissed: anything that
    /// blocks is signalled with the operator's stop file.
    /// </summary>
    public static bool IsSessionSix(ProbeStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step.Probe is "51" or "52" or "53" or "54" or "55" or AssociatedDataReadProbe or SingleObjectSelectProbe;
    }

    /// <summary>Probe 53: the items a highlight request names, in order; empty for any other request.</summary>
    public static IReadOnlyList<string> HighlightedNames(IMessage request) => request switch
    {
        Api.HighlightObjectsRequest objects => [.. objects.ObjectNames.Select(static name => name.ObjectName)],
        Api.HighlightRelationshipsRequest relationships => [.. relationships.Relationships.Select(static name => name.ItemName)],
        _ => []
    };

    /// <summary>
    /// Probe 53: a step after which the operator reports which of the probe's two harness items
    /// show a highlight. No shipped getter reads highlight state, so this report is the measurement.
    /// </summary>
    public static bool AsksHighlightCount(ProbeStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return string.Equals(step.Probe, HighlightCountProbe, StringComparison.Ordinal) &&
            step.Request is Api.HighlightObjectsRequest or Api.HighlightRelationshipsRequest;
    }

    // Probes 54 and 55: the frames of the harness's own frame-set file, in the first frame
    // layout (frame name, position, three fixed angles; the optional timestamp left out). The
    // frames themselves are FrameSetData.Frames, which every later comparison uses too.
    public const int HarnessFrameCount = 3;

    public static IReadOnlyList<string> HarnessFrameLines(string prefix) => FrameSetData.FrameLines(prefix);

    // Probe 54: the same three positions in the plainest layout that is not a frame layout.
    public static IReadOnlyList<string> HarnessPointLines => FrameSetData.PositionLines;

    // Probes 54 and 55: the two indices at which a frame of a three-frame set is read. Both name
    // a frame whether the first index is zero or one, and one of the two frames read is the
    // turned one either way. No other index is ever sent.
    public static IReadOnlyList<int> FrameReadIndices { get; } = [1, 2];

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
            ProbeOperations.HistoricalSignedRadialProjection);
        AddHighlightOmitProbe(steps);
    }

    /// <summary>
    /// Probe 51's steps for the two given operations, in plan order. The catalog passes the
    /// shipped frame copy and the historical signed radial projection; portable tests pass
    /// operations that send the other family of axis names, so both orientations of each pair
    /// are built and checked.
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
    // The forward step records the public result for the second Z rotation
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
                    new("the public result returns the second Z rotation", "second_rz_retrieval", "distinct"),
                    new("the three public angles rebuild the input in degrees", "shipped_outputs_rebuild_input", "as-sent"),
                    new("the second Z rotation left in the input rebuilds it", "matrix_candidate", "verified"),
                    new("that rotation is the one the harness sent", "matrix_second_matches_sent", "true")
                ];
                ProbeHypothesis[] inverseHypotheses =
                [
                    new("the three public angles rebuild the inverse in degrees", "shipped_outputs_rebuild_input", "as-sent"),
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

    // Probe 53 (worker): what does a highlight step with its list setter skipped and the flag
    // false do? For objects and then for relationships: the first item is highlighted by a call
    // of its own and the operator must report exactly it; the second by another call of its own,
    // and the operator must report both (or the run stops). So the last list any call named
    // holds only the second item, and the step that skips the list setter can show whether it
    // clears everything, only the item of that last list, or nothing. Both are highlighted again;
    // then the shipped named clear of the first item, the list setter called with no items, and
    // the shipped named clear of both. After every step the operator reports which items show a
    // highlight. What a clearing step did is worked out from the report before it and the report
    // after it (see HighlightEffect), and only that effect is a hypothesis: never the count alone.
    //
    // Which of the two clears is the shipped sequence changed with #555. Until then the request
    // that clears all highlights sent the list setter with no items, and the skipped list setter
    // was the variation. Since then that request skips the list setter, and the list setter with
    // no items is the variation: the named clear of both with its list emptied, so the flag stays
    // false. Each step id still sends the sequence it sent in licensed session 6.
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

        // The words themselves are in the rule every checkpoint states; a purpose holds no digit.
        static string Asks(string items) =>
            $" (operator: add the word for which of the two {items} show a highlight: neither, the first only, the second only, or both)";
        static ProbeHypothesis Effect(string label, string effect) => new(label, HighlightEffect.EffectKey, effect);

        void Sequence(
            string kind, string items, string listLabel, ProbeOperation operation, Func<bool, bool, bool, IMessage> request, params string[] first)
        {
            var asks = Asks(items);
            var highlightFirst = $"p53-{kind}-highlight-first";
            var highlightSecond = $"p53-{kind}-highlight-second";
            var omit = $"p53-{kind}-omit-clear";
            var rehighlight = $"p53-{kind}-rehighlight";
            var clearOne = $"p53-{kind}-named-clear-one";
            var clearEmpty = $"p53-{kind}-empty-clear";
            steps.Add(steps.NewControl(highlightFirst, "53",
                $"Highlight the first of the two {items} by name; the run stops unless the operator reports exactly it" + asks,
                operation, request(true, true, false)) with
            {
                Checkpoints = OperatorCheckpoint.After,
                RequiredOperatorDetail = OperatorObservationText.HighlightsFirstOnly,
                Prerequisites = first
            });
            steps.Add(steps.NewControl(highlightSecond, "53",
                $"Highlight the second of the two {items} by name, in a call of its own; the run stops unless the operator reports both" + asks,
                operation, request(true, false, true)) with
            {
                Checkpoints = OperatorCheckpoint.After,
                RequiredOperatorDetail = OperatorObservationText.HighlightsBoth,
                Derives = HighlightEffect.After(highlightFirst, clears: false),
                Prerequisites = [highlightFirst]
            });
            steps.Add(steps.NewProbe(omit, "53",
                "The shipped request that clears all highlights: the list setter is skipped and the flag is false; the last list a call named holds only the second item" + asks,
                operation, request(false, false, false)) with
            {
                Checkpoints = OperatorCheckpoint.After,
                Hypotheses =
                [
                    Effect("skipping the list setter cleared both highlights", HighlightEffect.ClearedAllShown),
                    Effect("skipping the list setter cleared only the item the last list named", HighlightEffect.ClearedSecondKeptFirst)
                ],
                Derives = HighlightEffect.After(highlightSecond, clears: true),
                Prerequisites = [highlightSecond]
            });
            steps.Add(steps.NewControl(rehighlight, "53", $"Highlight both {items} by name; the run stops unless the operator reports both" + asks,
                operation, request(true, true, true)) with
            {
                Checkpoints = OperatorCheckpoint.After,
                RequiredOperatorDetail = OperatorObservationText.HighlightsBoth,
                Derives = HighlightEffect.After(omit, clears: false),
                Prerequisites = [omit]
            });
            steps.Add(steps.NewProbe(clearOne, "53", "Clear the highlight of the first item by name (shipped sequence)" + asks,
                operation, request(false, true, false)) with
            {
                Checkpoints = OperatorCheckpoint.After,
                Hypotheses = [Effect("the named clear removed the first item's highlight and left the second", HighlightEffect.ClearedFirstKeptSecond)],
                Derives = HighlightEffect.After(rehighlight, clears: true),
                Prerequisites = [rehighlight]
            });
            steps.Add(steps.NewVariant(clearEmpty, "53",
                "The list setter called with no items and the flag false (the earlier shipped sequence of the request that clears all highlights)" + asks,
                operation, request(false, true, true), CommandVariant.EmptyList(listLabel)) with
            {
                Checkpoints = OperatorCheckpoint.After,
                Hypotheses = [Effect("the empty list cleared every highlight that was shown", HighlightEffect.ClearedAllShown)],
                Derives = HighlightEffect.After(clearOne, clears: true),
                Prerequisites = [clearOne]
            });
            steps.Add(steps.NewProbe($"p53-{kind}-named-clear-all", "53", "Clear the highlights of both items by name (shipped sequence)" + asks,
                operation, request(false, true, true)) with
            {
                Checkpoints = OperatorCheckpoint.After,
                Hypotheses = [Effect("the named clear of both removed every highlight that was shown", HighlightEffect.ClearedAllShown)],
                Derives = HighlightEffect.After(clearEmpty, clears: true),
                Prerequisites = [clearEmpty]
            });
        }

        static IEnumerable<string> Named(bool first, bool second, string firstName, string secondName) =>
            new[] { (first, firstName), (second, secondName) }.Where(static item => item.Item1).Select(static item => item.Item2);

        Sequence("objects", "harness planes", HighlightObjectsListLabel, ProbeOperations.HighlightObjects, static (highlight, first, second) =>
        {
            var request = new Api.HighlightObjectsRequest { HighLightObjects = highlight };
            request.ObjectNames.AddRange(Named(first, second, FixtureNames.PlaneA, FixtureNames.PlaneB)
                .Select(static name => Object(name, Api.ObjectType.Plane)));
            return request;
        });
        Sequence("relationships", "harness relationships", HighlightRelationshipsListLabel, ProbeOperations.HighlightRelationships, static (highlight, first, second) =>
        {
            var request = new Api.HighlightRelationshipsRequest { HighLightRelationships = highlight };
            request.Relationships.AddRange(Named(first, second, FixtureNames.Relationship, SessionSixNames.HighlightRelationship)
                .Select(Relationship));
            return request;
        }, "p53-relationship", "p53-objects-named-clear-all");
    }

    // Probe 54: one frame layout against one other layout. The harness writes a small frame-set
    // file and imports it; that frame set must hold its three frames, or the run stops, and two
    // of its frames are read back and compared with the known frames (the control of every later
    // frame read). It is exported in the frame layout (the control export, which the step must be
    // seen to write) and in the other layout; the content of both is compared with the known
    // frames. Then three imports, each into a frame set of its own and each of a file in its own
    // layout: the control export, a harness file of positions in the other layout, and the other
    // layout's own export. Each import's frame set is counted only after that import succeeded,
    // and two of its frames are read only after that count was three.
    //
    // No step imports a file with another layout than the one that wrote it: what such an import
    // does with the first frame layout's text says nothing the record could verify.
    private static void AddFrameSetLayoutProbe(StepList steps, ProbeFileArea area)
    {
        const string source = SessionSixNames.FrameSet;
        var control = new ProbeDataFileControl();
        var controls = AddHarnessFrameSet(steps, area, "54", source, "p54-harness-frames.txt", "c54-harness-frames", "c54-harness-frame");

        var frameFile = ProbeDataFile.AbsentBefore(area, "p54-export-frame-layout.txt", captures: control,
            fields: static content => FrameSetData.FileFields(content, source));
        steps.Add(steps.NewControl("p54-export-frame-layout", "54", "Export the harness frame set in a frame layout (the control; the step must be seen to write its file)",
            ProbeOperations.ExportAsciiFrameSet, Export(source, frameFile, ControlFrameLayout)) with
        {
            DataFile = frameFile,
            Requirement = WroteItsFile,
            Hypotheses = [FileHoldsKnownFrames],
            Prerequisites = ["c54-harness-frames"]
        });
        var otherFile = ProbeDataFile.AbsentBefore(area, "p54-export-other-layout.txt", comparesWith: control,
            fields: static content => FrameSetData.FileFields(content, framePrefix: null));
        steps.Add(steps.NewProbe("p54-export-other-layout", "54", "Export the same frame set in a layout that is not a frame layout",
            ProbeOperations.ExportAsciiFrameSet, Export(source, otherFile, ComparedOtherLayout)) with
        {
            DataFile = otherFile,
            Checkpoints = OperatorCheckpoint.After,
            Hypotheses = [StepWroteItsFile, FileHoldsKnownFrames],
            Prerequisites = ["p54-export-frame-layout"]
        });

        void Import(
            string suffix, string purpose, ProbeDataFile file, Api.AsciiFileFormat layout, string frameSet, bool watched, bool withRotation,
            string? producer)
        {
            var id = $"p54-{suffix}";
            var count = $"c54-{suffix}";
            var checkpoint = watched ? OperatorCheckpoint.After : OperatorCheckpoint.None;
            steps.Add(steps.NewProbe(id, "54", purpose, ProbeOperations.ImportAsciiPredefinedFrameSetFormats, FrameSetImport(file, layout, frameSet)) with
            {
                DataFile = file,
                Checkpoints = checkpoint,
                Hypotheses = [new ProbeHypothesis("MP code 2", ProbeOutcome.FactPrefix + "mp_result_code", "2")],
                Prerequisites = producer is null ? ["c54-harness-frames"] : [producer],
                OnlyAfterSuccessOf = producer is null ? [] : [producer]
            });
            steps.Add(CountCheck(steps, count, "Count the frames in the frame set that import named",
                ProbeOperations.GetNumberOfFramesInFrameSet, FrameCount(frameSet)) with
            {
                Checkpoints = checkpoint,
                Hypotheses = [new ProbeHypothesis("the import made every frame", "frame_count", Observations.Count(HarnessFrameCount))],
                Prerequisites = [id],
                OnlyAfterSuccessOf = [id]
            });
            AddFrameReads(steps, count + "-frame", static index => Observations.Count(index), frameSet, withRotation, count, controls);
        }

        Import("reimport-frame-layout", "Import the control export in the frame layout it was written in",
            ProbeDataFile.ProducedBy(frameFile), ControlFrameLayout, SessionSixNames.ReimportedFrameSet, watched: false, withRotation: true,
            "p54-export-frame-layout");
        Import("import-harness-other", "Import a harness file of three positions in the layout that is not a frame layout",
            ProbeDataFile.HarnessWritten(area, "p54-harness-positions.txt", HarnessPointLines), ComparedOtherLayout,
            SessionSixNames.HarnessOtherFrameSet, watched: true, withRotation: false, producer: null);
        Import("reimport-other-layout", "Import the other layout's own export in that layout",
            ProbeDataFile.ProducedBy(otherFile), ComparedOtherLayout, SessionSixNames.ReimportedOtherFrameSet, watched: true, withRotation: true,
            "p54-export-other-layout");
    }

    // Probe 55: every layout of the shared file format domain, the eight frame layouts first.
    // The harness frame set is exported in each layout to a file of its own; that file is then
    // imported in the same layout, only after its export succeeded and was seen to write it, and
    // only while it is still the file that export's observation saw; the imported frame set is
    // counted only after that import succeeded; and two of its frames are read and compared with
    // the known frames only after that count was three. A layout whose export wrote no file has
    // no import at all: no step reads another layout's file with it.
    private static void AddFrameSetLayoutSweepProbe(StepList steps, ProbeFileArea area)
    {
        const string source = SessionSixNames.SweepFrameSet;
        var control = new ProbeDataFileControl();
        var controls = AddHarnessFrameSet(steps, area, "55", source, "p55-harness-frames.txt", "c55-harness-frames", "c55-harness-frame");
        ProbeHypothesis mp2 = new("MP code 2", ProbeOutcome.FactPrefix + "mp_result_code", "2");
        ProbeHypothesis everyFrame = new("the import made every frame", "frame_count", Observations.Count(HarnessFrameCount));
        foreach (var layout in FrameLayouts.Concat(OtherLayouts))
        {
            var number = ((int)layout).ToString("00", CultureInfo.InvariantCulture);

            // The two layouts whose form the harness knows on its own have their fields compared.
            Func<byte[], IReadOnlyDictionary<string, string>>? fields = layout == ControlFrameLayout
                ? static content => FrameSetData.FileFields(content, source)
                : layout == ComparedOtherLayout ? static content => FrameSetData.FileFields(content, framePrefix: null) : null;
            var file = layout == ControlFrameLayout
                ? ProbeDataFile.AbsentBefore(area, $"p55-export-{number}.txt", captures: control, fields: fields)
                : ProbeDataFile.AbsentBefore(area, $"p55-export-{number}.txt", comparesWith: control, fields: fields);
            var kind = FrameLayouts.Contains(layout) ? "a frame layout" : "not a frame layout";
            var export = $"p55-export-{number}";
            var import = $"p55-import-{number}";
            var count = $"c55-count-{number}";
            var frameSet = SessionSixNames.SweepImportedFrameSet(number);
            steps.Add(steps.NewProbe(export, "55", $"Export the harness frame set in the step's layout ({kind})",
                ProbeOperations.ExportAsciiFrameSet, Export(source, file, layout)) with
            {
                DataFile = file,
                Hypotheses = fields is null ? [StepWroteItsFile] : [StepWroteItsFile, FileHoldsKnownFrames],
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
            steps.Add(CountCheck(steps, count, "Count the frames in the frame set that import named",
                ProbeOperations.GetNumberOfFramesInFrameSet, FrameCount(frameSet)) with
            {
                Hypotheses = [everyFrame],
                Prerequisites = [import],
                OnlyAfterSuccessOf = [import]
            });
            AddFrameReads(steps, "c55-frame", index => $"{Observations.Count(index)}-{number}", frameSet, withRotation: true, count, controls);
        }
    }

    // No shipped operation constructs a frame set, so the harness writes its own file in the
    // first frame layout and imports it. The import must succeed with MP code 2 and the frame
    // set must hold exactly the file's frames; anything else stops the run before a step names it.
    // Two of its frames are then read back: the control of every later frame read. They show
    // that an import of a known file gives the known frames, and how the getter returns them.
    // Returns the ids of those two control reads.
    private static List<string> AddHarnessFrameSet(
        StepList steps, ProbeFileArea area, string probe, string frameSet, string fileName, string countId, string readPrefix)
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
        return AddFrameReads(steps, readPrefix, static index => Observations.Count(index), frameSet, withRotation: true, countId, controls: []);
    }

    // Two reads of one frame set, at the two indices that name a frame under either index base.
    // A read is sent only after the count step recorded three frames, after the read before it
    // succeeded, and, for a frame set a later import made, after both control reads of the
    // harness's own frame set recorded the known frames. Otherwise it is never sent: a read that
    // cannot be compared is not worth a call that might fail. Returns the ids of the reads.
    private static List<string> AddFrameReads(
        StepList steps, string prefix, Func<int, string> suffix, string frameSet, bool withRotation, string countId, List<string> controls)
    {
        var ids = new List<string>();
        foreach (var index in FrameReadIndices)
        {
            var id = $"{prefix}-{suffix(index)}";
            string[] after = [countId, .. ids.TakeLast(1)];
            steps.Add(CountCheck(steps, id,
                $"Read one frame of that frame set (the {(ids.Count == 0 ? "first" : "second")} of two reads) and compare it with the harness's known frames, in memory",
                ProbeOperations.FrameSetTransformRead(FrameSetData.Reader(withRotation)), new Api.GetTransformForIthFrameInFrameSetRequest
                {
                    FrameSet = Object(frameSet, Api.ObjectType.FrameSet),
                    FrameSetIndex = index
                }) with
            {
                Hypotheses =
                [
                    new ProbeHypothesis("the frame is at a known frame's position", "frame_position_known", "true"),
                    new ProbeHypothesis("with that frame's rotation", "frame_rotation", "as-expected")
                ],
                Derives = controls.Count == 0 && ids.Count == 1 ? FrameSetData.ControlPair(ids[0]) : null,
                Prerequisites = [.. after, .. controls],
                OnlyAfterSuccessOf = after,
                OnlyAfterObservation =
                [
                    new RequiredObservation(countId, "frame_count", Observations.Count(HarnessFrameCount)),
                    .. controls.TakeLast(1).Select(static control => new RequiredObservation(control, "control_pair_verified", "true"))
                ]
            });
            ids.Add(id);
        }

        return ids;
    }

    // An export is seen to write its file when the step succeeded with MP code 2 and the file,
    // absent before, is there afterwards with at least one line of content.
    private static ProbeRequirement WroteItsFile { get; } = new("the export was seen to write its file",
        static (_, outcome) => outcome.Observations.TryGetValue("data_file_written_by_step", out var written) &&
            string.Equals(written, "true", StringComparison.Ordinal));

    private static ProbeHypothesis StepWroteItsFile { get; } = new("the step wrote a file with content", "data_file_written_by_step", "true");

    private static ProbeHypothesis FileHoldsKnownFrames { get; } =
        new("the file holds the harness's known frames in the layout's fields", "data_file_fields", "as-expected");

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
    public const string HarnessOtherFrameSet = "FS54H";
    public const string ReimportedOtherFrameSet = "FS54Q";
    public const string SweepFrameSet = "FS55";

    public static string SignedCopy(string axis) => "F51S" + axis;

    public static string UnsignedCopy(string axis) => "F51U" + axis;

    public static string SignedRadialGroup(string axis) => "P51RS" + axis;

    public static string UnsignedRadialGroup(string axis) => "P51RU" + axis;

    public static string SweepImportedFrameSet(string layoutNumber) => "FS55I" + layoutNumber;
}
