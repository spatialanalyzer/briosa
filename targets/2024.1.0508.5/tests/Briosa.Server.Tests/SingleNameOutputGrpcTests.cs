using Briosa.Server.Operations;
using Briosa.Server.Operations.AnalysisOperations;
using Briosa.Server.Operations.ConstructionOperations;
using Briosa.Server.Operations.EventOperations;
using Briosa.Server.Operations.GdtOperations;
using Briosa.Server.Operations.InstrumentOperations;
using Briosa.Server.Operations.RelationshipOperations;
using Briosa.Server.Operations.UtilityOperations;
using Briosa.Server.Operations.Values;
using Briosa.Server.Operations.Variables;
using Briosa.Server.Operations.VectorOperations;
using Briosa.Server.Services;
using Briosa.Server.Workers;
using Briosa.Worker.Control;
using Grpc.Core;
using Api = global::Briosa;

namespace Briosa.Server.Tests;

// Generated client -> service -> private frames -> production adapter -> managed SDK.
// Give the two methods different replies so a test cannot select the wrong getter and
// still get the expected output. All names and types below are synthetic.
public sealed class SingleNameOutputGrpcTests
{
    private static DateTime Deadline => DateTime.UtcNow.AddSeconds(20);

    private static SdkScript Typed(string label, SdkGetter answer, int code = 2)
    {
        var script = new SdkScript { MpResultCode = code };
        script.MethodGetters[("GetObjectNameArg", label)] = answer;
        script.MethodGetters[("GetCollectionObjectNameArg", label)] = SdkGetter.DeliversBuffers("Parts", "Bare");
        return script;
    }

    private static Api.CollectionObjectName Object(string name, Api.ObjectType type = Api.ObjectType.Any) =>
        new() { CollectionName = "Parts", ObjectName = name, ObjectType = type };

    private static Api.CollectionItemName Item(string name, Api.ItemType type) =>
        new() { CollectionName = "Parts", ItemName = name, ItemType = type };

    private static Api.PointName Point(string name) =>
        new() { CollectionName = "Parts", GroupName = "Points", TargetName = name };

    private static void OneStep(ScriptedAdapterWorker worker, params string[] reads)
    {
        Assert.Single(worker.Commands);
        var calls = Assert.Single(worker.SdkCalls);
        Assert.Single(calls, static call => call == "ExecuteStep()");
        Assert.Equal(["GetMPStepResult()", .. reads],
            calls.Where(static call => call.StartsWith("Get", StringComparison.Ordinal)));
    }

    private static Api.OperationError Failure(RpcException exception, string field, string diagnostic,
        int code = 2, Api.OperationFailureKind kind = Api.OperationFailureKind.OutputRetrievalFailure)
    {
        Assert.Equal(StatusCode.DataLoss, exception.StatusCode);
        var error = Api.OperationError.Parser.ParseFrom(Assert.Single(exception.Trailers,
            entry => entry.Key == GrpcOperationOutcomeMapper.ErrorTrailerName).ValueBytes);
        Assert.Equal((kind, diagnostic, Api.ExecutionDisposition.Completed, Api.ReplayGuidance.DoNotReplay),
            (error.Kind, error.DiagnosticCode, error.ExecutionDisposition, error.ReplayGuidance));
        Assert.Equal(code, error.MpExecution.MpResultCode);
        Assert.Equal(code == 2 ? Api.MpExecutionState.Succeeded : Api.MpExecutionState.PartialSuccess, error.MpExecution.State);
        var failed = Assert.Single(error.MpExecution.OutputRetrievals, row => row.FieldName == field);
        Assert.Equal((Api.OutputRetrievalState.Failed, diagnostic), (failed.State, failed.DiagnosticCode));
        return error;
    }

