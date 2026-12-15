using Google.Protobuf;
using Api = global::Briosa;
using Fixture = Briosa.LicensedProbes.SilentRegressionFixture;
using Kind = Briosa.LicensedProbes.SilentRegressionCategory;
using Rpc = Briosa.LicensedProbes.SilentRegressionOperations;

namespace Briosa.LicensedProbes;

/// <summary>What one sweep remembers between steps. It is kept in memory only.</summary>
internal sealed class SilentRegressionState
{
    public SilentRegressionNames Names { get; } = new();

    public int InitialCount { get; set; }

    public IReadOnlyList<string> InitialCollections { get; set; } = [];

    public string InitialActiveCollection { get; set; } = string.Empty;
}

/// <summary>One step of the plan: one category, one operation and the observation it has to make.</summary>
internal abstract class SilentRegressionCheck(SilentRegressionCategory category, string operationId, string fullyQualifiedMethod)
{
    public SilentRegressionStep At(int position) => new(position, category, operationId, fullyQualifiedMethod);

    public abstract Task RunAsync(SilentRegressionCaller caller, SilentRegressionState state);
}

/// <summary>A step that can call only the operation it declares.</summary>
internal sealed class SilentRegressionCheck<TRequest, TResult>(
    SilentRegressionCategory category,
    SilentRegressionOperation<TRequest, TResult> operation,
    Func<SilentRegressionState, Func<TRequest, Task<TResult>>, Task<bool>> matches)
    : SilentRegressionCheck(category, operation.OperationId, operation.FullyQualifiedMethod)
    where TRequest : class, IMessage<TRequest>
    where TResult : class, IMessage<TResult>
{
    public override async Task RunAsync(SilentRegressionCaller caller, SilentRegressionState state)
    {
        if (!await matches(state, request => caller.CallAsync(operation, request)).ConfigureAwait(false))
        {
            throw new SilentRegressionStopException(SilentRegressionDecision.ObservationContradictory);
        }
    }
}

