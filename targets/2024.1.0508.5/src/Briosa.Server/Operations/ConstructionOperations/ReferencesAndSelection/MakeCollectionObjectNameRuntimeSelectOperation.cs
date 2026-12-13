using Briosa.Server.Operations.Values;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.ConstructionOperations;

internal static class MakeCollectionObjectNameRuntimeSelectOperation
{
    public static OperationDescriptor Descriptor { get; } = new(
        "construction_operations.make_collection_object_name_runtime_select", "Make a Collection Object Name - Runtime Select",
        "briosa.ConstructionOperations", "MakeCollectionObjectNameRuntimeSelect", "/briosa.ConstructionOperations/MakeCollectionObjectNameRuntimeSelect",
        "read_only", Api.OperationExecutionScope.GlobalStateRead, Api.ReplaySafety.Unsafe, []);
    public static IReadOnlyList<OperationOutputContract> OutputContracts { get; } =
        [new("resultant_collection_object_name", "Resultant Collection Object Name", WorkerMpValueKind.CollectionObjectName)];

    // The selected object is read with GetObjectNameArg, which answers with the object's own
    // type. In a licensed run on SpatialAnalyzer 2024.1.0508.5, GetCollectionObjectNameArg
    // returned this output without a type, also under the ANY filter. The two getters have not
    // been compared on another release. The requested filter is not a substitute for the type,
    // so this output carries no type to assume.
    public static WorkerMpCommand CreateCommand(Api.MakeCollectionObjectNameRuntimeSelectRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(Descriptor.OperationId, Descriptor.MpStep,
        [
            new("User Prompt", WorkerMpValueKind.Text, new WorkerTextValue(request.UserPrompt), "SetStringArg"),
            new("Object Type", WorkerMpValueKind.ObjectType, ObjectTypeMapper.RequiredChoice(request.ObjectType, "object_type"), "SetObjectTypeArg")
        ], [new("Resultant Collection Object Name", WorkerMpValueKind.CollectionObjectName, "GetObjectNameArg")]);
    }

    public static Api.MakeCollectionObjectNameRuntimeSelectResult CreateResult(SuccessfulOperationExecution completed) =>
        new()
        {
            ResultantCollectionObjectName = CollectionObjectNameMapper.ToProtocol(completed.Execution.OutputValues[0].RequireValue<WorkerCollectionObjectNameValue>()),
            Execution = completed.Details
        };
}
