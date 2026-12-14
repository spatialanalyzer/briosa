using Api = global::Briosa;

namespace Briosa.LicensedProbes;

internal static partial class ProbeCatalog
{
    public const string FramePointProbe = "58";
    public const string RadialProbe = "59";

    // Equal free coordinates would also put the nearest point at the radial intersection.
    public static (string Name, double X, double Y, double Z) RadialSource => ("P5", 40, 60, 20);

    public static IReadOnlyList<(string Name, double X, double Y, double Z)> RadialPlaces =>
        SessionSixGeometry.ProjectionPlaces((RadialSource.X, RadialSource.Y, RadialSource.Z), ObliquePlaneNormal,
            (ObliquePlaneNormal.X * ObliquePlaneCenter.X) + (ObliquePlaneNormal.Y * ObliquePlaneCenter.Y) + (ObliquePlaneNormal.Z * ObliquePlaneCenter.Z));

    private static readonly ProbeRequirement VerifiedSource = WithMpSuccess(MustObserve("projection", "source"));
    private static readonly ProbeRequirement VerifiedGradient = WithMpSuccess(new("projected point and normal match",
        static (_, outcome) => outcome.Fact("foot_matches") == "true" && outcome.Fact("normal_matches") == "true"));

    private static ProbeRequirement WithMpSuccess(ProbeRequirement? condition) =>
        new("MP code 2 with execution and retrieval confirmed" + (condition is null ? "" : " and " + condition.Description),
            (history, outcome) => AxisEvidence.Succeeded(outcome) && (condition?.IsSatisfied(history, outcome) ?? true));

    // These isolated jobs need only the shared collection guard and specific G1 points.
    // Construct the frame points after switching to identity, even on a non-world start.
    internal static IReadOnlyList<ProbeStep> CreateAxisCheck(ProbePhase phase)
    {
        var steps = new StepList(phase);
        if (phase == ProbePhase.PublicApi)
        {
            steps.Add(FrameIdentity(steps, StartingFrame.CaptureId, "Verify the starting working frame before setup", null));
            AddCollectionGuard(steps);
            AddFramePointCheck(steps);
        }
        else
        {
            AddCollectionGuard(steps);
            AddRadialCheck(steps);
        }

        // Preserve the guard's count check. Every control and fixture also needs actual MP
        // success, including steps whose ordinary acceptance set includes partial success.
        return [.. steps.ToList().Select(static step => step with
        {
            Operation = step.Request is Api.GetNumberOfCollectionsRequest ? ProbeOperations.AxisCollectionCount : step.Operation,
            Requirement = step.Id switch
            {
                "g-collections-before" => WithMpSuccess(new("a retrieved nonnegative collection count that can increase by one",
                    (_, outcome) => AxisEvidence.CanAddCollection(step.Phase, outcome))),
                "c59-source" => VerifiedSource,
                "c59-surface" => VerifiedGradient,
                _ when step.Acceptable == ProbeOutcomes.Succeeded => WithMpSuccess(step.Requirement),
                _ => new ProbeRequirement("a reported success has execution and MP result evidence",
                    static (_, outcome) => outcome.Kind != ProbeOutcomeKind.Succeeded ||
                        outcome is { ExecuteStepReturned: true, MpResultRetrieved: true, MpResultCode: 2 or 4 })
            }
        })];
    }