/// <summary>
/// The fixed order of the sweep. Steps whose result a licensed session has already seen come first.
/// The steps no session has seen come last, so a stop there hides nothing else.
/// </summary>
internal static class SilentRegressionPlan
{
    public static IReadOnlyList<SilentRegressionCheck> Checks { get; } =
    [
        // The collections the job starts with, and the one that is active.
        Read(Kind.InitialCollections, Rpc.GetNumberOfCollections, static _ => new(), static (state, result) =>
        {
            state.InitialCount = result.TotalCount;
            return result.TotalCount is >= 1 and <= Fixture.MaximumInitialCollections;
        }),
        Check(Kind.InitialCollections, Rpc.GetIthCollectionName, static async (state, call) =>
        {
            state.InitialCollections = await ReadNamesAsync(state.InitialCount, call).ConfigureAwait(false);
            return AreNames(state.InitialCollections) &&
                !state.InitialCollections.Intersect(Scratch(state), StringComparer.OrdinalIgnoreCase).Any();
        }),
        Read(Kind.InitialActiveCollection, Rpc.GetActiveCollectionName, static _ => new(), static (state, result) =>
        {
            state.InitialActiveCollection = result.CurrentlyActiveCollectionName;
            return state.InitialCollections.Contains(state.InitialActiveCollection, StringComparer.Ordinal);
        }),

        // Two new collections, neither made active, and nothing else changed.
        Send(Kind.ScratchCollections, Rpc.ConstructCollection, static state => NewCollection(state.Names.ActiveCollection)),
        Send(Kind.ScratchCollections, Rpc.ConstructCollection, static state => NewCollection(state.Names.GeometryCollection)),
        Read(Kind.CollectionDelta, Rpc.GetNumberOfCollections, static _ => new(), HoldsScratchCount),
        Check(Kind.CollectionDelta, Rpc.GetIthCollectionName, static async (state, call) =>
            Fixture.SameSet([.. state.InitialCollections, .. Scratch(state)],
                await ReadNamesAsync(state.InitialCount + 2, call).ConfigureAwait(false))),
        Read(Kind.CollectionDelta, Rpc.GetActiveCollectionName, static _ => new(), static (state, result) =>
            result.CurrentlyActiveCollectionName == state.InitialActiveCollection),

        // Selecting an existing collection makes it active and constructs none.
        Send(Kind.ActiveCollection, Rpc.SetOrConstructDefaultCollection, static state => new()
        {
            CollectionName = new Api.CollectionName { Name = state.Names.ActiveCollection }
        }),
        Read(Kind.ActiveCollection, Rpc.GetActiveCollectionName, static _ => new(), static (state, result) =>
            result.CurrentlyActiveCollectionName == state.Names.ActiveCollection),
        Read(Kind.ActiveCollection, Rpc.GetNumberOfCollections, static _ => new(), HoldsScratchCount),

        // Five points in the collection that is not active.
        Check(Kind.PointConstruction, Rpc.ConstructPoint, static async (state, call) =>
        {
            foreach (var (target, position) in Fixture.Points)
            {
                await call(new()
                {
                    PointName = state.Names.Point(target),
                    WorkingCoordinates = position.ToProtocol()
                }).ConfigureAwait(false);
            }

            return true;
        }),
        Check(Kind.PointCoordinates, Rpc.GetPointCoordinate, static async (state, call) =>
        {
            foreach (var (target, position) in Fixture.Points)
            {
                var result = await call(new() { PointName = state.Names.Point(target) }).ConfigureAwait(false);
                if (!position.Matches(SilentRegressionVector.Read(result.VectorRepresentation), Fixture.RoundTripTolerance) ||
                    !position.Matches(new(result.XValue, result.YValue, result.ZValue), Fixture.RoundTripTolerance))
                {
                    return false;
                }
            }

            return true;
        }),
        Read(Kind.PointNames, Rpc.GetNumberOfPointsInGroup, static state => new() { GroupName = state.Names.PointGroup },
            static (_, result) => result.TotalCount == Fixture.Points.Count),
        Read(Kind.PointNames, Rpc.MakePointNameRefListFromGroup, static state => new() { GroupName = state.Names.PointGroup },
            static (state, result) => Fixture.SameSet(PointNames(state), result.ResultantPointNameList)),
        Read(Kind.ObjectNames, Rpc.MakeObjectNameRefListWildcard, static state => ObjectsOf(state, Api.ObjectType.Any),
            static (state, result) => Fixture.SameSet([state.Names.PointGroup], result.ResultantCollectionObjectNameRefList)),

        // The plane those points define.
        Send(Kind.PlaneFit, Rpc.FitGeometryToPointGroup, static state => new()
        {
            GeometryType = Api.GeometryType.Plane,
            GroupToFit = state.Names.PointGroup,
            ResultingObjectName = state.Names.Plane,
            // True would open the deviation report, which needs an operator.
            ReportDeviations = false,
            IgnoreOutOfTolerancePoints = false
        }),
        Read(Kind.PlaneProperties, Rpc.GetPlaneProperties, static state => new() { PlaneName = state.Names.Plane },
            static (_, result) => IsFixturePlane(result)),
        Read(Kind.ObjectNames, Rpc.MakeObjectNameRefListWildcard, static state => ObjectsOf(state, Api.ObjectType.Plane),
            static (state, result) => Fixture.SameSet([state.Names.Plane], result.ResultantCollectionObjectNameRefList)),

        // A frame with a rotation about no main axis and a translation.
        Send(Kind.FrameConstruction, Rpc.ConstructFrame, static state => new()
        {
            NewFrameName = state.Names.Frame,
            TransformInWorkingCoordinates = new Api.Transform { Values = { Fixture.FrameTransform } }
        }),
        Read(Kind.FrameTransform, Rpc.GetWorkingTransform, static state => new() { ObjectName = state.Names.Frame },
            static (_, result) => Fixture.Near(Fixture.FrameTransform, result.Transform.Values)),
        Read(Kind.ObjectNames, Rpc.MakeObjectNameRefListWildcard, static state => ObjectsOf(state, Api.ObjectType.Frame),
            static (state, result) => Fixture.SameSet([state.Names.Frame], result.ResultantCollectionObjectNameRefList)),

        // Variables. Both Boolean values are written, so a getter stuck at one of them is visible.
        Send(Kind.BooleanVariable, Rpc.SetBooleanVariable, static state => new() { Name = state.Names.Variable("BOOLEAN"), Value = true }),
        Read(Kind.BooleanVariable, Rpc.GetBooleanVariable, static state => new() { Name = state.Names.Variable("BOOLEAN") },
            static (_, result) => result.Value),
        Send(Kind.BooleanVariable, Rpc.SetBooleanVariable, static state => new() { Name = state.Names.Variable("BOOLEAN"), Value = false }),
        Read(Kind.BooleanVariable, Rpc.GetBooleanVariable, static state => new() { Name = state.Names.Variable("BOOLEAN") },
            static (_, result) => !result.Value),
        Send(Kind.IntegerVariable, Rpc.SetIntegerVariable, static state => new() { Name = state.Names.Variable("INTEGER"), Value = Fixture.Integer }),
        Read(Kind.IntegerVariable, Rpc.GetIntegerVariable, static state => new() { Name = state.Names.Variable("INTEGER") },
            static (_, result) => result.Value == Fixture.Integer),
        Send(Kind.DoubleVariable, Rpc.SetDoubleVariable, static state => new() { Name = state.Names.Variable("DOUBLE"), Value = Fixture.Double }),
        Read(Kind.DoubleVariable, Rpc.GetDoubleVariable, static state => new() { Name = state.Names.Variable("DOUBLE") },
            static (_, result) => Fixture.Near(Fixture.Double, result.Value)),
        Send(Kind.TextVariable, Rpc.SetStringVariable, static state => new() { Name = state.Names.Variable("TEXT"), Value = Fixture.Text }),
        Read(Kind.TextVariable, Rpc.GetStringVariable, static state => new() { Name = state.Names.Variable("TEXT") },
            static (_, result) => result.Value == Fixture.Text),
        Send(Kind.VectorVariable, Rpc.SetVectorVariable, static state => new() { Name = state.Names.Variable("VECTOR"), Value = Fixture.Vector.ToProtocol() }),
        Read(Kind.VectorVariable, Rpc.GetVectorVariable, static state => new() { Name = state.Names.Variable("VECTOR") },
            static (_, result) => Fixture.Vector.Matches(SilentRegressionVector.Read(result.Value), Fixture.RoundTripTolerance)),
        Send(Kind.StringListVariable, Rpc.SetStringRefListVariable, static state => new() { Name = state.Names.Variable("TEXTS"), Value = { Fixture.Texts } }),
        Read(Kind.StringListVariable, Rpc.GetStringRefListVariable, static state => new() { Name = state.Names.Variable("TEXTS") },
            static (_, result) => result.Value.SequenceEqual(Fixture.Texts, StringComparer.Ordinal)),
        Send(Kind.DoubleListVariable, Rpc.SetNamedDoubleListVariable, static state => new()
        {
            Name = state.Names.Variable("DOUBLES"),
            DoubleListVariable = { Fixture.Doubles }
        }),
        Read(Kind.DoubleListVariable, Rpc.GetNamedDoubleListVariable, static state => new() { Name = state.Names.Variable("DOUBLES") },
            static (_, result) => Fixture.Near(Fixture.Doubles, result.DoubleListVariable)),
        Read(Kind.DoubleListVariable, Rpc.GetNamedDoubleListVariableMinMax, static state => new() { Name = state.Names.Variable("DOUBLES") },
            static (_, result) => Fixture.Near(Fixture.DoublesMinimum, result.MinimumValue) &&
                Fixture.Near(Fixture.DoublesMaximum, result.MaximumValue)),
        Send(Kind.TransformVariable, Rpc.SetTransformVariable, static state => new()
        {
            Name = state.Names.Variable("TRANSFORM"),
            Value = new Api.Transform { Values = { Fixture.VariableTransform } }
        }),
        Read(Kind.TransformVariable, Rpc.GetTransformVariable, static state => new() { Name = state.Names.Variable("TRANSFORM") },
            static (_, result) => Fixture.Near(Fixture.VariableTransform, result.Value.Values)),

        // A round trip alone cannot show which values SpatialAnalyzer reads as the origin and the axes.
        Read(Kind.TransformDecomposition, Rpc.DecomposeTransform,
            static _ => new() { Transform = new Api.Transform { Values = { Fixture.VariableTransform } } },
            static (_, result) =>
                Fixture.VariableOrigin.Matches(SilentRegressionVector.Read(result.Origin), Fixture.RoundTripTolerance) &&
                Fixture.XAxis.Matches(SilentRegressionVector.Read(result.XAxis), Fixture.RoundTripTolerance) &&
                Fixture.YAxis.Matches(SilentRegressionVector.Read(result.YAxis), Fixture.RoundTripTolerance) &&
                Fixture.ZAxis.Matches(SilentRegressionVector.Read(result.ZAxis), Fixture.RoundTripTolerance)),

        // References to the objects above. The order of a returned reference list is not asserted.
        Send(Kind.PointNameVariable, Rpc.SetPointNameVariable, static state => new()
        {
            Name = state.Names.Variable("POINT"),
            Value = PointNames(state)[2]
        }),
        Read(Kind.PointNameVariable, Rpc.GetPointNameVariable, static state => new() { Name = state.Names.Variable("POINT") },
            static (state, result) => result.Value.Equals(PointNames(state)[2])),
        Send(Kind.PointNameListVariable, Rpc.SetPointNameRefListVariable, static state => new()
        {
            Name = state.Names.Variable("POINTS"),
            Value = { PointNames(state) }
        }),
        Read(Kind.PointNameListVariable, Rpc.GetPointNameRefListVariable, static state => new() { Name = state.Names.Variable("POINTS") },
            static (state, result) => Fixture.SameSet(PointNames(state), result.Value)),
        Send(Kind.ObjectNameListVariable, Rpc.SetCollectionObjectRefListVariable, static state => new()
        {
            Name = state.Names.Variable("OBJECTS"),
            Value = { ObjectNames(state) }
        }),
        Read(Kind.ObjectNameListVariable, Rpc.GetCollectionObjectRefListVariable, static state => new() { Name = state.Names.Variable("OBJECTS") },
            static (state, result) => Fixture.SameSet(ObjectNames(state), result.Value))
    ];

