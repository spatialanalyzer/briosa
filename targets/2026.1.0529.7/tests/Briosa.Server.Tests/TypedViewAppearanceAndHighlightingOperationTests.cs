using Briosa.Server.Operations;
using Briosa.Server.Operations.ViewControl;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Server.Workers;
using Briosa.Worker.Control;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Api = global::Briosa;

namespace Briosa.Server.Tests;

public sealed class TypedViewAppearanceAndHighlightingOperationTests
{
    private static readonly string[] Ids =
    [
        "view_control.highlight_objects", "view_control.highlight_point", "view_control.highlight_relationships",
        "view_control.set_background_color", "view_control.set_objects_color", "view_control.set_objects_translucency",
        "view_control.set_target_labels_use_full_names", "view_control.set_working_color",
        "view_control.set_working_color_auto_increment"
    ];

    [Fact]
    public void AppearanceAndHighlightingOperationsAreRegisteredAndRemovedFromCatalog()
    {
        foreach (var id in Ids)
        {
            Assert.Single(SpatialAnalyzerApi.Operations, operation => operation.OperationId == id);
        }

        Assert.Equal("Set Background Color", SetBackgroundColorOperation.Descriptor.MpStep);
        Assert.Equal("Highlight Relationships", HighlightRelationshipsOperation.Descriptor.MpStep);
    }

    [Fact]
    public void MappingsPreserveColorDefaultsInputOrderAndEmptyHighlightSemantics()
    {
        var background = SetBackgroundColorOperation.CreateCommand(new());
        Assert.Equal(["SetColorArg", "SetColorArg", "SetColorArg", "SetColorArg"],
            background.InputArguments.Select(argument => argument.SdkBinding));
        Assert.All(background.InputArguments, argument =>
            Assert.Equal(new WorkerRgbColorValue(255, 0, 0), argument.RequireValue<WorkerRgbColorValue>()));
        var explicitColor = SetBackgroundColorOperation.CreateCommand(new()
        {
            SolidColorName = new Api.Color { Red = 12, Green = 34, Blue = 56 }
        });
        Assert.Equal(new WorkerRgbColorValue(12, 34, 56),
            explicitColor.InputArguments[0].RequireValue<WorkerRgbColorValue>());
        Assert.Throws<RequestFieldViolation>(() => SetWorkingColorOperation.CreateCommand(new()
        {
            NewWorkingColorName = new Api.Color { Red = 256 }
        }));

        Assert.Throws<RequestFieldViolation>(() => SetObjectsColorOperation.CreateCommand(new()));
        var objectColor = SetObjectsColorOperation.CreateCommand(new()
        {
            ObjectsToChange = { new Api.CollectionObjectName
                { CollectionName = "Parts", ObjectName = "Bracket", ObjectType = Api.ObjectType.Surface } }
        });
        Assert.Equal("SetCollectionObjectNameRefListArg", objectColor.InputArguments[0].SdkBinding);
        Assert.Equal("Bracket", objectColor.InputArguments[0].RequireValue<WorkerCollectionObjectNameListValue>()
            .Values[0].ObjectName);
        Assert.Equal(new WorkerRgbColorValue(255, 0, 0),
            objectColor.InputArguments[1].RequireValue<WorkerRgbColorValue>());
        Assert.False(objectColor.InputArguments[2].RequireValue<WorkerBooleanValue>().Value);

        Assert.Throws<RequestFieldViolation>(() => SetObjectsTranslucencyOperation.CreateCommand(new()));
        var translucency = SetObjectsTranslucencyOperation.CreateCommand(new()
        {
            ObjectsToChange = { new Api.CollectionObjectName
                { CollectionName = "Parts", ObjectName = "Bracket", ObjectType = Api.ObjectType.Surface } },
            RenderingType = Api.TranslucencyType.Translucent,
            OpacityValue = 0.35
        });
        Assert.Equal(WorkerTranslucencyTypeValue.Translucent,
            translucency.InputArguments[1].RequireValue<WorkerChoiceValue<WorkerTranslucencyTypeValue>>().Value);
        Assert.Equal(0.35d, translucency.InputArguments[2].RequireValue<WorkerDoubleValue>().Value);

        // The request that clears all highlights sends the flag alone (#555); see the list
        // highlight tests below. Highlight Point takes no list and is unchanged.
        var objectHighlights = HighlightObjectsOperation.CreateCommand(new());
        Assert.False(Assert.Single(objectHighlights.InputArguments).RequireValue<WorkerBooleanValue>().Value);
        var pointHighlight = HighlightPointOperation.CreateCommand(new());
        Assert.Equal(new WorkerPointNameValue("", "", ""),
            pointHighlight.InputArguments[0].RequireValue<WorkerPointNameValue>());
        Assert.False(pointHighlight.InputArguments[1].RequireValue<WorkerBooleanValue>().Value);
        var relationshipHighlights = HighlightRelationshipsOperation.CreateCommand(new());
        Assert.False(Assert.Single(relationshipHighlights.InputArguments).RequireValue<WorkerBooleanValue>().Value);

        Assert.False(SetTargetLabelsUseFullNamesOperation.CreateCommand(new()).InputArguments[0]
            .RequireValue<WorkerBooleanValue>().Value);
        Assert.Equal(new WorkerRgbColorValue(255, 0, 0),
            SetWorkingColorOperation.CreateCommand(new()).InputArguments[0].RequireValue<WorkerRgbColorValue>());
        Assert.False(SetWorkingColorAutoIncrementOperation.CreateCommand(new()).InputArguments[0]
            .RequireValue<WorkerBooleanValue>().Value);
    }

