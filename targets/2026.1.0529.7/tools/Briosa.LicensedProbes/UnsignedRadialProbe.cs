using System.Globalization;
using Briosa.Worker.Control;
using Api = global::Briosa;
using Gradient = Briosa.Server.Operations.ConstructionOperations.GetGradientAtProjectedPointOnSurfaceOperation;
using PointRead = Briosa.Server.Operations.AnalysisOperations.GetPointCoordinateOperation;

namespace Briosa.LicensedProbes;

internal static partial class ProbeCatalog
{
    // Probe 61 (#614, worker): whether the radial projection accepts the unsigned axis names.
    // Probe 59 stopped at its first signed trial with an unknown outcome. Worker probes 51 and
    // 59 are now dry-run only. This plan has no signed control. It runs alone on a fresh
    // scratch job, sends one unsigned trial per axis and reads each trial's own destination
    // point. Every step needs the one before it to be verified; anything else ends the run.
    public const string UnsignedRadialProbe = "61";

    // No earlier plan uses these names.
    private const string UnsignedRadialCollection = "B614";
    private const string UnsignedRadialSourceGroup = "U61Source";
    private const string UnsignedRadialTarget = "Q61";

    // The three unequal weights of the plane x + 2y + 3z = 600 keep each radial apart from the
    // other axes, the parallels, the perpendicular foot and the nearest point of the plane.
    public static (double X, double Y, double Z) UnsignedRadialSource => (30, 40, 20);

    public static (double X, double Y, double Z) UnsignedRadialCenter => (100, 100, 100);

    public static (double X, double Y, double Z) UnsignedRadialNormal => (1 / Math.Sqrt(14), 2 / Math.Sqrt(14), 3 / Math.Sqrt(14));

    public static IReadOnlyList<(string Name, double X, double Y, double Z)> UnsignedRadialPlaces =>
        SessionSixGeometry.ProjectionPlaces(UnsignedRadialSource, UnsignedRadialNormal,
            (UnsignedRadialNormal.X * UnsignedRadialCenter.X) + (UnsignedRadialNormal.Y * UnsignedRadialCenter.Y) + (UnsignedRadialNormal.Z * UnsignedRadialCenter.Z));

    // X is last: its signed name is the one that stopped probe 59 on both releases.
    private static readonly (string Name, Api.WcfAxis Axis, ProbeRequirement Landed)[] UnsignedRadialTrials =
    [
        ("z", Api.WcfAxis.Z, WithMpSuccess(MustObserve("projection", "radial-z"))),
        ("y", Api.WcfAxis.Y, WithMpSuccess(MustObserve("projection", "radial-y"))),
        ("x", Api.WcfAxis.X, WithMpSuccess(MustObserve("projection", "radial-x")))
    ];

    private static readonly ProbeRequirement UnsignedRadialMpTwo = WithMpSuccess(null);
    private static readonly ProbeRequirement UnsignedRadialAddable = WithMpSuccess(MustObserve(UnsignedRadialRun.Addable, "true"));
    private static readonly ProbeRequirement UnsignedRadialAdded = WithMpSuccess(MustObserve(UnsignedRadialRun.Added, "true"));