    public static IReadOnlyList<SilentRegressionStep> Steps { get; } =
        [.. Checks.Select(static (check, index) => check.At(index + 1))];

    private static SilentRegressionCheck<TRequest, TResult> Check<TRequest, TResult>(
        SilentRegressionCategory category, SilentRegressionOperation<TRequest, TResult> operation,
        Func<SilentRegressionState, Func<TRequest, Task<TResult>>, Task<bool>> matches)
        where TRequest : class, IMessage<TRequest>
        where TResult : class, IMessage<TResult> => new(category, operation, matches);

    private static SilentRegressionCheck<TRequest, TResult> Read<TRequest, TResult>(
        SilentRegressionCategory category, SilentRegressionOperation<TRequest, TResult> operation,
        Func<SilentRegressionState, TRequest> request, Func<SilentRegressionState, TResult, bool> matches)
        where TRequest : class, IMessage<TRequest>
        where TResult : class, IMessage<TResult> =>
        new(category, operation, async (state, call) => matches(state, await call(request(state)).ConfigureAwait(false)));

    // A call whose result holds only its execution record. A later step observes its effect.
    private static SilentRegressionCheck<TRequest, TResult> Send<TRequest, TResult>(
        SilentRegressionCategory category, SilentRegressionOperation<TRequest, TResult> operation,
        Func<SilentRegressionState, TRequest> request)
        where TRequest : class, IMessage<TRequest>
        where TResult : class, IMessage<TResult> => Read(category, operation, request, static (_, _) => true);

