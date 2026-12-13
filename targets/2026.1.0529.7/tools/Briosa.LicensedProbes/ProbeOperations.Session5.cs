using Briosa.Worker.Control;
using Api = global::Briosa;
using Ops = Briosa.Server.Operations;

namespace Briosa.LicensedProbes;

/// <summary>
/// The operations of licensed session 5 (#546) that both targets ship. Every observer keeps
/// returned values in memory and records only flags and counts.
/// </summary>
internal static partial class ProbeOperations
{
    // Probe 38: a harness frame, its left-handed copy, and both working transforms.
    public static ProbeOperation ConstructFrameFromTransformInWorld { get; } = Op<Api.ConstructFrameFromTransformInWorldRequest, Api.ConstructFrameFromTransformInWorldResult>(
        Ops.ConstructionOperations.ConstructFrameFromTransformInWorldOperation.Descriptor,
        Ops.ConstructionOperations.ConstructFrameFromTransformInWorldOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).ConstructFrameFromTransformInWorldAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation ConstructFrameCopyAndMakeLeftHanded { get; } = Op<Api.ConstructFrameCopyAndMakeLeftHandedRequest, Api.ConstructFrameCopyAndMakeLeftHandedResult>(
        Ops.ConstructionOperations.ConstructFrameCopyAndMakeLeftHandedOperation.Descriptor,
        Ops.ConstructionOperations.ConstructFrameCopyAndMakeLeftHandedOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).ConstructFrameCopyAndMakeLeftHandedAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation WorkingTransformObserved(Func<IReadOnlyList<double>, IReadOnlyDictionary<string, string>> observe)
    {
        ArgumentNullException.ThrowIfNull(observe);
        return Op<Api.GetWorkingTransformOfObjectFixedXyzRequest, Api.GetWorkingTransformOfObjectFixedXyzResult>(
            Ops.ConstructionOperations.GetWorkingTransformOfObjectFixedXyzOperation.Descriptor,
            Ops.ConstructionOperations.GetWorkingTransformOfObjectFixedXyzOperation.CreateCommand,
            static (invoker, request, options) => Construction(invoker).GetWorkingTransformOfObjectFixedXyzAsync(request, options),
            static result => result.Execution,
            (_, result) => observe(result.Transform?.Values ?? (IReadOnlyList<double>)[]));
    }

