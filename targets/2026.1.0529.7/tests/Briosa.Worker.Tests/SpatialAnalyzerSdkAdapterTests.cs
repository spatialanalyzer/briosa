using Briosa.Worker.Control;
using System.Collections;
using System.Runtime.InteropServices;
using Briosa.Worker.Sdk;

namespace Briosa.Worker.Tests;

// These tests intentionally exercise the exact COM rectangular-array contract.
#pragma warning disable CA1814

public sealed partial class SpatialAnalyzerSdkAdapterTests
{
    // The server command tests cover presence. These are the corresponding
    // effective values at the other end of the worker boundary.
    [Theory]
    [InlineData(0.05, 0.25, null)]
    [InlineData(0.5, 0.25, "mesh.json")]
    [InlineData(0.05, 1.5, "mesh.json")]
    [InlineData(0, 0.25, null)]
    [InlineData(0.05, 0, null)]
    [InlineData(0.75, 2.5, null)]
    [InlineData(0, 0, "mesh.json")]
    public void GeneralMeshPassesSizesAndExternalPathToTheSdk(double triangle, double hole, string? path)
    {
        using var calls = new RecordingSdkCalls();
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        List<WorkerMpInputArgument> inputs =
        [
            new("Output Mesh Name", WorkerMpValueKind.CollectionObjectName,
                new WorkerCollectionObjectNameValue("Meshes", "MeshA", WorkerObjectTypeValue.ScanStripeMesh), "SetCollectionObjectNameArg2"),
            new("Clouds to Mesh", WorkerMpValueKind.CollectionObjectNameList,
                new WorkerCollectionObjectNameListValue([new("Scans", "CloudA", WorkerObjectTypeValue.Cloud)]), "SetCollectionObjectNameRefListArg"),
            new("Maximum Triangle Size", WorkerMpValueKind.FloatingPoint, new WorkerDoubleValue(triangle), "SetDoubleArg"),
            new("Smallest Hole Diameter", WorkerMpValueKind.FloatingPoint, new WorkerDoubleValue(hole), "SetDoubleArg"),
            new("Finalize", WorkerMpValueKind.Logical, new WorkerBooleanValue(true), "SetBoolArg"),
            new("Use Scan Direction For Point Normal", WorkerMpValueKind.Logical, new WorkerBooleanValue(true), "SetBoolArg")
        ];
        if (path is not null)
            inputs.Add(new("JSON File(optional)", WorkerMpValueKind.Text, new WorkerTextValue(path), "SetStringArg"));

        var result = adapter.Execute(new WorkerMpCommand(
            "cloud_and_mesh_operations.generate_general_mesh", "Generate General Mesh", inputs, []));

        Assert.True(result.MpSucceeded);
        Assert.Equal([("Maximum Triangle Size", triangle), ("Smallest Hole Diameter", hole)], calls.DoubleArguments);
        if (path is null)
            Assert.DoesNotContain("JSON File(optional)", calls.StringArguments.Keys);
        else
            Assert.Equal(path, calls.StringArguments["JSON File(optional)"]);
        Assert.Empty(calls.FileArguments);
    }

    [Fact]
    public void SuccessfulMpRetrievesRequestedOutputsAfterInspectingMpResult()
    {
        using var calls = new RecordingSdkCalls();
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var command = new WorkerMpCommand(
            "get-point-properties",
            "Get Point Properties",
            [
                new WorkerMpInputArgument("Point Name", WorkerMpValueKind.PointName, new WorkerPointNameValue("", "", ""))
            ],
            [
                new WorkerMpOutputArgument("Planar Offset", WorkerMpValueKind.FloatingPoint),
                new WorkerMpOutputArgument(
                    "Position Tolerance",
                    WorkerMpValueKind.ToleranceVectorOptions),
                new WorkerMpOutputArgument("Component Weights", WorkerMpValueKind.Vector)
            ]);

        var result = adapter.Execute(command);

        Assert.Equal(
            [
                "SetStep:Get Point Properties",
                "SetPointNameArg:Point Name",
                "ExecuteStep",
                "GetMPStepResult",
                "GetDoubleArg:Planar Offset",
                "GetToleranceVectorOptionsArg:Position Tolerance",
                "GetVectorArg:Component Weights"
            ],
            calls.Events);
        Assert.True(result.ExecuteStepReturned);
        Assert.True(result.MpSucceeded);
        Assert.Equal(3, result.OutputValues.Count);
        Assert.All(result.OutputValues, output => Assert.True(output.Retrieved));
        Assert.Equal(1.25, ((result.OutputValues[0].ReadValue() as WorkerDoubleValue)?.Value));
        Assert.Equal(3, (result.OutputValues[2].ReadValue() as WorkerVectorValue)!.Z);
        Assert.True(
            (result.OutputValues[1].ReadValue() as WorkerToleranceVectorOptionsValue)!.HighX.Enabled);
        Assert.Null(result.DiagnosticCode);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(42)]
    public void NonSuccessMpCodesDoNotAttemptResultOnlyArgumentGetters(int resultCode)
    {
        using var calls = new RecordingSdkCalls
        {
            MpResultCode = resultCode
        };
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var command = new WorkerMpCommand(
            "failed-operation",
            "Failed Operation",
            inputArguments: [],
            [new WorkerMpOutputArgument("Result", WorkerMpValueKind.Text)]);

        var result = adapter.Execute(command);

        Assert.Equal(
            ["SetStep:Failed Operation", "ExecuteStep", "GetMPStepResult"],
            calls.Events);
        Assert.False(result.MpSucceeded);
        Assert.True(result.MpResultRetrieved);
        Assert.Equal(resultCode, result.MpResultCode);
        Assert.Empty(result.OutputValues);
        Assert.IsType<WorkerMpResultAvailable>(result);
        Assert.Equal("mp-command-failed", result.DiagnosticCode);
    }

    [Fact]
    public void MpResultRetrievalFailureDoesNotAttemptOutputGetters()
    {
        using var calls = new RecordingSdkCalls { MpResultRetrieved = false };
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var command = new WorkerMpCommand(
            "result-retrieval-failure",
            "Result Retrieval Failure",
            inputArguments: [],
            [new WorkerMpOutputArgument("Result", WorkerMpValueKind.Text)]);

        var result = adapter.Execute(command);

        Assert.Equal(
            ["SetStep:Result Retrieval Failure", "ExecuteStep", "GetMPStepResult"],
            calls.Events);
        Assert.True(result.ExecuteStepReturned);
        Assert.False(result.MpResultRetrieved);
        Assert.False(result.MpSucceeded);
        Assert.Null(result.MpResultCode);
        Assert.Empty(result.OutputValues);
        Assert.IsType<WorkerMpResultUnavailable>(result);
        Assert.Equal("sdk-mp-result-retrieval-failed", result.DiagnosticCode);
    }