    /// <summary>
    /// The whole plan of probe 61. Empty in the public phase: the public API sends only the
    /// shipped signed names.
    /// </summary>
    internal static IReadOnlyList<ProbeStep> CreateUnsignedRadialCheck(ProbePhase phase)
    {
        if (phase != ProbePhase.Worker)
        {
            return [];
        }

        static Api.PointName Named(string group) =>
            new() { CollectionName = UnsignedRadialCollection, GroupName = group, TargetName = UnsignedRadialTarget };
        var plane = new Api.CollectionObjectName { CollectionName = UnsignedRadialCollection, ObjectName = "U61Plane", ObjectType = Api.ObjectType.Plane };
        var surface = new Api.CollectionObjectName { CollectionName = UnsignedRadialCollection, ObjectName = "U61Surface", ObjectType = Api.ObjectType.Surface };
        var steps = new List<ProbeStep>();

        void Add(string id, ProbeStepKind kind, string purpose, ProbeOperation operation, Google.Protobuf.IMessage request, ProbeRequirement requirement) =>
            steps.Add(new(id, UnsignedRadialProbe, kind, phase, purpose, operation, request, CommandVariant.Shipped, ProbeOutcomes.Succeeded)
            {
                ChecksScratchJob = true,
                Checkpoints = OperatorCheckpoint.Before | OperatorCheckpoint.After,
                Requirement = requirement,
                Prerequisites = steps.Count == 0 ? [] : [steps[^1].Id]
            });

        Add(UnsignedRadialRun.CountBefore, ProbeStepKind.Guard, "Count collections before any write",
            ProbeOperations.AxisCollectionCount, new Api.GetNumberOfCollectionsRequest(), UnsignedRadialAddable);
        Add("s61-collection", ProbeStepKind.Setup, "Create the plan's own collection", ProbeOperations.ConstructCollection,
            new Api.ConstructCollectionRequest
            {
                CollectionName = new Api.CollectionName { Name = UnsignedRadialCollection },
                FolderPath = string.Empty,
                MakeDefaultCollection = false
            }, UnsignedRadialMpTwo);
        Add(UnsignedRadialRun.CountAfter, ProbeStepKind.Guard, "Prove the collection is new",
            ProbeOperations.AxisCollectionCount, new Api.GetNumberOfCollectionsRequest(), UnsignedRadialAdded);
        Add("s61-active", ProbeStepKind.Setup, "Make the new collection active for every destination", ProbeOperations.SetOrConstructDefaultCollection,
            new Api.SetOrConstructDefaultCollectionRequest { CollectionName = new Api.CollectionName { Name = UnsignedRadialCollection } }, UnsignedRadialMpTwo);
        Add("s61-source", ProbeStepKind.Setup, "Construct the source point", ProbeOperations.ConstructPoint,
            new Api.ConstructPointInWorkingCoordinatesRequest
            {
                PointName = Named(UnsignedRadialSourceGroup),
                WorkingCoordinates = Vector(UnsignedRadialSource.X, UnsignedRadialSource.Y, UnsignedRadialSource.Z)
            }, UnsignedRadialMpTwo);
        Add("c61-source", ProbeStepKind.Check, "Verify the source point", ProbeOperations.UnsignedRadialPoint,
            new Api.GetPointCoordinateRequest { PointName = Named(UnsignedRadialSourceGroup) }, VerifiedSource);
        Add("s61-plane", ProbeStepKind.Setup, "Construct the oblique plane", ProbeOperations.ConstructPlane,
            new Api.ConstructPlaneRequest
            {
                PlaneName = plane,
                PlaneCenter = Vector(UnsignedRadialCenter.X, UnsignedRadialCenter.Y, UnsignedRadialCenter.Z),
                PlaneNormal = Vector(UnsignedRadialNormal.X, UnsignedRadialNormal.Y, UnsignedRadialNormal.Z),
                PlaneEdgeDimension = 1000
            }, UnsignedRadialMpTwo);
        Add("s61-surface", ProbeStepKind.Setup, "Construct the surface from the plane", ProbeOperations.ConstructSurfaceFromPlane,
            new Api.ConstructSurfaceFromPlaneRequest { ResultingSurfaceName = surface, PlaneName = plane.Clone() }, UnsignedRadialMpTwo);
        Add("c61-surface", ProbeStepKind.Check, "Verify the perpendicular foot and normal without generating lines", ProbeOperations.UnsignedRadialSurface,
            new Api.GetGradientAtProjectedPointOnSurfaceRequest
            {
                PointToProject = Named(UnsignedRadialSourceGroup),
                SurfaceName = surface.Clone(),
                GenerateOutputVectorLines = false
            }, VerifiedGradient);

        RequiredObservation[] verified = [new("c61-surface", "foot_matches", "true"), new("c61-surface", "normal_matches", "true")];
        foreach (var (name, axis, landed) in UnsignedRadialTrials)
        {
            var group = "U61" + name.ToUpperInvariant();
            Add("p61-" + name, ProbeStepKind.Probe, "Send only the unsigned name of the axis", ProbeOperations.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxis,
                new Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest
                {
                    SurfaceList = { surface.Clone() },
                    PointNames = { Named(UnsignedRadialSourceGroup) },
                    GroupNameToContainNewPoints = group,
                    Axis = axis
                }, UnsignedRadialMpTwo);

            // The trial records any determinate outcome. Its requirement ends the run unless
            // execution, the result and MP code 2 are all confirmed.
            steps[^1] = steps[^1] with
            {
                Variant = CommandVariant.AxisName(RadialProjectionAxisLabel, AxisNameFamily.Unsigned),
                Acceptable = ProbeOutcomes.AnyDeterminateSdkOutcome,
                OnlyAfterSuccessOf = steps[^1].Prerequisites,
                OnlyAfterObservation = verified
            };
            Add("c61-" + name, ProbeStepKind.Check, "Read the destination point of this trial", ProbeOperations.UnsignedRadialPoint,
                new Api.GetPointCoordinateRequest { PointName = Named(group) }, landed);
            steps[^1] = steps[^1] with
            {
                OnlyAfterSuccessOf = steps[^1].Prerequisites,
                OnlyAfterObservation = [new("p61-" + name, "trial_succeeded", "true")],
                Hypotheses = [new("the point lies on the radial from the requested axis", "projection", "radial-" + name)]
            };
            verified = [new("c61-" + name, "projection", "radial-" + name)];
        }

        return steps;
    }

