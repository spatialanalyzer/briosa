using Briosa.Worker.Control;
using Briosa.Worker.Sdk;

namespace Briosa.Worker.Tests;

// A reference list of no entries still goes to its setter, wrapped like any other list. The
// worker sends what the command holds and decides nothing about an empty list: an SDK that
// refuses it ends the step before ExecuteStep, and a command that leaves the list out runs.
public sealed partial class SpatialAnalyzerSdkAdapterTests
{
    private const string ListSetter = "SetCollectionObjectNameRefListArg";

    public static TheoryData<string, string, string> ListHighlightSteps() => new()
    {
        { "Highlight Objects", "Object Names (Empty to clear all)", "HighLight Objects?" },
        { "Highlight Relationships", "Relationships (Empty to clear all)", "HighLight Relationships?" }
    };

    private static WorkerMpInputArgument HighlightList(string step, string label, params string[] names) =>
        step == "Highlight Objects"
            ? new WorkerMpInputArgument(label, WorkerMpValueKind.CollectionObjectNameList,
                new WorkerCollectionObjectNameListValue([.. names.Select(static name => new WorkerCollectionObjectNameValue("Parts", name, WorkerObjectTypeValue.Plane))]),
                sdkBinding: ListSetter)
            : new WorkerMpInputArgument(label, WorkerMpValueKind.CollectionItemNameList,
                new WorkerCollectionItemNameListValue([.. names.Select(static name => new WorkerCollectionItemNameValue("Parts", name, WorkerItemTypeValue.Relationship))]),
                sdkBinding: ListSetter);

    private static WorkerMpInputArgument HighlightFlag(string label, bool value) =>
        new(label, WorkerMpValueKind.Logical, new WorkerBooleanValue(value), sdkBinding: "SetBoolArg");

    [Theory]
    [MemberData(nameof(ListHighlightSteps))]
    public void EmptyReferenceListReachesItsSetterWrappedAndARefusalEndsTheStepBeforeExecution(string step, string list, string flag)
    {
        using var calls = new RecordingSdkCalls { RefuseEmptyReferenceLists = true };
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);

        var result = adapter.Execute(new WorkerMpCommand("empty-list", step, [HighlightList(step, list), HighlightFlag(flag, false)], []));

        Assert.IsType<WorkerArgumentsRejected>(result);
        Assert.Equal("sdk-argument-rejected", result.DiagnosticCode);
        Assert.False(result.ExecuteStepReturned);
        Assert.False(result.MpSucceeded);
        Assert.Equal([$"SetStep:{step}", $"{ListSetter}:{list}"], calls.Events);
        Assert.True(calls.ReferenceSettersReceivedVariantWrapper);
        Assert.Empty(calls.ReferenceArguments[list]);
    }

    [Theory]
    [MemberData(nameof(ListHighlightSteps))]
    public void StepWithoutItsListSetterExecutesWhereAnEmptyListIsRefused(string step, string list, string flag)
    {
        using var calls = new RecordingSdkCalls { RefuseEmptyReferenceLists = true };
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);

        var result = adapter.Execute(new WorkerMpCommand("flag-alone", step, [HighlightFlag(flag, false)], []));

        Assert.Equal([$"SetStep:{step}", $"SetBoolArg:{flag}", "ExecuteStep", "GetMPStepResult"], calls.Events);
        Assert.True(result.ExecuteStepReturned);
        Assert.True(result.MpSucceeded);
        Assert.DoesNotContain(list, calls.ReferenceArguments.Keys);
    }

    [Theory]
    [MemberData(nameof(ListHighlightSteps))]
    public void NamedReferenceListStillExecutesWhereAnEmptyListIsRefused(string step, string list, string flag)
    {
        using var calls = new RecordingSdkCalls { RefuseEmptyReferenceLists = true };
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);

        var result = adapter.Execute(new WorkerMpCommand("named-list", step, [HighlightList(step, list, "First", "Second"), HighlightFlag(flag, true)], []));

        Assert.Equal([$"SetStep:{step}", $"{ListSetter}:{list}", $"SetBoolArg:{flag}", "ExecuteStep", "GetMPStepResult"], calls.Events);
        Assert.True(result.MpSucceeded);
        Assert.True(calls.ReferenceSettersReceivedVariantWrapper);
        var type = step == "Highlight Objects" ? "Plane" : "Relationship";
        Assert.Equal([$"Parts::First::{type}", $"Parts::Second::{type}"], calls.ReferenceArguments[list]);
    }
}