    [Fact]
    public void ExecuteStepRejectionDoesNotRequestMpResultOrOutputs()
    {
        using var calls = new RecordingSdkCalls { ExecuteStepReturned = false };
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var command = new WorkerMpCommand(
            "execute-rejected",
            "Execute Rejected",
            inputArguments: [],
            [new WorkerMpOutputArgument("Result", WorkerMpValueKind.Text)]);

        var result = adapter.Execute(command);

        Assert.Equal(["SetStep:Execute Rejected", "ExecuteStep"], calls.Events);
        Assert.False(result.ExecuteStepReturned);
        Assert.False(result.MpResultRetrieved);
        Assert.False(result.MpSucceeded);
        Assert.Null(result.MpResultCode);
        Assert.Empty(result.OutputValues);
        Assert.IsType<WorkerExecuteRejected>(result);
        Assert.Equal("execute-step-rejected", result.DiagnosticCode);
    }

    [Fact]
    public void OutputGetterFailureIsPreservedAsAResultDiagnostic()
    {
        using var calls = new RecordingSdkCalls
        {
            FailedOutputName = "Result"
        };
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var command = new WorkerMpCommand(
            "output-failure",
            "Output Failure",
            inputArguments: [],
            [new WorkerMpOutputArgument("Result", WorkerMpValueKind.Text)]);

        var result = adapter.Execute(command);

        var output = Assert.Single(result.OutputValues);
        Assert.False(output.Retrieved);
        Assert.Null(((output.ReadValue() as WorkerTextValue)?.Value));
        Assert.Equal("sdk-output-retrieval-failed", result.DiagnosticCode);
    }
    [Fact]
    public void IdentityAndReferenceValuesUseExactSdkBindings()
    {
        using var calls = new RecordingSdkCalls();
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        calls.TypedObjectAnswers["Item Result"] = "Collection,Picture,Picture,";
        calls.TypedObjectAnswers["Object Result"] = "Collection,Object,Point Group,";
        var command = new WorkerMpCommand(
            "identity-reference-values",
            "Identity Reference Values",
            [
                new WorkerMpInputArgument("Chart", WorkerMpValueKind.ChartName, new WorkerTextValue("Chart A"), sdkBinding: "SetChartNameArg"),
                new WorkerMpInputArgument("Cloud", WorkerMpValueKind.CloudName, new WorkerTextValue("Cloud A"), sdkBinding: "SetCloudNameArg"),
                new WorkerMpInputArgument("Instrument", WorkerMpValueKind.CollectionInstrumentId, new WorkerCollectionInstrumentIdValue("Collection", 17), sdkBinding: "SetColInstIdArg"),
                new WorkerMpInputArgument("Instruments", WorkerMpValueKind.CollectionInstrumentIdList, new WorkerCollectionInstrumentIdListValue([new("Collection", 17)]), sdkBinding: "SetColInstIdRefListArg"),
                new WorkerMpInputArgument("Machine", WorkerMpValueKind.CollectionMachineId, new WorkerCollectionMachineIdValue("Collection", 4), sdkBinding: "SetColMachineIdArg"),
                new WorkerMpInputArgument("Groups", WorkerMpValueKind.CollectionGroupNameList, new WorkerCollectionGroupNameListValue([new("Collection", "Group")]), sdkBinding: "SetCollectionGroupNameRefListArg"),
                new WorkerMpInputArgument("Collection", WorkerMpValueKind.CollectionName, new WorkerTextValue("Collection"), sdkBinding: "SetCollectionNameArg"),
                new WorkerMpInputArgument("Item", WorkerMpValueKind.CollectionItemName, new WorkerCollectionItemNameValue("Collection", "Picture", WorkerItemTypeValue.Picture), sdkBinding: "SetCollectionObjectNameArg2"),
                new WorkerMpInputArgument("Items", WorkerMpValueKind.CollectionItemNameList, new WorkerCollectionItemNameListValue([new("Collection", "Report", WorkerItemTypeValue.SaReport)]), sdkBinding: "SetCollectionObjectNameRefListArg"),
                new WorkerMpInputArgument("Object", WorkerMpValueKind.CollectionObjectName, new WorkerCollectionObjectNameValue("Collection", "Object", WorkerObjectTypeValue.PointGroup), sdkBinding: "SetCollectionObjectNameArg2"),
                new WorkerMpInputArgument("Objects", WorkerMpValueKind.CollectionObjectNameList, new WorkerCollectionObjectNameListValue([new("Collection", "Object", WorkerObjectTypeValue.PointGroup)]), sdkBinding: "SetCollectionObjectNameRefListArg"),
                new WorkerMpInputArgument("Vector Group", WorkerMpValueKind.CollectionVectorGroupName, new WorkerCollectionVectorGroupNameValue("Collection", "Vectors"), sdkBinding: "SetColVectorGroupNameArg"),
                new WorkerMpInputArgument("Vector Groups", WorkerMpValueKind.CollectionVectorGroupNameList, new WorkerCollectionVectorGroupNameListValue([new("Collection", "Vectors")]), sdkBinding: "SetCollectionVectorGroupNameRefListArg"),
                new WorkerMpInputArgument("Frame", WorkerMpValueKind.FrameName, new WorkerTextValue("Frame A"), sdkBinding: "SetFrameNameArg"),
                new WorkerMpInputArgument("Points", WorkerMpValueKind.PointNameList, new WorkerPointNameListValue([new("Collection", "Group", "Point")]), sdkBinding: "SetPointNameRefListArg"),
                new WorkerMpInputArgument("Strings", WorkerMpValueKind.StringList, new WorkerStringListValue(["A", "B"]), sdkBinding: "SetStringRefListArg"),
                new WorkerMpInputArgument("Vector Group Name", WorkerMpValueKind.VectorGroupName, new WorkerTextValue("Vectors"), sdkBinding: "SetVectorGroupNameArg"),
                new WorkerMpInputArgument("Vectors", WorkerMpValueKind.VectorNameList, new WorkerVectorNameListValue([new("Collection", "Vectors", "Vector")]), sdkBinding: "SetVectorNameRefListArg"),
                new WorkerMpInputArgument("View", WorkerMpValueKind.ViewName, new WorkerTextValue("View A"), sdkBinding: "SetViewNameArg")
            ],
            [
                new("Instrument Result", WorkerMpValueKind.CollectionInstrumentId, "GetColInstIdArg"),
                new("Instrument Results", WorkerMpValueKind.CollectionInstrumentIdList, "GetColInstIdRefListArg"),
                new("Collection Result", WorkerMpValueKind.CollectionName, "GetCollectionNameArg"),
                new("Item Result", WorkerMpValueKind.CollectionItemName, "GetObjectNameArg"),
                new("Item Results", WorkerMpValueKind.CollectionItemNameList, "GetCollectionObjectNameRefListArg"),
                new("Object Result", WorkerMpValueKind.CollectionObjectName, "GetObjectNameArg"),
                new("Object Results", WorkerMpValueKind.CollectionObjectNameList, "GetCollectionObjectNameRefListArg"),
                new("Point Results", WorkerMpValueKind.PointNameList, "GetPointNameRefListArg"),
                new("String Results", WorkerMpValueKind.StringList, "GetStringRefListArg"),
                new("Vector Results", WorkerMpValueKind.VectorNameList, "GetVectorNameRefListArg")
            ]);

        var result = adapter.Execute(command);

        Assert.True(result.MpSucceeded);
        Assert.All(result.OutputValues, output => Assert.True(output.Retrieved));
        Assert.Equal(17, (result.OutputValues[0].ReadValue() as WorkerCollectionInstrumentIdValue)!.InstrumentId);
        Assert.Equal(2, (result.OutputValues[1].ReadValue() as WorkerCollectionInstrumentIdListValue)!.Values.Count);
        Assert.Equal(WorkerItemTypeValue.Picture, (result.OutputValues[3].ReadValue() as WorkerCollectionItemNameValue)!.ItemType);
        Assert.Equal(WorkerItemTypeValue.SaReport, (result.OutputValues[4].ReadValue() as WorkerCollectionItemNameListValue)!.Values[0].ItemType);
        Assert.Equal(
            WorkerObjectTypeValue.PointGroup,
            (result.OutputValues[5].ReadValue() as WorkerCollectionObjectNameValue)!.ObjectType);
        Assert.Equal(WorkerObjectTypeValue.PointGroup, (result.OutputValues[6].ReadValue() as WorkerCollectionObjectNameListValue)!.Values[0].ObjectType);
        Assert.Equal("Point B", (result.OutputValues[7].ReadValue() as WorkerPointNameListValue)!.Values[1].TargetName);
        Assert.Equal(["A", "B"], (result.OutputValues[8].ReadValue() as WorkerStringListValue)!.Values);
        Assert.Equal("Vector A", (result.OutputValues[9].ReadValue() as WorkerVectorNameListValue)!.Values[0].VectorName);
        Assert.Equal("Picture", calls.StringArguments["Item"]);
        Assert.Equal("Point Group", calls.StringArguments["Object"]);
        Assert.Equal(["Collection::Report::SA Report"], calls.ReferenceArguments["Items"]);
        Assert.Equal(["Collection::17"], calls.ReferenceArguments["Instruments"]);
        Assert.Equal(["Collection::Group::Point"], calls.ReferenceArguments["Points"]);
        Assert.Contains("SetCollectionObjectNameArg2:Item", calls.Events);
        Assert.Contains("SetCollectionObjectNameArg2:Object", calls.Events);
        Assert.Contains("GetObjectNameArg:Item Result", calls.Events);
        Assert.Contains("GetObjectNameArg:Object Result", calls.Events);
        Assert.True(calls.ReferenceGettersReceivedVariantWrapper);
    }