    // The old SDK method returned true with a collection and bare name during step 57.
    // Only that omission was observed on the 2026 variable. The typed answer here
    // models the separately observed shape of the single-object selector.
    [Theory]
    [InlineData("Parts,Bare,Plane,", Api.ObjectType.Plane, 2)]
    [InlineData("Parts,Bare,Frame", Api.ObjectType.Frame, 4)]
    [InlineData("Parts,Bare,Any,", Api.ObjectType.Any, 2)]
    public async Task VariableReadsItsStoredReferenceOnce(string answer, Api.ObjectType type, int code)
    {
        var worker = new ScriptedAdapterWorker(Typed("Value", SdkGetter.Delivers(answer), code));
        var host = await GrpcTestHost.StartAsync<VariablesService>(worker);
        await using var running = host.ConfigureAwait(true);
        var result = await new Api.Variables.VariablesClient(host.Channel)
            .GetCollectionObjectNameVariableAsync(new() { Name = "Stored" }, deadline: Deadline);

        Assert.Equal(Object("Bare", type), result.Value);
        Assert.Equal(code, result.Execution.MpResultCode);
        Assert.Equal(code == 2 ? Api.MpExecutionState.Succeeded : Api.MpExecutionState.PartialSuccess, result.Execution.State);
        Assert.Equal(Api.OutputRetrievalState.Retrieved, Assert.Single(result.Execution.OutputRetrievals).State);
        Assert.Equal(["SetStep(\"Get Collection Object Name Variable\")", "SetStringArg(\"Name\", \"Stored\")",
            "ExecuteStep()", "GetMPStepResult()", "GetObjectNameArg(\"Value\")"], Assert.Single(worker.SdkCalls));
    }

    [Theory]
    [InlineData("Parts,Bare", "sdk-output-collection-object-type-omitted", 2)]
    [InlineData("Parts,Bare,,", "sdk-output-collection-object-type-omitted", 4)]
    [InlineData("Parts,Bare,Relationship,", "sdk-output-collection-object-type-unrecognized", 2)]
    [InlineData("Parts,Bare,Plane,Other,", "sdk-output-retrieval-failed", 2)]
    [InlineData("Parts,,Plane,", "sdk-output-collection-object-name-missing", 2)]
    [InlineData(null, "sdk-output-getter-rejected", 4)]
    public async Task FailedVariableReadDoesNotGuessOrTryAnotherGetter(string? answer, string diagnostic, int code)
    {
        var script = Typed("Value", answer is null ? SdkGetter.Refuses : SdkGetter.Delivers(answer), code);
        script.MethodGetters[("GetCollectionObjectNameArg", "Value")] = SdkGetter.DeliversBuffers("Parts", "Bare,Plane,");
        var worker = new ScriptedAdapterWorker(script);
        var host = await GrpcTestHost.StartAsync<VariablesService>(worker);
        await using var running = host.ConfigureAwait(true);
        var client = new Api.Variables.VariablesClient(host.Channel);
        var exception = await Assert.ThrowsAsync<RpcException>(() =>
            client.GetCollectionObjectNameVariableAsync(new() { Name = "Stored" }, deadline: Deadline).ResponseAsync);

        var error = Failure(exception, "value", diagnostic, code);
        Assert.Equal("variables.get_collection_object_name_variable", error.OperationId);
        Assert.Equal(Api.ReplaySafety.Safe, error.ReplaySafety);
        OneStep(worker, "GetObjectNameArg(\"Value\")");
    }

    [Fact]
    public async Task ObjectAndFeatureReportingFramesHaveNoInferredType()
    {
        var worker = new ScriptedAdapterWorker(Typed("Reporting Frame", SdkGetter.Delivers("Parts,Reported,Frame,")));
        var host = await GrpcTestHost.StartAsync<AnalysisOperationsService, GdtOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var first = await new Api.AnalysisOperations.AnalysisOperationsClient(host.Channel)
            .GetObjectReportingFrameAsync(new() { ObjectName = Object("Measured", Api.ObjectType.Plane) }, deadline: Deadline);
        var second = await new Api.GdtOperations.GdtOperationsClient(host.Channel)
            .GetFeatureCheckReportingFrameAsync(new() { FeatureCheck = Item("Check", Api.ItemType.FeatureCheck) }, deadline: Deadline);
        Assert.Equal(Object("Reported", Api.ObjectType.Frame), first.ReportingFrame);
        Assert.Equal(first.ReportingFrame, second.ReportingFrame);
        Assert.Equal(2, worker.Commands.Count);
        Assert.All(worker.SdkCalls, calls => Assert.Equal("GetObjectNameArg(\"Reporting Frame\")", calls[^1]));
    }