    // Fail before connecting if either isolated plan loses its controls or a shipped
    // choice changes family. The generic variant and prerequisite checks still apply.
    internal static void ValidateAxisCheck(ProbePhase phase, IReadOnlyList<ProbeStep> steps)
    {
        var probe = phase == ProbePhase.PublicApi ? FramePointProbe : RadialProbe;
        if (steps.Any(step => (step.Probe != "setup" && step.Probe != probe) ||
            step.Requirement is null || step.RequiredFixture is not null || step.DataFile is not null || step.JsonFile is not null ||
            (step.Variant.Kind != VariantKind.Shipped && step is not
                { Probe: RadialProbe, Variant.Kind: VariantKind.UnsignedAxisName,
                    Request: Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest }) ||
            step.Request is Api.ConstructPointsAtProjectionOnSurfacesParallelToWcfAxisRequest))
        {
            throw new InvalidOperationException("An axis check requires its own complete plan.");
        }

        // Only the public starting-frame read may precede the count.
        var before = phase == ProbePhase.PublicApi ? 1 : 0;
        if (steps.Count <= before || steps[before] is not { Id: "g-collections-before", Kind: ProbeStepKind.Guard,
                Request: Api.GetNumberOfCollectionsRequest, Acceptable: ProbeOutcomes.Succeeded } ||
            steps[before].Operation != ProbeOperations.AxisCollectionCount)
        {
            throw new InvalidOperationException("An axis check must verify the collection count before any write.");
        }

        if (phase == ProbePhase.PublicApi)
        {
            if (steps is not [{ Id: StartingFrame.CaptureId, Request: Api.GetWorkingFramePropertiesRequest }, ..,
                { Id: StartingFrame.RestoreId, Request: Api.SetWorkingFrameRequest },
                { Id: StartingFrame.VerifyId, Request: Api.GetWorkingFramePropertiesRequest }] ||
                steps.Zip(steps.Skip(1)).Any(pair => pair.First.Request is Api.SetWorkingFrameRequest &&
                    (pair.First.Acceptable != ProbeOutcomes.Succeeded || pair.Second is not
                        { Request: Api.GetWorkingFramePropertiesRequest, Acceptable: ProbeOutcomes.Succeeded })))
            {
                throw new InvalidOperationException("Every frame switch, including restoration, needs verification.");
            }

            var copies = steps.Where(static step => step.Request is Api.ConstructFrameCopyAndMakeLeftHandedRequest);
            if (copies.Select(static step => CommandVariant.AxisNameOf(step.Command, FrameCopyAxisLabel)).ToList() is not
                [(AxisNameFamily.Unsigned, 0), (AxisNameFamily.Unsigned, 1), (AxisNameFamily.Unsigned, 2)])
            {
                throw new InvalidOperationException("The public check requires the three shipped unsigned frame choices.");
            }

            return;
        }

        // A prerequisite alone only proves ordering. Neither control may be skipped,
        // and both must verify the same newly constructed source and surface.
        var point = Point(FixtureNames.GroupOne, RadialSource.Name);
        if (steps.ToArray() is not [
            { Id: "g-collections-before" }, { Id: "s-collection" }, { Id: "g-collections-after" },
            { Request: Api.ConstructPointInWorkingCoordinatesRequest source },
            { Request: Api.ConstructPlaneRequest plane },
            { Id: "s59-surface", Request: Api.ConstructSurfaceFromPlaneRequest surface },
            { Id: "p59-active", Request: Api.SetOrConstructDefaultCollectionRequest active,
                Acceptable: ProbeOutcomes.Succeeded, OnlyAfterSuccessOf: [], OnlyAfterObservation: [] },
            { Id: "c59-source", Request: Api.GetPointCoordinateRequest read } sourceCheck,
            { Id: "c59-surface", Request: Api.GetGradientAtProjectedPointOnSurfaceRequest
                { HasGenerateOutputVectorLines: true, GenerateOutputVectorLines: false } gradient } surfaceCheck,
            .. var trials] || trials.Length != 12 ||
            active.CollectionName?.Name != FixtureNames.Collection || !point.Equals(source.PointName) ||
            !point.Equals(read.PointName) || !point.Equals(gradient.PointToProject) ||
            plane.PlaneName?.Equals(surface.PlaneName) != true || surface.ResultingSurfaceName?.Equals(gradient.SurfaceName) != true ||
            !VerifiedControl(sourceCheck, ProbeOperations.RadialPoint, VerifiedSource) ||
            !VerifiedControl(surfaceCheck, ProbeOperations.SurfaceGradient, VerifiedGradient) ||
            surfaceCheck.Prerequisites is not ["s59-surface", "c59-source"])
        {
            throw new InvalidOperationException("Radial trials require a verified source and gradient with line generation off.");
        }

        for (var index = 0; index < trials.Length / 2; index++)
        {
            var step = trials[2 * index];
            var family = index % 2 == 0 ? AxisNameFamily.Signed : AxisNameFamily.Unsigned;
            var name = family == AxisNameFamily.Signed ? "signed" : "unsigned";
            var axis = SessionSixAxes[index / 2].Name;
            var tag = $"{name}-{axis}";
            if (step is not { Probe: RadialProbe, Kind: ProbeStepKind.Probe, Acceptable: ProbeOutcomes.AnyDeterminateSdkOutcome,
                    OnlyAfterSuccessOf: [], OnlyAfterObservation: [],
                    Request: Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest request } ||
                step.Operation != ProbeOperations.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxis ||
                step.Id != "p59-" + tag || !step.Prerequisites.Contains(sourceCheck.Id, StringComparer.Ordinal) ||
                !step.Prerequisites.Contains(surfaceCheck.Id, StringComparer.Ordinal) ||
                request.SurfaceList is not [var target] || !target.Equals(gradient.SurfaceName) ||
                request.PointNames is not [var input] || !point.Equals(input) ||
                request.GroupNameToContainNewPoints != $"P59{name}{axis}" ||
                CommandVariant.AxisNameOf(step.ShippedCommand, RadialProjectionAxisLabel) != (AxisNameFamily.Signed, index / 2) ||
                CommandVariant.AxisNameOf(step.Command, RadialProjectionAxisLabel) != (family, index / 2))
            {
                throw new InvalidOperationException("Radial trials require paired choices on the controlled fixture and distinct destinations.");
            }

            var next = trials[(2 * index) + 1];
            if (next is not { Probe: RadialProbe, Kind: ProbeStepKind.Check, Acceptable: ProbeOutcomes.AnyDeterminateSdkOutcome,
                    Request: Api.GetPointCoordinateRequest destination,
                    Prerequisites: [var prerequisite], OnlyAfterSuccessOf: [var success], OnlyAfterObservation: [var observation] } ||
                next.Id != "c59-" + tag || next.Operation != ProbeOperations.RadialPoint ||
                !Point(request.GroupNameToContainNewPoints, point.TargetName).Equals(destination.PointName) ||
                prerequisite != step.Id || success != step.Id || observation != new RequiredObservation(step.Id, "trial_succeeded", "true"))
            {
                throw new InvalidOperationException("Each radial trial needs its own immediate destination read gated on MP success.");
            }
        }

        static bool VerifiedControl(ProbeStep step, ProbeOperation operation, ProbeRequirement requirement) =>
            step is { Probe: RadialProbe, Kind: ProbeStepKind.Check, Acceptable: ProbeOutcomes.Succeeded,
                OnlyAfterSuccessOf: [], OnlyAfterObservation: [] } && step.Operation == operation && step.Requirement == requirement;
    }