    // Probe 38: the projection along a WCF axis, where its new points went, and where one of them is.
    public static ProbeOperation SetOrConstructDefaultCollection { get; } = Op<Api.SetOrConstructDefaultCollectionRequest, Api.SetOrConstructDefaultCollectionResult>(
        Ops.ConstructionOperations.SetOrConstructDefaultCollectionOperation.Descriptor,
        Ops.ConstructionOperations.SetOrConstructDefaultCollectionOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).SetOrConstructDefaultCollectionAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation ConstructPointsAtProjectionOnSurfacesParallelToWcfAxis { get; } = Op<Api.ConstructPointsAtProjectionOnSurfacesParallelToWcfAxisRequest, Api.ConstructPointsAtProjectionOnSurfacesParallelToWcfAxisResult>(
        Ops.ConstructionOperations.ConstructPointsAtProjectionOnSurfacesParallelToWcfAxisOperation.Descriptor,
        Ops.ConstructionOperations.ConstructPointsAtProjectionOnSurfacesParallelToWcfAxisOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).ConstructPointsAtProjectionOnSurfacesParallelToWcfAxisAsync(request, options),
        static result => result.Execution);

    // How many points match, and whether one of them kept the source point's name.
    public static ProbeOperation PointNameWildcardObserved(string sourceTarget)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceTarget);
        return Op<Api.MakePointNameRefListWildcardSelectRequest, Api.MakePointNameRefListWildcardSelectResult>(
            Ops.ConstructionOperations.MakePointNameRefListWildcardSelectOperation.Descriptor,
            Ops.ConstructionOperations.MakePointNameRefListWildcardSelectOperation.CreateCommand,
            static (invoker, request, options) => Construction(invoker).MakePointNameRefListWildcardSelectAsync(request, options),
            static result => result.Execution,
            (_, result) => Observations.Of(
                ("match_count", Observations.Count(result.ResultantPointNameList.Count)),
                ("source_name_kept", Observations.Flag(result.ResultantPointNameList.Any(point =>
                    string.Equals(point.TargetName, sourceTarget, StringComparison.Ordinal))))));
    }

    // Which coordinates of the new point differ from the source point's: x, y, z, none or several.
    public static ProbeOperation PointCoordinateMovedFrom(double x, double y, double z) =>
        Op<Api.GetPointCoordinateRequest, Api.GetPointCoordinateResult>(
            Ops.AnalysisOperations.GetPointCoordinateOperation.Descriptor,
            Ops.AnalysisOperations.GetPointCoordinateOperation.CreateCommand,
            static (invoker, request, options) => Analysis(invoker).GetPointCoordinateAsync(request, options),
            static result => result.Execution,
            (_, result) => Observations.Of(("moved_along", SessionFiveGeometry.MovedAlong(
                [result.XValue - x, result.YValue - y, result.ZValue - z]))));

    // Probes 39 and 40: a dense harness grid, its cloud, and the mesh.
    public static ProbeOperation ConstructPointsLayoutOnGrid { get; } = Op<Api.ConstructPointsLayoutOnGridRequest, Api.ConstructPointsLayoutOnGridResult>(
        Ops.ConstructionOperations.ConstructPointsLayoutOnGridOperation.Descriptor,
        Ops.ConstructionOperations.ConstructPointsLayoutOnGridOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).ConstructPointsLayoutOnGridAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation GenerateGeneralMesh { get; } = Op<Api.GenerateGeneralMeshRequest, Api.GenerateGeneralMeshResult>(
        Ops.CloudAndMeshOperations.GenerateGeneralMeshOperation.Descriptor,
        Ops.CloudAndMeshOperations.GenerateGeneralMeshOperation.CreateCommand,
        static (invoker, request, options) => CloudAndMesh(invoker).GenerateGeneralMeshAsync(request, options),
        static result => result.Execution);

    // Probe 41: both Euler decompositions whose first and second Rz share one getter label.
    public static ProbeOperation DecomposeEulerZxz(IReadOnlyList<double> expectedDegrees) =>
        Op<Api.DecomposeTransformIntoDoublesEulerZxzRequest, Api.DecomposeTransformIntoDoublesEulerZxzResult>(
            Ops.ConstructionOperations.DecomposeTransformIntoDoublesEulerZxzOperation.Descriptor,
            Ops.ConstructionOperations.DecomposeTransformIntoDoublesEulerZxzOperation.CreateCommand,
            static (invoker, request, options) => Construction(invoker).DecomposeTransformIntoDoublesEulerZxzAsync(request, options),
            static result => result.Execution,
            (request, result) => SessionFiveGeometry.EulerObservations(
                'X', expectedDegrees, request.InputTransform?.Values ?? (IReadOnlyList<double>)[],
                [result.X, result.Y, result.Z], [result.FirstRz, result.Rx, result.SecondRz]));

    public static ProbeOperation DecomposeEulerZyz(IReadOnlyList<double> expectedDegrees) =>
        Op<Api.DecomposeTransformIntoDoublesEulerZyzRequest, Api.DecomposeTransformIntoDoublesEulerZyzResult>(
            Ops.ConstructionOperations.DecomposeTransformIntoDoublesEulerZyzOperation.Descriptor,
            Ops.ConstructionOperations.DecomposeTransformIntoDoublesEulerZyzOperation.CreateCommand,
            static (invoker, request, options) => Construction(invoker).DecomposeTransformIntoDoublesEulerZyzAsync(request, options),
            static result => result.Execution,
            (request, result) => SessionFiveGeometry.EulerObservations(
                'Y', expectedDegrees, request.InputTransform?.Values ?? (IReadOnlyList<double>)[],
                [result.X, result.Y, result.Z], [result.FirstRz, result.Ry, result.SecondRz]));

    // Probe 42: the link getter whose Active Joint Component parser accepts upper case only. A
    // value it cannot parse arrives as a result-mapping failure; no value is recorded.
    public static ProbeOperation GetRobotMachineModelLinkParameters { get; } = Op<Api.GetRobotMachineModelLinkParametersRequest, Api.GetRobotMachineModelLinkParametersResult>(
        Ops.RobotOperations.GetRobotMachineModelLinkParametersOperation.Descriptor,
        Ops.RobotOperations.GetRobotMachineModelLinkParametersOperation.CreateCommand,
        static (invoker, request, options) => Robot(invoker).GetRobotMachineModelLinkParametersAsync(request, options),
        static result => result.Execution);

    // Probe 43: which of the two outputs labelled Instrument ID names the fixture's last
    // instrument, and which names the other one. The ids stay in memory. Each collection numbers
    // its own instruments, so unless the run's check confirmed that the active collection is the
    // fixture instruments' collection, the comparison is inconclusive.
    public static ProbeOperation LastInstrumentIndexObserved(Api.CollectionInstrumentId last, Api.CollectionInstrumentId other, ActiveCollectionCheck check)
    {
        ArgumentNullException.ThrowIfNull(last);
        ArgumentNullException.ThrowIfNull(other);
        ArgumentNullException.ThrowIfNull(check);
        return Op<Api.GetLastInstrumentIndexRequest, Api.GetLastInstrumentIndexResult>(
            Ops.InstrumentOperations.GetLastInstrumentIndexOperation.Descriptor,
            Ops.InstrumentOperations.GetLastInstrumentIndexOperation.CreateCommand,
            static (invoker, request, options) => Instrument(invoker).GetLastInstrumentIndexAsync(request, options),
            static result => result.Execution,
            (_, result) =>
            {
                static bool Same(Api.CollectionInstrumentId? value, Api.CollectionInstrumentId expected) =>
                    value is not null && value.InstrumentId == expected.InstrumentId &&
                    string.Equals(value.CollectionName, expected.CollectionName, StringComparison.Ordinal);
                if (!check.Confirmed)
                {
                    return Observations.Of(
                        (Observations.FixtureComparison, Observations.Inconclusive),
                        ("outputs_equal", Observations.Flag(result.Instrument is { } returned && returned.InstrumentId == result.InstrumentIndex)));
                }

                return Observations.Of(
                    ("index_is_last", Observations.Flag(result.InstrumentIndex == last.InstrumentId)),
                    ("index_is_other", Observations.Flag(result.InstrumentIndex == other.InstrumentId)),
                    ("instrument_is_last", Observations.Flag(Same(result.Instrument, last))),
                    ("instrument_is_other", Observations.Flag(Same(result.Instrument, other))),
                    ("outputs_equal", Observations.Flag(result.Instrument is { } instrument && instrument.InstrumentId == result.InstrumentIndex)));
            });
    }

    // Probe 43: the getter reads the active collection, so whether that collection is the fixture
    // instruments' collection is recorded as a flag and kept for the instrument comparison. The
    // names stay in memory.
    public static ProbeOperation ActiveCollectionIs(IReadOnlyCollection<string> fixtureCollections, ActiveCollectionCheck check)
    {
        ArgumentNullException.ThrowIfNull(fixtureCollections);
        ArgumentNullException.ThrowIfNull(check);
        return Op<Api.GetActiveCollectionNameRequest, Api.GetActiveCollectionNameResult>(
            Ops.ConstructionOperations.GetActiveCollectionNameOperation.Descriptor,
            Ops.ConstructionOperations.GetActiveCollectionNameOperation.CreateCommand,
            static (invoker, request, options) => Construction(invoker).GetActiveCollectionNameAsync(request, options),
            static result => result.Execution,
            (_, result) => Observations.Of(("active_collection_matches_fixture", check.Record(
                result.HasCurrentlyActiveCollectionName && fixtureCollections.Count > 0 &&
                fixtureCollections.All(name => string.Equals(name, result.CurrentlyActiveCollectionName, StringComparison.Ordinal))))));
    }

    // Probe 44: the two list highlight operations whose empty list, with the flag false, means "clear all".
    public static ProbeOperation HighlightObjects { get; } = Op<Api.HighlightObjectsRequest, Api.HighlightObjectsResult>(
        Ops.ViewControl.HighlightObjectsOperation.Descriptor,
        Ops.ViewControl.HighlightObjectsOperation.CreateCommand,
        static (invoker, request, options) => View(invoker).HighlightObjectsAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation HighlightRelationships { get; } = Op<Api.HighlightRelationshipsRequest, Api.HighlightRelationshipsResult>(
        Ops.ViewControl.HighlightRelationshipsOperation.Descriptor,
        Ops.ViewControl.HighlightRelationshipsOperation.CreateCommand,
        static (invoker, request, options) => View(invoker).HighlightRelationshipsAsync(request, options),
        static result => result.Execution);

    // Probe 46: three skipped setters against their documented defaults.
    public static ProbeOperation PointGroupsFromVectorGroupsObserved(
        Func<string, IReadOnlyList<Api.CollectionObjectName>, IReadOnlyDictionary<string, string>> observe)
    {
        ArgumentNullException.ThrowIfNull(observe);
        return Op<Api.ConstructPointGroupsFromVectorGroupsRequest, Api.ConstructPointGroupsFromVectorGroupsResult>(
            Ops.ConstructionOperations.ConstructPointGroupsFromVectorGroupsOperation.Descriptor,
            Ops.ConstructionOperations.ConstructPointGroupsFromVectorGroupsOperation.CreateCommand,
            static (invoker, request, options) => Construction(invoker).ConstructPointGroupsFromVectorGroupsAsync(request, options),
            static result => result.Execution,
            (request, result) => observe(request.VectorGroups.Count == 1 ? request.VectorGroups[0].ObjectName : string.Empty, result.PointGroups));
    }

    public static ProbeOperation ConstructLineTwoPoints { get; } = Op<Api.ConstructLineTwoPointsRequest, Api.ConstructLineTwoPointsResult>(
        Ops.ConstructionOperations.ConstructLineTwoPointsOperation.Descriptor,
        Ops.ConstructionOperations.ConstructLineTwoPointsOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).ConstructLineTwoPointsAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation ConstructPointsAtIntersectionOfPrincipalObjectAxesAndSurfaces { get; } = Op<Api.ConstructPointsAtIntersectionOfPrincipalObjectAxesAndSurfacesRequest, Api.ConstructPointsAtIntersectionOfPrincipalObjectAxesAndSurfacesResult>(
        Ops.ConstructionOperations.ConstructPointsAtIntersectionOfPrincipalObjectAxesAndSurfacesOperation.Descriptor,
        Ops.ConstructionOperations.ConstructPointsAtIntersectionOfPrincipalObjectAxesAndSurfacesOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).ConstructPointsAtIntersectionOfPrincipalObjectAxesAndSurfacesAsync(request, options),
        static result => result.Execution);

    // A group's point names, kept in memory for one comparison; only counts and flags are recorded.
    public static ProbeOperation PointNamesInGroupObserved(Func<IReadOnlyList<Api.PointName>, IReadOnlyDictionary<string, string>> observe)
    {
        ArgumentNullException.ThrowIfNull(observe);
        return Op<Api.MakePointNameRefListFromGroupRequest, Api.MakePointNameRefListFromGroupResult>(
            Ops.ConstructionOperations.MakePointNameRefListFromGroupOperation.Descriptor,
            Ops.ConstructionOperations.MakePointNameRefListFromGroupOperation.CreateCommand,
            static (invoker, request, options) => Construction(invoker).MakePointNameRefListFromGroupAsync(request, options),
            static result => result.Execution,
            (_, result) => observe(result.ResultantPointNameList));
    }

    public static ProbeOperation CreatePictureCallout { get; } = Op<Api.CreatePictureCalloutRequest, Api.CreatePictureCalloutResult>(
        Ops.ConstructionOperations.CreatePictureCalloutOperation.Descriptor,
        Ops.ConstructionOperations.CreatePictureCalloutOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).CreatePictureCalloutAsync(request, options),
        static result => result.Execution);

    // Probes 38 and 46: the harness makes their projection surface from a plane, when the
    // manifest's projection_surface has construct true.
    public static ProbeOperation ConstructSurfaceFromPlane { get; } = Op<Api.ConstructSurfaceFromPlaneRequest, Api.ConstructSurfaceFromPlaneResult>(
        Ops.ConstructionOperations.ConstructSurfaceFromPlaneOperation.Descriptor,
        Ops.ConstructionOperations.ConstructSurfaceFromPlaneOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).ConstructSurfaceFromPlaneAsync(request, options),
        static result => result.Execution);

    // Probes 47 and 49: Set Relationship Associated Data and Generate Geometry Relationship
    // Summary act on geometry relationships, so each probe makes a plane fit of G1.
    public static ProbeOperation MakeGeometryFitOnlyRelationship { get; } = Op<Api.MakeGeometryFitOnlyRelationshipRequest, Api.MakeGeometryFitOnlyRelationshipResult>(
        Ops.RelationshipOperations.MakeGeometryFitOnlyRelationshipOperation.Descriptor,
        Ops.RelationshipOperations.MakeGeometryFitOnlyRelationshipOperation.CreateCommand,
        static (invoker, request, options) => Relationship(invoker).MakeGeometryFitOnlyRelationshipAsync(request, options),
        static result => result.Execution);

    // Probe 47 (worker): Set Relationship Associated Data, and the associations read back and
    // compared in memory with the lists the shipped request names.
    public static ProbeOperation SetRelationshipAssociatedData { get; } = Op<Api.SetRelationshipAssociatedDataRequest, Api.SetRelationshipAssociatedDataResult>(
        Ops.RelationshipOperations.SetRelationshipAssociatedDataOperation.Descriptor,
        Ops.RelationshipOperations.SetRelationshipAssociatedDataOperation.CreateCommand,
        static (invoker, request, options) => Relationship(invoker).SetRelationshipAssociatedDataAsync(request, options),
        static result => result.Execution);

    // A case's Set step: its observer runs only when the step succeeded, and marks that.
    public static ProbeOperation SetRelationshipAssociatedDataMarking(VariationApplied applied)
    {
        ArgumentNullException.ThrowIfNull(applied);
        return Op<Api.SetRelationshipAssociatedDataRequest, Api.SetRelationshipAssociatedDataResult>(
            Ops.RelationshipOperations.SetRelationshipAssociatedDataOperation.Descriptor,
            Ops.RelationshipOperations.SetRelationshipAssociatedDataOperation.CreateCommand,
            static (invoker, request, options) => Relationship(invoker).SetRelationshipAssociatedDataAsync(request, options),
            static result => result.Execution,
            observeWorker: (_, _) => applied.Mark());
    }

    public static ProbeOperation RelationshipAssociatedDataComparedWith(Api.SetRelationshipAssociatedDataRequest control, VariationApplied applied)
    {
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(applied);
        return Op<Api.GetRelationshipAssociatedDataRequest, Api.GetRelationshipAssociatedDataResult>(
            Ops.RelationshipOperations.GetRelationshipAssociatedDataOperation.Descriptor,
            Ops.RelationshipOperations.GetRelationshipAssociatedDataOperation.CreateCommand,
            static (invoker, request, options) => Relationship(invoker).GetRelationshipAssociatedDataAsync(request, options),
            static result => result.Execution,
            observeWorker: (_, outputs) => AssociatedDataComparison.Observe(control, outputs, applied.Succeeded),
            observeUnretrievedWorker: (_, outputs) => AssociatedDataComparison.ObserveUnretrieved(control, outputs, applied.Succeeded));
    }

    // Probe 49 (worker): a non-destructive item-list operation whose shipped mapping sends Any.
    public static ProbeOperation GenerateGeometryRelationshipSummary { get; } = Op<Api.GenerateGeometryRelationshipSummaryRequest, Api.GenerateGeometryRelationshipSummaryResult>(
        Ops.RelationshipOperations.GenerateGeometryRelationshipSummaryOperation.Descriptor,
        Ops.RelationshipOperations.GenerateGeometryRelationshipSummaryOperation.CreateCommand,
        static (invoker, request, options) => Relationship(invoker).GenerateGeometryRelationshipSummaryAsync(request, options),
        static result => result.Execution);

    // How many relationships match a pattern (probe 48 on 2026).
    public static ProbeOperation RelationshipWildcardSelection { get; } = Op<Api.MakeRelationshipRefListWildcardSelectionRequest, Api.MakeRelationshipRefListWildcardSelectionResult>(
        Ops.ConstructionOperations.MakeRelationshipRefListWildcardSelectionOperation.Descriptor,
        Ops.ConstructionOperations.MakeRelationshipRefListWildcardSelectionOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).MakeRelationshipRefListWildcardSelectionAsync(request, options),
        static result => result.Execution,
        static (_, result) => Observations.Of(("match_count", Observations.Count(result.ResultantRelationshipRefList.Count))),
        static (_, outputs) => Observations.Of(("match_count", Observations.Count(
            outputs[0].RequireValue<WorkerCollectionItemNameListValue>().Values.Count))));

    // Object names matching a pattern, kept in memory: how many, and whether one is the expected
    // prefix followed by a space, or directly by the rest of the name (probe 45 on 2026).
    public static ProbeOperation ObjectNamesWithPrefixObserved(string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        return Op<Api.MakeCollectionObjectNameRefListWildcardSelectionRequest, Api.MakeCollectionObjectNameRefListWildcardSelectionResult>(
            Ops.ConstructionOperations.MakeCollectionObjectNameRefListWildcardSelectionOperation.Descriptor,
            Ops.ConstructionOperations.MakeCollectionObjectNameRefListWildcardSelectionOperation.CreateCommand,
            static (invoker, request, options) => Construction(invoker).MakeCollectionObjectNameRefListWildcardSelectionAsync(request, options),
            static result => result.Execution,
            (_, result) => SessionFiveGeometry.PrefixObservations(prefix, [.. result.ResultantCollectionObjectNameRefList.Select(static item => item.ObjectName)]));
    }
}

