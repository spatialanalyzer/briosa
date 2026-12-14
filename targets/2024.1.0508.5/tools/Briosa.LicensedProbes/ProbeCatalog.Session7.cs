using Api = global::Briosa;

namespace Briosa.LicensedProbes;

internal static partial class ProbeCatalog
{
    public const string FramePointProbe = "58";
    public const string RadialProbe = "59";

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
            Requirement = step.Acceptable == ProbeOutcomes.Succeeded
                ? new ProbeRequirement("MP code 2 with execution and retrieval confirmed" +
                    (step.Requirement is { } requirement ? " and " + requirement.Description : ""),
                    (history, outcome) => AxisEvidence.Succeeded(outcome) &&
                        (step.Requirement?.IsSatisfied(history, outcome) ?? true))
                : new ProbeRequirement("a reported success has execution and MP result evidence",
                    static (_, outcome) => outcome.Kind != ProbeOutcomeKind.Succeeded ||
                        outcome is { ExecuteStepReturned: true, MpResultRetrieved: true, MpResultCode: 2 or 4 })
        })];
    }

    // Fail before connecting if either isolated plan loses its controls or a shipped
    // choice changes family. The generic variant and prerequisite checks still apply.
    internal static void ValidateAxisCheck(ProbePhase phase, IReadOnlyList<ProbeStep> steps)
    {
        var probe = phase == ProbePhase.PublicApi ? FramePointProbe : RadialProbe;
        if (steps.Any(step => (step.Probe != "setup" && step.Probe != probe) ||
            step.Requirement is null || step.DataFile is not null || step.JsonFile is not null ||
            (step.Variant.Kind != VariantKind.Shipped && step is not
                { Probe: RadialProbe, Variant.Kind: VariantKind.UnsignedAxisName,
                    Request: Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest }) ||
            step.Request is Api.ConstructPointsAtProjectionOnSurfacesParallelToWcfAxisRequest))
        {
            throw new InvalidOperationException("An axis check requires its own complete plan.");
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

        var controls = steps.Where(static step => step.Request is Api.GetGradientAtProjectedPointOnSurfaceRequest).ToList();
        if (controls is not [{ Acceptable: ProbeOutcomes.Succeeded, Request: Api.GetGradientAtProjectedPointOnSurfaceRequest
            { HasGenerateOutputVectorLines: true, GenerateOutputVectorLines: false } gradient }])
        {
            throw new InvalidOperationException("The radial check requires one surface control with line generation off.");
        }

        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in steps.Where(static step => step.Request is Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest))
        {
            var request = (Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest)step.Request;
            var index = destinations.Count;
            var family = index % 2 == 0 ? AxisNameFamily.Signed : AxisNameFamily.Unsigned;
            if (!step.Prerequisites.Contains(controls[0].Id, StringComparer.Ordinal) ||
                request.SurfaceList is not [var surface] || !surface.Equals(gradient.SurfaceName) ||
                request.PointNames is not [var source] || !source.Equals(gradient.PointToProject) ||
                !destinations.Add(request.GroupNameToContainNewPoints) ||
                CommandVariant.AxisNameOf(step.ShippedCommand, RadialProjectionAxisLabel) != (AxisNameFamily.Signed, index / 2) ||
                CommandVariant.AxisNameOf(step.Command, RadialProjectionAxisLabel) != (family, index / 2))
            {
                throw new InvalidOperationException("Radial trials require paired choices on the controlled fixture and distinct destinations.");
            }
        }

        if (destinations.Count != 6)
            throw new InvalidOperationException("The radial check requires three signed and unsigned pairs.");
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
                        ? [new("Only the requested sign changed, with the origin fixed", "frame_effect", tag)] : []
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
        AddPointGroup(steps, FixtureNames.GroupOne, [ProjectionSource]);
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
            ProbeOperations.RadialPoint, new Api.GetPointCoordinateRequest { PointName = Point(FixtureNames.GroupOne, ProjectionSource.Name) }) with
        {
            Kind = ProbeStepKind.Check,
            Requirement = MustObserve("projection", "source")
        });
        steps.Add(steps.NewControl("c59-surface", RadialProbe, "Check the perpendicular foot and normal without generating lines",
            ProbeOperations.SurfaceGradient, new Api.GetGradientAtProjectedPointOnSurfaceRequest
            {
                PointToProject = Point(FixtureNames.GroupOne, ProjectionSource.Name),
                SurfaceName = Object(surface, Api.ObjectType.Surface),
                GenerateOutputVectorLines = false
            }) with
        {
            Kind = ProbeStepKind.Check,
            Prerequisites = ["s59-surface", "c59-source"],
            Requirement = new ProbeRequirement("projected point and normal match",
                static (_, outcome) => outcome.Fact("foot_matches") == "true" && outcome.Fact("normal_matches") == "true")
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
                    PointNames = { Point(FixtureNames.GroupOne, ProjectionSource.Name) }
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
                    ProbeOperations.RadialPoint, new Api.GetPointCoordinateRequest { PointName = Point(group, ProjectionSource.Name) }) with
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
