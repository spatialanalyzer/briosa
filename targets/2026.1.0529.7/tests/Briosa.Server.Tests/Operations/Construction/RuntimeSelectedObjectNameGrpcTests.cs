using System.Runtime.InteropServices;
using Briosa.Server.Operations.ConstructionOperations;
using Briosa.Server.Services;
using Briosa.Server.Workers;
using Briosa.Worker.Control;
using Grpc.Core;
using Api = global::Briosa;

namespace Briosa.Server.Tests;

/// <summary>
/// Make a Collection Object Name - Runtime Select (#543), from the generated client through
/// the gRPC service, the real private control frame and the production worker adapter, to a
/// scripted managed SDK and back.
/// <list type="bullet">
/// <item>After MP success the call returns the one selected object with its collection, its
/// name and its own object type, for a specific object-type filter and for <c>ANY</c>.</item>
/// <item>The type comes only from the SDK's typed answer. When the getter refuses, or its
/// answer has no type, a type outside the object domain, more fields than one object has, or
/// is malformed in another way, the call fails after the completed step. The requested filter
/// is never used as the type, no other getter is tried, and the step is not run again.</item>
/// </list>
/// </summary>
public sealed class RuntimeSelectedObjectNameGrpcTests
{
    private const string Step = "Make a Collection Object Name - Runtime Select";

    private const string Label = "Resultant Collection Object Name";

    private const string TypedGetter = "GetObjectNameArg";

    private const string SplitGetter = "GetCollectionObjectNameArg";

    private const string Prompt = "Select one object";

    // A specific filter and ANY.
    private static readonly Api.ObjectType[] BothFilters = [Api.ObjectType.VectorGroup, Api.ObjectType.Any];

    public static TheoryData<Api.ObjectType> Filters() => [.. BothFilters];

    // Each answer is tried under a specific filter and under ANY. The specific filter is the
    // type a guess would use, so a result of that type would show the filter was used.
    public static TheoryData<string, string, Api.ObjectType> RejectedAnswers()
    {
        (string Answer, string Code)[] answers =
        [
            (string.Empty, "sdk-output-collection-object-collection-missing"),
            (",Selected Vectors,Vector Group,", "sdk-output-collection-object-collection-missing"),
            (" ,Selected Vectors,Vector Group,", "sdk-output-collection-object-collection-missing"),
            ("Parts", "sdk-output-collection-object-name-missing"),
            ("Parts,", "sdk-output-collection-object-name-missing"),
            ("Parts,,Vector Group,", "sdk-output-collection-object-name-missing"),
            // The collection and the bare name, as the two-string getter gives them.
            ("Parts,Selected Vectors", "sdk-output-collection-object-type-omitted"),
            ("Parts,Selected Vectors,", "sdk-output-collection-object-type-omitted"),
            ("Parts,Selected Vectors,,", "sdk-output-collection-object-type-omitted"),
            ("Parts,Selected Vectors,Future Type,", "sdk-output-collection-object-type-unrecognized"),
            ("Parts,Selected Vectors,vector group,", "sdk-output-collection-object-type-unrecognized"),
            ("Parts,Selected Vectors, Vector Group,", "sdk-output-collection-object-type-unrecognized"),
            ("Parts,Selected Vectors,Vector Group ,", "sdk-output-collection-object-type-unrecognized"),
            // ANY is a filter, not the type of an object.
            ("Parts,Selected Vectors,Any,", "sdk-output-collection-object-type-unrecognized"),
            // Item types that are not object types.
            ("Parts,Selected Relationship,Relationship,", "sdk-output-collection-object-type-unrecognized"),
            ("Parts,Selected Report,SA Report,", "sdk-output-collection-object-type-unrecognized"),
            // More fields than one object has: no single reading of collection, name and type.
            ("Parts,Selected,Vectors,Vector Group,", "sdk-output-retrieval-failed"),
            ("Parts,Selected Vectors,Vector Group,Plane,", "sdk-output-retrieval-failed"),
            ("Parts,Selected Vectors,Vector Group,,", "sdk-output-retrieval-failed"),
            ("Parts::Selected Vectors::Vector Group", "sdk-output-collection-object-name-missing")
        ];
        var data = new TheoryData<string, string, Api.ObjectType>();
        foreach (var (answer, code) in answers)
        {
            foreach (var filter in BothFilters)
            {
                data.Add(answer, code, filter);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Filters))]
    public async Task ACompletedSelectionReturnsTheObjectWithItsOwnType(Api.ObjectType filter)
    {
        var worker = new AdapterWorker(ObservedSelection());
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        var result = await Client(host).MakeCollectionObjectNameRuntimeSelectAsync(Request(filter), deadline: Deadline);

        Assert.Equal(
            new Api.CollectionObjectName
            {
                CollectionName = "Parts",
                ObjectName = "Selected Vectors",
                ObjectType = Api.ObjectType.VectorGroup
            },
            result.ResultantCollectionObjectName);
        Assert.Equal((Api.MpExecutionState.Succeeded, 2), (result.Execution.State, result.Execution.MpResultCode));
        Assert.Equal(
            [("resultant_collection_object_name", Api.OutputRetrievalState.Retrieved, string.Empty)],
            result.Execution.OutputRetrievals.Select(static output => (output.FieldName, output.State, output.DiagnosticCode)));
        AssertOneStepReadOnlyWithTheTypedGetter(worker, filter);
        Assert.Equal(
            new WorkerCollectionObjectNameValue("Parts", "Selected Vectors", WorkerObjectTypeValue.VectorGroup),
            Assert.Single(Assert.Single(worker.Results).OutputValues).RequireValue<WorkerCollectionObjectNameValue>());
    }

