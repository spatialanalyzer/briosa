using Grpc.Core;
using Api = global::Briosa;
using Ops = Briosa.Server.Operations;

namespace Briosa.LicensedProbes;

/// <summary>
/// Every public RPC the Silent regression sweep may call, with the outputs each one must deliver. The
/// <c>standard</c> profile admits all of them. None asks an operator to select something, but that does
/// not prove that SpatialAnalyzer opens no dialog: outside Silent, a wildcard selection that matched
/// nothing did.
/// </summary>
internal static class SilentRegressionOperations
{
    public static SilentRegressionOperation<Api.GetNumberOfCollectionsRequest, Api.GetNumberOfCollectionsResult> GetNumberOfCollections { get; } = new(
        Ops.AnalysisOperations.GetNumberOfCollectionsOperation.Descriptor,
        static (invoker, request, options) => Analysis(invoker).GetNumberOfCollectionsAsync(request, options),
        static result => result.Execution, "total_count");

    public static SilentRegressionOperation<Api.GetIthCollectionNameRequest, Api.GetIthCollectionNameResult> GetIthCollectionName { get; } = new(
        Ops.AnalysisOperations.GetIthCollectionNameOperation.Descriptor,
        static (invoker, request, options) => Analysis(invoker).GetIthCollectionNameAsync(request, options),
        static result => result.Execution, "resultant_name");

    public static SilentRegressionOperation<Api.GetActiveCollectionNameRequest, Api.GetActiveCollectionNameResult> GetActiveCollectionName { get; } = new(
        Ops.ConstructionOperations.GetActiveCollectionNameOperation.Descriptor,
        static (invoker, request, options) => Construction(invoker).GetActiveCollectionNameAsync(request, options),
        static result => result.Execution, "currently_active_collection_name");

    public static SilentRegressionOperation<Api.ConstructCollectionRequest, Api.ConstructCollectionResult> ConstructCollection { get; } = new(
        Ops.ConstructionOperations.ConstructCollectionOperation.Descriptor,
        static (invoker, request, options) => Construction(invoker).ConstructCollectionAsync(request, options),
        static result => result.Execution);

    public static SilentRegressionOperation<Api.SetOrConstructDefaultCollectionRequest, Api.SetOrConstructDefaultCollectionResult> SetOrConstructDefaultCollection { get; } = new(
        Ops.ConstructionOperations.SetOrConstructDefaultCollectionOperation.Descriptor,
        static (invoker, request, options) => Construction(invoker).SetOrConstructDefaultCollectionAsync(request, options),
        static result => result.Execution);

    public static SilentRegressionOperation<Api.ConstructPointInWorkingCoordinatesRequest, Api.ConstructPointInWorkingCoordinatesResult> ConstructPoint { get; } = new(
        Ops.ConstructionOperations.ConstructPointInWorkingCoordinatesOperation.Descriptor,
        static (invoker, request, options) => Construction(invoker).ConstructPointInWorkingCoordinatesAsync(request, options),
        static result => result.Execution);

    public static SilentRegressionOperation<Api.GetPointCoordinateRequest, Api.GetPointCoordinateResult> GetPointCoordinate { get; } = new(
        Ops.AnalysisOperations.GetPointCoordinateOperation.Descriptor,
        static (invoker, request, options) => Analysis(invoker).GetPointCoordinateAsync(request, options),
        static result => result.Execution, "vector_representation", "x_value", "y_value", "z_value");

    public static SilentRegressionOperation<Api.GetNumberOfPointsInGroupRequest, Api.GetNumberOfPointsInGroupResult> GetNumberOfPointsInGroup { get; } = new(
        Ops.AnalysisOperations.GetNumberOfPointsInGroupOperation.Descriptor,
        static (invoker, request, options) => Analysis(invoker).GetNumberOfPointsInGroupAsync(request, options),
        static result => result.Execution, "total_count");

