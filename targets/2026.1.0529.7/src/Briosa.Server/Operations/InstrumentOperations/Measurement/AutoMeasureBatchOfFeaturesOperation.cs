using Briosa.Server.Operations.Values;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.InstrumentOperations;

internal static class AutoMeasureBatchOfFeaturesOperation
{
    public static OperationDescriptor Descriptor { get; } = new(
        "instrument_operations.auto_measure_batch_of_features", "Auto-Measure Batch of Features",
        "briosa.InstrumentOperations", "AutoMeasureBatchOfFeatures",
        "/briosa.InstrumentOperations/AutoMeasureBatchOfFeatures",
        "state_mutation", Api.OperationExecutionScope.GlobalStateMutation, Api.ReplaySafety.Unsafe, []);
    public static IReadOnlyList<OperationOutputContract> OutputContracts { get; } = [];

    public static WorkerMpCommand CreateCommand(Api.AutoMeasureBatchOfFeaturesRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(Descriptor.OperationId, Descriptor.MpStep,
        [
            new("Instrument ID", WorkerMpValueKind.CollectionInstrumentId,
                InstrumentIdMapper.Required(request.Instrument, "instrument"), "SetColInstIdArg"),
            new("Feature List", WorkerMpValueKind.CollectionItemNameList,
                CollectionItemNameMapper.RequiredListWithUnspecifiedAsAny(request.Features, "features", itemNameRequired: false),
                "SetCollectionObjectNameRefListArg"),
            new("Wait for Complete", WorkerMpValueKind.Logical,
                new WorkerBooleanValue(request.HasWaitForComplete ? request.WaitForComplete : true), "SetBoolArg")
        ], []);
    }

    public static Api.AutoMeasureBatchOfFeaturesResult CreateResult(SuccessfulOperationExecution completed) =>
        new() { Execution = completed.Details };
}