    private static Api.CollectionObjectName Frame(string name) => Object(name, Api.ObjectType.Frame);

    private static ProbeRequirement MustObserve(string key, string value) =>
        new($"{key} = {value}", (_, outcome) => outcome.Fact(key) == value);

    private static ProbeStep FrameIdentity(StepList steps, string id, string purpose, Api.CollectionObjectName? expected) =>
        steps.NewControl(id, FramePointProbe, purpose, ProbeOperations.WorkingFrameRead(frame => frame.Equals(expected)),
            new Api.GetWorkingFramePropertiesRequest()) with
        {
            Kind = ProbeStepKind.Check,
            Requirement = MustObserve("frame_verified", "true")
        };

    private static void AddFramePointCheck(StepList steps)
    {
        const string identity = "F58Base";
        const string turned = "F58Turn";
        var points = GroupOnePoints.Where(static point => point.Name is "P1" or "P2" or "P3" or "P5").ToArray();

        void Construct(string id, string name, IReadOnlyList<double> values)
        {
            var request = new Api.ConstructFrameFromTransformInWorldRequest
            {
                NewFrameName = Frame(name),
                TransformInWorldCoordinates = new Api.Transform()
            };
            request.TransformInWorldCoordinates.Values.AddRange(values);
            steps.Add(steps.NewControl(id, FramePointProbe, "Construct a reference frame in world coordinates",
                ProbeOperations.ConstructFrameFromTransformInWorld, request) with { Prerequisites = ["g-collections-after"] });
        }

        void Switch(string tag, string name, string made, bool trial = false)
        {
            var change = steps.NewControl($"p58-set-{tag}", FramePointProbe, "Switch the working frame",
                ProbeOperations.SetWorkingFrame, new Api.SetWorkingFrameRequest { NewWorkingFrameName = Frame(name) }) with
            {
                Prerequisites = [made],
                OnlyAfterSuccessOf = trial ? [made] : [],
                OnlyAfterObservation = trial ? [new(made, "trial_succeeded", "true")] : []
            };
            steps.Add(change);
            steps.Add(FrameIdentity(steps, $"c58-frame-{tag}", "Verify both names and the type of the active frame", Frame(name)) with
            {
                Prerequisites = [change.Id],
                OnlyAfterSuccessOf = trial ? [change.Id] : []
            });
        }

        void Measure(string tag, bool trial)
        {
            var readings = new List<string>();
            var verified = $"c58-frame-{tag}";
            foreach (var point in points)
            {
                var id = $"c58-{tag}-{point.Name}";
                readings.Add(id);
                var last = readings.Count == points.Length;
                steps.Add(steps.NewProbe(id, FramePointProbe, "Compare a known point in working coordinates",
                    ProbeOperations.FramePoint(point.X, point.Y, point.Z),
                    new Api.GetPointCoordinateRequest { PointName = Point(FixtureNames.GroupOne, point.Name) }) with
                {
                    Kind = ProbeStepKind.Check,
                    Acceptable = trial ? ProbeOutcomes.AnyDeterminateSdkOutcome : ProbeOutcomes.Succeeded,
                    Requirement = trial ? null : MustObserve("matches_" + tag, "true"),
                    Prerequisites = [verified, .. readings.Take(readings.Count - 1)],
                    OnlyAfterSuccessOf = trial ? [verified] : [],
                    Derives = last ? (history, _) => AxisEvidence.ClassifyFrame(history, readings) : null,
                    Hypotheses = last && trial
                        ? [new("The four point readings match the requested sign reversal with the origin fixed", "frame_effect", tag)] : []
                });
            }
        }

        Construct("p58-identity", identity, IdentityTransform);
        // A proper half turn about Z is its own inverse. It changes two signs, unlike
        // identity and each of the three reflections, in either matrix convention.
        Construct("p58-turned", turned, [-1, 0, 0, 0, 0, -1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]);
        Switch("identity", identity, "p58-identity");
        AddPointGroup(steps, FixtureNames.GroupOne, points);
        Measure("identity", trial: false);
        Switch("turned", turned, "p58-turned");
        Measure("turned", trial: false);
        Switch("base", identity, "p58-identity");

        foreach (var (axis, frameAxis, _) in SessionSixAxes)
        {
            var copy = steps.NewProbe($"p58-copy-{axis}", FramePointProbe, "Make the shipped unsigned copy of the identity frame",
                ProbeOperations.ConstructFrameCopyAndMakeLeftHanded, new Api.ConstructFrameCopyAndMakeLeftHandedRequest
                {
                    ReferenceFrame = Frame(identity),
                    FrameName = Frame("F58Copy" + axis),
                    AxisToReverse = frameAxis
                }) with { Prerequisites = ["c58-frame-base", "c58-turned-P5"] };
            steps.Add(copy);
        }

        foreach (var (axis, _, _) in SessionSixAxes)
        {
            Switch(axis, "F58Copy" + axis, $"p58-copy-{axis}", trial: true);
            Measure(axis, trial: true);
        }

        // Validate the setter shape with a harness frame. StartingFrame binds only the
        // dispatch copy of this one step to the verified reference from this run.
        steps.Add(steps.NewControl(StartingFrame.RestoreId, FramePointProbe, "Restore only the verified starting frame",
            ProbeOperations.SetWorkingFrame, new Api.SetWorkingFrameRequest { NewWorkingFrameName = Frame(identity) }) with
        {
            Prerequisites = [StartingFrame.CaptureId, "c58-x-P5", "c58-y-P5", "c58-z-P5"]
        });
        steps.Add(FrameIdentity(steps, StartingFrame.VerifyId, "Verify the restored starting frame", null) with
        {
            Prerequisites = [StartingFrame.RestoreId]
        });
    }

