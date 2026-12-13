using Briosa.Worker.Control;
using Briosa.Worker.Sdk;

namespace Briosa.Worker.Tests;

// One collection object name can be read with GetObjectNameArg, which answers with one string
// holding the object's collection, its name and its own type. The worker decodes exactly one
// object from it, takes the type only from the object domain, and never falls back to another
// getter. Every other collection object name stays on the two-string getter.
public sealed partial class SpatialAnalyzerSdkAdapterTests
{
    private const string TypedObjectGetter = "GetObjectNameArg";

    private const string TwoStringObjectGetter = "GetCollectionObjectNameArg";

    [Theory]
    // The shape of the licensed observation on SpatialAnalyzer 2024.1.0508.5: a comma after the type.
    [InlineData("Collection,Object,Vector Group,", "Collection", "Object")]
    // Not observed. Accepted because it reads the same way.
    [InlineData("Collection,Object,Vector Group", "Collection", "Object")]
    [InlineData(" Collection , Object ,Vector Group,", " Collection ", " Object ")]
    public void TypedObjectGetterReturnsTheObjectWithItsOwnType(string answer, string collection, string name)
    {
        using var calls = new RecordingSdkCalls();
        calls.TypedObjectAnswers["Object"] = answer;

        var (result, output) = ReadTypedObject(calls);

        Assert.Equal(
            new WorkerCollectionObjectNameValue(collection, name, WorkerObjectTypeValue.VectorGroup),
            output.RequireValue<WorkerCollectionObjectNameValue>());
        Assert.True(result.MpSucceeded);
        Assert.Null(result.DiagnosticCode);
        Assert.Equal([$"{TypedObjectGetter}:Object"], OutputGetterEvents(calls));
    }

    [Fact]
    public void TypedObjectGetterDecodesEveryObjectTypeOfThisRelease()
    {
        var types = Enum.GetValues<WorkerObjectTypeValue>()
            .Where(static type => type is not (WorkerObjectTypeValue.Unspecified or WorkerObjectTypeValue.Any))
            .ToArray();

        Assert.NotEmpty(types);
        foreach (var type in types)
        {
            var (_, output) = ReadTypedAnswer($"Collection,Object,{SdkSpecializedValueCodec.ToSdkString(type)},");

            Assert.Equal(type, output.RequireValue<WorkerCollectionObjectNameValue>().ObjectType);
        }
    }

    // ANY is a filter, and an item-only type names no object. Neither is the type of an object.
    [Fact]
    public void TypedObjectGetterRefusesAnyAndEveryItemOnlyType()
    {
        var itemOnly = Enum.GetValues<WorkerItemTypeValue>()
            .Where(static type => type != WorkerItemTypeValue.Unspecified)
            .Select(static type => SdkSpecializedValueCodec.ToSdkString(type))
            .Where(static literal => !SdkSpecializedValueCodec.TryParseObjectType(literal, out _))
            .ToArray();

        Assert.Contains("Relationship", itemOnly);
        Assert.Contains("SA Report", itemOnly);
        Assert.Contains("TCP Fixture", itemOnly);
        foreach (var literal in (string[])["Any", .. itemOnly])
        {
            var (result, output) = ReadTypedAnswer($"Collection,Object,{literal},");

            Assert.False(output.Retrieved);
            Assert.Equal("sdk-output-collection-object-type-unrecognized", result.DiagnosticCode);
        }
    }

    [Theory]
    [InlineData("", "sdk-output-collection-object-collection-missing")]
    [InlineData(",", "sdk-output-collection-object-collection-missing")]
    [InlineData(",Object,Vector Group,", "sdk-output-collection-object-collection-missing")]
    [InlineData(" ,Object,Vector Group,", "sdk-output-collection-object-collection-missing")]
    [InlineData("Collection", "sdk-output-collection-object-name-missing")]
    [InlineData("Collection,", "sdk-output-collection-object-name-missing")]
    [InlineData("Collection,,Vector Group,", "sdk-output-collection-object-name-missing")]
    [InlineData("Collection, ,Vector Group,", "sdk-output-collection-object-name-missing")]
    [InlineData("Collection::Object::Vector Group,", "sdk-output-collection-object-name-missing")]
    [InlineData("Collection,Object", "sdk-output-collection-object-type-omitted")]
    [InlineData("Collection,Object,", "sdk-output-collection-object-type-omitted")]
    [InlineData("Collection,Object,,", "sdk-output-collection-object-type-omitted")]
    [InlineData("Collection,Object, ,", "sdk-output-collection-object-type-omitted")]
    [InlineData("Collection,Object,Future Type,", "sdk-output-collection-object-type-unrecognized")]
    [InlineData("Collection,Object,vector group,", "sdk-output-collection-object-type-unrecognized")]
    [InlineData("Collection,Object, Vector Group,", "sdk-output-collection-object-type-unrecognized")]
    [InlineData("Collection,Object,Vector Group ,", "sdk-output-collection-object-type-unrecognized")]
    // More fields than one object has. No field is picked as the type.
    [InlineData("Collection,Object,Part,Vector Group,", "sdk-output-retrieval-failed")]
    [InlineData("Collection,Object,Vector Group,Plane,", "sdk-output-retrieval-failed")]
    [InlineData("Collection,Object,Vector Group,,", "sdk-output-retrieval-failed")]
    public void TypedObjectAnswerWithoutOneObjectAndItsTypeIsNotRetrieved(string answer, string diagnosticCode)
    {
        using var calls = new RecordingSdkCalls();
        calls.TypedObjectAnswers["Object"] = answer;

        var (result, output) = ReadTypedObject(calls);

        AssertTypedObjectNotRetrieved(result, output, diagnosticCode);
        Assert.Equal([$"{TypedObjectGetter}:Object"], OutputGetterEvents(calls));
    }