    // The index is zero-based on both releases. The caller bounds the count first.
    private static async Task<IReadOnlyList<string>> ReadNamesAsync(
        int count, Func<Api.GetIthCollectionNameRequest, Task<Api.GetIthCollectionNameResult>> call)
    {
        var names = new List<string>(count);
        for (var index = 0; index < count; index++)
        {
            names.Add((await call(new() { CollectionIndex = index }).ConfigureAwait(false)).ResultantName);
        }

        return names;
    }

    private static bool AreNames(IReadOnlyList<string> names) =>
        !names.Any(string.IsNullOrWhiteSpace) && names.Distinct(StringComparer.Ordinal).Count() == names.Count;

    private static bool HoldsScratchCount(SilentRegressionState state, Api.GetNumberOfCollectionsResult result) =>
        result.TotalCount == state.InitialCount + 2;

    private static string[] Scratch(SilentRegressionState state) =>
        [state.Names.ActiveCollection, state.Names.GeometryCollection];

    private static Api.ConstructCollectionRequest NewCollection(string name) => new()
    {
        CollectionName = new Api.CollectionName { Name = name },
        FolderPath = string.Empty,
        MakeDefaultCollection = false
    };

    private static Api.MakeCollectionObjectNameRefListWildcardSelectionRequest ObjectsOf(
        SilentRegressionState state, Api.ObjectType type) => new()
        {
            CollectionWildcardCriteria = state.Names.GeometryCollection,
            ObjectWildcardCriteria = "*",
            ObjectType = type
        };

    private static Api.PointName[] PointNames(SilentRegressionState state) =>
        [.. Fixture.Points.Select(point => state.Names.Point(point.Target))];

    private static Api.CollectionObjectName[] ObjectNames(SilentRegressionState state) =>
        [state.Names.PointGroup, state.Names.Plane, state.Names.Frame];

    // The sign of the normal is SpatialAnalyzer's choice. No evidence says which sign or unit the D
    // parameter has, so it only has to be a finite number.
    private static bool IsFixturePlane(Api.GetPlanePropertiesResult result)
    {
        if (SilentRegressionVector.Read(result.NormalDirection) is not { } normal ||
            SilentRegressionVector.Read(result.PointOnPlane) is not { } origin ||
            !double.IsFinite(result.DParameter))
        {
            return false;
        }

        var sign = normal.Dot(Fixture.Normal) < 0 ? -1 : 1;
        return Fixture.Normal.Matches(new(sign * normal.X, sign * normal.Y, sign * normal.Z), Fixture.FitTolerance) &&
            Fixture.Points.All(point => Math.Abs(point.Position.Minus(origin).Dot(normal)) <= Fixture.FitTolerance);
    }
}