/// <summary>
/// Probe 38: the reference frame's transform, kept in memory, and the copy's reversed axis.
/// Only which axis was reversed, and whether the origin moved, are recorded.
/// </summary>
internal sealed class FrameAxisComparison
{
    private double[]? _reference;

    public IReadOnlyDictionary<string, string> Capture(IReadOnlyList<double> transform)
    {
        ArgumentNullException.ThrowIfNull(transform);
        _reference = SessionFiveGeometry.IsTransform(transform) ? [.. transform] : null;
        return Observations.Of(("transform_captured", Observations.Flag(_reference is not null)));
    }

    public IReadOnlyDictionary<string, string> Classify(IReadOnlyList<double> transform)
    {
        ArgumentNullException.ThrowIfNull(transform);
        if (_reference is null)
        {
            return Observations.Of(("reversed_axis", "no-control"));
        }

        if (!SessionFiveGeometry.IsTransform(transform))
        {
            return Observations.Of(("reversed_axis", "unreadable"));
        }

        return Observations.Of(
            ("reversed_axis", SessionFiveGeometry.ReversedAxis(_reference, transform)),
            ("origin_unchanged", Observations.Flag(SessionFiveGeometry.SameOrigin(_reference, transform))));
    }
}

/// <summary>
/// Probe 46: the result of the step with the setter skipped, kept in memory, and whether the
/// step with the documented default given explicitly produced the same. Only counts and flags
/// are recorded.
/// </summary>
internal sealed class SkippedSetterComparison
{
    private List<string>? _skipped;

