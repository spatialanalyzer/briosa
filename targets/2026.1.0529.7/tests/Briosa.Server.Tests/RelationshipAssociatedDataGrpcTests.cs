using System.Runtime.InteropServices;
using Briosa.Server.Operations.RelationshipOperations;
using Briosa.Server.Services;
using Briosa.Server.Workers;
using Briosa.Worker.Control;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Api = global::Briosa;

namespace Briosa.Server.Tests;

/// <summary>
/// Set and Get Relationship Associated Data, from the generated client through the gRPC
/// service, the real private control frame and the production worker adapter, to a scripted
/// managed SDK and back.
/// <list type="bullet">
/// <item>Set sends the setter of each list the request holds, in MP order, and skips the
/// setter of each list it omits. A request without any list, or with a list that is present
/// but has no entries, fails before dispatch.</item>
/// <item>Get tells a list getter that returned false from one that returned a value the
/// worker could not decode, in the private worker result only. Both still fail the public
/// call: neither is reported as an empty list.</item>
/// <item>One reviewed pattern can return a result on explicit opt-in. After MP code 2, with a relationship
/// type and at least one individual point, the three object list getters each returned false.
/// The result holds the type and the points, leaves the three lists empty and reports each
/// of them as failed, with its own code. Every other pattern fails as before.</item>
/// </list>
/// </summary>
public sealed class RelationshipAssociatedDataGrpcTests
{
    // The private reasons, by name.
    private const string GetterRefused = nameof(WorkerUnavailableOutputReason.GetterRefused);
    private const string ValueMalformed = nameof(WorkerUnavailableOutputReason.ValueMalformed);
    private const string SdkCallFaulted = nameof(WorkerUnavailableOutputReason.SdkCallFaulted);

    // The code of each refused getter in the reviewed result, and of no failure.
    private const string RefusedCode = "sdk-output-getter-refused";

    private static readonly string[] ListFields = ["individual_points", "point_groups", "point_clouds", "objects"];

    private static readonly string[] ListLabels = ["Individual Points", "Point Groups", "Point Clouds", "Objects"];

    // What the worker sends for each list of Request(mask): labels, setters, entry text and order.
    private static readonly string[] ListSetterCalls =
    [
        "SetPointNameRefListArg(\"Individual Points\", [\"Points::Group A::P2\", \"Points::Group A::P1\"])",
        "SetCollectionObjectNameRefListArg(\"Point Groups\", [\"Groups::G1::Point Group\"])",
        "SetCollectionObjectNameRefListArg(\"Point Clouds\", [\"Clouds::C1::Cloud\"])",
        "SetCollectionObjectNameRefListArg(\"Objects\", [\"Objects::O2::Plane\", \"Objects::O1::Sphere\"])"
    ];

    private const string RelationshipSetterCall =
        "SetCollectionObjectNameArg2(\"Relationship Name\", \"Relationships\", \"R1\", \"Relationship\")";

    public static TheoryData<int, bool?> ListCombinations()
    {
        var data = new TheoryData<int, bool?>();
        for (var mask = 1; mask < 16; mask++)
        {
            foreach (var flag in new bool?[] { null, true, false })
            {
                data.Add(mask, flag);
            }
        }

        return data;
    }