    [Fact]
    public void MalformedReferenceListOutputFailsAtomically()
    {
        using var calls = new RecordingSdkCalls { MalformedOutputName = "Points" };
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var command = new WorkerMpCommand(
            "malformed-list",
            "Malformed List",
            [],
            [new WorkerMpOutputArgument("Points", WorkerMpValueKind.PointNameList, "GetPointNameRefListArg")]);

        var result = adapter.Execute(command);

        var output = Assert.Single(result.OutputValues);
        Assert.False(output.Retrieved);
        Assert.Null((output.ReadValue() as WorkerPointNameListValue));
        Assert.Equal("sdk-output-retrieval-failed", result.DiagnosticCode);
    }

    [Fact]
    public void CollectionObjectOutputWithoutEmbeddedTypeIsNotRetrieved()
    {
        using var calls = new RecordingSdkCalls();
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var command = new WorkerMpCommand(
            "malformed-object",
            "Malformed Object",
            [],
            [new WorkerMpOutputArgument(
                "Object",
                WorkerMpValueKind.CollectionObjectName,
                "GetCollectionObjectNameArg")]);

        var result = adapter.Execute(command);

        var output = Assert.Single(result.OutputValues);
        Assert.False(output.Retrieved);
        Assert.Null((output.ReadValue() as WorkerCollectionObjectNameValue));
        Assert.Equal(
            "sdk-output-collection-object-type-omitted",
            result.DiagnosticCode);
    }

    [Fact]
    public void CollectionObjectGetterRejectionHasAValueFreeDiagnostic()
    {
        using var calls = new RecordingSdkCalls { FailedOutputName = "Object" };
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var command = new WorkerMpCommand(
            "rejected-object-getter",
            "Rejected Object Getter",
            [],
            [new WorkerMpOutputArgument(
                "Object",
                WorkerMpValueKind.CollectionObjectName,
                "GetCollectionObjectNameArg")]);

        var result = adapter.Execute(command);

        var output = Assert.Single(result.OutputValues);
        Assert.False(output.Retrieved);
        Assert.Null((output.ReadValue() as WorkerCollectionObjectNameValue));
        Assert.Equal("sdk-output-getter-rejected", result.DiagnosticCode);
    }

    [Fact]
    public void ExplicitObjectTypeSupportsAnExactOutputThatOmitsTheRedundantType()
    {
        using var calls = new RecordingSdkCalls();
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var command = new WorkerMpCommand(
            "object-type-omitted",
            "Object Type Omitted",
            [],
            [new WorkerMpOutputArgument(
                "Object",
                WorkerMpValueKind.CollectionObjectName,
                "GetCollectionObjectNameArg",
                WorkerObjectTypeValue.Frame)]);

        var result = adapter.Execute(command);

        var output = Assert.Single(result.OutputValues);
        Assert.True(output.Retrieved);
        Assert.Equal(
            WorkerObjectTypeValue.Frame,
            (output.ReadValue() as WorkerCollectionObjectNameValue)!.ObjectType);
        Assert.Null(result.DiagnosticCode);
    }

    [Fact]
    public void UnknownCollectionObjectOrItemTypesFailClosed()
    {
        using var calls = new RecordingSdkCalls();
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        calls.TypedObjectAnswers["Unknown Item"] = "Collection,Item,Future Type,";
        calls.TypedObjectAnswers["Unknown Object"] = "Collection,Object,Future Type,";
        var command = new WorkerMpCommand(
            "unknown-collection-types",
            "Unknown Collection Types",
            [],
            [
                new("Unknown Item", WorkerMpValueKind.CollectionItemName, "GetObjectNameArg"),
                new("Unknown Items", WorkerMpValueKind.CollectionItemNameList, "GetCollectionObjectNameRefListArg"),
                new("Unknown Object", WorkerMpValueKind.CollectionObjectName, "GetObjectNameArg"),
                new("Unknown Objects", WorkerMpValueKind.CollectionObjectNameList, "GetCollectionObjectNameRefListArg")
            ]);

        var result = adapter.Execute(command);

        Assert.All(result.OutputValues, output => Assert.False(output.Retrieved));
        Assert.Equal("sdk-output-collection-item-type-unrecognized", result.DiagnosticCode);
    }