    // Construct Point Groups from Vector Groups: each new group's name with the source vector
    // group's name removed from its start, so two different sources compare.
    public IReadOnlyDictionary<string, string> CaptureGroups(string source, IReadOnlyList<Api.CollectionObjectName> groups)
    {
        _skipped = GroupNameRests(source, groups);
        return GroupObservations(groups, _skipped);
    }

    public IReadOnlyDictionary<string, string> CompareGroups(string source, IReadOnlyList<Api.CollectionObjectName> groups)
    {
        var rests = GroupNameRests(source, groups);
        var observations = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["equals_skipped_setter_result"] = _skipped is null ? "no-control" : Observations.Flag(Same(_skipped, rests))
        };
        foreach (var (key, value) in GroupObservations(groups, rests))
        {
            observations[key] = value;
        }

        return observations;
    }

    // Construct Points at Intersection of Principal Object Axes and Surfaces: the point names in
    // the resultant group.
    public IReadOnlyDictionary<string, string> CapturePoints(IReadOnlyList<Api.PointName> points)
    {
        _skipped = PointNames(points);
        return Observations.Of(("element_count", Observations.Count(points.Count)));
    }

    public IReadOnlyDictionary<string, string> ComparePoints(IReadOnlyList<Api.PointName> points) => Observations.Of(
        ("element_count", Observations.Count(points.Count)),
        ("equals_skipped_setter_result", _skipped is null ? "no-control" : Observations.Flag(Same(_skipped, PointNames(points)))));

    private static List<string> PointNames(IReadOnlyList<Api.PointName> points) =>
        [.. points.Select(static point => point.TargetName).Order(StringComparer.Ordinal)];

    // A name that does not start with the source's name is kept whole, marked, so it never
    // compares equal to a name that does.
    private static List<string> GroupNameRests(string source, IReadOnlyList<Api.CollectionObjectName> groups) =>
        [.. groups.Select(group => source.Length > 0 && group.ObjectName.StartsWith(source, StringComparison.Ordinal)
                ? "rest:" + group.ObjectName[source.Length..]
                : "whole:" + group.ObjectName)
            .Order(StringComparer.Ordinal)];

    private static IReadOnlyDictionary<string, string> GroupObservations(IReadOnlyList<Api.CollectionObjectName> groups, List<string> rests) =>
        Observations.Of(
            ("group_count", Observations.Count(groups.Count)),
            ("names_start_with_source", Observations.Flag(rests.Count > 0 && rests.All(static rest => rest.StartsWith("rest:", StringComparison.Ordinal)))));

    private static bool Same(List<string> left, List<string> right) =>
        left.Count == right.Count && left.SequenceEqual(right, StringComparer.Ordinal);
}

