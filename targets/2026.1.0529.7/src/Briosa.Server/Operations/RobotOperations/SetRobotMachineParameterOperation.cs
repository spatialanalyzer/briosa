using Briosa.Server.Operations.Values;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.RobotOperations;

internal static class SetRobotMachineParameterOperation
{
    public static OperationDescriptor Descriptor { get; } = new(
        "robot_operations.set_robot_machine_parameter", "Set Robot/Machine Parameter",
        "briosa.RobotOperations", "SetRobotMachineParameter", "/briosa.RobotOperations/SetRobotMachineParameter",
        "state_mutation", Api.OperationExecutionScope.GlobalStateMutation, Api.ReplaySafety.Unsafe, []);
    public static IReadOnlyList<OperationOutputContract> OutputContracts { get; } = [];

    public static WorkerMpCommand CreateCommand(Api.SetRobotMachineParameterRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var machineId = CollectionMachineIdMapper.Required(request.MachineId, "machine_id");

        return new(Descriptor.OperationId, Descriptor.MpStep,
            [
                new("Machine ID", WorkerMpValueKind.CollectionMachineId,
                    machineId,
                    "SetColMachineIdArg"),
                new("Parameter Name", WorkerMpValueKind.Text,
                    new WorkerTextValue(request.ParameterName), "SetStringArg"),
                new("Parameter Value", WorkerMpValueKind.FloatingPoint,
                    RequiredValueMapper.Double(request.HasParameterValue, request.ParameterValue, "parameter_value"),
                    "SetDoubleArg")
            ], []);
    }

    public static Api.SetRobotMachineParameterResult CreateResult(SuccessfulOperationExecution completed) =>
        new() { Execution = completed.Details };
}
