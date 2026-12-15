using Briosa.Server.Operations.Values;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.RobotOperations;

internal static class StartRobotMachineInterfaceOperation
{
    public static OperationDescriptor Descriptor { get; } = new(
        "robot_operations.start_robot_machine_interface", "Start Robot/Machine Interface",
        "briosa.RobotOperations", "StartRobotMachineInterface", "/briosa.RobotOperations/StartRobotMachineInterface",
        "state_mutation", Api.OperationExecutionScope.GlobalStateMutation, Api.ReplaySafety.Unsafe, []);
    public static IReadOnlyList<OperationOutputContract> OutputContracts { get; } = [];

    public static WorkerMpCommand CreateCommand(Api.StartRobotMachineInterfaceRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var machineId = InstrumentIdMapper.Required(request.MachineId, "machine_id");

        return new(Descriptor.OperationId, Descriptor.MpStep,
            [
                new("Machine ID", WorkerMpValueKind.CollectionInstrumentId,
                    machineId,
                    "SetColInstIdArg"),
                new("Interface Type", WorkerMpValueKind.WholeNumber,
                    new WorkerIntegerValue(request.InterfaceType), "SetIntegerArg"),
                new("Run in Simulation", WorkerMpValueKind.Logical,
                    new WorkerBooleanValue(request.RunInSimulation), "SetBoolArg")
            ], []);
    }

    public static Api.StartRobotMachineInterfaceResult CreateResult(SuccessfulOperationExecution completed) =>
        new() { Execution = completed.Details };
}