    [Fact]
    public void AmbiguousReferenceComponentIsRejectedBeforeSdkExecution()
    {
        using var calls = new RecordingSdkCalls();
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var command = new WorkerMpCommand(
            "ambiguous-reference",
            "Ambiguous Reference",
            [new WorkerMpInputArgument("Points", WorkerMpValueKind.PointNameList, new WorkerPointNameListValue([new("Collection", "Group", "Point::Suffix")]), sdkBinding: "SetPointNameRefListArg")],
            []);

        var result = adapter.Execute(command);

        Assert.False(result.ExecuteStepReturned);
        Assert.IsType<WorkerArgumentsRejected>(result);
        Assert.Equal("sdk-argument-rejected", result.DiagnosticCode);
        Assert.DoesNotContain("ExecuteStep", calls.Events);
    }
    [Fact]
    public void SpecializedIdentifierCannotFallBackToGenericStringSetter()
    {
        using var calls = new RecordingSdkCalls();
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var command = new WorkerMpCommand(
            "wrong-binding",
            "Wrong Binding",
            [new WorkerMpInputArgument("Chart", WorkerMpValueKind.ChartName, new WorkerTextValue("Chart A"), sdkBinding: "SetStringArg")],
            []);

        var result = adapter.Execute(command);

        Assert.False(result.ExecuteStepReturned);
        Assert.IsType<WorkerArgumentsRejected>(result);
        Assert.Equal("sdk-argument-rejected", result.DiagnosticCode);
        Assert.DoesNotContain(calls.Events, value => value.StartsWith("SetStringArg", StringComparison.Ordinal));
    }
    [Fact]
    public void ContainerValueFamiliesUseExactSdkBindingsAndRoundTripOutputs()
    {
        using var calls = new RecordingSdkCalls();
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var transform = Enumerable.Range(0, 16).Select(value => (double)value).ToArray();
        var command = new WorkerMpCommand(
            "container-values",
            "Container Values",
            [
                new WorkerMpInputArgument("Array", WorkerMpValueKind.DoubleArray, new WorkerDoubleArrayValue([]), sdkBinding: "SetDoubleArrayArg"),
                new WorkerMpInputArgument("Edit", WorkerMpValueKind.EditText, new WorkerStringListValue([]), sdkBinding: "SetEditTextArg"),
                new WorkerMpInputArgument("Transform", WorkerMpValueKind.Transform, new WorkerTransformValue(transform), sdkBinding: "SetTransformArg"),
                new WorkerMpInputArgument("World", WorkerMpValueKind.WorldTransform, new WorkerWorldTransformValue(new(transform), 0), sdkBinding: "SetWorldTransformArg"),
                new WorkerMpInputArgument("Color", WorkerMpValueKind.RgbColor, new WorkerRgbColorValue(0, 127, 255), sdkBinding: "SetColorArg"),
                new WorkerMpInputArgument("File", WorkerMpValueKind.FileReference, new WorkerFileReferenceValue("", false), sdkBinding: "SetFilePathArg"),
                new WorkerMpInputArgument("Angle", WorkerMpValueKind.AngularUnit, new WorkerAngularUnitChoice(WorkerAngularUnitValue.DegreesMinutesSeconds), sdkBinding: "SetAngularUnitsArg"),
                new WorkerMpInputArgument("Distance", WorkerMpValueKind.DistanceUnit, new WorkerDistanceUnitChoice(WorkerDistanceUnitValue.UsSurveyFeet), sdkBinding: "SetDistanceUnitsArg"),
                new WorkerMpInputArgument("Temperature", WorkerMpValueKind.TemperatureUnit, new WorkerTemperatureUnitChoice(WorkerTemperatureUnitValue.Celsius), sdkBinding: "SetTemperatureUnitsArg"),
                new WorkerMpInputArgument("Font", WorkerMpValueKind.Font, new WorkerFontValue("Segoe UI", 12, new(10, 20, 30)), sdkBinding: "SetFontTypeArg")
            ],
            [
                new("Array Result", WorkerMpValueKind.DoubleArray, "GetDoubleArrayArg", ArraySize: 3),
                new("Edit Result", WorkerMpValueKind.EditText, "GetEditTextArg"),
                new("Transform Result", WorkerMpValueKind.Transform, "GetTransformArg"),
                new("World Result", WorkerMpValueKind.WorldTransform, "GetWorldTransformArg"),
                new("File Result", WorkerMpValueKind.FileReference, "GetFilePathArg")
            ]);

        var result = adapter.Execute(command);

        Assert.True(result.MpSucceeded);
        Assert.All(result.OutputValues, output => Assert.True(output.Retrieved));
        Assert.Empty(Assert.IsType<double[]>(calls.ContainerArguments["Array"]));
        Assert.Empty(Assert.IsType<object[]>(calls.ContainerArguments["Edit"]));
        var transformArgument = Assert.IsType<double[,]>(calls.ContainerArguments["Transform"]);
        Assert.Equal(15d, transformArgument[3, 3]);
        Assert.Equal(0, calls.ScaleArguments["World"]);
        Assert.Equal(((byte)0, (byte)127, byte.MaxValue), calls.ColorArguments["Color"]);
        Assert.Equal(("", false), calls.FileArguments["File"]);
        Assert.Equal("Deg:Min:Sec", calls.StringArguments["Angle"]);
        Assert.Equal("US Survey Feet", calls.StringArguments["Distance"]);
        Assert.Equal("Celsius", calls.StringArguments["Temperature"]);
        Assert.Equal(("Segoe UI", (byte)12, (byte)10, (byte)20, (byte)30), calls.FontArgument);
        Assert.Equal([1d, 2d, 3d], (result.OutputValues[0].ReadValue() as WorkerDoubleArrayValue)!.Values);
        Assert.Equal(["A", "", "C"], (result.OutputValues[1].ReadValue() as WorkerStringListValue)!.Values);
        Assert.Equal(15d, (result.OutputValues[2].ReadValue() as WorkerTransformValue)!.Values[15]);
        Assert.Equal(2.5, (result.OutputValues[3].ReadValue() as WorkerWorldTransformValue)!.ScaleFactor);
        Assert.Equal(@"C:\sensitive\model.xit", (result.OutputValues[4].ReadValue() as WorkerFileReferenceValue)!.Path);
        Assert.True((result.OutputValues[4].ReadValue() as WorkerFileReferenceValue)!.EmbeddedFile);
        Assert.True(calls.ContainerGettersReceivedVariantWrapper);
        Assert.Equal(3, calls.DoubleArrayRequestedSizes["Array Result"]);
        Assert.Equal(3, calls.DoubleArrayBufferSizes["Array Result"]);
    }