    private static void AddRadialCheck(StepList steps)
    {
        const string plane = "P59Plane";
        const string surface = "P59Surface";
        AddPointGroup(steps, FixtureNames.GroupOne, [RadialSource]);
        steps.Setup("s59-plane", "Construct the oblique plane", ProbeOperations.ConstructPlane, new Api.ConstructPlaneRequest
        {
            PlaneName = Object(plane, Api.ObjectType.Plane),
            PlaneCenter = Vector(ObliquePlaneCenter.X, ObliquePlaneCenter.Y, ObliquePlaneCenter.Z),
            PlaneNormal = Vector(ObliquePlaneNormal.X, ObliquePlaneNormal.Y, ObliquePlaneNormal.Z),
            PlaneEdgeDimension = ObliquePlaneEdge
        });
        steps.Setup("s59-surface", "Construct a fresh surface from the plane", ProbeOperations.ConstructSurfaceFromPlane,
            new Api.ConstructSurfaceFromPlaneRequest
            {
                ResultingSurfaceName = Object(surface, Api.ObjectType.Surface),
                PlaneName = Object(plane, Api.ObjectType.Plane)
            });
        steps.Add(steps.NewControl("p59-active", RadialProbe, "Make the new collection active for all destinations",
            ProbeOperations.SetOrConstructDefaultCollection, new Api.SetOrConstructDefaultCollectionRequest
            {
                CollectionName = new Api.CollectionName { Name = FixtureNames.Collection }
            }));
        steps.Add(steps.NewControl("c59-source", RadialProbe, "Verify the source point in working coordinates",
            ProbeOperations.RadialPoint, new Api.GetPointCoordinateRequest { PointName = Point(FixtureNames.GroupOne, RadialSource.Name) }) with
        {
            Kind = ProbeStepKind.Check
        });
        steps.Add(steps.NewControl("c59-surface", RadialProbe, "Check the perpendicular foot and normal without generating lines",
            ProbeOperations.SurfaceGradient, new Api.GetGradientAtProjectedPointOnSurfaceRequest
            {
                PointToProject = Point(FixtureNames.GroupOne, RadialSource.Name),
                SurfaceName = Object(surface, Api.ObjectType.Surface),
                GenerateOutputVectorLines = false
            }) with
        {
            Kind = ProbeStepKind.Check,
            Prerequisites = ["s59-surface", "c59-source"]
        });

        foreach (var (axis, _, wcfAxis) in SessionSixAxes)
        {
            var shipped = $"p59-signed-{axis}";
            foreach (var signed in new[] { true, false })
            {
                var family = signed ? "signed" : "unsigned";
                var group = $"P59{family}{axis}";
                var request = new Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest
                {
                    GroupNameToContainNewPoints = group,
                    Axis = wcfAxis,
                    SurfaceList = { Object(surface, Api.ObjectType.Surface) },
                    PointNames = { Point(FixtureNames.GroupOne, RadialSource.Name) }
                };
                var trial = steps.NewProbe($"p59-{family}-{axis}", RadialProbe,
                    signed ? "Send the shipped positive signed axis" : "Vary only the axis name to unsigned for a separate destination",
                    ProbeOperations.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxis, request) with
                {
                    Variant = signed ? CommandVariant.Shipped : CommandVariant.AxisName(RadialProjectionAxisLabel, AxisNameFamily.Unsigned),
                    Prerequisites = signed ? ["c59-source", "c59-surface"] : ["c59-source", "c59-surface", shipped]
                };
                steps.Add(trial);
                steps.Add(steps.NewProbe($"c59-{family}-{axis}", RadialProbe, "Classify the destination point against the seven computed places",
                    ProbeOperations.RadialPoint, new Api.GetPointCoordinateRequest { PointName = Point(group, RadialSource.Name) }) with
                {
                    Kind = ProbeStepKind.Check,
                    Prerequisites = [trial.Id],
                    OnlyAfterSuccessOf = [trial.Id],
                    OnlyAfterObservation = [new(trial.Id, "trial_succeeded", "true")],
                    Hypotheses = [new("The point lies on the radial from the requested axis", "projection", "radial-" + axis)]
                });
            }
        }
    }
}