/// <summary>
/// Probe 43: whether the run's check confirmed that the active collection is the fixture
/// instruments' collection. The check's observer runs only on a successful reply, so a check
/// that failed or did not run leaves it unconfirmed.
/// </summary>
internal sealed class ActiveCollectionCheck
{
    public bool Confirmed { get; private set; }

    public string Record(bool matches)
    {
        Confirmed = matches;
        return Observations.Flag(matches);
    }
}

/// <summary>
/// Probe 47: whether one case's Set step succeeded. The step's observer runs only on
/// success, so a read-back after a Set step that did not succeed records that it did not.
/// </summary>
internal sealed class VariationApplied
{
    public bool Succeeded { get; private set; }

    public IReadOnlyDictionary<string, string> Mark()
    {
        Succeeded = true;
        return ProbeOutcome.EmptyObservations;
    }
}

/// <summary>
/// Probe 47: the four association lists read back, each compared in memory with the list the
/// shipped request names (the keys keep the name <c>_match_control</c>), and whether the
/// case's Set step succeeded. Only counts and flags are recorded.
/// </summary>
internal static class AssociatedDataComparison
{
    public static IReadOnlyDictionary<string, string> Observe(
        Api.SetRelationshipAssociatedDataRequest control, IReadOnlyList<WorkerMpOutputValue> outputs, bool variationSucceeded)
    {
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(outputs);

        // The shipped result mapping's order: type, individual points, point groups, clouds, objects.
        var points = outputs[1].RequireValue<WorkerPointNameListValue>().Values
            .Select(static point => $"{point.CollectionName}::{point.GroupName}::{point.TargetName}").ToList();
        var groups = Names(outputs[2]);
        var clouds = Names(outputs[3]);
        var objects = Names(outputs[4]);
        return Observations.Of(
            ("individual_points_count", Observations.Count(points.Count)),
            ("individual_points_match_control", Observations.Flag(Same(points,
                control.IndividualPoints?.Values.Select(static point => $"{point.CollectionName}::{point.GroupName}::{point.TargetName}") ?? []))),
            ("point_groups_count", Observations.Count(groups.Count)),
            ("point_groups_match_control", Observations.Flag(Same(groups, Expected(control.PointGroups)))),
            ("point_clouds_count", Observations.Count(clouds.Count)),
            ("point_clouds_match_control", Observations.Flag(Same(clouds, Expected(control.PointClouds)))),
            ("objects_count", Observations.Count(objects.Count)),
            ("objects_match_control", Observations.Flag(Same(objects, Expected(control.Objects)))),
            ("variation_succeeded", Observations.Flag(variationSucceeded)));
    }