    public static SilentRegressionOperation<Api.MakePointNameRefListFromGroupRequest, Api.MakePointNameRefListFromGroupResult> MakePointNameRefListFromGroup { get; } = new(
        Ops.ConstructionOperations.MakePointNameRefListFromGroupOperation.Descriptor,
        static (invoker, request, options) => Construction(invoker).MakePointNameRefListFromGroupAsync(request, options),
        static result => result.Execution, "resultant_point_name_list");

    public static SilentRegressionOperation<Api.MakeCollectionObjectNameRefListWildcardSelectionRequest, Api.MakeCollectionObjectNameRefListWildcardSelectionResult> MakeObjectNameRefListWildcard { get; } = new(
        Ops.ConstructionOperations.MakeCollectionObjectNameRefListWildcardSelectionOperation.Descriptor,
        static (invoker, request, options) => Construction(invoker).MakeCollectionObjectNameRefListWildcardSelectionAsync(request, options),
        static result => result.Execution, "resultant_collection_object_name_ref_list");

    public static SilentRegressionOperation<Api.MakeCollectionItemNameRefListWildcardSelectionRequest, Api.MakeCollectionItemNameRefListWildcardSelectionResult> MakeItemNameRefListWildcard { get; } = new(
        Ops.ConstructionOperations.MakeCollectionItemNameRefListWildcardSelectionOperation.Descriptor,
        static (invoker, request, options) => Construction(invoker).MakeCollectionItemNameRefListWildcardSelectionAsync(request, options),
        static result => result.Execution, "resultant_collection_item_name_ref_list");

    public static SilentRegressionOperation<Api.FitGeometryToPointGroupRequest, Api.FitGeometryToPointGroupResult> FitGeometryToPointGroup { get; } = new(
        Ops.AnalysisOperations.FitGeometryToPointGroupOperation.Descriptor,
        static (invoker, request, options) => Analysis(invoker).FitGeometryToPointGroupAsync(request, options),
        static result => result.Execution);

    public static SilentRegressionOperation<Api.GetPlanePropertiesRequest, Api.GetPlanePropertiesResult> GetPlaneProperties { get; } = new(
        Ops.AnalysisOperations.GetPlanePropertiesOperation.Descriptor,
        static (invoker, request, options) => Analysis(invoker).GetPlanePropertiesAsync(request, options),
        static result => result.Execution, "normal_direction", "point_on_plane", "d_parameter");

    public static SilentRegressionOperation<Api.ConstructFrameRequest, Api.ConstructFrameResult> ConstructFrame { get; } = new(
        Ops.ConstructionOperations.ConstructFrameOperation.Descriptor,
        static (invoker, request, options) => Construction(invoker).ConstructFrameAsync(request, options),
        static result => result.Execution);

    public static SilentRegressionOperation<Api.GetWorkingTransformOfObjectFixedXyzRequest, Api.GetWorkingTransformOfObjectFixedXyzResult> GetWorkingTransform { get; } = new(
        Ops.ConstructionOperations.GetWorkingTransformOfObjectFixedXyzOperation.Descriptor,
        static (invoker, request, options) => Construction(invoker).GetWorkingTransformOfObjectFixedXyzAsync(request, options),
        static result => result.Execution, "transform");

    public static SilentRegressionOperation<Api.DecomposeTransformIntoVectorsOriginAndAxesRequest, Api.DecomposeTransformIntoVectorsOriginAndAxesResult> DecomposeTransform { get; } = new(
        Ops.ConstructionOperations.DecomposeTransformIntoVectorsOriginAndAxesOperation.Descriptor,
        static (invoker, request, options) => Construction(invoker).DecomposeTransformIntoVectorsOriginAndAxesAsync(request, options),
        static result => result.Execution, "origin", "x_axis", "y_axis", "z_axis");