    [Fact]
    public async Task GeneratedClientRoutesAppearanceAndHighlightingThroughTypedWorkerMappings()
    {
        var worker = new ViewWorker();
        var grpcHost = await GrpcTestHost.StartAsync<ViewControlService>(worker).ConfigureAwait(true);
        await using var grpcLifetime = grpcHost.ConfigureAwait(true);
        var channel = grpcHost.Channel;
        var client = new Api.ViewControl.ViewControlClient(channel);
        var options = new CallOptions(deadline: DateTime.UtcNow.AddSeconds(20));

        var color = await client.SetBackgroundColorAsync(new(), options);
        var highlight = await client.HighlightRelationshipsAsync(new(), options);

        Assert.Equal(Api.MpExecutionState.Succeeded, color.Execution.State);
        Assert.Equal(Api.MpExecutionState.Succeeded, highlight.Execution.State);
        Assert.Equal(["view_control.set_background_color", "view_control.highlight_relationships"],
            worker.Commands.Select(command => command.OperationId));
    }

    // Highlight Objects and Highlight Relationships (#555). The SDK refuses their list setter
    // when the list has no items, before anything executes: licensed sessions 5 and 6 recorded
    // that on this target for the request that clears all highlights. Session 6 also recorded
    // that the same step with only the list setter skipped and the flag false returned MP code
    // 2 and cleared both highlights. So an empty selection with the flag false or omitted sends
    // the flag alone. A selection that names items is sent as before. An empty selection with
    // the flag true was not observed in SA: it still sends the list setter, as before.

    private const string Objects = "objects";
    private const string Relationships = "relationships";
    private const string ListSetter = "SetCollectionObjectNameRefListArg";

    public static TheoryData<string, bool?> ClearAllRequests() => new()
    {
        { Objects, null }, { Objects, false }, { Relationships, null }, { Relationships, false }
    };

    public static TheoryData<string, bool?> NamedRequests() => new()
    {
        { Objects, null }, { Objects, false }, { Objects, true },
        { Relationships, null }, { Relationships, false }, { Relationships, true }
    };