    /// <summary>
    /// The same read-back when the MP succeeded but at least one getter delivered no usable
    /// value. A list that was retrieved keeps its count and its comparison. Every other output
    /// records only why it is unavailable, as one word from a closed list, so a getter that
    /// returned false can be told from one whose value the worker could not decode.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ObserveUnretrieved(
        Api.SetRelationshipAssociatedDataRequest control, IReadOnlyList<WorkerMpOutputValue> outputs, bool variationSucceeded)
    {
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(outputs);
        if (outputs.Count != 5)
        {
            throw new ArgumentException("The read-back does not have the shipped five outputs.", nameof(outputs));
        }

        var entries = new List<(string Key, string Value)> { ("variation_succeeded", Observations.Flag(variationSucceeded)) };
        if (!outputs[0].Retrieved)
        {
            entries.Add(("relationship_type_unavailable_reason", UnavailableReason(outputs[0])));
        }

        void Add(string key, WorkerMpOutputValue output, Func<WorkerMpOutputValue, List<string>> read, IEnumerable<string> sent)
        {
            if (!output.Retrieved)
            {
                entries.Add(($"{key}_unavailable_reason", UnavailableReason(output)));
                return;
            }

            var returned = read(output);
            entries.Add(($"{key}_count", Observations.Count(returned.Count)));
            entries.Add(($"{key}_match_control", Observations.Flag(Same(returned, sent))));
        }

        Add("individual_points", outputs[1],
            static output => [.. output.RequireValue<WorkerPointNameListValue>().Values
                .Select(static point => $"{point.CollectionName}::{point.GroupName}::{point.TargetName}")],
            control.IndividualPoints?.Values.Select(static point => $"{point.CollectionName}::{point.GroupName}::{point.TargetName}") ?? []);
        Add("point_groups", outputs[2], Names, Expected(control.PointGroups));
        Add("point_clouds", outputs[3], Names, Expected(control.PointClouds));
        Add("objects", outputs[4], Names, Expected(control.Objects));
        return Observations.Of([.. entries]);
    }

    // Why an output is unavailable, from the worker's private result. The words are fixed here;
    // no text from the worker or from SpatialAnalyzer reaches a record.
    internal static string UnavailableReason(WorkerMpOutputValue output) =>
        (output as WorkerUnavailableOutput)?.Reason switch
        {
            WorkerUnavailableOutputReason.GetterRefused => "getter-refused",
            WorkerUnavailableOutputReason.ValueMalformed => "value-malformed",
            WorkerUnavailableOutputReason.SdkCallFaulted => "sdk-call-faulted",
            WorkerUnavailableOutputReason.EncodingRejected => "encoding-rejected",
            _ => "unspecified"
        };

    // Compared by collection and name; the returned object type is not compared.
    private static List<string> Names(WorkerMpOutputValue output) =>
        [.. output.RequireValue<WorkerCollectionObjectNameListValue>().Values.Select(static item => $"{item.CollectionName}::{item.ObjectName}")];

    private static IEnumerable<string> Expected(Api.CollectionObjectNameList? list) =>
        list?.Values.Select(static item => $"{item.CollectionName}::{item.ObjectName}") ?? [];

    private static bool Same(List<string> returned, IEnumerable<string> sent)
    {
        var expected = sent.ToList();
        return returned.Count == expected.Count &&
            returned.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }
}