    [Theory]
    [InlineData("DoubleArray", "GetDoubleArrayArg")]
    [InlineData("EditText", "GetEditTextArg")]
    [InlineData("Transform", "GetTransformArg")]
    [InlineData("WorldTransform", "GetWorldTransformArg")]
    public void MalformedContainerOutputIsReportedAsRetrievalFailure(
        string kindName,
        string binding)
    {
        var kind = Enum.Parse<WorkerMpValueKind>(kindName);
        using var calls = new RecordingSdkCalls { MalformedOutputName = "Result" };
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var command = new WorkerMpCommand(
            "malformed-container",
            "Malformed Container",
            [],
            [new WorkerMpOutputArgument("Result", kind, binding)]);

        var result = adapter.Execute(command);

        var output = Assert.Single(result.OutputValues);
        Assert.False(output.Retrieved);
        Assert.Equal("sdk-output-retrieval-failed", result.DiagnosticCode);
    }

    [Theory]
    [InlineData("DoubleArray", "GetDoubleArrayArg")]
    [InlineData("EditText", "GetEditTextArg")]
    [InlineData("Transform", "GetTransformArg")]
    [InlineData("WorldTransform", "GetWorldTransformArg")]
    [InlineData("FileReference", "GetFilePathArg")]
    public void ContainerGetterFailureDoesNotExposeDefaultLikeValues(
        string kindName,
        string binding)
    {
        using var calls = new RecordingSdkCalls { FailedOutputName = "Result" };
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var command = new WorkerMpCommand(
            "failed-container-getter",
            "Failed Container Getter",
            [],
            [new WorkerMpOutputArgument(
                "Result",
                Enum.Parse<WorkerMpValueKind>(kindName),
                binding)]);

        var result = adapter.Execute(command);

        var output = Assert.Single(result.OutputValues);
        Assert.False(output.Retrieved);
        Assert.Null((output.ReadValue() as WorkerDoubleArrayValue));
        Assert.Null((output.ReadValue() as WorkerStringListValue));
        Assert.Null((output.ReadValue() as WorkerTransformValue));
        Assert.Null((output.ReadValue() as WorkerWorldTransformValue));
        Assert.Null((output.ReadValue() as WorkerFileReferenceValue));
        Assert.Equal("sdk-output-retrieval-failed", result.DiagnosticCode);
    }

    [Fact]
    public void TransformWithWrongDimensionsIsRejectedBeforeExecution()
    {
        using var calls = new RecordingSdkCalls();
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var command = new WorkerMpCommand(
            "bad-transform",
            "Bad Transform",
            [new WorkerMpInputArgument("Transform", WorkerMpValueKind.Transform, new WorkerTransformValue([1d, 2d]), sdkBinding: "SetTransformArg")],
            []);

        var result = adapter.Execute(command);

        Assert.False(result.ExecuteStepReturned);
        Assert.IsType<WorkerArgumentsRejected>(result);
        Assert.Equal("sdk-argument-rejected", result.DiagnosticCode);
        Assert.DoesNotContain("ExecuteStep", calls.Events);
    }

    public static TheoryData<WorkerMpValueKind> AllValueKinds() =>
        [.. Enum.GetValues<WorkerMpValueKind>()];

    [Theory]
    [MemberData(nameof(AllValueKinds))]
    public void AdapterRetrievesExactlyTheSharedRetrievableOutputKinds(WorkerMpValueKind kind)
    {
        using var calls = new RecordingSdkCalls();
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var command = new WorkerMpCommand(
            "output-kind",
            "Output Kind",
            [],
            [new WorkerMpOutputArgument($"{kind} Result", kind,
                kind is WorkerMpValueKind.CollectionItemName or WorkerMpValueKind.CollectionObjectName ? TypedObjectGetter : null)]);

        var result = adapter.Execute(command);

        Assert.True(result.MpSucceeded);
        var output = Assert.Single(result.OutputValues);
        Assert.Equal(kind, output.Kind);
        Assert.Equal(WorkerRetrievableOutputKinds.Contains(kind), output.Retrieved);
        Assert.Equal(output.Retrieved, output.ReadValue() is not null);
    }

    [Fact]
    public void CollectionVectorGroupNameListOutputRetrievesMultipleReferencesInOrder()
    {
        using var calls = new RecordingSdkCalls();
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var command = new WorkerMpCommand(
            "vector-group-list",
            "Vector Group List",
            [],
            [new WorkerMpOutputArgument(
                "Vector Groups",
                WorkerMpValueKind.CollectionVectorGroupNameList,
                "GetCollectionVectorGroupNameRefListArg")]);

        var result = adapter.Execute(command);

        var output = Assert.Single(result.OutputValues);
        Assert.True(output.Retrieved);
        Assert.Null(result.DiagnosticCode);
        Assert.Contains("GetCollectionVectorGroupNameRefListArg:Vector Groups", calls.Events);
        Assert.True(calls.ReferenceGettersReceivedVariantWrapper);
        Assert.Equal(
            [new WorkerCollectionVectorGroupNameValue("Collection A", "Vectors A"),
                new WorkerCollectionVectorGroupNameValue("Collection B", "Vectors B")],
            (output.ReadValue() as WorkerCollectionVectorGroupNameListValue)!.Values);
    }

    [Fact]
    public void EmptyCollectionVectorGroupNameListOutputIsRetrieved()
    {
        using var calls = new RecordingSdkCalls();
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var command = new WorkerMpCommand(
            "empty-vector-group-list",
            "Empty Vector Group List",
            [],
            [new WorkerMpOutputArgument(
                "Empty Vector Groups",
                WorkerMpValueKind.CollectionVectorGroupNameList,
                "GetCollectionVectorGroupNameRefListArg")]);

        var result = adapter.Execute(command);

        var output = Assert.Single(result.OutputValues);
        Assert.True(output.Retrieved);
        Assert.Empty((output.ReadValue() as WorkerCollectionVectorGroupNameListValue)!.Values);
        Assert.Null(result.DiagnosticCode);
    }

    [Theory]
    [InlineData("Vector Groups", "Vector Groups", null)]
    [InlineData("Vector Groups", null, "Vector Groups")]
    [InlineData("Unseparated Vector Groups", null, null)]
    [InlineData("Three Part Vector Groups", null, null)]
    public void UnavailableOrMalformedCollectionVectorGroupNameListFailsAtomically(
        string outputName,
        string? failedOutputName,
        string? malformedOutputName)
    {
        using var calls = new RecordingSdkCalls
        {
            FailedOutputName = failedOutputName,
            MalformedOutputName = malformedOutputName
        };
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        var command = new WorkerMpCommand(
            "failed-vector-group-list",
            "Failed Vector Group List",
            [],
            [new WorkerMpOutputArgument(
                outputName,
                WorkerMpValueKind.CollectionVectorGroupNameList,
                "GetCollectionVectorGroupNameRefListArg")]);

        var result = adapter.Execute(command);

        Assert.True(result.MpSucceeded);
        var output = Assert.Single(result.OutputValues);
        Assert.False(output.Retrieved);
        Assert.IsType<WorkerUnavailableOutput>(output);
        Assert.Null(output.ReadValue() as WorkerCollectionVectorGroupNameListValue);
        Assert.Equal("sdk-output-retrieval-failed", result.DiagnosticCode);
    }