    /// <summary>
    /// Any plan with a probe 61 step is exactly the plan above. This takes the place of the
    /// shipped signed control that an unsigned axis name needs in every other plan.
    /// </summary>
    internal static void ValidateUnsignedRadialCheck(ProbePhase phase, IReadOnlyList<ProbeStep> steps)
    {
        var expected = CreateUnsignedRadialCheck(phase);
        if (steps.Count != expected.Count || !steps.Zip(expected).All(static pair => SameStep(pair.First, pair.Second)))
        {
            throw new InvalidOperationException("The unsigned radial check needs its own complete plan, unchanged.");
        }

        // Read the commands themselves too, so that no change to the plan above can send a signed name.
        var sent = steps.Select(static step => step.Command)
            .Where(static command => command.OperationId == ProbePlan.RadialProjectionOperation)
            .Select(static command => CommandVariant.AxisNameOf(command, RadialProjectionAxisLabel)).ToList();
        if (sent is not [(AxisNameFamily.Unsigned, 2), (AxisNameFamily.Unsigned, 1), (AxisNameFamily.Unsigned, 0)])
        {
            throw new InvalidOperationException("The unsigned radial check sends the unsigned Z, Y and X names once each and no other axis name.");
        }
    }

    // Record equality compares every other member, including any a later change adds.
    private static bool SameStep(ProbeStep step, ProbeStep expected) =>
        step.Prerequisites.SequenceEqual(expected.Prerequisites, StringComparer.Ordinal) &&
        step.OnlyAfterSuccessOf.SequenceEqual(expected.OnlyAfterSuccessOf, StringComparer.Ordinal) &&
        step.OnlyAfterObservation.SequenceEqual(expected.OnlyAfterObservation) &&
        step.Hypotheses.SequenceEqual(expected.Hypotheses) &&
        step with
        {
            Prerequisites = expected.Prerequisites,
            OnlyAfterSuccessOf = expected.OnlyAfterSuccessOf,
            OnlyAfterObservation = expected.OnlyAfterObservation,
            Hypotheses = expected.Hypotheses
        } == expected;
}

