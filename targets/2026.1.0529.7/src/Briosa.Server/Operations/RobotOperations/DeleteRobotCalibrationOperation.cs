using Briosa.Server.Operations.Values;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.RobotOperations;

internal static class DeleteRobotCalibrationOperation
{
    public static OperationDescriptor Descriptor { get; } = new(
        "robot_operations.delete_robot_calibration", "Delete Robot Calibration",
        "briosa.RobotOperations", "DeleteRobotCalibration", "/briosa.RobotOperations/DeleteRobotCalibration",
        "state_mutation", Api.OperationExecutionScope.GlobalStateMutation, Api.ReplaySafety.Unsafe, ["destructive"]);
    public static IReadOnlyList<OperationOutputContract> OutputContracts { get; } = [];

    public static WorkerMpCommand CreateCommand(Api.DeleteRobotCalibrationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var machineId = CollectionMachineIdMapper.Required(request.MachineId, "machine_id");

        return new(Descriptor.OperationId, Descriptor.MpStep,
            [
                new("Machine ID", WorkerMpValueKind.CollectionMachineId,
                    machineId,
                    "SetColMachineIdArg"),
                new("Calibration Name", WorkerMpValueKind.Text,
                    RequiredValueMapper.NonEmptyText(request.HasCalibrationName, request.CalibrationName, "calibration_name"),
                    "SetStringArg")
            ], []);
    }

    public static Api.DeleteRobotCalibrationResult CreateResult(SuccessfulOperationExecution completed) =>
        new() { Execution = completed.Details };
}
