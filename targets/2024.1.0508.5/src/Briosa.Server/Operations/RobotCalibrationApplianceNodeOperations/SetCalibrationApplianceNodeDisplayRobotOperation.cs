using Briosa.Server.Operations.Values;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.RobotCalibrationApplianceNodeOperations;

internal static class SetCalibrationApplianceNodeDisplayRobotOperation
{
    public static OperationDescriptor Descriptor { get; } = CalibrationApplianceNodeOperation.MutatingDescriptor(
        "robot_calibration_appliance_node_operations.set_calibration_appliance_node_display_robot",
        "Set Calibration Appliance Node Display Robot", "SetCalibrationApplianceNodeDisplayRobot");

    public static WorkerMpCommand CreateCommand(Api.SetCalibrationApplianceNodeDisplayRobotRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var machineId = CollectionMachineIdMapper.Required(request.MachineId, "machine_id");

        return CalibrationApplianceNodeOperation.MutatingCommand(Descriptor,
            CalibrationApplianceNodeOperation.NodeItemArgument(
                request.CalibrationApplianceNodeItem, request.CalibrationApplianceNode),
            new WorkerMpInputArgument("Machine ID", WorkerMpValueKind.CollectionMachineId,
                machineId, "SetColMachineIdArg"));
    }

    public static Api.SetCalibrationApplianceNodeDisplayRobotResult CreateResult(SuccessfulOperationExecution completed) =>
        new() { Execution = CalibrationApplianceNodeOperation.ExecutionDetails(completed) };
}
