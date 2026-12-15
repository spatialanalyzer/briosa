using Briosa.Server.Operations.Values;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.RobotOperations;

internal static class StartStopRobotCalibrationTrappingOperation
{
    public static OperationDescriptor Descriptor { get; } = new(
        "robot_operations.start_stop_robot_calibration_trapping", "Start/Stop Robot Calibration Trapping",
        "briosa.RobotOperations", "StartStopRobotCalibrationTrapping", "/briosa.RobotOperations/StartStopRobotCalibrationTrapping",
        "state_mutation", Api.OperationExecutionScope.GlobalStateMutation, Api.ReplaySafety.Unsafe, []);
    public static IReadOnlyList<OperationOutputContract> OutputContracts { get; } = [];

    public static WorkerMpCommand CreateCommand(Api.StartStopRobotCalibrationTrappingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var machineId = CollectionMachineIdMapper.Required(request.MachineId, "machine_id");
        var instrumentId = InstrumentIdMapper.Required(request.InstrumentId, "instrument_id");

        return new(Descriptor.OperationId, Descriptor.MpStep,
            [
                new("Machine ID", WorkerMpValueKind.CollectionMachineId,
                    machineId, "SetColMachineIdArg"),
                new("Calibration Name", WorkerMpValueKind.Text, new WorkerTextValue(request.CalibrationName), "SetStringArg"),
                new("Instrument ID", WorkerMpValueKind.CollectionInstrumentId,
                    instrumentId, "SetColInstIdArg"),
                new("Start Trapping (FALSE = Stop)", WorkerMpValueKind.Logical,
                    new WorkerBooleanValue(request.HasStartTrapping && request.StartTrapping), "SetBoolArg")
            ], []);
    }

    public static Api.StartStopRobotCalibrationTrappingResult CreateResult(SuccessfulOperationExecution completed) =>
        new() { Execution = completed.Details };
}