/// <summary>Pure computations behind the session 5 flags. Inputs stay in memory.</summary>
internal static class SessionFiveGeometry
{
    // Coordinates, matrix entries and angles are equal within these tolerances.
    public const double LengthTolerance = 1e-6;
    public const double MatrixTolerance = 1e-6;
    public const double AngleToleranceDegrees = 1e-4;

    private static readonly string[] AxisNames = ["x", "y", "z"];

    // Translation entries under both readings of the 16 values (rows or columns).
    private static readonly int[] TranslationIndices = [3, 7, 11, 12, 13, 14];

    public static bool IsTransform(IReadOnlyList<double> values) => values.Count == 16 && values.All(double.IsFinite);

    /// <summary>x, y, z, none, or several: which components of a difference are not zero.</summary>
    public static string MovedAlong(IReadOnlyList<double> delta)
    {
        if (delta.Count != 3 || !delta.All(double.IsFinite))
        {
            return "unreadable";
        }

        var moved = Enumerable.Range(0, 3).Where(axis => Math.Abs(delta[axis]) > LengthTolerance).ToList();
        return moved.Count switch
        {
            0 => "none",
            1 => AxisNames[moved[0]],
            _ => "several"
        };
    }

    /// <summary>
    /// Which axis the copy reverses relative to the reference: x, y, z, none, other, or
    /// ambiguous. Both readings of the 16 values (rows or columns) are tried; when both name
    /// a reversed axis and the axes differ, the answer is ambiguous.
    /// </summary>
    public static string ReversedAxis(IReadOnlyList<double> reference, IReadOnlyList<double> copy)
    {
        var r = Rotation(reference);
        var c = Rotation(copy);
        var local = Multiply(Transpose(r), c);
        var localAxis = ReversalAxis(local);
        var otherAxis = ReversalAxis(Multiply(c, Transpose(r)));
        if (localAxis is not null && otherAxis is not null && localAxis != otherAxis)
        {
            return "ambiguous";
        }

        return localAxis ?? otherAxis ?? (Near(local, Diagonal(-1)) ? "none" : "other");
    }

    private static string? ReversalAxis(double[][] matrix)
    {
        for (var axis = 0; axis < 3; axis++)
        {
            if (Near(matrix, Diagonal(axis)))
            {
                return AxisNames[axis];
            }
        }

        return null;
    }

    public static bool SameOrigin(IReadOnlyList<double> reference, IReadOnlyList<double> copy) =>
        TranslationIndices.All(index => Math.Abs(reference[index] - copy[index]) <= LengthTolerance);

    /// <summary>
    /// A transform with zero translation and the rotation Rz(first) R(middle) Rz(second), where
    /// R turns about <paramref name="middleAxis"/> ('X' or 'Y'), as 16 values row by row.
    /// </summary>
    public static IReadOnlyList<double> EulerTransform(char middleAxis, IReadOnlyList<double> degrees)
    {
        var rotation = EulerRotation(middleAxis, degrees[0], degrees[1], degrees[2]);
        return
        [
            rotation[0][0], rotation[0][1], rotation[0][2], 0,
            rotation[1][0], rotation[1][1], rotation[1][2], 0,
            rotation[2][0], rotation[2][1], rotation[2][2], 0,
            0, 0, 0, 1
        ];
    }

