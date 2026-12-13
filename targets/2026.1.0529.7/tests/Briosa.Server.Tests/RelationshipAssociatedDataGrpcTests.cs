using System.Runtime.InteropServices;
using Briosa.Server.Operations.RelationshipOperations;
using Briosa.Server.Services;
using Briosa.Server.Workers;
using Briosa.Worker.Control;
using Grpc.Core;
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
/// </list>
/// </summary>
public sealed class RelationshipAssociatedDataGrpcTests
{
    // The private reasons, by name.
    private const string GetterRefused = nameof(WorkerUnavailableOutputReason.GetterRefused);
    private const string ValueMalformed = nameof(WorkerUnavailableOutputReason.ValueMalformed);
    private const string SdkCallFaulted = nameof(WorkerUnavailableOutputReason.SdkCallFaulted);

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

        // The four lists are not a oneof and no constraint says "one of these", so the failure
        // names the first list, as it did when all four were required.
        await AssertRejectedBeforeDispatchAsync(worker,
            () => Client(host).SetRelationshipAssociatedDataAsync(SetRequest(0, ignoreEmpty), deadline: Deadline).ResponseAsync,
            "individual_points", Api.RequestFieldConstraint.Required).ConfigureAwait(true);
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

    [Theory]
    [InlineData(0)]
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
        foreach (var label in ListLabels[1..])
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
        Assert.Equal([null, null, GetterRefused, GetterRefused, GetterRefused], Reasons(refusedWorker));
        Assert.Equal([null, null, ValueMalformed, ValueMalformed, ValueMalformed], Reasons(malformedWorker));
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

    private static async Task<(AdapterWorker Worker, RpcException Exception)> GetFailsAsync(SdkScript script)
    {
        var worker = new AdapterWorker(script);
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);
        var exception = await Assert.ThrowsAsync<RpcException>(
            () => Client(host).GetRelationshipAssociatedDataAsync(GetRequest(), deadline: Deadline).ResponseAsync).ConfigureAwait(true);
        Assert.Equal(GetRelationshipAssociatedDataOperation.Descriptor.OperationId, Assert.Single(worker.Commands).OperationId);
        return (worker, exception);
    }

    // The public failure of a Get whose MP succeeded and at least one output was not retrieved.
    private static void AssertOutputRetrievalFailure(RpcException exception, bool[] retrieved)
    {
        Assert.Equal(StatusCode.DataLoss, exception.StatusCode);
        var error = ErrorOf(exception);
        Assert.Equal(GetRelationshipAssociatedDataOperation.Descriptor.OperationId, error.OperationId);
        Assert.Equal(
            (Api.OperationFailureKind.OutputRetrievalFailure, "sdk-output-retrieval-failed", Api.ExecutionDisposition.Completed),
            (error.Kind, error.DiagnosticCode, error.ExecutionDisposition));
        Assert.Equal((Api.MpExecutionState.Succeeded, 2), (error.MpExecution.State, error.MpExecution.MpResultCode));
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
        AdapterWorker worker, Func<Task> call, string fieldPath, Api.RequestFieldConstraint constraint)
    {
        var exception = await Assert.ThrowsAsync<RpcException>(call).ConfigureAwait(true);

        Assert.Equal(StatusCode.InvalidArgument, exception.StatusCode);
        var error = ErrorOf(exception);
        Assert.Equal(
            (Api.OperationFailureKind.Validation, "request-validation-failed", Api.ExecutionDisposition.NotStarted),
            (error.Kind, error.DiagnosticCode, error.ExecutionDisposition));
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

    private static Api.GetRelationshipAssociatedDataRequest GetRequest() => new()
    {
        RelationshipName = new() { CollectionName = "Relationships", ItemName = "R1" }
    };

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
