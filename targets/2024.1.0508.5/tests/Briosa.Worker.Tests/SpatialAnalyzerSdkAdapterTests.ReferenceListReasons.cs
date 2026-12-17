using Briosa.Worker.Control;
using Briosa.Worker.Sdk;

namespace Briosa.Worker.Tests;

// A reference-list output can be unavailable because its getter returned false, or because the
// getter returned true with a value the worker cannot decode. The worker records which; no
// other getter's reason changes, and the result's diagnostic code stays the same.
public sealed partial class SpatialAnalyzerSdkAdapterTests
{
    // The private reasons, by name.
    private const string GetterRefused = nameof(WorkerUnavailableOutputReason.GetterRefused);
    private const string ValueMalformed = nameof(WorkerUnavailableOutputReason.ValueMalformed);

    public static TheoryData<string, string> ReferenceListOutputs() => new()
    {
        { nameof(WorkerMpValueKind.CollectionInstrumentIdList), "GetColInstIdRefListArg" },
        { nameof(WorkerMpValueKind.CollectionItemNameList), "GetCollectionObjectNameRefListArg" },
        { nameof(WorkerMpValueKind.CollectionObjectNameList), "GetCollectionObjectNameRefListArg" },
        { nameof(WorkerMpValueKind.CollectionVectorGroupNameList), "GetCollectionVectorGroupNameRefListArg" },
        { nameof(WorkerMpValueKind.PointNameList), "GetPointNameRefListArg" },
        { nameof(WorkerMpValueKind.StringList), "GetStringRefListArg" },
        { nameof(WorkerMpValueKind.VectorNameList), "GetVectorNameRefListArg" }
    };

    [Theory]
    [MemberData(nameof(ReferenceListOutputs))]
    public void SuccessfulGetterWithNullOutputDoesNotMeanAnEmptyList(string kindName, string binding)
    {
        using var calls = new RecordingSdkCalls { ReferenceListReply = static _ => null };
        var (result, output) = ExecuteOneOutput(calls, kindName, binding);
        Assert.Equal(WorkerUnavailableOutputReason.ValueMalformed, output.Reason);
        AssertPlainOutputRetrievalFailure(result, output);
    }

    [Theory]
    [MemberData(nameof(ReferenceListOutputs))]
    public void UnchangedReferenceListBufferIsIndistinguishableFromAnEmptyReply(string kindName, string binding)
    {
        using var calls = new RecordingSdkCalls
        {
            ReferenceListReply = static buffer =>
            {
                var wrapper = Assert.IsType<System.Runtime.InteropServices.VariantWrapper>(buffer);
                Assert.Empty(Assert.IsType<object[]>(wrapper.WrappedObject));
                return buffer;
            }
        };
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var result = adapter.Execute(new WorkerMpCommand("one-output", "One Output", [],
            [new WorkerMpOutputArgument("List", Enum.Parse<WorkerMpValueKind>(kindName), binding)]));
        Assert.True(result.MpSucceeded);
        var output = Assert.IsType<WorkerRetrievedOutput>(Assert.Single(result.OutputValues));
        Assert.Contains($"{binding}:List", calls.Events);
        Assert.True(output.Retrieved);
    }

    [Theory]
    [MemberData(nameof(ReferenceListOutputs))]
    public void ReferenceListGetterThatReturnsFalseIsRecordedAsRefused(string kindName, string binding)
    {
        using var calls = new RecordingSdkCalls { FailedOutputName = "List" };

        var (result, output) = ExecuteOneOutput(calls, kindName, binding);

        Assert.Equal(GetterRefused, output.Reason.ToString());
        AssertPlainOutputRetrievalFailure(result, output);
        Assert.Contains($"{binding}:List", calls.Events);
    }

    [Theory]
    [MemberData(nameof(ReferenceListOutputs))]
    public void ReferenceListGetterThatReturnsAnUndecodableValueIsRecordedAsMalformed(string kindName, string binding)
    {
        using var calls = new RecordingSdkCalls { MalformedOutputName = "List" };

        var (result, output) = ExecuteOneOutput(calls, kindName, binding);

        Assert.Equal(ValueMalformed, output.Reason.ToString());
        AssertPlainOutputRetrievalFailure(result, output);
        Assert.Contains($"{binding}:List", calls.Events);
    }

    // A list whose entries are text the list's own parser refuses is malformed too.
    [Theory]
    [InlineData("Unknown Items", nameof(WorkerMpValueKind.CollectionItemNameList), "GetCollectionObjectNameRefListArg")]
    [InlineData("Unknown Objects", nameof(WorkerMpValueKind.CollectionObjectNameList), "GetCollectionObjectNameRefListArg")]
    [InlineData("Unseparated Vector Groups", nameof(WorkerMpValueKind.CollectionVectorGroupNameList), "GetCollectionVectorGroupNameRefListArg")]
    [InlineData("Three Part Vector Groups", nameof(WorkerMpValueKind.CollectionVectorGroupNameList), "GetCollectionVectorGroupNameRefListArg")]
    public void ReferenceListWithAnEntryItsParserRefusesIsRecordedAsMalformed(string outputName, string kindName, string binding)
    {
        using var calls = new RecordingSdkCalls();

        var (result, output) = ExecuteOneOutput(calls, kindName, binding, outputName);

        Assert.Equal(ValueMalformed, output.Reason.ToString());
        AssertPlainOutputRetrievalFailure(result, output);
    }

