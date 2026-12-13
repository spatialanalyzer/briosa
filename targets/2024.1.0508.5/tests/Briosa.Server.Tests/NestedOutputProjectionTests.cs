using Briosa.Server.Operations.InstrumentOperations;
using Briosa.Server.Operations.RelationshipOperations;
using Briosa.Server.Operations.RobotOperations;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Google.Protobuf;

namespace Briosa.Server.Tests;

public sealed class NestedOutputProjectionTests
{
    [Fact]
    public void EachRetrievalIdentifiesTheFieldThatReceivesItsValue()
    {
        Check(GetInstrumentTargetStatusOperation.OutputContracts, GetInstrumentTargetStatusOperation.CreateResult);
        Check(GetWrtlChannelAndStatusOperation.OutputContracts, GetWrtlChannelAndStatusOperation.CreateResult);
        Check(LrGetMostRecentSnrInfoOperation.OutputContracts, LrGetMostRecentSnrInfoOperation.CreateResult);
        Check(LrSelfTestFlipTestOperation.OutputContracts, LrSelfTestFlipTestOperation.CreateResult);
        Check(LrSelfTestLoSepOperation.OutputContracts, LrSelfTestLoSepOperation.CreateResult);
        Check(GetCurrentTrappingStatusOperation.OutputContracts, GetCurrentTrappingStatusOperation.CreateResult);
        Check(GetInstrumentBaseUncertaintyCovarianceMatrixWrtWorldOperation.OutputContracts,
            GetInstrumentBaseUncertaintyCovarianceMatrixWrtWorldOperation.CreateResult);
        Check(GetObservationInfoOperation.OutputContracts, GetObservationInfoOperation.CreateResult);
        Check(CalculateTcpFixtureUncertaintiesOperation.OutputContracts,
            CalculateTcpFixtureUncertaintiesOperation.CreateResult);
        Check(GetLastSolvedTcpFixtureUncertaintyCovarianceMatrixOperation.OutputContracts,
            GetLastSolvedTcpFixtureUncertaintyCovarianceMatrixOperation.CreateResult);
        Check(FilterGeometryRelationshipOutlierCloudPointsOperation.OutputContracts,
            FilterGeometryRelationshipOutlierCloudPointsOperation.CreateResult);
        Check(PerformRobotCalibrationAlternateOperation.OutputContracts,
            PerformRobotCalibrationAlternateOperation.CreateResult);
        Check(PerformRobotCalibrationOperation.OutputContracts, PerformRobotCalibrationOperation.CreateResult);
    }

    private static void Check(
        IReadOnlyList<OperationOutputContract> outputs, Func<SuccessfulOperationExecution, IMessage> createResult)
    {
        // Change just one worker output. Removing the advertised field must remove the entire difference.
        Assert.NotEmpty(outputs);
        for (var i = 0; i < outputs.Count; i++)
        {
            var original = Project(-1);
            var changed = Project(i);
            var path = outputs[i].FieldName;
            Assert.False(original.Equals(changed), $"{original.Descriptor.Name} ignored {outputs[i].ArgumentName}.");
            ClearField(original, path);
            ClearField(changed, path);
            Assert.True(original.Equals(changed),
                $"{original.Descriptor.Name} did not map {outputs[i].ArgumentName} to {path} alone.");
        }

        IMessage Project(int changedIndex)
        {
            var values = outputs.Select((output, index) => new WorkerRetrievedOutput(
                output.ArgumentName, output.Kind, Sample(output.Kind, index == changedIndex))).ToArray();
            var execution = WorkerMpExecutionResult.FromEvidence(true, true, true, 2, 1, values, "completed");
            return createResult(new SuccessfulOperationExecution(execution, new MpExecutionDetails()));
        }
    }

    private static void ClearField(IMessage result, string path)
    {
        var parts = path.Split('.');
        Assert.Equal(2, parts.Length);
        var parent = result.Descriptor.FindFieldByName(parts[0]).Accessor.GetValue(result);
        var message = Assert.IsAssignableFrom<IMessage>(parent);
        message.Descriptor.FindFieldByName(parts[1]).Accessor.Clear(message);
    }

    private static WorkerMpValue Sample(WorkerMpValueKind kind, bool changed)
    {
        var number = changed ? 2 : 1;
        var text = changed ? "second" : "first";
        return kind switch
        {
            WorkerMpValueKind.Logical => new WorkerBooleanValue(changed),
            WorkerMpValueKind.WholeNumber => new WorkerIntegerValue(number),
            WorkerMpValueKind.FloatingPoint => new WorkerDoubleValue(number),
            WorkerMpValueKind.Text => new WorkerTextValue(text),
            WorkerMpValueKind.EditText => new WorkerStringListValue([text]),
            WorkerMpValueKind.CollectionInstrumentId => new WorkerCollectionInstrumentIdValue("Trackers", number),
            WorkerMpValueKind.CollectionItemName => new WorkerCollectionItemNameValue("Items", text, WorkerItemTypeValue.Any),
            WorkerMpValueKind.Vector => new WorkerVectorValue(number, 2, 3),
            WorkerMpValueKind.DoubleArray => new WorkerDoubleArrayValue([number, 2, 3, 4, 5, 6]),
            WorkerMpValueKind.Transform => new WorkerTransformValue([1, 0, 0, number, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }
}
