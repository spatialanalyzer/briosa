using System.Globalization;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Api = global::Briosa;
using CollectionCount = Briosa.Server.Operations.AnalysisOperations.GetNumberOfCollectionsOperation;
using Gradient = Briosa.Server.Operations.ConstructionOperations.GetGradientAtProjectedPointOnSurfaceOperation;
using PointRead = Briosa.Server.Operations.AnalysisOperations.GetPointCoordinateOperation;
using ReadFrame = Briosa.Server.Operations.UtilityOperations.GetWorkingFramePropertiesOperation;
using SetFrame = Briosa.Server.Operations.UtilityOperations.SetWorkingFrameOperation;

namespace Briosa.LicensedProbes;

internal static partial class ProbeOperations
{
    // Both isolated plans require an explicit value, including when the count is zero.
    public static ProbeOperation AxisCollectionCount { get; } =
        Op<Api.GetNumberOfCollectionsRequest, Api.GetNumberOfCollectionsResult>(
            CollectionCount.Descriptor, CollectionCount.CreateCommand,
            static (invoker, request, options) => Analysis(invoker).GetNumberOfCollectionsAsync(request, options),
            static result => result.Execution,
            static (_, result) => result.HasTotalCount && Retrieved(result.Execution, CollectionCount.OutputContracts)
                ? Observations.Of(("collection_count", Observations.Count(result.TotalCount))) : AxisEvidence.Inconclusive,
            static (_, outputs) => Retrieved(outputs, CollectionCount.OutputContracts) &&
                outputs is [WorkerRetrievedOutput { Value: WorkerIntegerValue count }]
                ? Observations.Of(("collection_count", Observations.Count(count.Value))) : AxisEvidence.Inconclusive);

    public static ProbeOperation SetWorkingFrame { get; } =
        Op<Api.SetWorkingFrameRequest, Api.SetWorkingFrameResult>(
            SetFrame.Descriptor, SetFrame.CreateCommand,
            static (invoker, request, options) => Utility(invoker).SetWorkingFrameAsync(request, options),
            static result => result.Execution);

    public static ProbeOperation WorkingFrameRead(Func<Api.CollectionObjectName, bool> verify) =>
        Op<Api.GetWorkingFramePropertiesRequest, Api.GetWorkingFramePropertiesResult>(
            ReadFrame.Descriptor, ReadFrame.CreateCommand,
            static (invoker, request, options) => Utility(invoker).GetWorkingFramePropertiesAsync(request, options),
            static result => result.Execution,
            (_, result) => Observations.Of(("frame_verified", Observations.Flag(
                Retrieved(result.Execution, ReadFrame.OutputContracts) &&
                result.WorkingFrame is { ObjectType: Api.ObjectType.Frame } frame &&
                !string.IsNullOrWhiteSpace(result.FrameName) && !string.IsNullOrWhiteSpace(result.CollectionName) &&
                frame.ObjectName == result.FrameName && frame.CollectionName == result.CollectionName && verify(frame)))));

    public static ProbeOperation FramePoint(double x, double y, double z) =>
        Op<Api.GetPointCoordinateRequest, Api.GetPointCoordinateResult>(
            PointRead.Descriptor, PointRead.CreateCommand,
            static (invoker, request, options) => Analysis(invoker).GetPointCoordinateAsync(request, options),
            static result => result.Execution,
            (_, result) =>
            {
                if (!Retrieved(result.Execution, PointRead.OutputContracts) ||
                    result is not { HasXValue: true, HasYValue: true, HasZValue: true,
                        VectorRepresentation: { HasX: true, HasY: true, HasZ: true } vector } ||
                    !SamePoint(vector.X, vector.Y, vector.Z, result.XValue, result.YValue, result.ZValue))
                {
                    return AxisEvidence.Inconclusive;
                }

                string Matches(double a, double b, double c) =>
                    Observations.Flag(SamePoint(result.XValue, result.YValue, result.ZValue, a, b, c));
                return Observations.Of(("matches_identity", Matches(x, y, z)), ("matches_turned", Matches(-x, -y, z)),
                    ("matches_x", Matches(-x, y, z)), ("matches_y", Matches(x, -y, z)), ("matches_z", Matches(x, y, -z)));
            });