    public static TheoryData<int, int> PresentEmptyLists()
    {
        var data = new TheoryData<int, int>();
        for (var empty = 0; empty < 4; empty++)
        {
            for (var others = 0; others < 16; others++)
            {
                if ((others & (1 << empty)) == 0)
                {
                    data.Add(empty, others);
                }
            }
        }

        return data;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task SetWithOneListSendsThatListSetterAndNoOther(int list)
    {
        var worker = new AdapterWorker(new SdkScript());
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        var result = await Client(host).SetRelationshipAssociatedDataAsync(SetRequest(1 << list), deadline: Deadline);

        Assert.Equal(Api.MpExecutionState.Succeeded, result.Execution.State);
        Assert.Equal(
            [
                "SetStep(\"Set Relationship Associated Data\")",
                RelationshipSetterCall,
                ListSetterCalls[list],
                "SetBoolArg(\"Ignore Empty Arguments?\", true)",
                "ExecuteStep()",
                "GetMPStepResult()"
            ],
            Assert.Single(worker.SdkCalls));
        foreach (var other in ListLabels.Where((_, index) => index != list))
        {
            Assert.DoesNotContain(worker.SdkCalls[0], call => call.Contains($"\"{other}\"", StringComparison.Ordinal));
        }
    }

    [Theory]
    [MemberData(nameof(ListCombinations))]
    public async Task SetSendsEverySuppliedListInMpOrderAndSkipsEveryOmittedList(int mask, bool? ignoreEmpty)
    {
        var worker = new AdapterWorker(new SdkScript());
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        await Client(host).SetRelationshipAssociatedDataAsync(SetRequest(mask, ignoreEmpty), deadline: Deadline);

        // An omitted flag is sent as true, as before; an explicit value is sent as given.
        string[] expected =
        [
            "SetStep(\"Set Relationship Associated Data\")",
            RelationshipSetterCall,
            .. ListSetterCalls.Where((_, index) => (mask & (1 << index)) != 0),
            $"SetBoolArg(\"Ignore Empty Arguments?\", {(ignoreEmpty ?? true ? "true" : "false")})",
            "ExecuteStep()",
            "GetMPStepResult()"
        ];
        Assert.Equal(expected, Assert.Single(worker.SdkCalls));

        // The command that crossed the control frame names the same arguments and bindings.
        var command = Assert.Single(worker.Commands);
        Assert.Equal(SetRelationshipAssociatedDataOperation.Descriptor.OperationId, command.OperationId);
        (string, WorkerMpValueKind, string?)[] arguments =
        [
            ("Relationship Name", WorkerMpValueKind.CollectionItemName, "SetCollectionObjectNameArg2"),
            .. new (string, WorkerMpValueKind, string?)[]
            {
                ("Individual Points", WorkerMpValueKind.PointNameList, "SetPointNameRefListArg"),
                ("Point Groups", WorkerMpValueKind.CollectionObjectNameList, "SetCollectionObjectNameRefListArg"),
                ("Point Clouds", WorkerMpValueKind.CollectionObjectNameList, "SetCollectionObjectNameRefListArg"),
                ("Objects", WorkerMpValueKind.CollectionObjectNameList, "SetCollectionObjectNameRefListArg")
            }.Where((_, index) => (mask & (1 << index)) != 0),
            ("Ignore Empty Arguments?", WorkerMpValueKind.Logical, "SetBoolArg")
        ];
        Assert.Equal(arguments, command.InputArguments.Select(static argument => (argument.Name, argument.Kind, argument.SdkBinding)));
        Assert.Empty(command.OutputArguments);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SetWithoutAnyListFailsBeforeDispatch(bool? ignoreEmpty)
    {
        var worker = new AdapterWorker(new SdkScript());
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        // Any one list suffices. This constraint belongs to the whole request.
        await AssertRejectedBeforeDispatchAsync(worker,
            () => Client(host).SetRelationshipAssociatedDataAsync(SetRequest(0, ignoreEmpty), deadline: Deadline).ResponseAsync)
            .ConfigureAwait(true);
    }

    [Theory]
    [MemberData(nameof(PresentEmptyLists))]
    public async Task SetWithAPresentListWithoutEntriesFailsBeforeDispatch(int empty, int others)
    {
        var worker = new AdapterWorker(new SdkScript());
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);
        var request = SetRequest(others);
        switch (empty)
        {
            case 0: request.IndividualPoints = new(); break;
            case 1: request.PointGroups = new(); break;
            case 2: request.PointClouds = new(); break;
            default: request.Objects = new(); break;
        }

        // The first empty list in MP order is the one reported; here there is only one.
        await AssertRejectedBeforeDispatchAsync(worker,
            () => Client(host).SetRelationshipAssociatedDataAsync(request, deadline: Deadline).ResponseAsync,
            $"{ListFields[empty]}.values", Api.RequestFieldConstraint.NotEmpty).ConfigureAwait(true);
    }

    [Fact]
    public async Task SetStillChecksTheRelationshipAndTheEntriesOfASuppliedList()
    {
        var worker = new AdapterWorker(new SdkScript());
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        var noRelationship = SetRequest(0b0010);
        noRelationship.RelationshipName = null;
        await AssertRejectedBeforeDispatchAsync(worker,
            () => Client(host).SetRelationshipAssociatedDataAsync(noRelationship, deadline: Deadline).ResponseAsync,
            "relationship_name", Api.RequestFieldConstraint.Required).ConfigureAwait(true);

        // The one entry check the list mapping makes, an object type outside the enum, still
        // applies to a list that is supplied on its own, and to a later list in a combination.
        var unknownCloudType = SetRequest(0b0100);
        unknownCloudType.PointClouds.Values[0].ObjectType = (Api.ObjectType)int.MaxValue;
        await AssertRejectedBeforeDispatchAsync(worker,
            () => Client(host).SetRelationshipAssociatedDataAsync(unknownCloudType, deadline: Deadline).ResponseAsync,
            "point_clouds.values.object_type", Api.RequestFieldConstraint.SupportedChoice).ConfigureAwait(true);

        var unknownObjectType = SetRequest(0b1001);
        unknownObjectType.Objects.Values[1].ObjectType = (Api.ObjectType)int.MaxValue;
        await AssertRejectedBeforeDispatchAsync(worker,
            () => Client(host).SetRelationshipAssociatedDataAsync(unknownObjectType, deadline: Deadline).ResponseAsync,
            "objects.values.object_type", Api.RequestFieldConstraint.SupportedChoice).ConfigureAwait(true);
    }

    // With Individual Points as the one list retrieved, this is the reviewed pattern (below).
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task GetWithThreeRefusedListGettersFailsAndRecordsEachAsRefused(int retrieved)
    {
        var script = GetScript();
        foreach (var label in ListLabels.Where((_, index) => index != retrieved))
        {
            script.Getters[label] = SdkGetter.Refuses;
        }

        var (worker, exception) = await GetFailsAsync(script).ConfigureAwait(true);

        AssertOutputRetrievalFailure(exception, [true, .. Enumerable.Range(0, 4).Select(index => index == retrieved)]);
        Assert.Equal(
            [null, .. Enumerable.Range(0, 4).Select(index => index == retrieved ? null : GetterRefused)],
            Reasons(worker));
        AssertEveryGetterWasCalledOnce(worker);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task GetWithThreeUndecodableListsFailsAndRecordsEachAsMalformed(int retrieved)
    {
        // Three ways a getter can return true without a list the worker can decode: an entry
        // that is not text, an entry that is not a reference of this list, and no list at all.
        SdkGetter[] malformed =
        [
            SdkGetter.Delivers(new object[] { 42 }),
            SdkGetter.DeliversList("only-one-part"),
            SdkGetter.Delivers(null)
        ];
        var script = GetScript();
        var next = 0;
        foreach (var label in ListLabels.Where((_, index) => index != retrieved))
        {
            script.Getters[label] = malformed[next++];
        }

        var (worker, exception) = await GetFailsAsync(script).ConfigureAwait(true);

        AssertOutputRetrievalFailure(exception, [true, .. Enumerable.Range(0, 4).Select(index => index == retrieved)]);
        Assert.Equal(
            [null, .. Enumerable.Range(0, 4).Select(index => index == retrieved ? null : ValueMalformed)],
            Reasons(worker));
        AssertEveryGetterWasCalledOnce(worker);
    }

    [Fact]
    public async Task ARefusedGetterAndAMalformedListDifferOnlyInThePrivateResult()
    {
        var refused = GetScript();
        var malformed = GetScript();
        foreach (var label in ListLabels)
        {
            refused.Getters[label] = SdkGetter.Refuses;
            malformed.Getters[label] = SdkGetter.Delivers(new object[] { 42 });
        }

        var (refusedWorker, refusedFailure) = await GetFailsAsync(refused).ConfigureAwait(true);
        var (malformedWorker, malformedFailure) = await GetFailsAsync(malformed).ConfigureAwait(true);

        // The caller sees the same failure, down to every field of the error detail.
        Assert.Equal(refusedFailure.StatusCode, malformedFailure.StatusCode);
        Assert.Equal(refusedFailure.Status.Detail, malformedFailure.Status.Detail);
        Assert.Equal(ErrorOf(refusedFailure), ErrorOf(malformedFailure));
        Assert.Equal([null, GetterRefused, GetterRefused, GetterRefused, GetterRefused], Reasons(refusedWorker));
        Assert.Equal([null, ValueMalformed, ValueMalformed, ValueMalformed, ValueMalformed], Reasons(malformedWorker));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public async Task GetWithoutOptInKeepsTheOutputFailureForThreeRefusedGetters(bool? allowPartialResults)
    {
        var (worker, exception) = await GetFailsAsync(ReviewedScript(), allowPartialResults).ConfigureAwait(true);

        AssertOutputRetrievalFailure(exception, [true, true, false, false, false]);
        Assert.Equal(Api.ReplayGuidance.DoNotReplay, ErrorOf(exception).ReplayGuidance);
        Assert.Equal([null, null, GetterRefused, GetterRefused, GetterRefused], Reasons(worker));
        AssertEveryGetterWasCalledOnce(worker);
    }

    [Fact]
    public async Task OverlappingCallsBindTheirOwnChoiceBeforeDispatch()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new AdapterWorker(ReviewedScript(), release.Task);
        var service = new RelationshipOperationsService(new OperationExecutor(worker,
            new OperationAuditLogger(NullLogger<OperationAuditLogger>.Instance), TimeProvider.System));
        var strict = GetRequest();
        var optedIn = GetRequest(true);
        Task<Api.GetRelationshipAssociatedDataResult> Read(Api.GetRelationshipAssociatedDataRequest request) =>
            service.GetRelationshipAssociatedData(request, new InMemoryServerCallContext(
                GetRelationshipAssociatedDataOperation.Descriptor.FullyQualifiedMethod, Deadline, CancellationToken.None));

        // Hold both replies until the original requests say the opposite of what was sent.
        var first = Read(strict);
        var second = Read(optedIn);
        Assert.Equal(2, worker.Commands.Count);
        strict.AllowPartialResults = true;
        optedIn.ClearAllowPartialResults();
        release.SetResult();

        var failure = await Assert.ThrowsAsync<RpcException>(() => first).ConfigureAwait(true);
        AssertOutputRetrievalFailure(failure, [true, true, false, false, false]);
        var result = await second.ConfigureAwait(true);
        Assert.Equal(3, result.Execution.OutputRetrievals.Count(row => row.DiagnosticCode == RefusedCode));
        Assert.Equal(worker.SdkCalls[0], worker.SdkCalls[1]);
    }

    [Fact]
    public async Task GetWithOptInReturnsThePointsAndReportsTheThreeRefusedGetters()
    {
        var worker = new AdapterWorker(ReviewedScript());
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        var result = await Client(host).GetRelationshipAssociatedDataAsync(GetRequest(true), deadline: Deadline);

        // What was retrieved is returned as it was.
        Assert.Equal("Geometry Fit", result.AssociatedData.RelationshipType);
        Assert.Equal(
            [("Points", "Group A", "P2"), ("Points", "Group A", "P1")],
            result.AssociatedData.IndividualPoints.Select(static point => (point.CollectionName, point.GroupName, point.TargetName)));

        // The three lists are empty, and the details say that the SDK did not deliver them.
        Assert.Empty(result.AssociatedData.PointGroups);
        Assert.Empty(result.AssociatedData.PointClouds);
        Assert.Empty(result.AssociatedData.Objects);
        Assert.Equal((Api.MpExecutionState.Succeeded, 2), (result.Execution.State, result.Execution.MpResultCode));
        Assert.Equal(
            [
                ("relationship_type", Api.OutputRetrievalState.Retrieved, false, string.Empty),
                ("individual_points", Api.OutputRetrievalState.Retrieved, false, string.Empty),
                ("point_groups", Api.OutputRetrievalState.Failed, true, RefusedCode),
                ("point_clouds", Api.OutputRetrievalState.Failed, true, RefusedCode),
                ("objects", Api.OutputRetrievalState.Failed, true, RefusedCode)
            ],
            result.Execution.OutputRetrievals.Select(static output =>
                (output.FieldName, output.State, output.HasDiagnosticCode, output.DiagnosticCode)));

        // One command, each getter called once, and the private result keeps the SDK's refusals.
        Assert.Equal(GetRelationshipAssociatedDataOperation.Descriptor.OperationId, Assert.Single(worker.Commands).OperationId);
        Assert.Equal([null, null, GetterRefused, GetterRefused, GetterRefused], Reasons(worker));
        AssertEveryGetterWasCalledOnce(worker);
    }

    // Each case differs from the reviewed pattern in one respect.
    public static TheoryData<string> PatternsBesideTheReviewedOne() =>
    [
        "mp-code-4",
        "individual-points-empty", "individual-points-buffer-untouched", "individual-point-without-target",
        "individual-points-refused", "individual-points-malformed",
        "relationship-type-empty", "relationship-type-blank", "relationship-type-refused",
        "point-groups-empty", "point-clouds-empty", "objects-empty",
        "point-groups-with-entries", "point-clouds-with-entries", "objects-with-entries",
        "point-groups-malformed", "point-clouds-malformed", "objects-malformed"
    ];

    [Theory]
    [MemberData(nameof(PatternsBesideTheReviewedOne))]
    public async Task GetWithAnyPatternBesideTheReviewedOneKeepsItsFailure(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var script = ReviewedScript(pattern == "mp-code-4" ? 4 : 2);
        bool[] retrieved = [true, true, false, false, false];
        string?[] reasons = [null, null, GetterRefused, GetterRefused, GetterRefused];
        void Change(int output, SdkGetter getter, bool isRetrieved, string? reason)
        {
            script.Getters[output == 0 ? "Relationship Type" : ListLabels[output - 1]] = getter;
            retrieved[output] = isRetrieved;
            reasons[output] = reason;
        }

        var list = pattern.StartsWith("point-groups", StringComparison.Ordinal) ? 2
            : pattern.StartsWith("point-clouds", StringComparison.Ordinal) ? 3 : 4;
        switch (pattern)
        {
            case "mp-code-4":
                break;
            case "individual-points-empty":
                Change(1, SdkGetter.DeliversList(), true, null);
                break;
            case "individual-points-buffer-untouched":
                Change(1, SdkGetter.LeavesBuffer, true, null);
                break;
            case "individual-point-without-target":
                Change(1, SdkGetter.DeliversList("Points::Group A::P1", "Points::Group A::"), true, null);
                break;
            case "individual-points-refused":
                Change(1, SdkGetter.Refuses, false, GetterRefused);
                break;
            case "individual-points-malformed":
                Change(1, SdkGetter.DeliversList("Points::Group A"), false, ValueMalformed);
                break;
            case "relationship-type-empty":
                Change(0, SdkGetter.Delivers(string.Empty), true, null);
                break;
            case "relationship-type-blank":
                Change(0, SdkGetter.Delivers("  "), true, null);
                break;
            case "relationship-type-refused":
                Change(0, SdkGetter.Refuses, false, "None");
                break;
            case "point-groups-empty" or "point-clouds-empty" or "objects-empty":
                Change(list, SdkGetter.DeliversList(), true, null);
                break;
            case "point-groups-with-entries" or "point-clouds-with-entries" or "objects-with-entries":
                Change(list, SdkGetter.DeliversList("Objects::O1::Sphere"), true, null);
                break;
            default:
                Change(list, SdkGetter.Delivers(new object[] { 42 }), false, ValueMalformed);
                break;
        }

        foreach (var allowPartialResults in new bool?[] { null, true })
        {
            var (worker, exception) = await GetFailsAsync(script, allowPartialResults).ConfigureAwait(true);

            // No row carries the reviewed result's code, even with opt-in.
            AssertOutputRetrievalFailure(exception, retrieved, pattern == "mp-code-4" ? 4 : 2);
            Assert.Equal("SpatialAnalyzer did not return every requested output.", exception.Status.Detail);
            Assert.Equal(Api.ReplayGuidance.DoNotReplay, ErrorOf(exception).ReplayGuidance);
            Assert.Equal(reasons, Reasons(worker));
            AssertEveryGetterWasCalledOnce(worker);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    public async Task GetWithAFaultedObjectListGetterBesideTwoRefusedStaysAnSdkCallFault(bool? allowPartialResults)
    {
        var script = ReviewedScript();
        script.Getters["Objects"] = SdkGetter.Throws(ComFault());

        var (worker, exception) = await GetFailsAsync(script, allowPartialResults).ConfigureAwait(true);

        Assert.Equal(StatusCode.DataLoss, exception.StatusCode);
        var error = ErrorOf(exception);
        Assert.Equal(
            (Api.OperationFailureKind.SdkCallFaulted, "sdk-output-getter-faulted", Api.ExecutionDisposition.Completed),
            (error.Kind, error.DiagnosticCode, error.ExecutionDisposition));
        Assert.Equal(
            [
                ("relationship_type", Api.OutputRetrievalState.Retrieved, string.Empty),
                ("individual_points", Api.OutputRetrievalState.Retrieved, string.Empty),
                ("point_groups", Api.OutputRetrievalState.Failed, "sdk-output-retrieval-failed"),
                ("point_clouds", Api.OutputRetrievalState.Failed, "sdk-output-retrieval-failed"),
                ("objects", Api.OutputRetrievalState.Failed, "sdk-output-getter-faulted")
            ],
            error.MpExecution.OutputRetrievals.Select(static output => (output.FieldName, output.State, output.DiagnosticCode)));
        Assert.Equal([null, null, GetterRefused, GetterRefused, SdkCallFaulted], Reasons(worker));
    }

    // Results the scripted SDK cannot produce, given to the mapper as the supervisor would
    // receive them. Each is the reviewed result with one difference.
    public static TheoryData<string> ResultsBesideTheReviewedOne() =>
    [
        "another-operation", "another-field-name", "outputs-withheld",
        "reason-none", "reason-sdk-call-faulted", "reason-encoding-rejected", "reason-value-malformed",
        "point-without-collection", "point-without-group"
    ];

    [Fact]
    public void TheMapperReturnsTheReviewedResultWithTheRefusedGettersReportedAsFailed()
    {
        var completed = Map(GetRelationshipAssociatedDataOperation.Descriptor.OperationId,
            GetRelationshipAssociatedDataOperation.OutputContracts, ReviewedResult(ReviewedOutputs()));
        var result = GetRelationshipAssociatedDataOperation.CreateResult(completed);

        Assert.Equal(
            [
                ("relationship_type", Api.OutputRetrievalState.Retrieved, string.Empty),
                ("individual_points", Api.OutputRetrievalState.Retrieved, string.Empty),
                ("point_groups", Api.OutputRetrievalState.Failed, RefusedCode),
                ("point_clouds", Api.OutputRetrievalState.Failed, RefusedCode),
                ("objects", Api.OutputRetrievalState.Failed, RefusedCode)
            ],
            result.Execution.OutputRetrievals.Select(static output => (output.FieldName, output.State, output.DiagnosticCode)));
        Assert.Equal("P1", Assert.Single(result.AssociatedData.IndividualPoints).TargetName);
        Assert.Empty(result.AssociatedData.PointGroups);
        Assert.Empty(result.AssociatedData.PointClouds);
        Assert.Empty(result.AssociatedData.Objects);
    }

    [Theory]
    [InlineData("sdk-output-getter-faulted", null)]
    [InlineData("worker-output-encoding-rejected", null)]
    [InlineData("sdk-output-retrieval-failed", "worker-output-encoding-rejected")]
    [InlineData("sdk-output-getter-faulted", "sdk-output-retrieval-failed")]
    public void TheThreeRefusalsCannotMaskAContradictoryDiagnostic(string executionCode, string? responseCode)
    {
        var execution = new WorkerMpResultAvailable(2, 1, ReviewedOutputs(), executionCode);
        var exception = Assert.Throws<RpcException>(() => Map(
            GetRelationshipAssociatedDataOperation.Descriptor.OperationId,
            GetRelationshipAssociatedDataOperation.OutputContracts, execution, responseCode));

        Assert.Equal(StatusCode.DataLoss, exception.StatusCode);
        var error = ErrorOf(exception);
        Assert.Equal(
            (Api.OperationFailureKind.OutputRetrievalFailure, executionCode, Api.ExecutionDisposition.Completed),
            (error.Kind, error.DiagnosticCode, error.ExecutionDisposition));
        Assert.DoesNotContain(error.MpExecution.OutputRetrievals, static row => row.DiagnosticCode == RefusedCode);
    }

    [Theory]
    [MemberData(nameof(ResultsBesideTheReviewedOne))]
    public void TheMapperKeepsTheFailureOfEveryResultBesideTheReviewedOne(string difference)
    {
        var operationId = GetRelationshipAssociatedDataOperation.Descriptor.OperationId;
        IReadOnlyList<OperationOutputContract> contracts = GetRelationshipAssociatedDataOperation.OutputContracts;
        var outputs = ReviewedOutputs();
        WorkerMpExecutionResult execution;
        var code = "sdk-output-retrieval-failed";
        WorkerMpOutputValue WithReason(WorkerUnavailableOutputReason reason) =>
            new WorkerUnavailableOutput("Point Clouds", WorkerMpValueKind.CollectionObjectNameList, reason: reason);
        WorkerMpOutputValue Points(string? collection, string? group) =>
            new WorkerRetrievedOutput("Individual Points", WorkerMpValueKind.PointNameList,
                new WorkerPointNameListValue([new WorkerPointNameValue(collection!, group!, "P1")]));
        switch (difference)
        {
            case "another-operation":
                operationId = GetPointsToPointsRelationshipAssociatedDataOperation.Descriptor.OperationId;
                break;
            case "another-field-name":
                contracts = [.. contracts.Take(4), contracts[4] with { FieldName = "other_objects" }];
                break;
            case "reason-none":
                outputs[3] = WithReason(WorkerUnavailableOutputReason.None);
                break;
            case "reason-sdk-call-faulted":
                outputs[3] = WithReason(WorkerUnavailableOutputReason.SdkCallFaulted);
                break;
            case "reason-encoding-rejected":
                outputs[3] = WithReason(WorkerUnavailableOutputReason.EncodingRejected);
                break;
            case "reason-value-malformed":
                outputs[3] = WithReason(WorkerUnavailableOutputReason.ValueMalformed);
                break;
            case "point-without-collection":
                outputs[1] = Points(null, "Group A");
                break;
            case "point-without-group":
                outputs[1] = Points("Points", null);
                break;
        }

        if (difference == "outputs-withheld")
        {
            execution = new WorkerMpOutputsUnavailable(2, 1, WorkerExecutionDelivery.OutputEncodingRejected);
            code = "worker-output-encoding-rejected";
        }
        else
        {
            execution = ReviewedResult(outputs);
        }

        var exception = Assert.Throws<RpcException>(() => Map(operationId, contracts, execution));

        Assert.Equal(StatusCode.DataLoss, exception.StatusCode);
        var error = ErrorOf(exception);
        Assert.Equal(
            (Api.OperationFailureKind.OutputRetrievalFailure, code, Api.ExecutionDisposition.Completed),
            (error.Kind, error.DiagnosticCode, error.ExecutionDisposition));
        Assert.DoesNotContain(error.MpExecution.OutputRetrievals, static output => output.DiagnosticCode == RefusedCode);
        Assert.Contains(error.MpExecution.OutputRetrievals, static output => output.State == Api.OutputRetrievalState.Failed);
    }

    [Fact]
    public async Task GetKeepsEachUnavailableListsOwnReasonBesideRetrievedLists()
    {
        var script = GetScript();
        script.Getters["Point Groups"] = SdkGetter.Refuses;
        script.Getters["Point Clouds"] = SdkGetter.DeliversList("Clouds::C1::Not An Object Type");
        script.Getters["Objects"] = SdkGetter.DeliversList();

        var (worker, exception) = await GetFailsAsync(script).ConfigureAwait(true);

        AssertOutputRetrievalFailure(exception, [true, true, false, false, true]);
        Assert.Equal([null, null, GetterRefused, ValueMalformed, null], Reasons(worker));

        // The lists that were retrieved keep their values in the private result.
        var outputs = Assert.Single(worker.Results).OutputValues;
        Assert.Equal(
            [new WorkerPointNameValue("Points", "Group A", "P2"), new WorkerPointNameValue("Points", "Group A", "P1")],
            outputs[1].RequireValue<WorkerPointNameListValue>().Values);
        Assert.Empty(outputs[4].RequireValue<WorkerCollectionObjectNameListValue>().Values);
    }

    [Fact]
    public async Task GetWithAFaultedGetterStaysAnSdkCallFaultAndKeepsTheOtherReasons()
    {
        var script = GetScript();
        script.Getters["Individual Points"] = SdkGetter.Throws(ComFault());
        script.Getters["Point Groups"] = SdkGetter.Refuses;
        script.Getters["Point Clouds"] = SdkGetter.Delivers("not a list");

        var (worker, exception) = await GetFailsAsync(script).ConfigureAwait(true);

        Assert.Equal(StatusCode.DataLoss, exception.StatusCode);
        var error = ErrorOf(exception);
        Assert.Equal(
            (Api.OperationFailureKind.SdkCallFaulted, "sdk-output-getter-faulted", Api.ExecutionDisposition.Completed),
            (error.Kind, error.DiagnosticCode, error.ExecutionDisposition));
        Assert.Equal(
            [
                ("relationship_type", Api.OutputRetrievalState.Retrieved, string.Empty),
                ("individual_points", Api.OutputRetrievalState.Failed, "sdk-output-getter-faulted"),
                ("point_groups", Api.OutputRetrievalState.Failed, "sdk-output-retrieval-failed"),
                ("point_clouds", Api.OutputRetrievalState.Failed, "sdk-output-retrieval-failed"),
                ("objects", Api.OutputRetrievalState.Retrieved, string.Empty)
            ],
            error.MpExecution.OutputRetrievals.Select(static output => (output.FieldName, output.State, output.DiagnosticCode)));
        Assert.IsType<WorkerSdkCallFaulted>(Assert.Single(worker.Results));
        Assert.Equal([null, SdkCallFaulted, GetterRefused, ValueMalformed, null], Reasons(worker));
        Assert.DoesNotContain("fault text", exception.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, 2)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    [InlineData(true, 4)]
    public async Task RetrievedEmptyObjectListsKeepFiveCleanRows(bool? allowPartialResults, int code)
    {
        var script = GetScript(code);
        foreach (var label in ListLabels[1..])
        {
            script.Getters[label] = SdkGetter.DeliversList();
        }

        var worker = new AdapterWorker(script);
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        var result = await Client(host).GetRelationshipAssociatedDataAsync(GetRequest(allowPartialResults), deadline: Deadline);

        Assert.NotEmpty(result.AssociatedData.IndividualPoints);
        Assert.Empty(result.AssociatedData.PointGroups);
        Assert.Empty(result.AssociatedData.PointClouds);
        Assert.Empty(result.AssociatedData.Objects);
        Assert.Equal(code, result.Execution.MpResultCode);
        Assert.Equal(code == 4 ? Api.MpExecutionState.PartialSuccess : Api.MpExecutionState.Succeeded, result.Execution.State);
        Assert.Equal(["relationship_type", .. ListFields], result.Execution.OutputRetrievals.Select(row => row.FieldName));
        Assert.All(result.Execution.OutputRetrievals, row =>
            Assert.Equal((Api.OutputRetrievalState.Retrieved, false), (row.State, row.HasDiagnosticCode)));
        AssertEveryGetterWasCalledOnce(worker);
    }

    [Theory]
    [InlineData("empty-array")]
    [InlineData("untouched-buffer")]
    public async Task GetReturnsListsThatWereRetrievedWithoutEntriesAsEmptyLists(string emptyForm)
    {
        var empty = emptyForm == "empty-array" ? SdkGetter.DeliversList() : SdkGetter.LeavesBuffer;
        var script = GetScript();
        foreach (var label in ListLabels)
        {
            script.Getters[label] = empty;
        }

        var worker = new AdapterWorker(script);
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        var result = await Client(host).GetRelationshipAssociatedDataAsync(GetRequest(), deadline: Deadline);

        Assert.Equal(Api.MpExecutionState.Succeeded, result.Execution.State);
        Assert.Equal("Geometry Fit", result.AssociatedData.RelationshipType);
        Assert.Empty(result.AssociatedData.IndividualPoints);
        Assert.Empty(result.AssociatedData.PointGroups);
        Assert.Empty(result.AssociatedData.PointClouds);
        Assert.Empty(result.AssociatedData.Objects);
        Assert.Equal([null, null, null, null, null], Reasons(worker));
        AssertEveryGetterWasCalledOnce(worker);
    }

    [Fact]
    public async Task GetReturnsEveryRetrievedListWithItsEntriesInOrder()
    {
        var worker = new AdapterWorker(GetScript());
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        var result = await Client(host).GetRelationshipAssociatedDataAsync(GetRequest(), deadline: Deadline);

        Assert.Equal("Geometry Fit", result.AssociatedData.RelationshipType);
        Assert.Equal(
            [("Points", "Group A", "P2"), ("Points", "Group A", "P1")],
            result.AssociatedData.IndividualPoints.Select(static point => (point.CollectionName, point.GroupName, point.TargetName)));
        Assert.Equal(
            [("Groups", "G1", Api.ObjectType.PointGroup)],
            result.AssociatedData.PointGroups.Select(static item => (item.CollectionName, item.ObjectName, item.ObjectType)));
        Assert.Equal(
            [("Clouds", "C1", Api.ObjectType.Cloud)],
            result.AssociatedData.PointClouds.Select(static item => (item.CollectionName, item.ObjectName, item.ObjectType)));
        Assert.Equal(
            [("Objects", "O2", Api.ObjectType.Plane), ("Objects", "O1", Api.ObjectType.Sphere)],
            result.AssociatedData.Objects.Select(static item => (item.CollectionName, item.ObjectName, item.ObjectType)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetWithoutARelationshipTypeFailsWhateverTheListsReturn(bool listsHaveEntries)
    {
        var script = GetScript();
        script.Getters["Relationship Type"] = SdkGetter.Refuses;
        if (!listsHaveEntries)
        {
            foreach (var label in ListLabels)
            {
                script.Getters[label] = SdkGetter.DeliversList();
            }
        }

        var (worker, exception) = await GetFailsAsync(script).ConfigureAwait(true);

        AssertOutputRetrievalFailure(exception, [false, true, true, true, true]);

        // A text getter is not a list getter: its refusal keeps the unspecified reason.
        Assert.Equal(["None", null, null, null, null], Reasons(worker));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(5)]
    public async Task GetAfterAnMpFailureReportsTheMpFailureAndReadsNoOutput(int mpResultCode)
    {
        var script = GetScript(mpResultCode);
        foreach (var label in ListLabels)
        {
            script.Getters[label] = SdkGetter.Refuses;
        }

        var (worker, exception) = await GetFailsAsync(script).ConfigureAwait(true);

        Assert.Equal(StatusCode.FailedPrecondition, exception.StatusCode);
        var error = ErrorOf(exception);
        Assert.Equal(
            (Api.OperationFailureKind.MpFailure, "mp-command-failed", Api.ExecutionDisposition.Completed),
            (error.Kind, error.DiagnosticCode, error.ExecutionDisposition));
        Assert.Equal((Api.MpExecutionState.Failed, mpResultCode), (error.MpExecution.State, error.MpExecution.MpResultCode));
        Assert.All(error.MpExecution.OutputRetrievals, static output => Assert.Equal(Api.OutputRetrievalState.NotAttempted, output.State));
        Assert.Equal(
            [
                "SetStep(\"Get Relationship Associated Data\")",
                RelationshipSetterCall,
                "ExecuteStep()",
                "GetMPStepResult()"
            ],
            Assert.Single(worker.SdkCalls));
        Assert.Empty(Assert.Single(worker.Results).OutputValues);
    }

    // Another operation with list outputs: the reasons are recorded for it too, and it fails as before.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnotherListOperationStillFailsWhenAListGetterDoes(bool malformed)
    {
        var script = new SdkScript();
        script.Getters["Nominal Points"] = SdkGetter.DeliversList("Points::Group A::P1");
        script.Getters["Actual Points"] = malformed ? SdkGetter.DeliversList("Points::Group A") : SdkGetter.Refuses;
        var worker = new AdapterWorker(script);
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        var exception = await Assert.ThrowsAsync<RpcException>(() => Client(host).GetPointsToPointsRelationshipAssociatedDataAsync(
            new() { RelationshipName = new() { CollectionName = "Relationships", ItemName = "R1" } }, deadline: Deadline).ResponseAsync)
            .ConfigureAwait(true);

        Assert.Equal(StatusCode.DataLoss, exception.StatusCode);
        var error = ErrorOf(exception);
        Assert.Equal(
            (Api.OperationFailureKind.OutputRetrievalFailure, "sdk-output-retrieval-failed", Api.ExecutionDisposition.Completed),
            (error.Kind, error.DiagnosticCode, error.ExecutionDisposition));
        Assert.Equal(
            [Api.OutputRetrievalState.Retrieved, Api.OutputRetrievalState.Failed],
            error.MpExecution.OutputRetrievals.Select(static output => output.State));
        Assert.Equal([null, malformed ? ValueMalformed : GetterRefused], Reasons(worker));
    }

    private static async Task<(AdapterWorker Worker, RpcException Exception)> GetFailsAsync(
        SdkScript script, bool? allowPartialResults = null)
    {
        var worker = new AdapterWorker(script);
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);
        var exception = await Assert.ThrowsAsync<RpcException>(
            () => Client(host).GetRelationshipAssociatedDataAsync(GetRequest(allowPartialResults), deadline: Deadline)
                .ResponseAsync).ConfigureAwait(true);
        Assert.Equal(GetRelationshipAssociatedDataOperation.Descriptor.OperationId, Assert.Single(worker.Commands).OperationId);
        return (worker, exception);
    }

    // The public failure of a Get whose MP succeeded and at least one output was not retrieved.
    private static void AssertOutputRetrievalFailure(RpcException exception, bool[] retrieved, int mpResultCode = 2)
    {
        Assert.Equal(StatusCode.DataLoss, exception.StatusCode);
        var error = ErrorOf(exception);
        Assert.Equal(GetRelationshipAssociatedDataOperation.Descriptor.OperationId, error.OperationId);
        Assert.Equal(
            (Api.OperationFailureKind.OutputRetrievalFailure, "sdk-output-retrieval-failed", Api.ExecutionDisposition.Completed),
            (error.Kind, error.DiagnosticCode, error.ExecutionDisposition));
        Assert.Equal(
            (mpResultCode == 4 ? Api.MpExecutionState.PartialSuccess : Api.MpExecutionState.Succeeded, mpResultCode),
            (error.MpExecution.State, error.MpExecution.MpResultCode));
        string[] fields = ["relationship_type", .. ListFields];

        // Every output that was not retrieved carries the one general code: the public
        // detail does not say why a getter failed.
        Assert.Equal(
            fields.Select((field, index) => retrieved[index]
                ? (field, Api.OutputRetrievalState.Retrieved, string.Empty)
                : (field, Api.OutputRetrievalState.Failed, "sdk-output-retrieval-failed")),
            error.MpExecution.OutputRetrievals.Select(static output => (output.FieldName, output.State, output.DiagnosticCode)));
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2201:Do not raise reserved exception types", Justification = "The script raises the exact runtime type that COM interop raises for a failed HRESULT.")]
    private static COMException ComFault() => new("fault text", unchecked((int)0x80010108));

    // Per output, in order: null when retrieved, otherwise the private reason by name.
    private static IReadOnlyList<string?> Reasons(AdapterWorker worker) =>
        [.. Assert.Single(worker.Results).OutputValues.Select(static output =>
            output is WorkerUnavailableOutput unavailable ? unavailable.Reason.ToString() : null)];

    private static void AssertEveryGetterWasCalledOnce(AdapterWorker worker) =>
        Assert.Equal(
            [
                "SetStep(\"Get Relationship Associated Data\")",
                RelationshipSetterCall,
                "ExecuteStep()",
                "GetMPStepResult()",
                "GetStringArg(\"Relationship Type\")",
                "GetPointNameRefListArg(\"Individual Points\")",
                "GetCollectionObjectNameRefListArg(\"Point Groups\")",
                "GetCollectionObjectNameRefListArg(\"Point Clouds\")",
                "GetCollectionObjectNameRefListArg(\"Objects\")"
            ],
            Assert.Single(worker.SdkCalls));

    private static async Task AssertRejectedBeforeDispatchAsync(
        AdapterWorker worker, Func<Task> call, string? fieldPath = null, Api.RequestFieldConstraint constraint = default)
    {
        var exception = await Assert.ThrowsAsync<RpcException>(call).ConfigureAwait(true);

        Assert.Equal(StatusCode.InvalidArgument, exception.StatusCode);
        var error = ErrorOf(exception);
        Assert.Equal(
            (Api.OperationFailureKind.Validation, "request-validation-failed", Api.ExecutionDisposition.NotStarted),
            (error.Kind, error.DiagnosticCode, error.ExecutionDisposition));
        if (fieldPath is null)
            Assert.Null(error.RequestValidation);
        else
            Assert.Equal(new Api.RequestValidationDetails { FieldPath = fieldPath, Constraint = constraint }, error.RequestValidation);
        Assert.Empty(worker.Commands);
        Assert.Empty(worker.SdkCalls);
    }

    private static Api.OperationError ErrorOf(RpcException exception) =>
        Api.OperationError.Parser.ParseFrom(Assert.Single(exception.Trailers,
            entry => entry.Key == GrpcOperationOutcomeMapper.ErrorTrailerName).ValueBytes);

    // Every getter succeeds: a type, and each list with the entries the Set request names.
    private static SdkScript GetScript(int mpResultCode = 2)
    {
        var script = new SdkScript { MpResultCode = mpResultCode };
        script.Getters["Relationship Type"] = SdkGetter.Delivers("Geometry Fit");
        script.Getters["Individual Points"] = SdkGetter.DeliversList("Points::Group A::P2", "Points::Group A::P1");
        script.Getters["Point Groups"] = SdkGetter.DeliversList("Groups::G1::Point Group");
        script.Getters["Point Clouds"] = SdkGetter.DeliversList("Clouds::C1::Cloud");
        script.Getters["Objects"] = SdkGetter.DeliversList("Objects::O2::Plane", "Objects::O1::Sphere");
        return script;
    }

    // The reviewed pattern: a type, individual points, and three refused object list getters.
    private static SdkScript ReviewedScript(int mpResultCode = 2)
    {
        var script = GetScript(mpResultCode);
        foreach (var label in ListLabels[1..])
        {
            script.Getters[label] = SdkGetter.Refuses;
        }

        return script;
    }

    private static WorkerMpOutputValue[] ReviewedOutputs() =>
    [
        new WorkerRetrievedOutput("Relationship Type", WorkerMpValueKind.Text, new WorkerTextValue("Geometry Fit")),
        new WorkerRetrievedOutput("Individual Points", WorkerMpValueKind.PointNameList,
            new WorkerPointNameListValue([new WorkerPointNameValue("Points", "Group A", "P1")])),
        .. ListLabels[1..].Select(static label => new WorkerUnavailableOutput(
            label, WorkerMpValueKind.CollectionObjectNameList, reason: WorkerUnavailableOutputReason.GetterRefused))
    ];

    private static WorkerMpResultAvailable ReviewedResult(WorkerMpOutputValue[] outputs) =>
        new(2, 1, outputs, "sdk-output-retrieval-failed");

    private static SuccessfulOperationExecution Map(
        string operationId, IReadOnlyList<OperationOutputContract> contracts,
        WorkerMpExecutionResult execution, string? responseCode = null) =>
        GrpcOperationOutcomeMapper.RequireSuccess(
            WorkerExecutionOutcome.FromWorkerResponse(new(
                WorkerExecutionResponseStatus.Completed, execution,
                new(WorkerConnectionState.Disconnected, WorkerExecutionReadinessState.Unverified,
                    null, 0, 1, "test", DateTimeOffset.UnixEpoch),
                responseCode), 1, Guid.NewGuid()),
            operationId, Api.ReplaySafety.Safe, contracts, callerDeadlineExceeded: false, allowPartialResults: true);

    private static Api.GetRelationshipAssociatedDataRequest GetRequest(bool? allowPartialResults = null)
    {
        var request = new Api.GetRelationshipAssociatedDataRequest
        {
            RelationshipName = new() { CollectionName = "Relationships", ItemName = "R1" }
        };
        if (allowPartialResults is { } value)
        {
            request.AllowPartialResults = value;
        }

        return request;
    }

    // Bit 0 holds Individual Points, bit 1 Point Groups, bit 2 Point Clouds, bit 3 Objects.
    private static Api.SetRelationshipAssociatedDataRequest SetRequest(int mask, bool? ignoreEmpty = null)
    {
        var request = new Api.SetRelationshipAssociatedDataRequest
        {
            RelationshipName = new() { CollectionName = "Relationships", ItemName = "R1" }
        };
        if (ignoreEmpty is { } flag)
        {
            request.IgnoreEmptyArguments = flag;
        }

        if ((mask & 1) != 0)
        {
            request.IndividualPoints = new();
            request.IndividualPoints.Values.Add(new Api.PointName { CollectionName = "Points", GroupName = "Group A", TargetName = "P2" });
            request.IndividualPoints.Values.Add(new Api.PointName { CollectionName = "Points", GroupName = "Group A", TargetName = "P1" });
        }

        if ((mask & 2) != 0)
        {
            request.PointGroups = new();
            request.PointGroups.Values.Add(Object("Groups", "G1", Api.ObjectType.PointGroup));
        }

        if ((mask & 4) != 0)
        {
            request.PointClouds = new();
            request.PointClouds.Values.Add(Object("Clouds", "C1", Api.ObjectType.Cloud));
        }

        if ((mask & 8) != 0)
        {
            request.Objects = new();
            request.Objects.Values.Add(Object("Objects", "O2", Api.ObjectType.Plane));
            request.Objects.Values.Add(Object("Objects", "O1", Api.ObjectType.Sphere));
        }

        return request;
    }

    private static Api.CollectionObjectName Object(string collection, string name, Api.ObjectType type) =>
        new() { CollectionName = collection, ObjectName = name, ObjectType = type };

    private static Api.RelationshipOperations.RelationshipOperationsClient Client(GrpcTestHost host) => new(host.Channel);

    private static DateTime Deadline => DateTime.UtcNow.AddSeconds(20);

    private static async Task<GrpcTestHost> StartAsync(AdapterWorker worker) =>
        await GrpcTestHost.StartAsync<RelationshipOperationsService>(worker).ConfigureAwait(true);

    /// <summary>
    /// Takes each command across the real private control frame, runs it through the production
    /// worker adapter against the scripted SDK, and returns the adapter's result across the same
    /// frame, as the supervisor receives it.
    /// </summary>
    private sealed class AdapterWorker(SdkScript script, Task? beforeReply = null) : IWorkerCommandExecutor
    {
        public List<WorkerMpCommand> Commands { get; } = [];

        public List<IReadOnlyList<string>> SdkCalls { get; } = [];

        // Each execution result as it arrived on the host's side of the control frame.
        public List<WorkerMpExecutionResult> Results { get; } = [];

        public async Task<WorkerExecutionOutcome> ExecuteAsync(WorkerMpCommand command, CancellationToken cancellationToken = default)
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
            if (beforeReply is not null)
            {
                await beforeReply.ConfigureAwait(true);
            }

            return WorkerExecutionOutcome.FromWorkerResponse(response, 1, correlationId);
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