    [Theory]
    [MemberData(nameof(ClearAllRequests))]
    public void ClearAllRequestSendsTheFlagAloneAndNoListSetter(string kind, bool? flag)
    {
        var route = Route(kind);

        var command = route.Map(false, flag);

        Assert.Equal((route.Descriptor.OperationId, route.Descriptor.MpStep), (command.OperationId, command.StepName));
        var only = Assert.Single(command.InputArguments);
        Assert.Equal((route.FlagLabel, WorkerMpValueKind.Logical, "SetBoolArg"), (only.Name, only.Kind, only.SdkBinding));
        Assert.False(only.RequireValue<WorkerBooleanValue>().Value);
        Assert.DoesNotContain(command.InputArguments, argument => argument.Name == route.ListLabel);
        Assert.Empty(command.OutputArguments);
    }

    [Theory]
    [MemberData(nameof(NamedRequests))]
    public void ASelectionOfOneKeepsItsNameEvenWhenClearing(string kind, bool? flag)
    {
        var route = Route(kind);
        WorkerMpCommand command;
        if (kind == Objects)
        {
            var request = ObjectsRequest(true, flag);
            request.ObjectNames.RemoveAt(1);
            command = HighlightObjectsOperation.CreateCommand(request);
        }
        else
        {
            var request = RelationshipsRequest(true, flag);
            request.Relationships.RemoveAt(1);
            command = HighlightRelationshipsOperation.CreateCommand(request);
        }

        Assert.Collection(command.InputArguments,
            list =>
            {
                Assert.Equal(ListSetter, list.SdkBinding);
                Assert.Equal(route.Entries[0], Assert.Single(Entries(list)));
            },
            toggle =>
            {
                Assert.Equal("SetBoolArg", toggle.SdkBinding);
                Assert.Equal(flag ?? false, toggle.RequireValue<WorkerBooleanValue>().Value);
            });
    }

    [Theory]
    [MemberData(nameof(NamedRequests))]
    public void NamedSelectionKeepsTheListSetterItsEntriesAndTheFlagInMpOrder(string kind, bool? flag)
    {
        var route = Route(kind);

        var command = route.Map(true, flag);

        Assert.Equal(
            [(route.ListLabel, route.ListKind, ListSetter), (route.FlagLabel, WorkerMpValueKind.Logical, "SetBoolArg")],
            command.InputArguments.Select(static argument => (argument.Name, argument.Kind, argument.SdkBinding)));
        Assert.Equal(route.Entries, Entries(command.InputArguments[0]));
        Assert.Equal(flag ?? false, command.InputArguments[1].RequireValue<WorkerBooleanValue>().Value);
        Assert.Empty(command.OutputArguments);
    }

    // Not observed in SA, so not changed: the list setter is still sent with no items, and the
    // flag stays true. Skipping the setter here could highlight something the caller did not name.
    [Theory]
    [InlineData(Objects)]
    [InlineData(Relationships)]
    public void EmptySelectionWithTheFlagTrueStillSendsTheListSetter(string kind)
    {
        var route = Route(kind);

        var command = route.Map(false, true);

        Assert.Equal(
            [(route.ListLabel, route.ListKind, ListSetter), (route.FlagLabel, WorkerMpValueKind.Logical, "SetBoolArg")],
            command.InputArguments.Select(static argument => (argument.Name, argument.Kind, argument.SdkBinding)));
        Assert.Empty(Entries(command.InputArguments[0]));
        Assert.True(command.InputArguments[1].RequireValue<WorkerBooleanValue>().Value);
    }