internal static partial class ProbeOperations
{
    public static ProbeOperation UnsignedRadialPoint { get; } =
        Op<Api.GetPointCoordinateRequest, Api.GetPointCoordinateResult>(
            PointRead.Descriptor, PointRead.CreateCommand,
            static (invoker, request, options) => Analysis(invoker).GetPointCoordinateAsync(request, options),
            static result => result.Execution,
            observeWorker: static (_, outputs) =>
            {
                if (!Retrieved(outputs, PointRead.OutputContracts) || outputs is not
                    [WorkerRetrievedOutput { Value: WorkerVectorValue vector }, WorkerRetrievedOutput { Value: WorkerDoubleValue x },
                     WorkerRetrievedOutput { Value: WorkerDoubleValue y }, WorkerRetrievedOutput { Value: WorkerDoubleValue z }] ||
                    !SamePoint(vector.X, vector.Y, vector.Z, x.Value, y.Value, z.Value))
                {
                    return AxisEvidence.Inconclusive;
                }

                return Observations.Of(("projection", SessionSixGeometry.PlaceOf(x.Value, y.Value, z.Value, ProbeCatalog.UnsignedRadialPlaces)));
            });

    public static ProbeOperation UnsignedRadialSurface { get; } =
        Op<Api.GetGradientAtProjectedPointOnSurfaceRequest, Api.GetGradientAtProjectedPointOnSurfaceResult>(
            Gradient.Descriptor, Gradient.CreateCommand,
            static (invoker, request, options) => Construction(invoker).GetGradientAtProjectedPointOnSurfaceAsync(request, options),
            static result => result.Execution,
            observeWorker: static (_, outputs) =>
            {
                if (!Retrieved(outputs, Gradient.OutputContracts) || outputs is not
                    [WorkerRetrievedOutput { Value: WorkerVectorValue foot }, WorkerRetrievedOutput { Value: WorkerVectorValue normal }, ..])
                {
                    return AxisEvidence.Inconclusive;
                }

                var (p, c, n) = (ProbeCatalog.UnsignedRadialSource, ProbeCatalog.UnsignedRadialCenter, ProbeCatalog.UnsignedRadialNormal);
                var offset = ((c.X - p.X) * n.X) + ((c.Y - p.Y) * n.Y) + ((c.Z - p.Z) * n.Z);
                var length = Math.Sqrt((normal.X * normal.X) + (normal.Y * normal.Y) + (normal.Z * normal.Z));
                bool Along(double sign) => SamePoint(normal.X / length, normal.Y / length, normal.Z / length, sign * n.X, sign * n.Y, sign * n.Z);
                return Observations.Of(
                    ("foot_matches", Observations.Flag(SamePoint(foot.X, foot.Y, foot.Z,
                        p.X + (offset * n.X), p.Y + (offset * n.Y), p.Z + (offset * n.Z), SessionSixGeometry.ProjectionTolerance))),
                    ("normal_matches", Observations.Flag(double.IsFinite(length) && length > 0 && (Along(1) || Along(-1)))));
            });
}

/// <summary>
/// One probe 61 run's only copy of the collection count. Its records state what the count
/// proves, never the count.
/// </summary>
internal sealed class UnsignedRadialRun
{
    public const string CountBefore = "g61-before";
    public const string CountAfter = "g61-after";
    public const string Addable = "collection_can_be_added";
    public const string Added = "collection_added";
    private int? _before;

    public ProbeOutcome Observe(ProbeStep step, ProbeOutcome outcome)
    {
        outcome = AxisEvidence.Observe(step, outcome);
        if (step.Request is not Api.GetNumberOfCollectionsRequest)
        {
            return outcome;
        }

        if (!AxisEvidence.Succeeded(outcome) ||
            !int.TryParse(outcome.Fact("collection_count"), NumberStyles.None, CultureInfo.InvariantCulture, out var count))
        {
            return outcome with { Observations = AxisEvidence.Inconclusive };
        }

        if (step.Id == CountBefore)
        {
            _before = count;
            return outcome with { Observations = Observations.Of((Addable, Observations.Flag(count < int.MaxValue))) };
        }

        return outcome with { Observations = Observations.Of((Added, Observations.Flag(_before is { } before && count - 1 == before))) };
    }
}