    [Fact]
    public async Task QueryPreservesTheActualObjectAndTheOtherResults()
    {
        var script = Typed("Resultant Object", SdkGetter.Delivers("Parts,Selected,Surface,"));
        foreach (var label in new[] { "dX", "dY", "dZ", "dMag" })
        {
            script.Getters[label] = SdkGetter.Delivers(1d);
        }

        var worker = new ScriptedAdapterWorker(script);
        var host = await GrpcTestHost.StartAsync<AnalysisOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var result = await new Api.AnalysisOperations.AnalysisOperationsClient(host.Channel)
            .QueryPointToObjectsAsync(new() { PointName = Point("Source"), Objects = { Object("Selected") } }, deadline: Deadline);
        Assert.Equal(Object("Selected", Api.ObjectType.Surface), result.ResultantObject);
        Assert.Equal(1d, result.DMag);
        OneStep(worker, "GetDoubleArg(\"dX\")", "GetDoubleArg(\"dY\")", "GetDoubleArg(\"dZ\")",
            "GetDoubleArg(\"dMag\")", "GetObjectNameArg(\"Resultant Object\")");
    }

    // The CLI relies on this: a retrieved zero distance is present on the wire (#630).
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task QueryAssignsEveryRetrievedDistanceIncludingZero(int code)
    {
        var script = Typed("Resultant Object", SdkGetter.Delivers("Parts,Selected,Surface,"), code);
        foreach (var label in new[] { "dX", "dY", "dZ", "dMag" })
        {
            script.Getters[label] = SdkGetter.Delivers(0d);
        }

        var worker = new ScriptedAdapterWorker(script);
        var host = await GrpcTestHost.StartAsync<AnalysisOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var result = await new Api.AnalysisOperations.AnalysisOperationsClient(host.Channel)
            .QueryPointToObjectsAsync(new() { PointName = Point("Source"), Objects = { Object("Selected") } }, deadline: Deadline);

        Assert.Equal((true, true, true, true), (result.HasDX, result.HasDY, result.HasDZ, result.HasDMag));
        Assert.Equal((0d, 0d, 0d, 0d), (result.DX, result.DY, result.DZ, result.DMag));
        Assert.Equal(Object("Selected", Api.ObjectType.Surface), result.ResultantObject);
        Assert.Equal(["d_x", "d_y", "d_z", "d_mag", "resultant_object"],
            result.Execution.OutputRetrievals.Select(static row => row.FieldName));
        Assert.All(result.Execution.OutputRetrievals, static row =>
            Assert.Equal((Api.OutputRetrievalState.Retrieved, false), (row.State, row.HasDiagnosticCode)));
        OneStep(worker, "GetDoubleArg(\"dX\")", "GetDoubleArg(\"dY\")", "GetDoubleArg(\"dZ\")",
            "GetDoubleArg(\"dMag\")", "GetObjectNameArg(\"Resultant Object\")");
    }

    [Theory]
    [InlineData("Event", Api.ItemType.Event)]
    [InlineData("Any", Api.ItemType.Any)]
    public async Task EventReturnsTheItemLiteralFromTheGetter(string literal, Api.ItemType type)
    {
        var worker = new ScriptedAdapterWorker(Typed("Resultant Item", SdkGetter.Delivers($"Parts,Selected,{literal},")));
        var host = await GrpcTestHost.StartAsync<EventOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var result = await new Api.EventOperations.EventOperationsClient(host.Channel)
            .GetIthEventFromEventRefListAsync(new() { EventList = { Item("Selected", Api.ItemType.Any) } }, deadline: Deadline);
        Assert.Equal(Item("Selected", type), result.ResultantItem);
        OneStep(worker, "GetObjectNameArg(\"Resultant Item\")");
    }

