using Briosa.Server.Operations.Values;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.RobotOperations;

internal static class SetActiveRobotCalibrationOperation
{
    public static OperationDescriptor Descriptor { get; } = new(
        "robot_operations.set_active_robot_calibration", "Set Active Robot Calibration",
        "briosa.RobotOperations", "SetActiveRobotCalibration", "/briosa.RobotOperations/SetActiveRobotCalibration",
        "state_mutation", Api.OperationExecutionScope.GlobalStateMutation, Api.ReplaySafety.Unsafe, []);
    public static IReadOnlyList<OperationOutputContract> OutputContracts { get; } = [];

    public static WorkerMpCommand CreateCommand(Api.SetActiveRobotCalibrationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var machineId = CollectionMachineIdMapper.Required(request.MachineId, "machine_id");

        return new(Descriptor.OperationId, Descriptor.MpStep,
            [
                new("Machine ID", WorkerMpValueKind.CollectionMachineId,
                    machineId,
                    "SetColMachineIdArg"),
                new("Calibration Name", WorkerMpValueKind.Text,
                    new WorkerTextValue(request.CalibrationName), "SetStringArg")
            ], []);
    }

    public static Api.SetActiveRobotCalibrationResult CreateResult(SuccessfulOperationExecution completed) =>
        new() { Execution = completed.Details };
}