    /// <summary>
    /// Probe 41's flags for one decomposition: whether each returned angle is the angle sent
    /// (in degrees), whether the first and second Rz outputs are equal, whether the returned
    /// angles rebuild the input rotation (as sent, or its transpose; in degrees or radians), and
    /// whether the translation is zero.
    /// </summary>
    public static IReadOnlyDictionary<string, string> EulerObservations(
        char middleAxis, IReadOnlyList<double> expectedDegrees, IReadOnlyList<double> input,
        IReadOnlyList<double> translation, IReadOnlyList<double> angles)
    {
        if (!angles.All(double.IsFinite) || !translation.All(double.IsFinite) || !IsTransform(input))
        {
            return Observations.Of(("angles_readable", Observations.Flag(false)));
        }

        var sent = Rotation(input);
        return Observations.Of(
            ("angles_readable", Observations.Flag(true)),
            ("first_rz_matches", Observations.Flag(SameAngle(angles[0], expectedDegrees[0]))),
            ("middle_matches", Observations.Flag(SameAngle(angles[1], expectedDegrees[1]))),
            ("second_rz_matches", Observations.Flag(SameAngle(angles[2], expectedDegrees[2]))),
            ("rz_outputs_equal", Observations.Flag(Math.Abs(angles[0] - angles[2]) <= AngleToleranceDegrees)),
            ("reconstructs_input", Reconstructs(middleAxis, sent, angles)),
            ("translation_zero", Observations.Flag(translation.All(static value => Math.Abs(value) <= LengthTolerance))));
    }

    /// <summary>
    /// Probe 45's flags: how many names match, and whether one is the prefix followed by a space
    /// and the rest, or the prefix followed directly by the rest.
    /// </summary>
    public static IReadOnlyDictionary<string, string> PrefixObservations(string prefix, IReadOnlyList<string> names) =>
        Observations.Of(
            ("match_count", Observations.Count(names.Count)),
            ("prefix_then_space", Observations.Flag(names.Any(name =>
                name.Length > prefix.Length + 1 && name.StartsWith(prefix + " ", StringComparison.Ordinal) && name[prefix.Length + 1] != ' '))),
            ("prefix_then_name", Observations.Flag(names.Any(name =>
                name.Length > prefix.Length && name.StartsWith(prefix, StringComparison.Ordinal) && name[prefix.Length] != ' '))));

    private static readonly (double Scale, string Suffix)[] AngleUnits = [(1.0, string.Empty), (180 / Math.PI, "-radians")];

    private static string Reconstructs(char middleAxis, double[][] sent, IReadOnlyList<double> angles)
    {
        foreach (var (scale, suffix) in AngleUnits)
        {
            var rebuilt = EulerRotation(middleAxis, angles[0] * scale, angles[1] * scale, angles[2] * scale);
            if (Near(rebuilt, sent))
            {
                return "as-sent" + suffix;
            }

            if (Near(rebuilt, Transpose(sent)))
            {
                return "transposed" + suffix;
            }
        }

        return "no";
    }

    private static bool SameAngle(double value, double expected)
    {
        var difference = Math.IEEERemainder(value - expected, 360);
        return Math.Abs(difference) <= AngleToleranceDegrees;
    }

    // 3 by 3 matrices are jagged arrays of three rows.
    private static double[][] EulerRotation(char middleAxis, double first, double middle, double second) =>
        Multiply(Multiply(AboutZ(first), middleAxis == 'X' ? AboutX(middle) : AboutY(middle)), AboutZ(second));

    private static double[][] AboutX(double degrees)
    {
        var (s, c) = Math.SinCos(degrees * Math.PI / 180);
        return [[1, 0, 0], [0, c, -s], [0, s, c]];
    }

    private static double[][] AboutY(double degrees)
    {
        var (s, c) = Math.SinCos(degrees * Math.PI / 180);
        return [[c, 0, s], [0, 1, 0], [-s, 0, c]];
    }

    private static double[][] AboutZ(double degrees)
    {
        var (s, c) = Math.SinCos(degrees * Math.PI / 180);
        return [[c, -s, 0], [s, c, 0], [0, 0, 1]];
    }

    private static double[][] Zero() => [new double[3], new double[3], new double[3]];

    // The upper-left 3 by 3 block of 16 values read row by row.
    private static double[][] Rotation(IReadOnlyList<double> values)
    {
        var rotation = Zero();
        for (var row = 0; row < 3; row++)
        {
            for (var column = 0; column < 3; column++)
            {
                rotation[row][column] = values[(row * 4) + column];
            }
        }

        return rotation;
    }

    // The identity with -1 at one axis; -1 gives the identity itself.
    private static double[][] Diagonal(int reversedAxis)
    {
        var diagonal = Zero();
        for (var axis = 0; axis < 3; axis++)
        {
            diagonal[axis][axis] = axis == reversedAxis ? -1 : 1;
        }

        return diagonal;
    }

    private static double[][] Transpose(double[][] matrix)
    {
        var result = Zero();
        for (var row = 0; row < 3; row++)
        {
            for (var column = 0; column < 3; column++)
            {
                result[row][column] = matrix[column][row];
            }
        }

        return result;
    }

    private static double[][] Multiply(double[][] left, double[][] right)
    {
        var result = Zero();
        for (var row = 0; row < 3; row++)
        {
            for (var column = 0; column < 3; column++)
            {
                for (var inner = 0; inner < 3; inner++)
                {
                    result[row][column] += left[row][inner] * right[inner][column];
                }
            }
        }

        return result;
    }

    private static bool Near(double[][] left, double[][] right)
    {
        for (var row = 0; row < 3; row++)
        {
            for (var column = 0; column < 3; column++)
            {
                if (!(Math.Abs(left[row][column] - right[row][column]) <= MatrixTolerance))
                {
                    return false;
                }
            }
        }

        return true;
    }
}