    public static ProbeOperation RadialPoint { get; } =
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

                var place = SessionSixGeometry.PlaceOf(x.Value, y.Value, z.Value, ProbeCatalog.RadialPlaces);
                return place is "ambiguous" or "unreadable" ? AxisEvidence.Inconclusive : Observations.Of(("projection", place));
            });

    public static ProbeOperation SurfaceGradient { get; } =
        Op<Api.GetGradientAtProjectedPointOnSurfaceRequest, Api.GetGradientAtProjectedPointOnSurfaceResult>(
            Gradient.Descriptor, Gradient.CreateCommand,
            static (invoker, request, options) => Construction(invoker).GetGradientAtProjectedPointOnSurfaceAsync(request, options),
            static result => result.Execution,
            observeWorker: static (_, outputs) =>
            {
                if (!Retrieved(outputs, Gradient.OutputContracts) || outputs is not
                    [WorkerRetrievedOutput { Value: WorkerVectorValue foot }, WorkerRetrievedOutput { Value: WorkerVectorValue normal },
                     WorkerRetrievedOutput { Value: WorkerVectorValue }, WorkerRetrievedOutput { Value: WorkerVectorValue }])
                {
                    return AxisEvidence.Inconclusive;
                }

                var p = ProbeCatalog.RadialSource;
                var c = ProbeCatalog.ObliquePlaneCenter;
                var n = ProbeCatalog.ObliquePlaneNormal;
                var offset = ((c.X - p.X) * n.X) + ((c.Y - p.Y) * n.Y) + ((c.Z - p.Z) * n.Z);
                var onSurface = SamePoint(foot.X, foot.Y, foot.Z,
                    p.X + (offset * n.X), p.Y + (offset * n.Y), p.Z + (offset * n.Z), SessionSixGeometry.ProjectionTolerance);
                var length = Math.Sqrt((normal.X * normal.X) + (normal.Y * normal.Y) + (normal.Z * normal.Z));
                var aligned = double.IsFinite(length) && length > 0 &&
                    (SamePoint(normal.X / length, normal.Y / length, normal.Z / length, n.X, n.Y, n.Z) ||
                     SamePoint(normal.X / length, normal.Y / length, normal.Z / length, -n.X, -n.Y, -n.Z));
                return Observations.Of(("foot_matches", Observations.Flag(onSurface)), ("normal_matches", Observations.Flag(aligned)));
            });

    private static bool SamePoint(double x, double y, double z, double a, double b, double c,
        double tolerance = SessionSixGeometry.LengthTolerance) =>
        Math.Abs(x - a) <= tolerance && Math.Abs(y - b) <= tolerance && Math.Abs(z - c) <= tolerance;

    private static bool Retrieved(Api.MpExecutionDetails? execution, IReadOnlyList<OperationOutputContract> expected) =>
        execution is { State: Api.MpExecutionState.Succeeded, MpResultCode: 2 } &&
        execution.OutputRetrievals.Count == expected.Count &&
        expected.All(field => execution.OutputRetrievals.Count(item =>
            item.FieldName == field.FieldName && item.State == Api.OutputRetrievalState.Retrieved && !item.HasDiagnosticCode) == 1);

    private static bool Retrieved(IReadOnlyList<WorkerMpOutputValue> outputs, IReadOnlyList<OperationOutputContract> expected) =>
        outputs.Count == expected.Count && outputs.Zip(expected).All(pair =>
            pair.First.Retrieved && pair.First.Name == pair.Second.ArgumentName && pair.First.Kind == pair.Second.Kind);
}