    // Single-name getters have their own reasons, distinct from reference-list refusals.
    [Theory]
    [InlineData(nameof(WorkerMpValueKind.Text), "GetStringArg", true)]
    [InlineData(nameof(WorkerMpValueKind.DoubleArray), "GetDoubleArrayArg", true)]
    [InlineData(nameof(WorkerMpValueKind.DoubleArray), "GetDoubleArrayArg", false)]
    [InlineData(nameof(WorkerMpValueKind.EditText), "GetEditTextArg", true)]
    [InlineData(nameof(WorkerMpValueKind.EditText), "GetEditTextArg", false)]
    [InlineData(nameof(WorkerMpValueKind.Transform), "GetTransformArg", false)]
    [InlineData(nameof(WorkerMpValueKind.CollectionObjectName), "GetCollectionObjectNameArg", true)]
    [InlineData(nameof(WorkerMpValueKind.CollectionObjectName), "GetCollectionObjectNameArg", false)]
    public void OtherGettersNeverReportAReferenceListReason(string kindName, string binding, bool refused)
    {
        using var calls = refused
            ? new RecordingSdkCalls { FailedOutputName = "List" }
            : new RecordingSdkCalls { MalformedOutputName = "List" };

        var (_, output) = ExecuteOneOutput(calls, kindName, binding);

        var expected = kindName == nameof(WorkerMpValueKind.CollectionObjectName)
            ? refused ? WorkerUnavailableOutputReason.NameGetterRejected : WorkerUnavailableOutputReason.NameTypeOmitted
            : WorkerUnavailableOutputReason.None;
        Assert.Equal(expected, output.Reason);
    }

    // One retrieved list beside a refused and a malformed one: each output keeps its own state.
    [Fact]
    public void RetrievedRefusedAndMalformedListsAreReportedSideBySide()
    {
        using var calls = new RecordingSdkCalls { FailedOutputName = "Refused Points", MalformedOutputName = "Malformed Points" };
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);

        var result = adapter.Execute(new WorkerMpCommand("lists", "Lists", [],
        [
            new WorkerMpOutputArgument("Points", WorkerMpValueKind.PointNameList, "GetPointNameRefListArg"),
            new WorkerMpOutputArgument("Refused Points", WorkerMpValueKind.PointNameList, "GetPointNameRefListArg"),
            new WorkerMpOutputArgument("Malformed Points", WorkerMpValueKind.PointNameList, "GetPointNameRefListArg"),
            new WorkerMpOutputArgument("Empty Vector Groups", WorkerMpValueKind.CollectionVectorGroupNameList, "GetCollectionVectorGroupNameRefListArg")
        ]));

        Assert.IsType<WorkerMpResultAvailable>(result);
        Assert.Equal("sdk-output-retrieval-failed", result.DiagnosticCode);
        Assert.Equal(
            [null, GetterRefused, ValueMalformed, null],
            result.OutputValues.Select(static output => (output as WorkerUnavailableOutput)?.Reason.ToString()));
        Assert.Equal(2, result.OutputValues[0].RequireValue<WorkerPointNameListValue>().Values.Count);

        // A list retrieved without entries is retrieved: it is neither refused nor malformed.
        Assert.Empty(result.OutputValues[3].RequireValue<WorkerCollectionVectorGroupNameListValue>().Values);
    }

    private static (WorkerMpExecutionResult Result, WorkerUnavailableOutput Output) ExecuteOneOutput(
        RecordingSdkCalls calls, string kindName, string binding, string outputName = "List")
    {
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var result = adapter.Execute(new WorkerMpCommand("one-output", "One Output", [],
            [new WorkerMpOutputArgument(outputName, Enum.Parse<WorkerMpValueKind>(kindName), binding)]));
        Assert.True(result.MpSucceeded);
        return (result, Assert.IsType<WorkerUnavailableOutput>(Assert.Single(result.OutputValues)));
    }

    // The reason is the only new fact: no output-level code, and the result's usual code.
    private static void AssertPlainOutputRetrievalFailure(WorkerMpExecutionResult result, WorkerUnavailableOutput output)
    {
        Assert.IsType<WorkerMpResultAvailable>(result);
        Assert.Equal(2, result.MpResultCode);
        Assert.False(output.Retrieved);
        Assert.Null(output.DiagnosticCode);
        Assert.Null(output.ReadValue());
        Assert.Equal("sdk-output-retrieval-failed", result.DiagnosticCode);
    }
}
