using Briosa.Server.Operations.Values;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.RobotOperations;

internal static class DeleteRobotMachineOperation
{
    public static OperationDescriptor Descriptor { get; } = new(
        "robot_operations.delete_robot_machine", "Delete Robot/Machine",
        "briosa.RobotOperations", "DeleteRobotMachine", "/briosa.RobotOperations/DeleteRobotMachine",
        "state_mutation", Api.OperationExecutionScope.GlobalStateMutation, Api.ReplaySafety.Unsafe, ["destructive"]);
    public static IReadOnlyList<OperationOutputContract> OutputContracts { get; } = [];

    public static WorkerMpCommand CreateCommand(Api.DeleteRobotMachineRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var machineId = CollectionMachineIdMapper.Required(request.MachineId, "machine_id");
        return new(Descriptor.OperationId, Descriptor.MpStep,
            [new("Machine ID", WorkerMpValueKind.CollectionMachineId,
                machineId,
                "SetColMachineIdArg")], []);
    }

    public static Api.DeleteRobotMachineResult CreateResult(SuccessfulOperationExecution completed) =>
        new() { Execution = completed.Details };
}
