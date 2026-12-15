using Briosa.Server.Security;
using Briosa.Worker.Control;
using Grpc.Core;
using Api = global::Briosa;
using Ops = Briosa.Server.Operations;

namespace Briosa.LicensedProbes;

/// <summary>
/// The reviewed public RPCs used by the probe session. Each binds the generated
/// client call to the target's own shipped command builder.
/// </summary>
internal static partial class ProbeOperations
{
    // Fixture and guard operations.
    public static ProbeOperation GetNumberOfCollections { get; } = Op<Api.GetNumberOfCollectionsRequest, Api.GetNumberOfCollectionsResult>(
        Ops.AnalysisOperations.GetNumberOfCollectionsOperation.Descriptor,
        Ops.AnalysisOperations.GetNumberOfCollectionsOperation.CreateCommand,
        static (invoker, request, options) => Analysis(invoker).GetNumberOfCollectionsAsync(request, options),
        static result => result.Execution,
        static (_, result) => Observations.Of(("collection_count", Observations.Count(result.TotalCount))),
        static (_, outputs) => Observations.Of(("collection_count", Observations.Count(outputs[0].RequireValue<WorkerIntegerValue>().Value))));

    public static ProbeOperation ConstructCollection { get; } = Op<Api.ConstructCollectionRequest, Api.ConstructCollectionResult>(
        Ops.ConstructionOperations.ConstructCollectionOperation.Descriptor,
        Ops.ConstructionOperations.ConstructCollectionOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).ConstructCollectionAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation ObjectWildcardSelection { get; } = Op<Api.MakeCollectionObjectNameRefListWildcardSelectionRequest, Api.MakeCollectionObjectNameRefListWildcardSelectionResult>(
        Ops.ConstructionOperations.MakeCollectionObjectNameRefListWildcardSelectionOperation.Descriptor,
        Ops.ConstructionOperations.MakeCollectionObjectNameRefListWildcardSelectionOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).MakeCollectionObjectNameRefListWildcardSelectionAsync(request, options),
        static result => result.Execution,
        static (_, result) => Observations.Of(("match_count", Observations.Count(result.ResultantCollectionObjectNameRefList.Count))),
        static (_, outputs) => Observations.Of(("match_count", Observations.Count(
            outputs[0].RequireValue<WorkerCollectionObjectNameListValue>().Values.Count))));

    public static ProbeOperation ConstructPoint { get; } = Op<Api.ConstructPointInWorkingCoordinatesRequest, Api.ConstructPointInWorkingCoordinatesResult>(
        Ops.ConstructionOperations.ConstructPointInWorkingCoordinatesOperation.Descriptor,
        Ops.ConstructionOperations.ConstructPointInWorkingCoordinatesOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).ConstructPointInWorkingCoordinatesAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation ConstructCloudFromGroup { get; } = Op<Api.ConstructPointCloudsFromExistingPointGroupRequest, Api.ConstructPointCloudsFromExistingPointGroupResult>(
        Ops.ConstructionOperations.ConstructPointCloudsFromExistingPointGroupOperation.Descriptor,
        Ops.ConstructionOperations.ConstructPointCloudsFromExistingPointGroupOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).ConstructPointCloudsFromExistingPointGroupAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation ConstructPlane { get; } = Op<Api.ConstructPlaneRequest, Api.ConstructPlaneResult>(
        Ops.ConstructionOperations.ConstructPlaneOperation.Descriptor,
        Ops.ConstructionOperations.ConstructPlaneOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).ConstructPlaneAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation MakePointsToPointsRelationship { get; } = Op<Api.MakePointsToPointsRelationshipRequest, Api.MakePointsToPointsRelationshipResult>(
        Ops.RelationshipOperations.MakePointsToPointsRelationshipOperation.Descriptor,
        Ops.RelationshipOperations.MakePointsToPointsRelationshipOperation.CreateCommand,
        static (invoker, request, options) => Relationship(invoker).MakePointsToPointsRelationshipAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation ConstructVectorGroupFromRelationship { get; } = Op<Api.ConstructVectorGroupFromRelationshipRequest, Api.ConstructVectorGroupFromRelationshipResult>(
        Ops.ConstructionOperations.ConstructVectorGroupFromRelationshipOperation.Descriptor,
        Ops.ConstructionOperations.ConstructVectorGroupFromRelationshipOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).ConstructVectorGroupFromRelationshipAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation GetCloudPointCount { get; } = Op<Api.GetCloudPointCountRequest, Api.GetCloudPointCountResult>(
        Ops.CloudAndMeshOperations.GetCloudPointCountOperation.Descriptor,
        Ops.CloudAndMeshOperations.GetCloudPointCountOperation.CreateCommand,
        static (invoker, request, options) => CloudAndMesh(invoker).GetCloudPointCountAsync(request, options),
        static result => result.Execution,
        static (_, result) => Observations.Of(("points_count", Observations.Count(result.PointsCount))),
        static (_, outputs) => Observations.Of(("points_count", Observations.Count(outputs[0].RequireValue<WorkerIntegerValue>().Value))));

    // Probe 34 (#402): result sizes. A B-spline through four harness points, points evenly
    // spaced on it, the group's point count, and its point name list. Only the count and the
    // number of returned names are recorded, never a name.
    public static ProbeOperation ConstructBSplineFromPoints { get; } = Op<Api.ConstructBSplineFromPointsRequest, Api.ConstructBSplineFromPointsResult>(
        Ops.ConstructionOperations.ConstructBSplineFromPointsOperation.Descriptor,
        Ops.ConstructionOperations.ConstructBSplineFromPointsOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).ConstructBSplineFromPointsAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation ConstructPointsNSpacedOnCurves { get; } = Op<Api.ConstructPointsNSpacedOnCurvesRequest, Api.ConstructPointsNSpacedOnCurvesResult>(
        Ops.ConstructionOperations.ConstructPointsNSpacedOnCurvesOperation.Descriptor,
        Ops.ConstructionOperations.ConstructPointsNSpacedOnCurvesOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).ConstructPointsNSpacedOnCurvesAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation GetNumberOfPointsInGroup { get; } = Op<Api.GetNumberOfPointsInGroupRequest, Api.GetNumberOfPointsInGroupResult>(
        Ops.AnalysisOperations.GetNumberOfPointsInGroupOperation.Descriptor,
        Ops.AnalysisOperations.GetNumberOfPointsInGroupOperation.CreateCommand,
        static (invoker, request, options) => Analysis(invoker).GetNumberOfPointsInGroupAsync(request, options),
        static result => result.Execution,
        static (_, result) => Observations.Of(("points_count", Observations.Count(result.TotalCount))),
        static (_, outputs) => Observations.Of(("points_count", Observations.Count(outputs[0].RequireValue<WorkerIntegerValue>().Value))));

    public static ProbeOperation MakePointNameRefListFromGroup { get; } = Op<Api.MakePointNameRefListFromGroupRequest, Api.MakePointNameRefListFromGroupResult>(
        Ops.ConstructionOperations.MakePointNameRefListFromGroupOperation.Descriptor,
        Ops.ConstructionOperations.MakePointNameRefListFromGroupOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).MakePointNameRefListFromGroupAsync(request, options),
        static result => result.Execution,
        static (_, result) => Observations.Of(("element_count", Observations.Count(result.ResultantPointNameList.Count))),
        static (_, outputs) => Observations.Of(("element_count", Observations.Count(
            outputs[0].RequireValue<WorkerPointNameListValue>().Values.Count))));

    // Probe 35 (#402, #220): the five callouts whose notes or text now use SetEditTextArg,
    // and the callout count of the destination view before and after them.
    public static ProbeOperation GetNumberOfCalloutsInCalloutView { get; } = Op<Api.GetNumberOfCalloutsInCalloutViewRequest, Api.GetNumberOfCalloutsInCalloutViewResult>(
        Ops.ConstructionOperations.GetNumberOfCalloutsInCalloutViewOperation.Descriptor,
        Ops.ConstructionOperations.GetNumberOfCalloutsInCalloutViewOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).GetNumberOfCalloutsInCalloutViewAsync(request, options),
        static result => result.Execution,
        static (_, result) => Observations.Of(("callouts_count", Observations.Count(result.CalloutsCount))));

    public static ProbeOperation CreateTextCallout { get; } = Op<Api.CreateTextCalloutRequest, Api.CreateTextCalloutResult>(
        Ops.ConstructionOperations.CreateTextCalloutOperation.Descriptor,
        Ops.ConstructionOperations.CreateTextCalloutOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).CreateTextCalloutAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation CreatePointCallout { get; } = Op<Api.CreatePointCalloutRequest, Api.CreatePointCalloutResult>(
        Ops.ConstructionOperations.CreatePointCalloutOperation.Descriptor,
        Ops.ConstructionOperations.CreatePointCalloutOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).CreatePointCalloutAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation CreatePointComparisonCallout { get; } = Op<Api.CreatePointComparisonCalloutRequest, Api.CreatePointComparisonCalloutResult>(
        Ops.ConstructionOperations.CreatePointComparisonCalloutOperation.Descriptor,
        Ops.ConstructionOperations.CreatePointComparisonCalloutOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).CreatePointComparisonCalloutAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation CreateRelationshipCallout { get; } = Op<Api.CreateRelationshipCalloutRequest, Api.CreateRelationshipCalloutResult>(
        Ops.ConstructionOperations.CreateRelationshipCalloutOperation.Descriptor,
        Ops.ConstructionOperations.CreateRelationshipCalloutOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).CreateRelationshipCalloutAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation CreateVectorCallout { get; } = Op<Api.CreateVectorCalloutRequest, Api.CreateVectorCalloutResult>(
        Ops.ConstructionOperations.CreateVectorCalloutOperation.Descriptor,
        Ops.ConstructionOperations.CreateVectorCalloutOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).CreateVectorCalloutAsync(request, options),
        static result => result.Execution);

    // Probe 36 (#402, #220): the TCP uncertainty notes getter, now GetEditTextArg. Only how
    // many lines the notes hold is recorded (output retrieval is in the outcome), never the
    // text or any uncertainty value.
    public static ProbeOperation CalculateTcpFixtureUncertainties { get; } = Op<Api.CalculateTcpFixtureUncertaintiesRequest, Api.CalculateTcpFixtureUncertaintiesResult>(
        Ops.InstrumentOperations.CalculateTcpFixtureUncertaintiesOperation.Descriptor,
        Ops.InstrumentOperations.CalculateTcpFixtureUncertaintiesOperation.CreateCommand,
        static (invoker, request, options) => Instrument(invoker).CalculateTcpFixtureUncertaintiesAsync(request, options),
        static result => result.Execution,
        static (_, result) => Observations.Of(("result_notes_lines", Observations.Count(result.Uncertainties?.ResultNotes.Count ?? 0))));

    // Probe 37 (#402, #220): the corrected robot Machine ID route that the public API admits.
    // The parameter value is never recorded. Start and Stop Robot/Machine Interface use the
    // same corrected setter but are exclusive workflows, which no server setting admits.
    public static ProbeOperation GetRobotMachineParameter { get; } = Op<Api.GetRobotMachineParameterRequest, Api.GetRobotMachineParameterResult>(
        Ops.RobotOperations.GetRobotMachineParameterOperation.Descriptor,
        Ops.RobotOperations.GetRobotMachineParameterOperation.CreateCommand,
        static (invoker, request, options) => Robot(invoker).GetRobotMachineParameterAsync(request, options),
        static result => result.Execution);

    // Probe operations: omit versus blank (#1-6) and case sensitivity (#17).
    public static ProbeOperation LocateInstrumentsUsmn { get; } = Op<Api.LocateInstrumentsUsmnRequest, Api.LocateInstrumentsUsmnResult>(
        Ops.InstrumentOperations.LocateInstrumentsUsmnOperation.Descriptor,
        Ops.InstrumentOperations.LocateInstrumentsUsmnOperation.CreateCommand,
        static (invoker, request, options) => Instrument(invoker).LocateInstrumentsUsmnAsync(request, options),
        static result => result.Execution);

    // Probe 33: USMN whose worker outputs go to one of a comparison's two observers, which
    // keep the control's errors in memory and record only the comparison.
    public static ProbeOperation LocateInstrumentsUsmnObserved(
        Func<IReadOnlyList<WorkerMpOutputValue>, IReadOnlyDictionary<string, string>> observe)
    {
        ArgumentNullException.ThrowIfNull(observe);
        return Op<Api.LocateInstrumentsUsmnRequest, Api.LocateInstrumentsUsmnResult>(
            Ops.InstrumentOperations.LocateInstrumentsUsmnOperation.Descriptor,
            Ops.InstrumentOperations.LocateInstrumentsUsmnOperation.CreateCommand,
            static (invoker, request, options) => Instrument(invoker).LocateInstrumentsUsmnAsync(request, options),
            static result => result.Execution,
            observeWorker: (_, outputs) => observe(outputs));
    }

    public static ProbeOperation FitGeometryToPointGroup { get; } = Op<Api.FitGeometryToPointGroupRequest, Api.FitGeometryToPointGroupResult>(
        Ops.AnalysisOperations.FitGeometryToPointGroupOperation.Descriptor,
        Ops.AnalysisOperations.FitGeometryToPointGroupOperation.CreateCommand,
        static (invoker, request, options) => Analysis(invoker).FitGeometryToPointGroupAsync(request, options),
        static result => result.Execution);

    // Probe 31 (#311, #357): the two fits whose optional seed follows Fit Geometry to Point
    // Group by analogy and was not probed itself.
    public static ProbeOperation FitGeometryToPoints { get; } = Op<Api.FitGeometryToPointsRequest, Api.FitGeometryToPointsResult>(
        Ops.AnalysisOperations.FitGeometryToPointsOperation.Descriptor,
        Ops.AnalysisOperations.FitGeometryToPointsOperation.CreateCommand,
        static (invoker, request, options) => Analysis(invoker).FitGeometryToPointsAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation FitGeometryToPointGroupProjectedToPlane { get; } = Op<Api.FitGeometryToPointGroupProjectedToPlaneRequest, Api.FitGeometryToPointGroupProjectedToPlaneResult>(
        Ops.AnalysisOperations.FitGeometryToPointGroupProjectedToPlaneOperation.Descriptor,
        Ops.AnalysisOperations.FitGeometryToPointGroupProjectedToPlaneOperation.CreateCommand,
        static (invoker, request, options) => Analysis(invoker).FitGeometryToPointGroupProjectedToPlaneAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation CreateChartFromVectorGroup { get; } = Op<Api.CreateChartFromVectorGroupRequest, Api.CreateChartFromVectorGroupResult>(
        Ops.ReportingOperations.CreateChartFromVectorGroupOperation.Descriptor,
        Ops.ReportingOperations.CreateChartFromVectorGroupOperation.CreateCommand,
        static (invoker, request, options) => Reporting(invoker).CreateChartFromVectorGroupAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation SetUserInterfaceProfile { get; } = Op<Api.SetUserInterfaceProfileRequest, Api.SetUserInterfaceProfileResult>(
        Ops.UtilityOperations.SetUserInterfaceProfileOperation.Descriptor,
        Ops.UtilityOperations.SetUserInterfaceProfileOperation.CreateCommand,
        static (invoker, request, options) => Utility(invoker).SetUserInterfaceProfileAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation ConstructPlanesBoundingPointGroup { get; } = Op<Api.ConstructPlanesBoundingPointGroupRequest, Api.ConstructPlanesBoundingPointGroupResult>(
        Ops.ConstructionOperations.ConstructPlanesBoundingPointGroupOperation.Descriptor,
        Ops.ConstructionOperations.ConstructPlanesBoundingPointGroupOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).ConstructPlanesBoundingPointGroupAsync(request, options),
        static result => result.Execution);

    // Getters without licensed evidence (#12-13; #14 was retired with its operation) and the 0.9.1 getter (#23; #22
    // was retired with its operation).
    public static ProbeOperation MakePointNameEnsureUnique { get; } = Op<Api.MakePointNameEnsureUniqueRequest, Api.MakePointNameEnsureUniqueResult>(
        Ops.ConstructionOperations.MakePointNameEnsureUniqueOperation.Descriptor,
        Ops.ConstructionOperations.MakePointNameEnsureUniqueOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).MakePointNameEnsureUniqueAsync(request, options),
        static result => result.Execution,
        static (request, result) => Observations.Of(
            ("name_retrieved", Observations.Flag(result.ResultantPointName is not null)),
            ("differs_from_input", Observations.Flag(result.ResultantPointName is not null &&
                !string.Equals(result.ResultantPointName.TargetName, request.PointName.TargetName, StringComparison.Ordinal)))),
        static (request, outputs) =>
        {
            var value = outputs[0].RequireValue<WorkerPointNameValue>();
            return Observations.Of(
                ("name_retrieved", Observations.Flag(true)),
                ("differs_from_input", Observations.Flag(
                    !string.Equals(value.TargetName, request.PointName.TargetName, StringComparison.Ordinal))));
        });

    public static ProbeOperation MakeCollectionObjectNameEnsureUnique { get; } = Op<Api.MakeCollectionObjectNameEnsureUniqueRequest, Api.MakeCollectionObjectNameEnsureUniqueResult>(
        Ops.ConstructionOperations.MakeCollectionObjectNameEnsureUniqueOperation.Descriptor,
        Ops.ConstructionOperations.MakeCollectionObjectNameEnsureUniqueOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).MakeCollectionObjectNameEnsureUniqueAsync(request, options),
        static result => result.Execution,
        static (request, result) => Observations.Of(
            ("name_retrieved", Observations.Flag(result.CollectionObjectName is not null)),
            ("differs_from_input", Observations.Flag(result.CollectionObjectName is not null &&
                !string.Equals(result.CollectionObjectName.ObjectName, request.CollectionObjectName.ObjectName, StringComparison.Ordinal)))));

    // The reviewed destructive operation: probe 24, the #307 re-probe control R0 (probes 15
    // and 16 were retired with Delete Cloud Points by X Y Z Range). ProbePlan limits it to
    // one harness-created cloud.
    public static ProbeOperation DeleteCloudPointsByRadialDistanceFromPoints { get; } = Op<Api.DeleteCloudPointsByRadialDistanceFromPointsRequest, Api.DeleteCloudPointsByRadialDistanceFromPointsResult>(
        Ops.CloudAndMeshOperations.DeleteCloudPointsByRadialDistanceFromPointsOperation.Descriptor,
        Ops.CloudAndMeshOperations.DeleteCloudPointsByRadialDistanceFromPointsOperation.CreateCommand,
        static (invoker, request, options) => CloudAndMesh(invoker).DeleteCloudPointsByRadialDistanceFromPointsAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation GetVectorGroupProperties { get; } = Op<Api.GetVectorGroupPropertiesRequest, Api.GetVectorGroupPropertiesResult>(
        Ops.VectorOperations.GetVectorGroupPropertiesOperation.Descriptor,
        Ops.VectorOperations.GetVectorGroupPropertiesOperation.CreateCommand,
        static (invoker, request, options) => Vector(invoker).GetVectorGroupPropertiesAsync(request, options),
        static result => result.Execution,
        static (_, result) => Observations.Of(
            ("total_vectors", Observations.Count(result.TotalVectors)),
            ("percent_in_tolerance_fractional", Observations.Flag(IsFractional(result.VectorsInTolerance2))),
            ("percent_out_of_tolerance_fractional", Observations.Flag(IsFractional(result.VectorsOutOfTolerance2)))));

    // Probe 25 (#313): SA Interaction Mode and an operator prompt under it.
    public static ProbeOperation SetInteractionMode { get; } = Op<Api.SetInteractionModeRequest, Api.SetInteractionModeResult>(
        Ops.UtilityOperations.SetInteractionModeOperation.Descriptor,
        Ops.UtilityOperations.SetInteractionModeOperation.CreateCommand,
        static (invoker, request, options) => Utility(invoker).SetInteractionModeAsync(request, options),
        static result => result.Execution);

    // The answer is a value, so only its comparison with the two harness constants is recorded.
    public static ProbeOperation AskForString { get; } = Op<Api.AskForStringRequest, Api.AskForStringResult>(
        Ops.ProcessFlowOperations.AskForStringOperation.Descriptor,
        Ops.ProcessFlowOperations.AskForStringOperation.CreateCommand,
        static (invoker, request, options) => ProcessFlow(invoker).AskForStringAsync(request, options),
        static result => result.Execution,
        static (request, result) => Observations.Of(
            ("answer_is_initial", Observations.Flag(string.Equals(result.Answer, request.InitialAnswer, StringComparison.Ordinal))),
            ("answer_is_operator_entry", Observations.Flag(
                string.Equals(result.Answer, ProbeCatalog.AskOperatorEntry, StringComparison.Ordinal)))));

    // Step-text probes (#19-21).
    public static ProbeOperation ComputeGroupToGroupOrientation { get; } = Op<Api.ComputeGroupToGroupOrientationRxRyRzRequest, Api.ComputeGroupToGroupOrientationRxRyRzResult>(
        Ops.AnalysisOperations.ComputeGroupToGroupOrientationRxRyRzOperation.Descriptor,
        Ops.AnalysisOperations.ComputeGroupToGroupOrientationRxRyRzOperation.CreateCommand,
        static (invoker, request, options) => Analysis(invoker).ComputeGroupToGroupOrientationRxRyRzAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation AngleBetweenTwoPlanesNormals { get; } = Op<Api.AngleBetweenTwoPlanesNormalsRequest, Api.AngleBetweenTwoPlanesNormalsResult>(
        Ops.AnalysisOperations.AngleBetweenTwoPlanesNormalsOperation.Descriptor,
        Ops.AnalysisOperations.AngleBetweenTwoPlanesNormalsOperation.CreateCommand,
        static (invoker, request, options) => Analysis(invoker).AngleBetweenTwoPlanesNormalsAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation ShowHidePoints { get; } = Op<Api.ShowHidePointsRequest, Api.ShowHidePointsResult>(
        Ops.ViewControl.ShowHidePointsOperation.Descriptor,
        Ops.ViewControl.ShowHidePointsOperation.CreateCommand,
        static (invoker, request, options) => View(invoker).ShowHidePointsAsync(request, options),
        static result => result.Execution);

    // Probe 30 (#350, #312): runtime selects, one per sampled getter. The operator selects
    // one fixture; the record keeps only how many items came back and whether they are
    // exactly that fixture, never a name.
    public static ProbeOperation PointNameRefListRuntimeSelect(Func<Api.PointName, bool> isRequested) =>
        Op<Api.MakePointNameRefListRuntimeSelectRequest, Api.MakePointNameRefListRuntimeSelectResult>(
            Ops.ConstructionOperations.MakePointNameRefListRuntimeSelectOperation.Descriptor,
            Ops.ConstructionOperations.MakePointNameRefListRuntimeSelectOperation.CreateCommand,
            static (invoker, request, options) => Construction(invoker).MakePointNameRefListRuntimeSelectAsync(request, options),
            static result => result.Execution,
            (_, result) => Selection(result.ResultantPointNameList, isRequested));

    public static ProbeOperation CollectionObjectNameRefListRuntimeSelect(Func<Api.CollectionObjectName, bool> isRequested) =>
        Op<Api.MakeCollectionObjectNameRefListRuntimeSelectRequest, Api.MakeCollectionObjectNameRefListRuntimeSelectResult>(
            Ops.ConstructionOperations.MakeCollectionObjectNameRefListRuntimeSelectOperation.Descriptor,
            Ops.ConstructionOperations.MakeCollectionObjectNameRefListRuntimeSelectOperation.CreateCommand,
            static (invoker, request, options) => Construction(invoker).MakeCollectionObjectNameRefListRuntimeSelectAsync(request, options),
            static result => result.Execution,
            (_, result) => Selection(result.ResultantCollectionObjectNameRefList, isRequested));

    public static ProbeOperation RelationshipRefListRuntimeSelect(Func<Api.CollectionItemName, bool> isRequested) =>
        Op<Api.MakeRelationshipRefListRuntimeSelectRequest, Api.MakeRelationshipRefListRuntimeSelectResult>(
            Ops.ConstructionOperations.MakeRelationshipRefListRuntimeSelectOperation.Descriptor,
            Ops.ConstructionOperations.MakeRelationshipRefListRuntimeSelectOperation.CreateCommand,
            static (invoker, request, options) => Construction(invoker).MakeRelationshipRefListRuntimeSelectAsync(request, options),
            static result => result.Execution,
            (_, result) => Selection(result.ResultantRelationshipRefList, isRequested));

    public static ProbeOperation CollectionInstrumentRefListRuntimeSelect(Func<Api.CollectionInstrumentId, bool> isRequested) =>
        Op<Api.MakeCollectionInstrumentRefListRuntimeSelectRequest, Api.MakeCollectionInstrumentRefListRuntimeSelectResult>(
            Ops.ConstructionOperations.MakeCollectionInstrumentRefListRuntimeSelectOperation.Descriptor,
            Ops.ConstructionOperations.MakeCollectionInstrumentRefListRuntimeSelectOperation.CreateCommand,
            static (invoker, request, options) => Construction(invoker).MakeCollectionInstrumentRefListRuntimeSelectAsync(request, options),
            static result => result.Execution,
            (_, result) => Selection(result.ResultantCollectionInstrumentRefList, isRequested));

    public static ProbeOperation CollectionInstrumentIdRuntimeSelect(Func<Api.CollectionInstrumentId, bool> isRequested) =>
        Op<Api.MakeCollectionInstrumentIdRuntimeSelectRequest, Api.MakeCollectionInstrumentIdRuntimeSelectResult>(
            Ops.ConstructionOperations.MakeCollectionInstrumentIdRuntimeSelectOperation.Descriptor,
            Ops.ConstructionOperations.MakeCollectionInstrumentIdRuntimeSelectOperation.CreateCommand,
            static (invoker, request, options) => Construction(invoker).MakeCollectionInstrumentIdRuntimeSelectAsync(request, options),
            static result => result.Execution,
            (_, result) => Selection<Api.CollectionInstrumentId>(result.InstrumentId is { } instrument ? [instrument] : [], isRequested));

    public static ProbeOperation PointNameRuntimeSelect(Func<Api.PointName, bool> isRequested) =>
        Op<Api.MakePointNameRuntimeSelectRequest, Api.MakePointNameRuntimeSelectResult>(
            Ops.ConstructionOperations.MakePointNameRuntimeSelectOperation.Descriptor,
            Ops.ConstructionOperations.MakePointNameRuntimeSelectOperation.CreateCommand,
            static (invoker, request, options) => Construction(invoker).MakePointNameRuntimeSelectAsync(request, options),
            static result => result.Execution,
            (_, result) => Selection<Api.PointName>(result.ResultantPointName is { } point ? [point] : [], isRequested));

    public static ProbeOperation CollectionNameRuntimeSelect(Func<Api.CollectionName, bool> isRequested) =>
        Op<Api.MakeCollectionNameRuntimeSelectRequest, Api.MakeCollectionNameRuntimeSelectResult>(
            Ops.ConstructionOperations.MakeCollectionNameRuntimeSelectOperation.Descriptor,
            Ops.ConstructionOperations.MakeCollectionNameRuntimeSelectOperation.CreateCommand,
            static (invoker, request, options) => Construction(invoker).MakeCollectionNameRuntimeSelectAsync(request, options),
            static result => result.Execution,
            (_, result) => Selection<Api.CollectionName>(result.ResultantCollectionName is { } collection ? [collection] : [], isRequested));

    internal static IReadOnlyDictionary<string, string> Selection<T>(IReadOnlyList<T> selected, Func<T, bool> isRequested)
    {
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(isRequested);
        return Observations.Of(
            ("selection_count", Observations.Count(selected.Count)),
            ("selection_is_requested", Observations.Flag(selected.Count == 1 && isRequested(selected[0]))));
    }

    internal static bool IsFractional(double value) =>
        double.IsFinite(value) && Math.Abs(value - Math.Round(value)) > 1e-9;

    private static ProbeOperation<TRequest, TResult> Op<TRequest, TResult>(
        OperationDescriptor descriptor,
        Func<TRequest, WorkerMpCommand> build,
        Func<CallInvoker, TRequest, CallOptions, AsyncUnaryCall<TResult>> call,
        Func<TResult, Api.MpExecutionDetails?> execution,
        Func<TRequest, TResult, IReadOnlyDictionary<string, string>>? observePublic = null,
        Func<TRequest, IReadOnlyList<WorkerMpOutputValue>, IReadOnlyDictionary<string, string>>? observeWorker = null,
        Func<TRequest, IReadOnlyList<WorkerMpOutputValue>, IReadOnlyDictionary<string, string>>? observeUnretrievedWorker = null,
        IReadOnlyList<string>? outputNames = null)
        where TRequest : class, Google.Protobuf.IMessage<TRequest>
        where TResult : class, Google.Protobuf.IMessage<TResult>, new() =>
        new(descriptor.FullyQualifiedMethod, descriptor.RiskFlags.Contains("destructive", StringComparer.Ordinal),
            build, call, execution, observePublic, observeWorker, observeUnretrievedWorker, outputNames);

    private static Api.AnalysisOperations.AnalysisOperationsClient Analysis(CallInvoker invoker) => new(invoker);

    private static Api.CloudAndMeshOperations.CloudAndMeshOperationsClient CloudAndMesh(CallInvoker invoker) => new(invoker);

    private static Api.ConstructionOperations.ConstructionOperationsClient Construction(CallInvoker invoker) => new(invoker);

    private static Api.InstrumentOperations.InstrumentOperationsClient Instrument(CallInvoker invoker) => new(invoker);

    private static Api.ProcessFlowOperations.ProcessFlowOperationsClient ProcessFlow(CallInvoker invoker) => new(invoker);

    private static Api.RelationshipOperations.RelationshipOperationsClient Relationship(CallInvoker invoker) => new(invoker);

    private static Api.RobotOperations.RobotOperationsClient Robot(CallInvoker invoker) => new(invoker);

    private static Api.ReportingOperations.ReportingOperationsClient Reporting(CallInvoker invoker) => new(invoker);

    private static Api.UtilityOperations.UtilityOperationsClient Utility(CallInvoker invoker) => new(invoker);

    private static Api.VectorOperations.VectorOperationsClient Vector(CallInvoker invoker) => new(invoker);

    private static Api.ViewControl.ViewControlClient View(CallInvoker invoker) => new(invoker);
}

/// <summary>
/// Probe 33: compares each variant's USMN errors with the control's. The control's RMS and
/// maximum errors stay in memory for the variants of one plan and are never recorded,
/// printed, or written. Observations say only that they were captured and whether a
/// variant's errors equal them.
/// </summary>
internal sealed class UsmnErrorComparison
{
    // Equal within one part per million of the control's value, with a floor of 1e-9 in
    // the job's units so that a zero error compares with zero.
    public const double RelativeTolerance = 1e-6;
    public const double AbsoluteTolerance = 1e-9;

    private (double Rms, double Maximum)? _control;

    // The control's observer: it keeps the errors and records only that it did.
    public IReadOnlyDictionary<string, string> Capture(IReadOnlyList<WorkerMpOutputValue> outputs)
    {
        _control = Read(outputs);
        return Observations.Of(("errors_captured", Observations.Flag(true)));
    }

    // A variant's observer: true when both errors equal the control's, and no-control when
    // the control's errors were never captured.
    public IReadOnlyDictionary<string, string> Compare(IReadOnlyList<WorkerMpOutputValue> outputs)
    {
        var errors = Read(outputs);
        return Observations.Of(("errors_equal_control", _control is not { } control
            ? "no-control"
            : Observations.Flag(Equal(control.Rms, errors.Rms) && Equal(control.Maximum, errors.Maximum))));
    }

    internal static bool Equal(double control, double value) =>
        double.IsFinite(control) && double.IsFinite(value) &&
        Math.Abs(value - control) <= Math.Max(AbsoluteTolerance, RelativeTolerance * Math.Abs(control));

    // The shipped result mapping's order: RMS Error Value, then Max Error Value.
    private static (double Rms, double Maximum) Read(IReadOnlyList<WorkerMpOutputValue> outputs) =>
        (outputs[0].RequireValue<WorkerDoubleValue>().Value, outputs[1].RequireValue<WorkerDoubleValue>().Value);
}
