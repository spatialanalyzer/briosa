using Briosa.Server.Operations.Values;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.RobotCalibrationApplianceNodeOperations;

internal static class SetCalibrationApplianceNodeInstrumentOperation
{
    public static OperationDescriptor Descriptor { get; } = CalibrationApplianceNodeOperation.MutatingDescriptor(
        "robot_calibration_appliance_node_operations.set_calibration_appliance_node_instrument",
        "Set Calibration Appliance Node Instrument", "SetCalibrationApplianceNodeInstrument");

    public static WorkerMpCommand CreateCommand(Api.SetCalibrationApplianceNodeInstrumentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var instrument = InstrumentIdMapper.Required(request.Instrument, "instrument");

        return CalibrationApplianceNodeOperation.MutatingCommand(Descriptor,
            CalibrationApplianceNodeOperation.NodeItemArgument(
                request.CalibrationApplianceNodeItem, request.CalibrationApplianceNode),
            new WorkerMpInputArgument("Instrument ID", WorkerMpValueKind.CollectionInstrumentId,
                instrument, "SetColInstIdArg"));
    }

    public static Api.SetCalibrationApplianceNodeInstrumentResult CreateResult(SuccessfulOperationExecution completed) =>
        new() { Execution = CalibrationApplianceNodeOperation.ExecutionDetails(completed) };
}