    [Theory]
    [InlineData("Parts,Selected Plane,Plane,", "Parts", "Selected Plane", Api.ObjectType.Plane)]
    [InlineData("Parts,Selected Plane,Plane", "Parts", "Selected Plane", Api.ObjectType.Plane)]
    [InlineData("Folder::Parts,Selected Points,Point Group,", "Folder::Parts", "Selected Points", Api.ObjectType.PointGroup)]
    public async Task TheTypeIsTheOneTheSdkReturnsUnderAnyFilter(
        string answer, string collectionName, string objectName, Api.ObjectType selectedType)
    {
        // The SDK's answer is not checked against the filter: a specific filter of another
        // type returns the same object as ANY does.
        foreach (var filter in BothFilters)
        {
            var worker = new AdapterWorker(TypedAnswer(SdkGetter.Delivers(answer)));
            var host = await StartAsync(worker).ConfigureAwait(true);
            await using var running = host.ConfigureAwait(true);

            var result = await Client(host).MakeCollectionObjectNameRuntimeSelectAsync(Request(filter), deadline: Deadline);

            Assert.Equal(
                new Api.CollectionObjectName { CollectionName = collectionName, ObjectName = objectName, ObjectType = selectedType },
                result.ResultantCollectionObjectName);
            AssertOneStepReadOnlyWithTheTypedGetter(worker, filter);
        }
    }

    [Theory]
    [MemberData(nameof(RejectedAnswers))]
    public async Task AnAnswerWithoutOneObjectAndItsTypeFailsAfterTheCompletedStep(
        string answer, string diagnosticCode, Api.ObjectType filter)
    {
        var (worker, exception) = await FailsAsync(TypedAnswer(SdkGetter.Delivers(answer)), filter).ConfigureAwait(true);

        AssertOutputRetrievalFailure(exception, diagnosticCode);
        AssertOneStepReadOnlyWithTheTypedGetter(worker, filter);
        Assert.False(Assert.Single(Assert.Single(worker.Results).OutputValues).Retrieved);
    }