    [Fact]
    public void CollectionVectorGroupNameListMarshalingIsSymmetricWithTheSetter()
    {
        using var calls = new RecordingSdkCalls();
        using var adapter = new SpatialAnalyzerSdkAdapter(calls);
        WorkerCollectionVectorGroupNameValue[] values =
        [
            new("Collection A", "Vectors A"),
            new("Collection B", "Vectors B")
        ];
        var command = new WorkerMpCommand(
            "vector-group-round-trip",
            "Vector Group Round Trip",
            [new WorkerMpInputArgument(
                "Vector Groups to be Set",
                WorkerMpValueKind.CollectionVectorGroupNameList,
                new WorkerCollectionVectorGroupNameListValue(values),
                sdkBinding: "SetCollectionVectorGroupNameRefListArg")],
            [new WorkerMpOutputArgument(
                "Vector Groups",
                WorkerMpValueKind.CollectionVectorGroupNameList,
                "GetCollectionVectorGroupNameRefListArg")]);

        var result = adapter.Execute(command);

        Assert.True(calls.ReferenceSettersReceivedVariantWrapper);
        Assert.True(calls.ReferenceGettersReceivedVariantWrapper);
        Assert.Equal(
            RecordingSdkCalls.VectorGroupReferences,
            calls.ReferenceArguments["Vector Groups to be Set"]);
        Assert.Equal(
            values,
            (Assert.Single(result.OutputValues).ReadValue() as WorkerCollectionVectorGroupNameListValue)!.Values);
    }

    internal sealed partial class RecordingSdkCalls : ISpatialAnalyzerSdkCalls
    {
        public List<string> Events { get; } = [];

        public bool ExecuteStepReturned { get; init; } = true;

        public bool MpResultRetrieved { get; init; } = true;

        public int MpResultCode { get; init; } = 2;

        public static string[] VectorGroupReferences { get; } =
            ["Collection A::Vectors A", "Collection B::Vectors B"];

        public bool ReferenceGettersReceivedVariantWrapper { get; private set; } = true;

        public Func<object, object?>? ReferenceListReply { get; init; }

        public bool ReferenceSettersReceivedVariantWrapper { get; private set; } = true;

        // When true, a reference-list setter that receives no entries returns false: the refusal
        // the licensed sessions recorded for a list of no items. The call is still recorded.
        public bool RefuseEmptyReferenceLists { get; init; }

        public bool ContainerGettersReceivedVariantWrapper { get; private set; } = true;

        public Dictionary<string, object> ContainerArguments { get; } = [];

        public Dictionary<string, string> StringArguments { get; } = [];

        public List<(string Name, double Value)> DoubleArguments { get; } = [];

        public Dictionary<string, (byte Red, byte Green, byte Blue)> ColorArguments { get; } = [];

        public Dictionary<string, (string Path, bool Embedded)> FileArguments { get; } = [];

        public Dictionary<string, double> ScaleArguments { get; } = [];

        public Dictionary<string, int> DoubleArrayRequestedSizes { get; } = [];

        public Dictionary<string, int> DoubleArrayBufferSizes { get; } = [];

        public (string Name, byte Size, byte Red, byte Green, byte Blue)? FontArgument { get; private set; }

        public string? FailedOutputName { get; init; }

        // A getter for this output succeeds with a value the private channel cannot
        // encode: NaN for a double, a string over the frame bound for text.
        public string? UndeliverableOutputName { get; init; }

        public string? MalformedOutputName { get; init; }

        public Dictionary<string, IReadOnlyList<string>> ReferenceArguments { get; } = [];

        // Throw-at-phase hook: the matching call is recorded, then throws Fault.
        // FaultOrdinal selects the Nth setter or getter of the step; FaultStepName,
        // when set, limits the fault to that MP step.
        public SdkFaultPhase? FaultPhase { get; init; }

        public int FaultOrdinal { get; init; } = 1;

        public string? FaultStepName { get; init; }

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2201:Do not raise reserved exception types", Justification = "The fake raises the exact runtime type that COM interop raises for a failed HRESULT.")]
        public Exception Fault { get; init; } = new COMException(
            SensitiveFaultText,
            unchecked((int)0x80010108));

        public const string SensitiveFaultText = @"fault text C:\Sensitive\Customer\part.xit";

        private string? _currentStep;

        private int _setterCount;

        private int _getterCount;

        public bool ConnectEx(string host, ref int statusCode) => true;

        public void SetStep(string stepName)
        {
            _currentStep = stepName;
            _setterCount = 0;
            _getterCount = 0;
            Record($"SetStep:{stepName}");
        }

        public bool SetBoolArg(string name, bool value) => RecordSetter("SetBoolArg", name);

        public bool SetIntegerArg(string name, int value) =>
            RecordSetter("SetIntegerArg", name);

        public bool SetDoubleArg(string name, double value)
        {
            DoubleArguments.Add((name, value));
            return RecordSetter("SetDoubleArg", name);
        }

        public bool SetStringArg(string name, string value)
        {
            StringArguments[name] = value;
            return RecordSetter("SetStringArg", name);
        }

        public bool SetPointNameArg(
            string name,
            string collectionName,
            string groupName,
            string targetName) =>
            RecordSetter("SetPointNameArg", name);

        public bool SetChartNameArg(string name, string chartName) =>
            RecordSetter("SetChartNameArg", name);

        public bool SetCloudNameArg(string name, string cloudName) =>
            RecordSetter("SetCloudNameArg", name);

        public bool SetColInstIdArg(string name, string collectionName, int instrumentId) =>
            RecordSetter("SetColInstIdArg", name);

        public bool SetColInstIdRefListArg(string name, ref object values) =>
            RecordReferenceSetter("SetColInstIdRefListArg", name, values);

        public bool SetColMachineIdArg(string name, string collectionName, int machineId) =>
            RecordSetter("SetColMachineIdArg", name);

        public bool SetCollectionGroupNameRefListArg(string name, ref object values) =>
            RecordReferenceSetter("SetCollectionGroupNameRefListArg", name, values);

        public bool SetCollectionNameArg(string name, string collectionName) =>
            RecordSetter("SetCollectionNameArg", name);

        public bool SetCollectionObjectNameArg2(
            string name,
            string collectionName,
            string objectName,
            string objectType) =>
            RecordStringSetter("SetCollectionObjectNameArg2", name, objectType);

        public bool SetCollectionObjectNameRefListArg(string name, ref object values) =>
            RecordReferenceSetter("SetCollectionObjectNameRefListArg", name, values);

        public bool SetCollectionVectorGroupNameRefListArg(string name, ref object values) =>
            RecordReferenceSetter("SetCollectionVectorGroupNameRefListArg", name, values);

        public bool SetColVectorGroupNameArg(
            string name,
            string collectionName,
            string vectorGroupName) =>
            RecordSetter("SetColVectorGroupNameArg", name);

        public bool SetFrameNameArg(string name, string frameName) =>
            RecordSetter("SetFrameNameArg", name);

        public bool SetPointNameRefListArg(string name, ref object values) =>
            RecordReferenceSetter("SetPointNameRefListArg", name, values);