    [Fact]
    public void TypedObjectGetterThatReturnsTrueWithNoStringIsNotRetrieved()
    {
        var (result, output) = ReadTypedAnswer(null);

        AssertTypedObjectNotRetrieved(result, output, "sdk-output-collection-object-collection-missing");
    }

    // The two-string getter is not tried when the typed getter refuses.
    [Fact]
    public void RefusedTypedObjectGetterIsFinal()
    {
        using var calls = new RecordingSdkCalls { FailedOutputName = "Object" };

        var (result, output) = ReadTypedObject(calls);

        AssertTypedObjectNotRetrieved(result, output, "sdk-output-getter-rejected");
        Assert.Equal([$"{TypedObjectGetter}:Object"], OutputGetterEvents(calls));
    }

    [Theory]
    [InlineData(nameof(WorkerMpValueKind.CollectionItemName))]
    [InlineData(nameof(WorkerMpValueKind.CollectionObjectNameList))]
    [InlineData(nameof(WorkerMpValueKind.CollectionItemNameList))]
    [InlineData(nameof(WorkerMpValueKind.CollectionName))]
    [InlineData(nameof(WorkerMpValueKind.Text))]
    public void TypedObjectGetterNamedForAnotherKindIsRefusedWithoutAnSdkCall(string kindName)
    {
        using var calls = new RecordingSdkCalls();

        var (result, output) = ReadOneOutput(
            calls, new WorkerMpOutputArgument("Object", Enum.Parse<WorkerMpValueKind>(kindName), TypedObjectGetter));

        AssertTypedObjectNotRetrieved(result, output, "sdk-output-retrieval-failed");
        Assert.Empty(OutputGetterEvents(calls));
    }

    // The typed getter answers with the type, so a type to assume contradicts it.
    [Fact]
    public void TypedObjectGetterWithATypeToAssumeIsRefusedWithoutAnSdkCall()
    {
        using var calls = new RecordingSdkCalls();

        var (result, output) = ReadOneOutput(
            calls,
            new WorkerMpOutputArgument(
                "Object", WorkerMpValueKind.CollectionObjectName, TypedObjectGetter, WorkerObjectTypeValue.VectorGroup));

        AssertTypedObjectNotRetrieved(result, output, "sdk-output-retrieval-failed");
        Assert.Empty(OutputGetterEvents(calls));
    }

    [Theory]
    [InlineData(TwoStringObjectGetter)]
    [InlineData(null)]
    public void OtherCollectionObjectNamesStayOnTheTwoStringGetter(string? binding)
    {
        using var calls = new RecordingSdkCalls();

        var (_, output) = ReadOneOutput(
            calls, new WorkerMpOutputArgument("Object", WorkerMpValueKind.CollectionObjectName, binding));

        Assert.Equal(
            new WorkerCollectionObjectNameValue("Collection", "Object", WorkerObjectTypeValue.PointGroup),
            output.RequireValue<WorkerCollectionObjectNameValue>());
        Assert.Equal([$"{TwoStringObjectGetter}:Object"], OutputGetterEvents(calls));
    }

    private static (WorkerMpExecutionResult Result, WorkerMpOutputValue Output) ReadTypedAnswer(string? answer)
    {
        using var calls = new RecordingSdkCalls();
        calls.TypedObjectAnswers["Object"] = answer;
        return ReadTypedObject(calls);
    }

    private static (WorkerMpExecutionResult Result, WorkerMpOutputValue Output) ReadTypedObject(RecordingSdkCalls calls) =>
        ReadOneOutput(calls, new WorkerMpOutputArgument("Object", WorkerMpValueKind.CollectionObjectName, TypedObjectGetter));

    private static (WorkerMpExecutionResult Result, WorkerMpOutputValue Output) ReadOneOutput(
        RecordingSdkCalls calls, WorkerMpOutputArgument output)
    {
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var result = adapter.Execute(new WorkerMpCommand("one-object", "One Object", [], [output]));
        return (result, Assert.Single(result.OutputValues));
    }

    // The step completed, the output is unavailable with no value, and no reference-list reason
    // is recorded for this single-object getter.
    private static void AssertTypedObjectNotRetrieved(
        WorkerMpExecutionResult result, WorkerMpOutputValue output, string diagnosticCode)
    {
        Assert.IsType<WorkerMpResultAvailable>(result);
        Assert.Equal(2, result.MpResultCode);
        Assert.Null(output.ReadValue());
        Assert.Equal(WorkerUnavailableOutputReason.None, Assert.IsType<WorkerUnavailableOutput>(output).Reason);
        Assert.Equal(diagnosticCode, result.DiagnosticCode);
    }

    // Every SDK getter the step called for an output, in order.
    private static string[] OutputGetterEvents(RecordingSdkCalls calls) =>
        [.. calls.Events.Where(static value =>
            value.StartsWith("Get", StringComparison.Ordinal) && value != "GetMPStepResult")];

    internal sealed partial class RecordingSdkCalls
    {
        // The typed getter's answer by output name. Without an entry it answers in the shape of
        // the licensed observation on SpatialAnalyzer 2024.1.0508.5: collection, name and type,
        // each followed by a comma.
        public Dictionary<string, string?> TypedObjectAnswers { get; } = [];

        public bool GetObjectNameArg(string name, ref string value)
        {
            Record($"GetObjectNameArg:{name}");
            if (name == FailedOutputName)
            {
                return false;
            }

            value = TypedObjectAnswers.TryGetValue(name, out var answer)
                ? answer!
                : "Collection,Object,Vector Group,";
            return true;
        }
    }
}