    [Theory]
    [InlineData("Feature Check", Api.ItemType.FeatureCheck)]
    [InlineData("Relationship", Api.ItemType.Relationship)]
    public async Task TrappingUsesItemTypesAlongsideTheInstrument(string literal, Api.ItemType type)
    {
        var script = Typed("Relationship / Feature Check Name", SdkGetter.Delivers($"Parts,Focus,{literal}"));
        script.Getters["Trapping Active?"] = SdkGetter.Delivers(true);
        script.Getters["Instrument ID"] = SdkGetter.DeliversBuffers("Trackers", 4);
        var worker = new ScriptedAdapterWorker(script);
        var host = await GrpcTestHost.StartAsync<InstrumentOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var result = await new Api.InstrumentOperations.InstrumentOperationsClient(host.Channel)
            .GetCurrentTrappingStatusAsync(new(), deadline: Deadline);
        Assert.True(result.Status.Active);
        Assert.Equal(Item("Focus", type), result.Status.FocusedItem);
        Assert.Equal(4, result.Status.Instrument.InstrumentId);
        OneStep(worker, "GetBoolArg(\"Trapping Active?\")", "GetObjectNameArg(\"Relationship / Feature Check Name\")",
            "GetColInstIdArg(\"Instrument ID\")");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task AReportedInstrumentWithABlankCollectionCannotBeReusedAsAnInput(string collection)
    {
        var script = Typed("Relationship / Feature Check Name", SdkGetter.Delivers("Parts,Focus,Relationship"));
        script.Getters["Trapping Active?"] = SdkGetter.Delivers(true);
        script.Getters["Instrument ID"] = SdkGetter.DeliversBuffers(collection, 0);
        var worker = new ScriptedAdapterWorker(script);
        var host = await GrpcTestHost.StartAsync<InstrumentOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var result = await new Api.InstrumentOperations.InstrumentOperationsClient(host.Channel)
            .GetCurrentTrappingStatusAsync(new(), deadline: Deadline);

        var instrument = result.Status.Instrument;
        Assert.True(instrument.HasCollectionName);
        Assert.Equal(collection, instrument.CollectionName);
        Assert.True(instrument.HasInstrumentId);
        Assert.Equal(0, instrument.InstrumentId);
        var refusal = Assert.Throws<RequestFieldViolation>(() =>
            CollectionInstrumentIdMapper.Required(instrument, "instrument"));
        Assert.Equal("instrument.collection_name", refusal.FieldPath);
        Assert.Equal(Api.RequestFieldConstraint.NotBlank, refusal.Constraint);
        OneStep(worker, "GetBoolArg(\"Trapping Active?\")", "GetObjectNameArg(\"Relationship / Feature Check Name\")",
            "GetColInstIdArg(\"Instrument ID\")");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MirrorConstructionNeverRepeatsAfterAGetterFault(bool fault)
    {
        var getter = fault ? SdkGetter.Throws(new InvalidOperationException("private fault")) : SdkGetter.Delivers("Parts,Mirror,Plane,");
        var worker = new ScriptedAdapterWorker(Typed("Mirror Plane", getter));
        var host = await GrpcTestHost.StartAsync<InstrumentOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var client = new Api.InstrumentOperations.InstrumentOperationsClient(host.Channel);
        var request = new Api.ConstructMirrorFromTwoPointsRequest
        {
            Instrument = new() { CollectionName = "Trackers", InstrumentId = 3 },
            PointMeasuredDirectly = Point("Direct"),
            PointMeasuredThroughMirror = Point("Reflected"),
            SendMirrorToInstrument = false
        };

        if (fault)
        {
            var exception = await Assert.ThrowsAsync<RpcException>(() =>
                client.ConstructMirrorFromTwoPointsAsync(request, deadline: Deadline).ResponseAsync);
            var error = Failure(exception, "mirror_plane", "sdk-output-getter-faulted", kind: Api.OperationFailureKind.SdkCallFaulted);
            Assert.Equal(Api.ReplaySafety.Unsafe, error.ReplaySafety);
            Assert.DoesNotContain("private fault", exception.ToString(), StringComparison.Ordinal);
        }
        else
        {
            var result = await client.ConstructMirrorFromTwoPointsAsync(request, deadline: Deadline);
            Assert.Equal(Object("Mirror", Api.ObjectType.Plane), result.MirrorPlane);
        }

        OneStep(worker, "GetObjectNameArg(\"Mirror Plane\")");
    }

    [Fact]
    public async Task RelationshipFramesAndGeometryKeepTheirOwnLabelsAndTypes()
    {
        var script = Typed("Reporting Frame", SdkGetter.Delivers("Parts,Reported,Frame,"));
        script.MethodGetters[("GetObjectNameArg", "Measured Geometry")] = SdkGetter.Delivers("Parts,Measured,Sphere,");
        script.MethodGetters[("GetObjectNameArg", "Nominal Geometry")] = SdkGetter.Delivers("Parts,Nominal,Cylinder,");
        script.MethodGetters[("GetObjectNameArg", "Reference Frame")] = SdkGetter.Delivers("Parts,Reference,Frame,");
        foreach (var label in new[] { "Delta X", "Delta Y", "Delta Z", "Delta Magnitude" })
        {
            script.Getters[label] = SdkGetter.Delivers(1d);
        }

        var worker = new ScriptedAdapterWorker(script);
        var host = await GrpcTestHost.StartAsync<RelationshipOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var client = new Api.RelationshipOperations.RelationshipOperationsClient(host.Channel);
        var reporting = await client.GetRelationshipReportingFrameAsync(new() { RelationshipName = Object("Relation") }, deadline: Deadline);
        var measured = await client.GetGeomRelationshipMeasuredGeometryAsync(new() { RelationshipName = Object("Relation") }, deadline: Deadline);
        var nominal = await client.GetGeomRelationshipNominalGeometryAsync(new() { RelationshipName = Object("Relation") }, deadline: Deadline);
        var stats = await client.GetPointToPointRelationshipStatisticsAsync(
            new() { RelationshipName = Item("Relation", Api.ItemType.Relationship) }, deadline: Deadline);
        Assert.Equal(Object("Reported", Api.ObjectType.Frame), reporting.ReportingFrame);
        Assert.Equal(Object("Measured", Api.ObjectType.Sphere), measured.MeasuredGeometry);
        Assert.Equal(Object("Nominal", Api.ObjectType.Cylinder), nominal.NominalGeometry);
        Assert.Equal(Object("Reference", Api.ObjectType.Frame), stats.ReferenceFrame);
        Assert.Equal(4, worker.Commands.Count);
        Assert.Equal(["GetObjectNameArg(\"Reporting Frame\")", "GetObjectNameArg(\"Measured Geometry\")",
            "GetObjectNameArg(\"Nominal Geometry\")", "GetObjectNameArg(\"Reference Frame\")"],
            worker.SdkCalls.Select(static calls => calls[^1]));
    }

    private static SdkScript PipeScript(int failedPipe, int code = 2)
    {
        var script = new SdkScript { MpResultCode = code };
        for (var i = 1; i <= 2; i++)
        {
            var prefix = i == 1 ? "Pipe 1 - " : "Pipe 2 - ";
            script.MethodGetters[("GetObjectNameArg", prefix + "Object Name")] =
                SdkGetter.Delivers(i == failedPipe ? "Parts,Bare" : i == 1 ? "Parts,First,Cloud," : "Parts,Second,Cylinder,");
            foreach (var label in new[] { "Inner Diameter", "Outer Diameter", "Cut Begin", "Cut End" })
            {
                script.Getters[prefix + label] = SdkGetter.Delivers((double)i);
            }
        }

        return script;
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void AnUnencodableDiameterWithholdsThePipeGetterReasonsButPreservesCompletion(int code)
    {
        var command = GetPipeRelationshipPropertiesOperation.CreateCommand(
            new() { RelationshipItem = Item("R", Api.ItemType.Relationship) });
        var script = PipeScript(1, code);
        script.Getters["Pipe 2 - Outer Diameter"] = SdkGetter.Delivers(double.NaN);
        var (execution, calls) = ProductionWorkerAdapterRecorder.Execute(command, script);

        Assert.Single(calls, call => call == "ExecuteStep()");
        var missing = Assert.Single(execution.OutputValues, output => !output.Retrieved);
        Assert.Equal("Pipe 1 - Object Name", missing.Name);
        Assert.Equal("sdk-output-collection-object-type-omitted", missing.DiagnosticCode);

        var delivered = GrpcOperationOutcomeMapperTests.ThroughBoundedDelivery(execution);
        var outcome = WorkerExecutionOutcome.FromWorkerResponse(delivered, 1, Guid.NewGuid());
        var exception = Assert.Throws<RpcException>(() => GrpcOperationOutcomeMapper.RequireSuccess(
            outcome, command.OperationId, GetPipeRelationshipPropertiesOperation.Descriptor.ReplaySafety,
            GetPipeRelationshipPropertiesOperation.OutputContracts, callerDeadlineExceeded: false));
        Assert.Equal(StatusCode.DataLoss, exception.StatusCode);
        var error = Api.OperationError.Parser.ParseFrom(Assert.Single(exception.Trailers,
            entry => entry.Key == GrpcOperationOutcomeMapper.ErrorTrailerName).ValueBytes);
        Assert.Equal(Api.OperationFailureKind.OutputRetrievalFailure, error.Kind);
        Assert.Equal("worker-output-encoding-rejected", error.DiagnosticCode);
        Assert.Equal(Api.ExecutionDisposition.Completed, error.ExecutionDisposition);
        Assert.Equal(Api.ReplayGuidance.DoNotReplay, error.ReplayGuidance);
        Assert.Equal(code, error.MpExecution.MpResultCode);
        // Both pipe names and their eight scalars, each named once.
        Assert.Equal(["pipe_1_object_name", "pipe_1_inner_diameter", "pipe_1_outer_diameter", "pipe_1_cut_begin",
            "pipe_1_cut_end", "pipe_2_object_name", "pipe_2_inner_diameter", "pipe_2_outer_diameter",
            "pipe_2_cut_begin", "pipe_2_cut_end"], error.MpExecution.OutputRetrievals.Select(static row => row.FieldName));
        Assert.All(error.MpExecution.OutputRetrievals, row =>
        {
            Assert.Equal(Api.OutputRetrievalState.Failed, row.State);
            Assert.False(row.HasDiagnosticCode);
        });
    }

    [Theory]
    [InlineData("Parts,Second,Future,", "sdk-output-collection-object-type-unrecognized", 2)]
    [InlineData("Parts,,Plane,", "sdk-output-collection-object-name-missing", 4)]
    [InlineData(",Second,Cloud,", "sdk-output-collection-object-collection-missing", 2)]
    [InlineData("Parts,Second,Cloud,Extra,", "sdk-output-retrieval-failed", 4)]
    [InlineData(null, "sdk-output-getter-rejected", 4)]
    public async Task TwoUnusableNamesKeepSeparateDiagnosticsAcrossThePrivateChannel(string? second, string expected, int code)
    {
        var script = PipeScript(1, code);
        script.MethodGetters[("GetObjectNameArg", "Pipe 2 - Object Name")] =
            second is null ? SdkGetter.Refuses : SdkGetter.Delivers(second);
        var worker = new ScriptedAdapterWorker(script);
        var host = await GrpcTestHost.StartAsync<RelationshipOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var client = new Api.RelationshipOperations.RelationshipOperationsClient(host.Channel);
        var exception = await Assert.ThrowsAsync<RpcException>(() =>
            client.GetPipeRelationshipPropertiesAsync(new() { RelationshipItem = Item("R", Api.ItemType.Relationship) },
                deadline: Deadline).ResponseAsync);
        var error = Failure(exception, "pipe_1_object_name", "sdk-output-collection-object-type-omitted", code);
        var failed = error.MpExecution.OutputRetrievals.Where(row => row.State == Api.OutputRetrievalState.Failed);
        Assert.Equal(["pipe_1_object_name", "pipe_2_object_name"], failed.Select(row => row.FieldName));
        var last = Assert.Single(error.MpExecution.OutputRetrievals, row => row.FieldName == "pipe_2_object_name");
        Assert.Equal(expected, last.DiagnosticCode);
        Assert.Equal(8, error.MpExecution.OutputRetrievals.Count(row => row.State == Api.OutputRetrievalState.Retrieved));
        var calls = Assert.Single(worker.SdkCalls);
        Assert.Single(calls, call => call == "ExecuteStep()");
        Assert.Equal(2, calls.Count(call => call.StartsWith("GetObjectNameArg(", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task AGetterFaultPreservesTheOtherNameFailure()
    {
        var script = PipeScript(1);
        script.MethodGetters[("GetObjectNameArg", "Pipe 2 - Object Name")] =
            SdkGetter.Throws(new InvalidOperationException("private SDK detail"));
        var worker = new ScriptedAdapterWorker(script);
        var host = await GrpcTestHost.StartAsync<RelationshipOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var client = new Api.RelationshipOperations.RelationshipOperationsClient(host.Channel);
        var exception = await Assert.ThrowsAsync<RpcException>(() =>
            client.GetPipeRelationshipPropertiesAsync(new() { RelationshipItem = Item("R", Api.ItemType.Relationship) },
                deadline: Deadline).ResponseAsync);
        var error = Failure(exception, "pipe_2_object_name", "sdk-output-getter-faulted", kind: Api.OperationFailureKind.SdkCallFaulted);
        var first = Assert.Single(error.MpExecution.OutputRetrievals, row => row.FieldName == "pipe_1_object_name");
        Assert.Equal("sdk-output-collection-object-type-omitted", first.DiagnosticCode);
        Assert.Single(Assert.Single(worker.SdkCalls), call => call == "ExecuteStep()");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task BothPipesAreReadOnceAndEachKeepsItsOwnOutcome(int failedPipe)
    {
        var worker = new ScriptedAdapterWorker(PipeScript(failedPipe));
        var host = await GrpcTestHost.StartAsync<RelationshipOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var client = new Api.RelationshipOperations.RelationshipOperationsClient(host.Channel);
        var request = new Api.GetPipeRelationshipPropertiesRequest { RelationshipName = Object("Relation") };
        if (failedPipe == 0)
        {
            var result = await client.GetPipeRelationshipPropertiesAsync(request, deadline: Deadline);
            Assert.Equal(Object("First", Api.ObjectType.Cloud), result.Pipe1ObjectName);
            Assert.Equal(Object("Second", Api.ObjectType.Cylinder), result.Pipe2ObjectName);
        }
        else
        {
            var exception = await Assert.ThrowsAsync<RpcException>(() =>
                client.GetPipeRelationshipPropertiesAsync(request, deadline: Deadline).ResponseAsync);
            var field = failedPipe == 1 ? "pipe_1_object_name" : "pipe_2_object_name";
            var error = Failure(exception, field, "sdk-output-collection-object-type-omitted");
            Assert.Equal(10, error.MpExecution.OutputRetrievals.Count);
            Assert.All(error.MpExecution.OutputRetrievals.Where(row => row.FieldName != field),
                row => Assert.Equal(Api.OutputRetrievalState.Retrieved, row.State));
        }

        var calls = Assert.Single(worker.SdkCalls);
        Assert.Single(calls, static call => call == "ExecuteStep()");
        Assert.Equal(["GetObjectNameArg(\"Pipe 1 - Object Name\")", "GetObjectNameArg(\"Pipe 2 - Object Name\")"],
            calls.Where(static call => call.Contains("ObjectNameArg(\"Pipe", StringComparison.Ordinal)));
    }

    // Bare names remain supported for precisely the six outputs with reviewed defaults.
    [Fact]
    public async Task WorkingFrameAndUniqueNameRetainTheirDifferentDefaults()
    {
        var script = new SdkScript();
        script.Getters["Frame Name"] = SdkGetter.Delivers("Active");
        script.Getters["Collection Name"] = SdkGetter.Delivers("Parts");
        script.MethodGetters[("GetCollectionObjectNameArg", "Working Frame")] = SdkGetter.DeliversBuffers("Parts", "Active");
        script.MethodGetters[("GetCollectionObjectNameArg", "Collection Object Name")] = SdkGetter.DeliversBuffers("Parts", "Unique");
        var worker = new ScriptedAdapterWorker(script);
        var host = await GrpcTestHost.StartAsync<UtilityOperationsService, ConstructionOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var frame = await new Api.UtilityOperations.UtilityOperationsClient(host.Channel)
            .GetWorkingFramePropertiesAsync(new(), deadline: Deadline);
        var unique = await new Api.ConstructionOperations.ConstructionOperationsClient(host.Channel)
            .MakeCollectionObjectNameEnsureUniqueAsync(new() { CollectionObjectName = Object("Taken", Api.ObjectType.Sphere) }, deadline: Deadline);
        Assert.Equal(Object("Active", Api.ObjectType.Frame), frame.WorkingFrame);
        Assert.Equal(Object("Unique"), unique.CollectionObjectName);
        Assert.Equal(2, worker.Commands.Count);
    }

    [Theory]
    [InlineData("Projected,")]
    [InlineData("Projected,,")]
    [InlineData("Projected, ")]
    public async Task AnEmptyTypeSuffixCannotSelectTheBareNameDefault(string name)
    {
        var script = new SdkScript();
        script.MethodGetters[("GetCollectionObjectNameArg", "Projection Plane Name")] = SdkGetter.DeliversBuffers("Parts", name);
        var worker = new ScriptedAdapterWorker(script);
        var host = await GrpcTestHost.StartAsync<RelationshipOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var client = new Api.RelationshipOperations.RelationshipOperationsClient(host.Channel);
        var exception = await Assert.ThrowsAsync<RpcException>(() =>
            client.GetGeomRelationshipProjectionPlaneAsync(new() { RelationshipName = Object("Relation") },
                deadline: Deadline).ResponseAsync);

        Failure(exception, "projection_plane_name", "sdk-output-collection-object-type-unrecognized");
        OneStep(worker, "GetCollectionObjectNameArg(\"Projection Plane Name\")");
    }

    [Fact]
    public async Task ProjectionAndAutoVectorDefaultsApplyOnlyToTheirRespectiveBareNames()
    {
        var script = new SdkScript();
        script.MethodGetters[("GetCollectionObjectNameArg", "Projection Plane Name")] = SdkGetter.DeliversBuffers("Parts", "Projected");
        script.MethodGetters[("GetCollectionObjectNameArg", "Auto Vectors Nominal (AVN) - Name")] = SdkGetter.DeliversBuffers("Parts", "Nominal");
        script.MethodGetters[("GetCollectionObjectNameArg", "Auto Vectors Fit (AVF) - Name")] = SdkGetter.DeliversBuffers("Parts", "Fit");
        script.Getters["Auto Vectors Nominal (AVN) - Enabled?"] = SdkGetter.Delivers(true);
        script.Getters["Auto Vectors Fit (AVF) - Enabled?"] = SdkGetter.Delivers(true);
        script.Getters["Points Type"] = SdkGetter.Delivers("Points");
        var worker = new ScriptedAdapterWorker(script);
        var host = await GrpcTestHost.StartAsync<RelationshipOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var client = new Api.RelationshipOperations.RelationshipOperationsClient(host.Channel);
        var plane = await client.GetGeomRelationshipProjectionPlaneAsync(new() { RelationshipName = Object("Relation") }, deadline: Deadline);
        var vectors = await client.GetGeomRelationshipAutoVectorsAsync(new() { RelationshipName = Object("Relation") }, deadline: Deadline);
        Assert.Equal(Object("Projected", Api.ObjectType.Plane), plane.ProjectionPlaneName);
        Assert.Equal(Object("Nominal", Api.ObjectType.VectorGroup), vectors.AutoVectorsNominalName);
        Assert.Equal(Object("Fit", Api.ObjectType.VectorGroup), vectors.AutoVectorsFitName);
        Assert.Equal(2, worker.Commands.Count);
    }

    [Fact]
    public async Task VectorListUsesItsOwnGroupDefault()
    {
        var script = new SdkScript();
        script.MethodGetters[("GetCollectionObjectNameArg", "Vector Group Name")] = SdkGetter.DeliversBuffers("Parts", "Arrows");
        script.Getters["Vector Name"] = SdkGetter.Delivers("Arrow");
        script.Getters["Magnitude"] = SdkGetter.Delivers(1d);
        foreach (var label in new[] { "Begin in Working", "End in Working", "Total Delta in Working", "ijk Unit Vector in Working" })
        {
            script.Getters[label] = SdkGetter.DeliversBuffers(1d, 2d, 3d);
        }

        var worker = new ScriptedAdapterWorker(script);
        var host = await GrpcTestHost.StartAsync<VectorOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var result = await new Api.VectorOperations.VectorOperationsClient(host.Channel)
            .GetIthVectorFromVectorNameRefListAsync(new()
            {
                VectorNameList = { new Api.VectorName { CollectionName = "Parts", GroupName = "Arrows", Name = "Arrow" } }
            }, deadline: Deadline);
        Assert.Equal(Object("Arrows", Api.ObjectType.VectorGroup), result.VectorGroupName);
        Assert.Equal("Arrow", result.VectorName);
        Assert.Single(worker.Commands);
    }
}