    [Fact]
    public void ListHighlightOperationsKeepTheirRegistrationAndExecutionFacts()
    {
        foreach (var (descriptor, step, rpc) in new[]
        {
            (HighlightObjectsOperation.Descriptor, "Highlight Objects", "HighlightObjects"),
            (HighlightRelationshipsOperation.Descriptor, "Highlight Relationships", "HighlightRelationships")
        })
        {
            Assert.Equal(
                (step, "briosa.ViewControl", rpc, $"/briosa.ViewControl/{rpc}", Api.OperationExecutionScope.GlobalStateMutation,
                    Api.ReplaySafety.Unsafe),
                (descriptor.MpStep, descriptor.GrpcService, descriptor.Rpc, descriptor.FullyQualifiedMethod, descriptor.ExecutionScope,
                    descriptor.ReplaySafety));
            Assert.Equal("state_mutation", descriptor.EffectLabel);
            Assert.Empty(descriptor.RiskFlags);
        }

        Assert.Empty(HighlightObjectsOperation.OutputContracts);
        Assert.Empty(HighlightRelationshipsOperation.OutputContracts);
    }

    // The next tests go from the generated client through the gRPC service, the real private
    // control frame and the production worker adapter to a scripted SDK whose reference-list
    // setters refuse an empty array, as the licensed SDK did.