    public static SilentRegressionOperation<Api.SetBooleanVariableRequest, Api.SetBooleanVariableResult> SetBooleanVariable { get; } = new(
        Ops.Variables.SetBooleanVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).SetBooleanVariableAsync(request, options),
        static result => result.Execution);

    public static SilentRegressionOperation<Api.GetBooleanVariableRequest, Api.GetBooleanVariableResult> GetBooleanVariable { get; } = new(
        Ops.Variables.GetBooleanVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).GetBooleanVariableAsync(request, options),
        static result => result.Execution, "value");

    public static SilentRegressionOperation<Api.SetIntegerVariableRequest, Api.SetIntegerVariableResult> SetIntegerVariable { get; } = new(
        Ops.Variables.SetIntegerVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).SetIntegerVariableAsync(request, options),
        static result => result.Execution);

    public static SilentRegressionOperation<Api.GetIntegerVariableRequest, Api.GetIntegerVariableResult> GetIntegerVariable { get; } = new(
        Ops.Variables.GetIntegerVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).GetIntegerVariableAsync(request, options),
        static result => result.Execution, "value");

    public static SilentRegressionOperation<Api.SetDoubleVariableRequest, Api.SetDoubleVariableResult> SetDoubleVariable { get; } = new(
        Ops.Variables.SetDoubleVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).SetDoubleVariableAsync(request, options),
        static result => result.Execution);

    public static SilentRegressionOperation<Api.GetDoubleVariableRequest, Api.GetDoubleVariableResult> GetDoubleVariable { get; } = new(
        Ops.Variables.GetDoubleVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).GetDoubleVariableAsync(request, options),
        static result => result.Execution, "value");

    public static SilentRegressionOperation<Api.SetStringVariableRequest, Api.SetStringVariableResult> SetStringVariable { get; } = new(
        Ops.Variables.SetStringVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).SetStringVariableAsync(request, options),
        static result => result.Execution);

    public static SilentRegressionOperation<Api.GetStringVariableRequest, Api.GetStringVariableResult> GetStringVariable { get; } = new(
        Ops.Variables.GetStringVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).GetStringVariableAsync(request, options),
        static result => result.Execution, "value");

    public static SilentRegressionOperation<Api.SetVectorVariableRequest, Api.SetVectorVariableResult> SetVectorVariable { get; } = new(
        Ops.Variables.SetVectorVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).SetVectorVariableAsync(request, options),
        static result => result.Execution);

    public static SilentRegressionOperation<Api.GetVectorVariableRequest, Api.GetVectorVariableResult> GetVectorVariable { get; } = new(
        Ops.Variables.GetVectorVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).GetVectorVariableAsync(request, options),
        static result => result.Execution, "value");

    public static SilentRegressionOperation<Api.SetStringRefListVariableRequest, Api.SetStringRefListVariableResult> SetStringRefListVariable { get; } = new(
        Ops.Variables.SetStringRefListVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).SetStringRefListVariableAsync(request, options),
        static result => result.Execution);

    public static SilentRegressionOperation<Api.GetStringRefListVariableRequest, Api.GetStringRefListVariableResult> GetStringRefListVariable { get; } = new(
        Ops.Variables.GetStringRefListVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).GetStringRefListVariableAsync(request, options),
        static result => result.Execution, "value");

    public static SilentRegressionOperation<Api.SetNamedDoubleListVariableRequest, Api.SetNamedDoubleListVariableResult> SetNamedDoubleListVariable { get; } = new(
        Ops.Variables.SetNamedDoubleListVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).SetNamedDoubleListVariableAsync(request, options),
        static result => result.Execution);

    public static SilentRegressionOperation<Api.GetNamedDoubleListVariableRequest, Api.GetNamedDoubleListVariableResult> GetNamedDoubleListVariable { get; } = new(
        Ops.Variables.GetNamedDoubleListVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).GetNamedDoubleListVariableAsync(request, options),
        static result => result.Execution, "double_list_variable");

    public static SilentRegressionOperation<Api.GetNamedDoubleListVariableMinMaxRequest, Api.GetNamedDoubleListVariableMinMaxResult> GetNamedDoubleListVariableMinMax { get; } = new(
        Ops.Variables.GetNamedDoubleListVariableMinMaxOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).GetNamedDoubleListVariableMinMaxAsync(request, options),
        static result => result.Execution, "minimum_value", "maximum_value");

    public static SilentRegressionOperation<Api.SetTransformVariableRequest, Api.SetTransformVariableResult> SetTransformVariable { get; } = new(
        Ops.Variables.SetTransformVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).SetTransformVariableAsync(request, options),
        static result => result.Execution);

    public static SilentRegressionOperation<Api.GetTransformVariableRequest, Api.GetTransformVariableResult> GetTransformVariable { get; } = new(
        Ops.Variables.GetTransformVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).GetTransformVariableAsync(request, options),
        static result => result.Execution, "value");

    public static SilentRegressionOperation<Api.SetPointNameVariableRequest, Api.SetPointNameVariableResult> SetPointNameVariable { get; } = new(
        Ops.Variables.SetPointNameVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).SetPointNameVariableAsync(request, options),
        static result => result.Execution);

    public static SilentRegressionOperation<Api.GetPointNameVariableRequest, Api.GetPointNameVariableResult> GetPointNameVariable { get; } = new(
        Ops.Variables.GetPointNameVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).GetPointNameVariableAsync(request, options),
        static result => result.Execution, "value");

    public static SilentRegressionOperation<Api.SetPointNameRefListVariableRequest, Api.SetPointNameRefListVariableResult> SetPointNameRefListVariable { get; } = new(
        Ops.Variables.SetPointNameRefListVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).SetPointNameRefListVariableAsync(request, options),
        static result => result.Execution);

    public static SilentRegressionOperation<Api.GetPointNameRefListVariableRequest, Api.GetPointNameRefListVariableResult> GetPointNameRefListVariable { get; } = new(
        Ops.Variables.GetPointNameRefListVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).GetPointNameRefListVariableAsync(request, options),
        static result => result.Execution, "value");

    public static SilentRegressionOperation<Api.SetCollectionObjectRefListVariableRequest, Api.SetCollectionObjectRefListVariableResult> SetCollectionObjectRefListVariable { get; } = new(
        Ops.Variables.SetCollectionObjectRefListVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).SetCollectionObjectRefListVariableAsync(request, options),
        static result => result.Execution);

    public static SilentRegressionOperation<Api.GetCollectionObjectRefListVariableRequest, Api.GetCollectionObjectRefListVariableResult> GetCollectionObjectRefListVariable { get; } = new(
        Ops.Variables.GetCollectionObjectRefListVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).GetCollectionObjectRefListVariableAsync(request, options),
        static result => result.Execution, "value");

    public static SilentRegressionOperation<Api.SetCollectionObjectNameVariableRequest, Api.SetCollectionObjectNameVariableResult> SetCollectionObjectNameVariable { get; } = new(
        Ops.Variables.SetCollectionObjectNameVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).SetCollectionObjectNameVariableAsync(request, options),
        static result => result.Execution);

    public static SilentRegressionOperation<Api.GetCollectionObjectNameVariableRequest, Api.GetCollectionObjectNameVariableResult> GetCollectionObjectNameVariable { get; } = new(
        Ops.Variables.GetCollectionObjectNameVariableOperation.Descriptor,
        static (invoker, request, options) => Variables(invoker).GetCollectionObjectNameVariableAsync(request, options),
        static result => result.Execution, "value");

    private static Api.AnalysisOperations.AnalysisOperationsClient Analysis(CallInvoker invoker) => new(invoker);

    private static Api.ConstructionOperations.ConstructionOperationsClient Construction(CallInvoker invoker) => new(invoker);

    private static Api.Variables.VariablesClient Variables(CallInvoker invoker) => new(invoker);
}