    [Theory]
    [InlineData(Api.ObjectType.VectorGroup, 2, Api.MpExecutionState.Succeeded)]
    [InlineData(Api.ObjectType.Any, 2, Api.MpExecutionState.Succeeded)]
    [InlineData(Api.ObjectType.VectorGroup, 4, Api.MpExecutionState.PartialSuccess)]
    [InlineData(Api.ObjectType.Any, 4, Api.MpExecutionState.PartialSuccess)]
    public async Task ARefusedGetterFailsAfterTheCompletedStep(
        Api.ObjectType filter, int mpResultCode, Api.MpExecutionState expectedState)
    {
        var script = TypedAnswer(SdkGetter.Refuses, mpResultCode);
        var (worker, exception) = await FailsAsync(script, filter).ConfigureAwait(true);

        AssertOutputRetrievalFailure(exception, "sdk-output-getter-rejected", expectedState, mpResultCode);
        AssertOneStepReadOnlyWithTheTypedGetter(worker, filter);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AGetterThatReturnsTrueWithoutAnAnswerFails(bool deliversNull)
    {
        var getter = deliversNull ? SdkGetter.Delivers(null) : SdkGetter.LeavesBuffer;
        foreach (var filter in BothFilters)
        {
            var (worker, exception) = await FailsAsync(TypedAnswer(getter), filter).ConfigureAwait(true);

            AssertOutputRetrievalFailure(exception, "sdk-output-collection-object-collection-missing");
            AssertOneStepReadOnlyWithTheTypedGetter(worker, filter);
        }
    }

    [Theory]
    [MemberData(nameof(Filters))]
    public async Task ARefusedTypedGetterIsNotReplacedByTheOtherGetter(Api.ObjectType filter)
    {
        // The two-string getter would deliver a complete, typed value here. It is still not read.
        var script = TypedAnswer(SdkGetter.Refuses);
        script.MethodGetters[(SplitGetter, Label)] = SdkGetter.DeliversBuffers("Parts", "Selected Vectors,Vector Group,");

        var (worker, exception) = await FailsAsync(script, filter).ConfigureAwait(true);

        AssertOutputRetrievalFailure(exception, "sdk-output-getter-rejected");
        AssertOneStepReadOnlyWithTheTypedGetter(worker, filter);
    }

    [Fact]
    public async Task AFaultedGetterStaysAnSdkCallFault()
    {
        var (worker, exception) = await FailsAsync(TypedAnswer(SdkGetter.Throws(ComFault())), Api.ObjectType.Any).ConfigureAwait(true);

        Assert.Equal(StatusCode.DataLoss, exception.StatusCode);
        var error = ErrorOf(exception);
        Assert.Equal(
            (Api.OperationFailureKind.SdkCallFaulted, "sdk-output-getter-faulted", Api.ExecutionDisposition.Completed),
            (error.Kind, error.DiagnosticCode, error.ExecutionDisposition));
        Assert.Equal(Api.ReplayGuidance.DoNotReplay, error.ReplayGuidance);
        AssertOneStepReadOnlyWithTheTypedGetter(worker, Api.ObjectType.Any);
        Assert.DoesNotContain("fault text", exception.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(5)]
    public async Task AStepThatDidNotSucceedReadsNoSelection(int mpResultCode)
    {
        var script = new SdkScript { MpResultCode = mpResultCode };
        script.MethodGetters[(TypedGetter, Label)] = SdkGetter.Delivers("Parts,Selected Vectors,Vector Group,");

        var (worker, exception) = await FailsAsync(script, Api.ObjectType.Any).ConfigureAwait(true);

        Assert.Equal(StatusCode.FailedPrecondition, exception.StatusCode);
        var error = ErrorOf(exception);
        Assert.Equal(
            (Api.OperationFailureKind.MpFailure, "mp-command-failed", Api.ExecutionDisposition.Completed),
            (error.Kind, error.DiagnosticCode, error.ExecutionDisposition));
        Assert.Equal((Api.MpExecutionState.Failed, mpResultCode), (error.MpExecution.State, error.MpExecution.MpResultCode));
        Assert.Equal(
            [.. SetterCalls(Api.ObjectType.Any), "ExecuteStep()", "GetMPStepResult()"],
            Assert.Single(worker.SdkCalls));
    }

    [Fact]
    public void TheOutputIsReadWithTheTypedGetterAndNoAssumedType()
    {
        foreach (var filter in BothFilters)
        {
            var output = Assert.Single(MakeCollectionObjectNameRuntimeSelectOperation.CreateCommand(Request(filter)).OutputArguments);

            Assert.Equal(
                new WorkerMpOutputArgument(Label, WorkerMpValueKind.CollectionObjectName, TypedGetter),
                output);
            Assert.Null(output.ObjectTypeWhenOmitted);
        }

        Assert.Equal(Api.ReplaySafety.Unsafe, MakeCollectionObjectNameRuntimeSelectOperation.Descriptor.ReplaySafety);
    }

    private static async Task<(AdapterWorker Worker, RpcException Exception)> FailsAsync(SdkScript script, Api.ObjectType filter)
    {
        var worker = new AdapterWorker(script);
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);
        var exception = await Assert.ThrowsAsync<RpcException>(
            () => Client(host).MakeCollectionObjectNameRuntimeSelectAsync(Request(filter), deadline: Deadline).ResponseAsync)
            .ConfigureAwait(true);
        return (worker, exception);
    }

    // A failed read keeps the actual MP outcome.
    private static void AssertOutputRetrievalFailure(
        RpcException exception,
        string diagnosticCode,
        Api.MpExecutionState state = Api.MpExecutionState.Succeeded,
        int mpResultCode = 2)
    {
        Assert.Equal(StatusCode.DataLoss, exception.StatusCode);
        var error = ErrorOf(exception);
        Assert.Equal(MakeCollectionObjectNameRuntimeSelectOperation.Descriptor.OperationId, error.OperationId);
        Assert.Equal(
            (Api.OperationFailureKind.OutputRetrievalFailure, diagnosticCode, Api.ExecutionDisposition.Completed),
            (error.Kind, error.DiagnosticCode, error.ExecutionDisposition));
        Assert.Equal(Api.ReplayGuidance.DoNotReplay, error.ReplayGuidance);
        Assert.Equal((state, mpResultCode), (error.MpExecution.State, error.MpExecution.MpResultCode));
        Assert.Equal(
            [("resultant_collection_object_name", Api.OutputRetrievalState.Failed, diagnosticCode)],
            error.MpExecution.OutputRetrievals.Select(static output => (output.FieldName, output.State, output.DiagnosticCode)));
    }

    // One dispatched command, one executed step, and one read of the output: with the typed
    // getter, and never with the two-string getter.
    private static void AssertOneStepReadOnlyWithTheTypedGetter(AdapterWorker worker, Api.ObjectType filter)
    {
        Assert.Equal(MakeCollectionObjectNameRuntimeSelectOperation.Descriptor.OperationId, Assert.Single(worker.Commands).OperationId);
        Assert.Equal(
            [.. SetterCalls(filter), "ExecuteStep()", "GetMPStepResult()", $"{TypedGetter}(\"{Label}\")"],
            Assert.Single(worker.SdkCalls));
    }

    private static string[] SetterCalls(Api.ObjectType filter) =>
    [
        $"SetStep(\"{Step}\")",
        $"SetStringArg(\"User Prompt\", \"{Prompt}\")",
        $"SetObjectTypeArg(\"Object Type\", \"{(filter == Api.ObjectType.Any ? "Any" : "Vector Group")}\")"
    ];

    // One completed selection of a vector group, as the two SDK getters answered for this
    // output in the licensed diagnosis of #543 on SpatialAnalyzer 2024.1.0508.5. Both return
    // true. The two-string getter gives the collection and the bare object name. The one-string
    // getter gives the collection, the name and the type, each followed by a comma. That run
    // compared the getters under the ANY filter; the tests use the same answers under a specific
    // filter too. No licensed run on another release has compared them. The names are test values.
    private static SdkScript ObservedSelection()
    {
        var script = TypedAnswer(SdkGetter.Delivers("Parts,Selected Vectors,Vector Group,"));
        script.MethodGetters[(SplitGetter, Label)] = SdkGetter.DeliversBuffers("Parts", "Selected Vectors");
        return script;
    }

    // Only the typed getter is scripted, so a read with any other getter faults.
    private static SdkScript TypedAnswer(SdkGetter getter, int mpResultCode = 2)
    {
        var script = new SdkScript { MpResultCode = mpResultCode };
        script.MethodGetters[(TypedGetter, Label)] = getter;
        return script;
    }

    private static Api.MakeCollectionObjectNameRuntimeSelectRequest Request(Api.ObjectType filter) =>
        new() { UserPrompt = Prompt, ObjectType = filter };

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2201:Do not raise reserved exception types", Justification = "The script raises the exact runtime type that COM interop raises for a failed HRESULT.")]
    private static COMException ComFault() => new("fault text", unchecked((int)0x80010108));

    private static Api.OperationError ErrorOf(RpcException exception) =>
        Api.OperationError.Parser.ParseFrom(Assert.Single(exception.Trailers,
            entry => entry.Key == GrpcOperationOutcomeMapper.ErrorTrailerName).ValueBytes);

    private static Api.ConstructionOperations.ConstructionOperationsClient Client(GrpcTestHost host) => new(host.Channel);

    private static DateTime Deadline => DateTime.UtcNow.AddSeconds(20);

    private static async Task<GrpcTestHost> StartAsync(AdapterWorker worker) =>
        await GrpcTestHost.StartAsync<ConstructionOperationsService>(worker).ConfigureAwait(true);

    /// <summary>
    /// Takes each command across the real private control frame, runs it through the production
    /// worker adapter against the scripted SDK, and returns the adapter's result across the same
    /// frame, as the supervisor receives it.
    /// </summary>
    private sealed class AdapterWorker(SdkScript script) : IWorkerCommandExecutor
    {
        public List<WorkerMpCommand> Commands { get; } = [];

        public List<IReadOnlyList<string>> SdkCalls { get; } = [];

        // Each execution result as it arrived on the host's side of the control frame.
        public List<WorkerMpExecutionResult> Results { get; } = [];

        public Task<WorkerExecutionOutcome> ExecuteAsync(WorkerMpCommand command, CancellationToken cancellationToken = default)
        {
            var correlationId = Guid.NewGuid();
            var received = RoundTrip(WorkerControlMessage.Execute(correlationId, command)).Command
                ?? throw new InvalidOperationException("The frame carried no command.");
            Commands.Add(received);

            var (result, calls) = ProductionWorkerAdapterRecorder.Execute(received, script);
            SdkCalls.Add(calls);

            var response = RoundTrip(WorkerControlMessage.ExecutionResult(correlationId, new(
                WorkerExecutionResponseStatus.Completed, result,
                new(WorkerConnectionState.Disconnected, WorkerExecutionReadinessState.Unverified,
                    null, 0, 1, "test", DateTimeOffset.UnixEpoch),
                result.DiagnosticCode))).ExecutionResponse
                ?? throw new InvalidOperationException("The frame carried no execution response.");
            Results.Add(response.Execution ?? throw new InvalidOperationException("The response carried no execution."));
            return Task.FromResult(WorkerExecutionOutcome.FromWorkerResponse(response, 1, correlationId));
        }

        private static WorkerControlMessage RoundTrip(WorkerControlMessage message)
        {
            using var stream = new MemoryStream();
            using var channel = new WorkerControlChannel(stream);
            channel.Send(message);
            stream.Position = 0;
            return channel.Receive();
        }
    }
}