// The run owns the only copy of the starting name. Neither the plan nor a record retains
// these observers or the bound request. All three steps still use the normal public transport.
internal sealed class StartingFrame
{
    public const string CaptureId = "c58-start";
    public const string RestoreId = "p58-restore";
    public const string VerifyId = "c58-restored";
    private Api.CollectionObjectName? _verified;

    public ProbeStep? ForDispatch(ProbeStep step) => step.Id switch
    {
        CaptureId => step with { Operation = ProbeOperations.WorkingFrameRead(Capture) },
        RestoreId => _verified is null ? null : step with
        {
            Request = new Api.SetWorkingFrameRequest { NewWorkingFrameName = _verified.Clone() }
        },
        VerifyId => step with { Operation = ProbeOperations.WorkingFrameRead(frame => frame.Equals(_verified)) },
        _ => step
    };

    private bool Capture(Api.CollectionObjectName frame)
    {
        // The starting frame cannot be in a collection this run has yet to create.
        if (string.Equals(frame.CollectionName, FixtureNames.Collection, StringComparison.OrdinalIgnoreCase))
            return false;

        _verified = new Api.CollectionObjectName
        {
            CollectionName = frame.CollectionName,
            ObjectName = frame.ObjectName,
            ObjectType = frame.ObjectType
        };
        return true;
    }
}

internal static class AxisEvidence
{
    public static bool CanAddCollection(ProbePhase phase, ProbeOutcome outcome) =>
        outcome.Outputs is [{ Retrieved: true } output] &&
        output.Name == (phase == ProbePhase.PublicApi ? CollectionCount.OutputContracts[0].FieldName : CollectionCount.TotalCountArgumentName) &&
        int.TryParse(outcome.Fact("collection_count"), NumberStyles.None, CultureInfo.InvariantCulture, out var count) &&
        count is >= 0 and < int.MaxValue;

    public static IReadOnlyDictionary<string, string> Inconclusive { get; } =
        Observations.Of((Observations.FixtureComparison, Observations.Inconclusive));

    public static bool Succeeded(ProbeOutcome outcome) =>
        outcome is { Kind: ProbeOutcomeKind.Succeeded, ExecuteStepReturned: true, MpResultRetrieved: true, MpResultCode: 2,
            ExecutionDisposition: null or "Completed", CompletionUnknown: false, ExecutionState: null or "Succeeded" } &&
        outcome.Outputs.All(static output => output.Retrieved);

    public static ProbeOutcome Observe(ProbeStep step, ProbeOutcome outcome)
    {
        var observations = outcome.Observations;
        if (step.Request is Api.ConstructFrameCopyAndMakeLeftHandedRequest or Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest)
        {
            observations = Succeeded(outcome)
                ? Observations.Of(("trial_succeeded", "true"))
                : Observations.Of(("trial_succeeded", "false"), (Observations.FixtureComparison, Observations.Inconclusive));
        }
        else if (step.Kind == ProbeStepKind.Check && (!Succeeded(outcome) || observations.Count == 0 ||
            outcome.Outputs.Count != step.Command.OutputArguments.Count))
        {
            observations = Inconclusive;
        }

        return outcome with { Observations = observations, Size = null };
    }

    public static IReadOnlyDictionary<string, string> ClassifyFrame(
        IReadOnlyDictionary<string, ProbeOutcome> history, IReadOnlyList<string> readings)
    {
        if (readings.Count != 4 || readings.Any(id => !history.TryGetValue(id, out var reading) ||
            !Succeeded(reading) || Observations.IsInconclusive(reading.Observations) || reading.Fact("matches_identity") is null))
        {
            return Observations.Of(("frame_effect", Observations.Inconclusive), (Observations.FixtureComparison, Observations.Inconclusive));
        }

        string[] candidates = ["identity", "turned", "x", "y", "z"];
        var matches = candidates.Where(effect => readings.All(id => history[id].Fact("matches_" + effect) == "true")).ToList();
        return Observations.Of(("frame_effect", matches.Count == 1 ? matches[0] : "other"),
            ("origin_unchanged", history[readings[0]].Fact("matches_identity")!));
    }
}
