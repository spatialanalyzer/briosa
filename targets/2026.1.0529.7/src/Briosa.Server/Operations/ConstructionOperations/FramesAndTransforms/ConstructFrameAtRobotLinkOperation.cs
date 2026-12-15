using Briosa.Server.Operations.Values;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.ConstructionOperations;

internal static class ConstructFrameAtRobotLinkOperation
{
    public static OperationDescriptor Descriptor { get; } = new(
        "construction_operations.construct_frame_at_robot_link", "Construct Frame at Robot Link",
        "briosa.ConstructionOperations", "ConstructFrameAtRobotLink", "/briosa.ConstructionOperations/ConstructFrameAtRobotLink",
        "state_mutation", Api.OperationExecutionScope.GlobalStateMutation, Api.ReplaySafety.Unsafe, []);
    public static IReadOnlyList<OperationOutputContract> OutputContracts { get; } = [];

    public static WorkerMpCommand CreateCommand(Api.ConstructFrameAtRobotLinkRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var machineId = CollectionMachineIdMapper.Required(request.MachineId, "machine_id");
        return new(Descriptor.OperationId, Descriptor.MpStep,
        [
            new("Machine ID", WorkerMpValueKind.CollectionMachineId,
                machineId,
                "SetColMachineIdArg"),
            new("Link Name", WorkerMpValueKind.Text, new WorkerTextValue(request.LinkName), "SetStringArg"),
            new("Resulting Frame", WorkerMpValueKind.CollectionObjectName,
                CollectionObjectNameMapper.Required(request.ResultingFrame, "resulting_frame", WorkerObjectTypeValue.Frame),
                "SetCollectionObjectNameArg2")
        ], []);
    }

    public static Api.ConstructFrameAtRobotLinkResult CreateResult(SuccessfulOperationExecution completed) =>
        new() { Execution = completed.Details };
}