        public bool SetStringRefListArg(string name, ref object values) =>
            RecordReferenceSetter("SetStringRefListArg", name, values);

        public bool SetVectorGroupNameArg(string name, string vectorGroupName) =>
            RecordSetter("SetVectorGroupNameArg", name);

        public bool SetVectorNameRefListArg(string name, ref object values) =>
            RecordReferenceSetter("SetVectorNameRefListArg", name, values);

        public bool SetViewNameArg(string name, string viewName) =>
            RecordSetter("SetViewNameArg", name);
        public bool SetVectorArg(string name, double x, double y, double z) =>
            RecordSetter("SetVectorArg", name);

        public bool SetToleranceVectorOptionsArg(
            string name,
            bool useHighX,
            double highX,
            bool useHighY,
            double highY,
            bool useHighZ,
            double highZ,
            bool useHighMagnitude,
            double highMagnitude,
            bool useLowX,
            double lowX,
            bool useLowY,
            double lowY,
            bool useLowZ,
            double lowZ,
            bool useLowMagnitude,
            double lowMagnitude) =>
            RecordSetter("SetToleranceVectorOptionsArg", name);

        public bool SetDoubleArrayArg(string name, int arraySize, ref object values)
        {
            var recorded = Unwrap(values);
            Assert.Equal(arraySize, Assert.IsType<double[]>(recorded).Length);
            ContainerArguments[name] = recorded;
            return RecordSetter("SetDoubleArrayArg", name);
        }

        public bool SetEditTextArg(string name, ref object values)
        {
            ContainerArguments[name] = Unwrap(values);
            return RecordSetter("SetEditTextArg", name);
        }

        public bool SetTransformArg(string name, ref object transform)
        {
            ContainerArguments[name] = Unwrap(transform);
            return RecordSetter("SetTransformArg", name);
        }

        public bool SetWorldTransformArg(
            string name,
            ref object transform,
            double scaleFactor)
        {
            ContainerArguments[name] = Unwrap(transform);
            ScaleArguments[name] = scaleFactor;
            return RecordSetter("SetWorldTransformArg", name);
        }

        public bool SetColorArg(string name, byte red, byte green, byte blue)
        {
            ColorArguments[name] = (red, green, blue);
            return RecordSetter("SetColorArg", name);
        }

        public bool SetFilePathArg(string name, string path, bool embeddedFile)
        {
            FileArguments[name] = (path, embeddedFile);
            return RecordSetter("SetFilePathArg", name);
        }

        public bool SetAngularUnitsArg(string name, string angularUnits) =>
            RecordStringSetter("SetAngularUnitsArg", name, angularUnits);

        public bool SetDistanceUnitsArg(string name, string distanceUnits) =>
            RecordStringSetter("SetDistanceUnitsArg", name, distanceUnits);

        public bool SetTemperatureUnitsArg(string name, string temperatureUnits) =>
            RecordStringSetter("SetTemperatureUnitsArg", name, temperatureUnits);

        public bool SetFontTypeArg(
            string name,
            string fontName,
            byte fontSize,
            byte red,
            byte green,
            byte blue)
        {
            FontArgument = (fontName, fontSize, red, green, blue);
            return RecordSetter("SetFontTypeArg", name);
        }

        public bool ExecuteStep()
        {
            Record("ExecuteStep");
            return ExecuteStepReturned;
        }

        public bool GetMPStepResult(ref int resultCode)
        {
            Record("GetMPStepResult");
            resultCode = MpResultCode;
            return MpResultRetrieved;
        }

        public bool GetBoolArg(string name, ref bool value)
        {
            Record($"GetBoolArg:{name}");
            value = true;
            return true;
        }

        public bool GetIntegerArg(string name, ref int value)
        {
            Record($"GetIntegerArg:{name}");
            value = 7;
            return true;
        }

        public bool GetDoubleArg(string name, ref double value)
        {
            Record($"GetDoubleArg:{name}");
            value = name == UndeliverableOutputName ? double.NaN : 1.25;
            return true;
        }

        public bool GetStringArg(string name, ref string value)
        {
            Record($"GetStringArg:{name}");
            if (IsSaVersionRequest)
            {
                // Make a System String with SA Version, as licensed SA 2026.1.0529.7
                // answers it; a null SaVersionText makes the getter return false.
                if (SaVersionText is null)
                {
                    return false;
                }

                value = SaVersionText;
                return true;
            }

            var retrieved = name != FailedOutputName;
            if (retrieved)
            {
                value = name == UndeliverableOutputName
                    ? new string('x', WorkerControlProtocol.MaximumResponseBytes + 1)
                    : "scripted-output";
            }

            return retrieved;
        }

        public string? SaVersionText { get; init; } = Briosa.Worker.Testing.ScriptedSdkPlan.ObservedSaVersionText;

        private bool IsSaVersionRequest =>
            _currentStep == "Make a System String" &&
            StringArguments.TryGetValue("String Content", out var content) &&
            content == "SA Version";

        public bool GetPointNameArg(
            string name,
            ref string collectionName,
            ref string groupName,
            ref string targetName)
        {
            Record($"GetPointNameArg:{name}");
            collectionName = "Collection";
            groupName = "Group";
            targetName = "Point";
            return true;
        }

        public bool GetColInstIdArg(
            string name,
            ref string collectionName,
            ref int instrumentId)
        {
            Record($"GetColInstIdArg:{name}");
            collectionName = "Instruments";
            instrumentId = 17;
            return true;
        }

        public bool GetColInstIdRefListArg(string name, ref object values) =>
            ReturnReferenceList(name, "GetColInstIdRefListArg", ref values,
                "Instruments::17", "Instruments::18::Instrument");

        public bool GetCollectionNameArg(string name, ref string collectionName)
        {
            Record($"GetCollectionNameArg:{name}");
            collectionName = "Collection";
            return true;
        }

        public string SplitNameAnswer { get; set; } = "Object";

        public bool GetCollectionObjectNameArg(
            string name,
            ref string collectionName,
            ref string objectName)
        {
            Record($"GetCollectionObjectNameArg:{name}");
            if (name == FailedOutputName)
            {
                return false;
            }

            collectionName = "Collection";
            objectName = SplitNameAnswer;
            return true;
        }

        public bool GetCollectionObjectNameRefListArg(string name, ref object values) =>
            ReturnReferenceList(name, "GetCollectionObjectNameRefListArg", ref values,
                name.Contains("Unknown", StringComparison.Ordinal)
                    ? "Collection::Object::Future Type,"
                    : name.Contains("Item", StringComparison.Ordinal)
                        ? "Collection::Report::SA Report,"
                        : "Collection::Object::Point Group,");