    [Theory]
    [MemberData(nameof(ClearAllRequests))]
    public async Task GeneratedClientClearAllExecutesWithoutCallingTheListSetter(string kind, bool? flag)
    {
        var route = Route(kind);
        var script = StrictScript();
        var worker = new AdapterWorker(script);
        var host = await GrpcTestHost.StartAsync<ViewControlService>(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        var execution = await route.Call(Client(host), false, flag).ConfigureAwait(true);

        Assert.Equal((Api.MpExecutionState.Succeeded, 2), (execution.State, execution.MpResultCode));
        Assert.Equal(
            [
                $"SetStep(\"{route.Descriptor.MpStep}\")",
                $"SetBoolArg(\"{route.FlagLabel}\", false)",
                "ExecuteStep()",
                "GetMPStepResult()"
            ],
            Assert.Single(worker.SdkCalls));
        Assert.Empty(script.ReferenceListSetterCalls);
        Assert.IsType<WorkerMpResultAvailable>(Assert.Single(worker.Results));
        Assert.Equal(route.Descriptor.OperationId, Assert.Single(worker.Commands).OperationId);
    }

    [Theory]
    [MemberData(nameof(NamedRequests))]
    public async Task GeneratedClientNamedSelectionReachesTheListSetterInAVariantWrapper(string kind, bool? flag)
    {
        var route = Route(kind);
        var script = StrictScript();
        var worker = new AdapterWorker(script);
        var host = await GrpcTestHost.StartAsync<ViewControlService>(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        var execution = await route.Call(Client(host), true, flag).ConfigureAwait(true);

        Assert.Equal((Api.MpExecutionState.Succeeded, 2), (execution.State, execution.MpResultCode));
        Assert.Equal(
            [
                $"SetStep(\"{route.Descriptor.MpStep}\")",
                $"{ListSetter}(\"{route.ListLabel}\", {route.EntriesSent})",
                $"SetBoolArg(\"{route.FlagLabel}\", {(flag ?? false ? "true" : "false")})",
                "ExecuteStep()",
                "GetMPStepResult()"
            ],
            Assert.Single(worker.SdkCalls));
        Assert.Equal(
            new SdkReferenceListSetterCall(ListSetter, route.ListLabel, InVariantWrapper: true, Entries: 2, Accepted: true),
            Assert.Single(script.ReferenceListSetterCalls));
    }

    // The negative control of the two tests above: this SDK does refuse an empty array, and a
    // refused setter ends the step before the flag is set or anything executes. It is also the
    // unchanged outcome of an empty selection with the flag true.
    [Theory]
    [InlineData(Objects)]
    [InlineData(Relationships)]
    public async Task GeneratedClientEmptySelectionWithTheFlagTrueIsRefusedByTheSdkBeforeExecution(string kind)
    {
        var route = Route(kind);
        var script = StrictScript();
        var worker = new AdapterWorker(script);
        var host = await GrpcTestHost.StartAsync<ViewControlService>(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        var exception = await Assert.ThrowsAsync<RpcException>(() => route.Call(Client(host), false, true)).ConfigureAwait(true);

        Assert.Equal(StatusCode.FailedPrecondition, exception.StatusCode);
        var error = Error(exception);
        Assert.Equal(
            (route.Descriptor.OperationId, Api.OperationFailureKind.SdkArgumentRejected, "sdk-argument-rejected",
                Api.ExecutionDisposition.NotStarted, Api.ReplaySafety.Unsafe),
            (error.OperationId, error.Kind, error.DiagnosticCode, error.ExecutionDisposition, error.ReplaySafety));
        Assert.Equal(
            [$"SetStep(\"{route.Descriptor.MpStep}\")", $"{ListSetter}(\"{route.ListLabel}\", [])"],
            Assert.Single(worker.SdkCalls));
        Assert.Equal(
            new SdkReferenceListSetterCall(ListSetter, route.ListLabel, InVariantWrapper: true, Entries: 0, Accepted: false),
            Assert.Single(script.ReferenceListSetterCalls));
        Assert.IsType<WorkerArgumentsRejected>(Assert.Single(worker.Results));
    }

    [Theory]
    [MemberData(nameof(NamedRequests))]
    public async Task GeneratedClientEntryWithAnUndefinedTypeStillFailsBeforeDispatch(string kind, bool? flag)
    {
        var route = Route(kind);
        var worker = new AdapterWorker(StrictScript());
        var host = await GrpcTestHost.StartAsync<ViewControlService>(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        var exception = await Assert.ThrowsAsync<RpcException>(() => route.CallWithAnUndefinedType(Client(host), flag))
            .ConfigureAwait(true);

        Assert.Equal(StatusCode.InvalidArgument, exception.StatusCode);
        var error = Error(exception);
        Assert.Equal(
            (Api.OperationFailureKind.Validation, "request-validation-failed", Api.ExecutionDisposition.NotStarted),
            (error.Kind, error.DiagnosticCode, error.ExecutionDisposition));
        Assert.Equal(
            new Api.RequestValidationDetails { FieldPath = route.TypePath, Constraint = Api.RequestFieldConstraint.SupportedChoice },
            error.RequestValidation);
        Assert.Empty(worker.Commands);
        Assert.Empty(worker.SdkCalls);
    }

    private sealed record HighlightRoute(
        OperationDescriptor Descriptor,
        string ListLabel,
        WorkerMpValueKind ListKind,
        string FlagLabel,
        string TypePath,
        (string Collection, string Name, string Type)[] Entries,
        string EntriesSent,
        Func<bool, bool?, WorkerMpCommand> Map,
        Func<Api.ViewControl.ViewControlClient, bool, bool?, Task<Api.MpExecutionDetails>> Call,
        Func<Api.ViewControl.ViewControlClient, bool?, Task> CallWithAnUndefinedType);

    // Two entries each: one with a concrete type, and one whose omitted type is sent as Any.
    private static HighlightRoute Route(string kind) => kind == Objects
        ? new(HighlightObjectsOperation.Descriptor, "Object Names (Empty to clear all)",
            WorkerMpValueKind.CollectionObjectNameList, "HighLight Objects?", "object_names.object_type",
            [("Parts", "Bracket", "Surface"), ("Parts", "Plate", "Any")],
            "[\"Parts::Bracket::Surface\", \"Parts::Plate::Any\"]",
            static (named, flag) => HighlightObjectsOperation.CreateCommand(ObjectsRequest(named, flag)),
            static async (client, named, flag) =>
                (await client.HighlightObjectsAsync(ObjectsRequest(named, flag), deadline: Deadline).ConfigureAwait(true)).Execution,
            static async (client, flag) =>
            {
                var request = ObjectsRequest(true, flag);
                request.ObjectNames[1].ObjectType = (Api.ObjectType)99_999;
                await client.HighlightObjectsAsync(request, deadline: Deadline).ConfigureAwait(true);
            })
        : new(HighlightRelationshipsOperation.Descriptor, "Relationships (Empty to clear all)",
            WorkerMpValueKind.CollectionItemNameList, "HighLight Relationships?", "relationships.item_type",
            [("Checks", "R1", "Relationship"), ("Checks", "R2", "Any")],
            "[\"Checks::R1::Relationship\", \"Checks::R2::Any\"]",
            static (named, flag) => HighlightRelationshipsOperation.CreateCommand(RelationshipsRequest(named, flag)),
            static async (client, named, flag) =>
                (await client.HighlightRelationshipsAsync(RelationshipsRequest(named, flag), deadline: Deadline).ConfigureAwait(true)).Execution,
            static async (client, flag) =>
            {
                var request = RelationshipsRequest(true, flag);
                request.Relationships[1].ItemType = (Api.ItemType)99_999;
                await client.HighlightRelationshipsAsync(request, deadline: Deadline).ConfigureAwait(true);
            });

    private static Api.HighlightObjectsRequest ObjectsRequest(bool named, bool? flag)
    {
        var request = new Api.HighlightObjectsRequest();
        if (flag is { } value)
        {
            request.HighLightObjects = value;
        }

        if (named)
        {
            request.ObjectNames.Add(new Api.CollectionObjectName
                { CollectionName = "Parts", ObjectName = "Bracket", ObjectType = Api.ObjectType.Surface });
            request.ObjectNames.Add(new Api.CollectionObjectName { CollectionName = "Parts", ObjectName = "Plate" });
        }

        return request;
    }

    private static Api.HighlightRelationshipsRequest RelationshipsRequest(bool named, bool? flag)
    {
        var request = new Api.HighlightRelationshipsRequest();
        if (flag is { } value)
        {
            request.HighLightRelationships = value;
        }

        if (named)
        {
            request.Relationships.Add(new Api.CollectionItemName
                { CollectionName = "Checks", ItemName = "R1", ItemType = Api.ItemType.Relationship });
            request.Relationships.Add(new Api.CollectionItemName { CollectionName = "Checks", ItemName = "R2" });
        }

        return request;
    }

    private static IEnumerable<(string Collection, string Name, string Type)> Entries(WorkerMpInputArgument list) => list.Value switch
    {
        WorkerCollectionObjectNameListValue objects =>
            objects.Values.Select(static entry => (entry.CollectionName, entry.ObjectName, entry.ObjectType.ToString())),
        WorkerCollectionItemNameListValue items =>
            items.Values.Select(static entry => (entry.CollectionName, entry.ItemName, entry.ItemType.ToString())),
        _ => throw new InvalidOperationException("The argument is not a highlight list.")
    };

    private static SdkScript StrictScript() => new() { ReferenceListSettersRefuseEmptyOrBareArrays = true };

    private static Api.ViewControl.ViewControlClient Client(GrpcTestHost host) => new(host.Channel);

    private static DateTime Deadline => DateTime.UtcNow.AddSeconds(20);

    private static Api.OperationError Error(RpcException exception) => Api.OperationError.Parser.ParseFrom(
        Assert.Single(exception.Trailers, static entry => entry.Key == GrpcOperationOutcomeMapper.ErrorTrailerName).ValueBytes);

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

    private sealed class ViewWorker : IWorkerCommandExecutor
    {
        public List<WorkerMpCommand> Commands { get; } = [];

        public Task<WorkerExecutionOutcome> ExecuteAsync(
            WorkerMpCommand command, CancellationToken cancellationToken = default)
        {
            Commands.Add(command);
            var execution = WorkerMpExecutionResult.FromEvidence(true, true, true, 2, 1, [], "completed");
            return Task.FromResult(new WorkerExecutionOutcome(WorkerExecutionStatus.Completed,
                WorkerExecutionDisposition.Completed, execution, null, "completed", 1));
        }
    }
}