        public bool GetCollectionVectorGroupNameRefListArg(string name, ref object values) =>
            ReturnReferenceList(name, "GetCollectionVectorGroupNameRefListArg", ref values,
                name.StartsWith("Empty", StringComparison.Ordinal)
                    ? []
                    : name.StartsWith("Unseparated", StringComparison.Ordinal)
                        ? ["Collection A::Vectors A", "Vectors B"]
                        : name.StartsWith("Three Part", StringComparison.Ordinal)
                            ? ["Collection A::Vectors A", "Collection B::Vectors B::Extra"]
                            : VectorGroupReferences);

        public bool GetPointNameRefListArg(string name, ref object values) =>
            ReturnReferenceList(name, "GetPointNameRefListArg", ref values,
                "Collection::Group::Point A", "Collection::Group::Point B");

        public bool GetStringRefListArg(string name, ref object values) =>
            ReturnReferenceList(name, "GetStringRefListArg", ref values, "A", "B");

        public bool GetVectorNameRefListArg(string name, ref object values) =>
            ReturnReferenceList(name, "GetVectorNameRefListArg", ref values,
                "Collection::Vectors::Vector A");
        public bool GetVectorArg(
            string name,
            ref double x,
            ref double y,
            ref double z)
        {
            Record($"GetVectorArg:{name}");
            x = 1;
            y = 2;
            z = 3;
            return true;
        }

        public bool GetToleranceVectorOptionsArg(
            string name,
            ref bool useHighX,
            ref double highX,
            ref bool useHighY,
            ref double highY,
            ref bool useHighZ,
            ref double highZ,
            ref bool useHighMagnitude,
            ref double highMagnitude,
            ref bool useLowX,
            ref double lowX,
            ref bool useLowY,
            ref double lowY,
            ref bool useLowZ,
            ref double lowZ,
            ref bool useLowMagnitude,
            ref double lowMagnitude)
        {
            Record($"GetToleranceVectorOptionsArg:{name}");
            useHighX = true;
            highX = 1;
            useHighY = true;
            highY = 2;
            useHighZ = true;
            highZ = 3;
            useHighMagnitude = true;
            highMagnitude = 4;
            useLowX = false;
            lowX = -1;
            useLowY = false;
            lowY = -2;
            useLowZ = false;
            lowZ = -3;
            useLowMagnitude = false;
            lowMagnitude = -4;
            return true;
        }

        public bool GetDoubleArrayArg(
            string name,
            ref int arraySize,
            ref object values)
        {
            ContainerGettersReceivedVariantWrapper &= values is VariantWrapper;
            DoubleArrayRequestedSizes[name] = arraySize;
            DoubleArrayBufferSizes[name] = values is VariantWrapper wrapper &&
                wrapper.WrappedObject is double[] buffer
                    ? buffer.Length
                    : 0;
            Record($"GetDoubleArrayArg:{name}");
            values = name == MalformedOutputName
                ? new double[] { 1, 2 }
                : new double[] { 1, 2, 3 };
            arraySize = 3;
            return name != FailedOutputName;
        }

        public bool GetEditTextArg(string name, ref object values)
        {
            ContainerGettersReceivedVariantWrapper &= values is VariantWrapper;
            Record($"GetEditTextArg:{name}");
            values = name == MalformedOutputName
                ? new object[] { "A", 2 }
                : new object[] { "A", "", "C" };
            return name != FailedOutputName;
        }

        public bool GetTransformArg(string name, ref object transform)
        {
            ContainerGettersReceivedVariantWrapper &= transform is VariantWrapper;
            Record($"GetTransformArg:{name}");
            transform = name == MalformedOutputName
                ? new double[3, 4]
                : CreateMatrix();
            return name != FailedOutputName;
        }

        public bool GetWorldTransformArg(
            string name,
            ref object transform,
            ref double scaleFactor)
        {
            ContainerGettersReceivedVariantWrapper &= transform is VariantWrapper;
            Record($"GetWorldTransformArg:{name}");
            transform = name == MalformedOutputName
                ? new double[4, 3]
                : CreateMatrix();
            scaleFactor = 2.5;
            return name != FailedOutputName;
        }

        public bool GetFilePathArg(
            string name,
            ref string path,
            ref bool embeddedFile)
        {
            Record($"GetFilePathArg:{name}");
            path = @"C:\sensitive\model.xit";
            embeddedFile = true;
            return name != FailedOutputName;
        }

        public void Dispose()
        {
        }

        private bool RecordReferenceSetter(string method, string name, object values)
        {
            Record($"{method}:{name}");
            ReferenceSettersReceivedVariantWrapper &= values is VariantWrapper;
            if (values is VariantWrapper wrapper)
            {
                values = wrapper.WrappedObject!;
            }

            var entries = ((IEnumerable)values).Cast<object>()
                .Select(value => Assert.IsType<string>(value))
                .ToArray();
            ReferenceArguments[name] = entries;
            return !RefuseEmptyReferenceLists || entries.Length > 0;
        }

        private bool ReturnReferenceList(
            string name,
            string method,
            ref object values,
            params string[] result)
        {
            Record($"{method}:{name}");
            ReferenceGettersReceivedVariantWrapper &= values is VariantWrapper;
            if (ReferenceListReply is { } reply)
            {
                values = reply(values)!;
                return true;
            }

            if (name == MalformedOutputName)
            {
                values = new object[] { 42 };
                return true;
            }

            values = result.Cast<object>().ToArray();
            return name != FailedOutputName;
        }
        private bool RecordStringSetter(string method, string name, string value)
        {
            StringArguments[name] = value;
            return RecordSetter(method, name);
        }

        private static object Unwrap(object value) =>
            value is VariantWrapper wrapper ? wrapper.WrappedObject! : value;

        private static double[,] CreateMatrix()
        {
            var matrix = new double[4, 4];
            for (var index = 0; index < 16; index++)
            {
                matrix[index / 4, index % 4] = index;
            }

            return matrix;
        }

        private bool RecordSetter(string method, string name)
        {
            Record($"{method}:{name}");
            return true;
        }

        private void Record(string value)
        {
            Events.Add(value);
            SdkFaultPhase? phase = value switch
            {
                _ when value.StartsWith("SetStep:", StringComparison.Ordinal) => SdkFaultPhase.SetStep,
                "ExecuteStep" => SdkFaultPhase.ExecuteStep,
                "GetMPStepResult" => SdkFaultPhase.GetMPStepResult,
                _ when value.StartsWith("Set", StringComparison.Ordinal) => SdkFaultPhase.Setter,
                _ when value.StartsWith("Get", StringComparison.Ordinal) => SdkFaultPhase.Getter,
                _ => null
            };
            var ordinal = phase switch
            {
                SdkFaultPhase.Setter => ++_setterCount,
                SdkFaultPhase.Getter => ++_getterCount,
                _ => 1
            };
            if (phase is not null && phase == FaultPhase && ordinal == FaultOrdinal &&
                (FaultStepName is null || FaultStepName == _currentStep))
            {
                throw Fault;
            }
        }
    }

    internal enum SdkFaultPhase
    {
        SetStep,
        Setter,
        ExecuteStep,
        GetMPStepResult,
        Getter
    }
}
#pragma warning restore CA1814
