using Briosa.Server.Operations.GdtOperations;
using Briosa.Server.Operations.InstrumentOperations;
using Briosa.Server.Operations.RelationshipOperations;
using Briosa.Server.Services;
using Briosa.Server.Workers;
using Briosa.Worker.Control;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Api = global::Briosa;

namespace Briosa.Server.Tests;

/// <summary>
/// The type a caller gives a reference reaches the SDK setter unchanged, through the generated
/// client, the gRPC service, the real private control frame, and the production worker adapter.
/// <list type="bullet">
/// <item>Six item lists keep each entry's <c>item_type</c>. An omitted or explicitly
/// unspecified type is sent as <c>Any</c>, as these lists always sent it.</item>
/// <item>Fifteen GD&amp;T references send an explicit <c>Any</c> as <c>Any</c>. Only an
/// omitted type takes the input's own type.</item>
/// <item>A number the target's enum does not define fails before dispatch.</item>
/// </list>
/// </summary>
public sealed partial class ItemTypeQualifierGrpcTests
{
    private const int UndefinedNumber = 99_999;

    // Two concrete item types, an omitted type, explicit Any, and explicit UNSPECIFIED.
    private static readonly Api.CollectionItemName[] MixedEntries =
    [
        new() { CollectionName = "A", ItemName = "FC1", ItemType = Api.ItemType.FeatureCheck },
        new() { CollectionName = "A", ItemName = "R1", ItemType = Api.ItemType.Relationship },
        new() { CollectionName = "B", ItemName = "X1" },
        new() { CollectionName = "B", ItemName = "Y1", ItemType = Api.ItemType.Any },
        new() { CollectionName = "B", ItemName = "U1", ItemType = Api.ItemType.Unspecified }
    ];

    private const string MixedEntriesSent =
        "[\"A::FC1::Feature Check\", \"A::R1::Relationship\", \"B::X1::Any\", \"B::Y1::Any\", \"B::U1::Any\"]";

    public static TheoryData<string> ListRouteNames() => [.. ListRoutes().Keys];

    public static TheoryData<string> ScalarSlotNames() => [.. ScalarSlots().Keys];

    [Theory]
    [MemberData(nameof(ListRouteNames))]
    public async Task ListEntriesKeepTheirItemTypeThroughTheWorkerAdapter(string name)
    {
        var route = ListRoutes()[name];
        var worker = new DispatchRecorder();
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        await route.Call(host.Channel, MixedEntries).ConfigureAwait(true);

        var command = Assert.Single(worker.Commands);
        var list = Assert.Single(command.InputArguments, argument => argument.Name == route.Label);
        Assert.Equal(
            (WorkerMpValueKind.CollectionItemNameList, "SetCollectionObjectNameRefListArg"),
            (list.Kind, list.SdkBinding));
        var entries = Assert.IsType<WorkerCollectionItemNameListValue>(list.Value).Values;
        Assert.Equal(
            [
                ("A", "FC1", WorkerItemTypeValue.FeatureCheck),
                ("A", "R1", WorkerItemTypeValue.Relationship),
                ("B", "X1", WorkerItemTypeValue.Any),
                ("B", "Y1", WorkerItemTypeValue.Any),
                ("B", "U1", WorkerItemTypeValue.Any)
            ],
            entries.Select(static entry => (entry.CollectionName, entry.ItemName, entry.ItemType)));

        // The whole step as the worker sends it: every other input is unchanged.
        Assert.Equal(
            [.. route.SdkCalls.Select(static call => call.Replace("{list}", MixedEntriesSent, StringComparison.Ordinal))],
            ProductionWorkerAdapterRecorder.Record(command));
    }

    [Theory]
    [MemberData(nameof(ListRouteNames))]
    public async Task ListEntryWithAnUndefinedItemTypeFailsBeforeDispatch(string name)
    {
        var route = ListRoutes()[name];
        var worker = new DispatchRecorder();
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        foreach (var number in new[] { UndefinedNumber, 43, -1 })
        {
            await AssertRejectedBeforeDispatchAsync(worker,
                () => route.Call(host.Channel, [MixedEntries[0], Entry("A", "Bad", number)]),
                $"{route.FieldPath}.item_type", Api.RequestFieldConstraint.SupportedChoice).ConfigureAwait(true);
        }

        await AssertRejectedBeforeDispatchAsync(worker, () => route.Call(host.Channel, []),
            route.FieldPath, Api.RequestFieldConstraint.NotEmpty).ConfigureAwait(true);
        Assert.Empty(worker.Commands);
    }

    [Theory]
    [MemberData(nameof(ListRouteNames))]
    public async Task ListEntryNameChecksAreUnchanged(string name)
    {
        var route = ListRoutes()[name];
        var worker = new DispatchRecorder();
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);
        Api.CollectionItemName[] blank = [new() { CollectionName = "A", ItemName = " ", ItemType = Api.ItemType.FeatureCheck }];

        if (route.ItemNameMustNotBeBlank)
        {
            await AssertRejectedBeforeDispatchAsync(worker, () => route.Call(host.Channel, blank),
                $"{route.FieldPath}.item_name", Api.RequestFieldConstraint.NotBlank).ConfigureAwait(true);
            Assert.Empty(worker.Commands);
        }
        else
        {
            // Auto-Measure Batch of Features has never checked entry names; this change adds no check.
            await route.Call(host.Channel, blank).ConfigureAwait(true);
            var list = Assert.Single(Assert.Single(worker.Commands).InputArguments, input => input.Name == route.Label);
            var entry = Assert.Single(Assert.IsType<WorkerCollectionItemNameListValue>(list.Value).Values);
            Assert.Equal(("A", " ", WorkerItemTypeValue.FeatureCheck), (entry.CollectionName, entry.ItemName, entry.ItemType));
        }
    }

    [Theory]
    [MemberData(nameof(ScalarSlotNames))]
    public async Task ReferenceTypeIsPreservedAndOnlyAnOmittedTypeTakesTheInputsDefault(string name)
    {
        var slot = ScalarSlots()[name];
        var worker = new DispatchRecorder();
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        var omitted = await DispatchAsync(worker, () => slot.Call(host.Channel, null)).ConfigureAwait(true);
        var explicitAny = await DispatchAsync(worker, () => slot.Call(host.Channel, 1)).ConfigureAwait(true);
        var concrete = await DispatchAsync(worker, () => slot.Call(host.Channel, slot.ConcreteNumber)).ConfigureAwait(true);

        AssertSlot(slot, omitted, slot.OmittedLiteral);
        AssertSlot(slot, explicitAny, "Any");
        AssertSlot(slot, concrete, slot.ConcreteLiteral);

        // Every other call of the step is the same in the three requests.
        var sdk = new[] { omitted, explicitAny, concrete }.Select(ProductionWorkerAdapterRecorder.Record).ToArray();
        foreach (var (calls, literal) in sdk.Zip(new[] { slot.OmittedLiteral, "Any", slot.ConcreteLiteral }))
        {
            Assert.Single(calls, call => call == slot.SetterCall(literal));
            Assert.Equal(
                sdk[0].Where(call => !call.StartsWith(slot.SetterPrefix, StringComparison.Ordinal)),
                calls.Where(call => !call.StartsWith(slot.SetterPrefix, StringComparison.Ordinal)));
        }

        Assert.Equal(3, worker.Commands.Count);
    }

    [Theory]
    [MemberData(nameof(ScalarSlotNames))]
    public async Task ReferenceWithAnUndefinedTypeFailsBeforeDispatch(string name)
    {
        var slot = ScalarSlots()[name];
        var worker = new DispatchRecorder();
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        foreach (var number in new[] { UndefinedNumber, -1 })
        {
            await AssertRejectedBeforeDispatchAsync(worker, () => slot.Call(host.Channel, number),
                slot.TypePath, Api.RequestFieldConstraint.SupportedChoice).ConfigureAwait(true);
        }

        // An item reference rejects an explicit UNSPECIFIED, as before. An object reference
        // cannot tell it from an omitted type, so it takes the input's own type.
        if (slot.IsItem)
        {
            await AssertRejectedBeforeDispatchAsync(worker, () => slot.Call(host.Channel, 0),
                slot.TypePath, Api.RequestFieldConstraint.SupportedChoice).ConfigureAwait(true);
            Assert.Empty(worker.Commands);
        }
        else
        {
            AssertSlot(slot, await DispatchAsync(worker, () => slot.Call(host.Channel, 0)).ConfigureAwait(true),
                slot.OmittedLiteral);
        }
    }

    private static void AssertSlot(ScalarSlot slot, WorkerMpCommand command, string literal)
    {
        var argument = Assert.Single(command.InputArguments, input => input.Name == slot.Label);
        Assert.Equal("SetCollectionObjectNameArg2", argument.SdkBinding);
        if (slot.IsItem)
        {
            Assert.Equal(WorkerMpValueKind.CollectionItemName, argument.Kind);
            var value = Assert.IsType<WorkerCollectionItemNameValue>(argument.Value);
            Assert.Equal(("A", "N"), (value.CollectionName, value.ItemName));
        }
        else
        {
            Assert.Equal(WorkerMpValueKind.CollectionObjectName, argument.Kind);
            var value = Assert.IsType<WorkerCollectionObjectNameValue>(argument.Value);
            Assert.Equal(("A", "N"), (value.CollectionName, value.ObjectName));
        }

        Assert.Single(ProductionWorkerAdapterRecorder.Record(command), call => call == slot.SetterCall(literal));
    }

    private static async Task<WorkerMpCommand> DispatchAsync(DispatchRecorder worker, Func<Task> call)
    {
        var before = worker.Commands.Count;
        await call().ConfigureAwait(true);
        Assert.Equal(before + 1, worker.Commands.Count);
        return worker.Commands[^1];
    }

    private static async Task AssertRejectedBeforeDispatchAsync(
        DispatchRecorder worker, Func<Task> call, string fieldPath, Api.RequestFieldConstraint constraint)
    {
        var before = worker.Commands.Count;
        var exception = await Assert.ThrowsAsync<RpcException>(call).ConfigureAwait(true);

        Assert.Equal(StatusCode.InvalidArgument, exception.StatusCode);
        var error = Api.OperationError.Parser.ParseFrom(Assert.Single(exception.Trailers,
            entry => entry.Key == GrpcOperationOutcomeMapper.ErrorTrailerName).ValueBytes);
        Assert.Equal(
            (Api.OperationFailureKind.Validation, "request-validation-failed", Api.ExecutionDisposition.NotStarted),
            (error.Kind, error.DiagnosticCode, error.ExecutionDisposition));
        Assert.Equal(new Api.RequestValidationDetails { FieldPath = fieldPath, Constraint = constraint }, error.RequestValidation);
        Assert.Equal(before, worker.Commands.Count);
    }

    private static Api.CollectionItemName Entry(string collection, string item, int number) =>
        new() { CollectionName = collection, ItemName = item, ItemType = (Api.ItemType)number };

    private static async Task<GrpcTestHost> StartAsync(DispatchRecorder worker) =>
        await GrpcTestHost.StartAsync(worker, static app =>
        {
            app.MapGrpcService<GdtOperationsService>();
            app.MapGrpcService<RelationshipOperationsService>();
            app.MapGrpcService<InstrumentOperationsService>();
        }).ConfigureAwait(true);

    private static Api.GdtOperations.GdtOperationsClient Gdt(GrpcChannel channel) => new(channel);

    private static DateTime Deadline => DateTime.UtcNow.AddSeconds(20);

    private sealed record ListRoute(
        string FieldPath,
        string Label,
        bool ItemNameMustNotBeBlank,
        Func<GrpcChannel, IEnumerable<Api.CollectionItemName>, Task> Call,
        string[] SdkCalls);

    private static Dictionary<string, ListRoute> ListRoutes() => new(StringComparer.Ordinal)
    {
        ["DeleteFeatureChecks"] = new("feature_checks", "Feature Check Name List", true,
            (channel, entries) => Gdt(channel).DeleteFeatureChecksAsync(
                new() { FeatureChecks = { entries } }, deadline: Deadline).ResponseAsync,
            [
                "SetStep(\"Delete Feature Checks\")",
                "SetCollectionObjectNameRefListArg(\"Feature Check Name List\", {list})",
                "ExecuteStep()"
            ]),
        ["EvaluateFeatureChecks"] = new("feature_check_list", "Feature Check List", true,
            (channel, entries) => Gdt(channel).EvaluateFeatureChecksAsync(
                new() { FeatureCheckList = { entries }, SimultaneousEvaluation = true }, deadline: Deadline).ResponseAsync,
            [
                "SetStep(\"Evaluate Feature Checks\")",
                "SetCollectionObjectNameRefListArg(\"Feature Check List\", {list})",
                "SetBoolArg(\"Simultaneous Evaluation?\", true)",
                "SetBoolArg(\"Restrict Evaluations To Listed Checks?\", false)",
                "ExecuteStep()"
            ]),
        ["FeatureInspectionAutoFilter"] = new("feature_check_name_list", "Feature Check Name List", true,
            (channel, entries) => Gdt(channel).FeatureInspectionAutoFilterAsync(new()
            {
                PointNames = { new Api.PointName { CollectionName = "A", GroupName = "G", TargetName = "P1" } },
                GroupNames = { new Api.CollectionObjectName { CollectionName = "A", ObjectName = "G1", ObjectType = Api.ObjectType.PointGroup } },
                CloudNames = { new Api.CollectionObjectName { CollectionName = "A", ObjectName = "C1", ObjectType = Api.ObjectType.Cloud } },
                OffsetDirection = Api.OffsetDirectionType.PositiveOnly,
                MaxPointsPerFace = 5,
                FeatureCheckNameList = { entries }
            }, deadline: Deadline).ResponseAsync,
            [
                "SetStep(\"Feature Inspection Auto Filter\")",
                "SetPointNameRefListArg(\"Point Names\", [\"A::G::P1\"])",
                "SetCollectionObjectNameRefListArg(\"Group Names\", [\"A::G1::Point Group\"])",
                "SetCollectionObjectNameRefListArg(\"Cloud Names\", [\"A::C1::Cloud\"])",
                "SetDoubleArg(\"Surface Offset\", 0.1)",
                "SetDoubleArg(\"Edge Offset\", 0.1)",
                "SetOffsetDirectionTypeArg(\"Offset Direction\", \"Positive only\")",
                "SetBoolArg(\"Include Pts within Cylinder Axis Proximity?\", false)",
                "SetBoolArg(\"Enforce Max Pts per Face in Output?\", false)",
                "SetIntegerArg(\"Max Pts per Face\", 5)",
                "SetCollectionObjectNameRefListArg(\"Feature Check Name List\", {list})",
                "SetBoolArg(\"Include Datums?\", true)",
                "SetBoolArg(\"Create Cloud for Each Datum/Check\", false)",
                "ExecuteStep()"
            ]),
        ["GenerateFeatureCheckSummary"] = new("feature_check_list", "Feature Check List", true,
            (channel, entries) => Gdt(channel).GenerateFeatureCheckSummaryAsync(
                new() { FeatureCheckList = { entries }, SummaryTableName = "Checks" }, deadline: Deadline).ResponseAsync,
            [
                "SetStep(\"Generate Feature Check Summary\")",
                "SetCollectionObjectNameRefListArg(\"Feature Check List\", {list})",
                "SetStringArg(\"Summary Table Name\", \"Checks\")",
                "ExecuteStep()"
            ]),
        ["GenerateGeometryRelationshipSummary"] = new("relationship_ref_list", "Relationship Ref List", true,
            (channel, entries) => new Api.RelationshipOperations.RelationshipOperationsClient(channel)
                .GenerateGeometryRelationshipSummaryAsync(new() { RelationshipRefList = { entries } }, deadline: Deadline).ResponseAsync,
            [
                "SetStep(\"Generate Geometry Relationship Summary\")",
                "SetCollectionObjectNameRefListArg(\"Relationship Ref List\", {list})",
                "SetStringArg(\"Summary Table Name\", \"Geometry Relationship Summary\")",
                "ExecuteStep()"
            ]),
        // The instrument is the step's first input; the request needs it before its list is read.
        ["AutoMeasureBatchOfFeatures"] = new("features", "Feature List", false,
            (channel, entries) => new Api.InstrumentOperations.InstrumentOperationsClient(channel)
                .AutoMeasureBatchOfFeaturesAsync(new()
                {
                    Instrument = new Api.CollectionInstrumentId { CollectionName = "A", InstrumentId = 1 },
                    Features = { entries }
                }, deadline: Deadline).ResponseAsync,
            [
                "SetStep(\"Auto-Measure Batch of Features\")",
                "SetColInstIdArg(\"Instrument ID\", \"A\", 1)",
                "SetCollectionObjectNameRefListArg(\"Feature List\", {list})",
                "SetBoolArg(\"Wait for Complete\", true)",
                "ExecuteStep()"
            ])
    };

    /// <summary>One reference input; <c>Call</c> sends it as <c>A::N</c> with a raw type number, or none.</summary>
    private sealed record ScalarSlot(
        string FieldPath,
        string Label,
        bool IsItem,
        string OmittedLiteral,
        Func<GrpcChannel, int?, Task> Call)
    {
        public string TypePath => $"{FieldPath}.{(IsItem ? "item_type" : "object_type")}";

        // A concrete type other than the input's own: Datum for an item, Poly Surface for an object.
        public int ConcreteNumber => IsItem ? (int)Api.ItemType.Datum : (int)Api.ObjectType.PolySurface;

        public string ConcreteLiteral => IsItem ? "Datum" : "Poly Surface";

        public string SetterPrefix => $"SetCollectionObjectNameArg2(\"{Label}\", ";

        public string SetterCall(string literal) => $"{SetterPrefix}\"A\", \"N\", \"{literal}\")";
    }

    private static Api.CollectionItemName ItemReference(int? number)
    {
        var value = new Api.CollectionItemName { CollectionName = "A", ItemName = "N" };
        if (number is { } type)
        {
            value.ItemType = (Api.ItemType)type;
        }

        return value;
    }

    private static Api.CollectionObjectName ObjectReference(int? number) => new()
    {
        CollectionName = "A",
        ObjectName = "N",
        ObjectType = (Api.ObjectType)(number ?? 0)
    };

    private static Api.CollectionItemName UntypedFeatureCheck() => new() { CollectionName = "A", ItemName = "FC1" };

    private static Dictionary<string, ScalarSlot> ScalarSlots() => new(StringComparer.Ordinal)
    {
        ["DatumAlignment.feature_check"] = new("feature_check", "Feature Check", true, "Feature Check",
            (channel, number) => Gdt(channel).DatumAlignmentAsync(new()
            {
                FeatureCheck = ItemReference(number),
                ObjectsToMove = { new Api.CollectionObjectName { CollectionName = "A", ObjectName = "O1" } },
                InstrumentsToMove = { new Api.CollectionInstrumentId { CollectionName = "A", InstrumentId = 1 } },
                ApplyFeatureCheckTransform = true
            }, deadline: Deadline).ResponseAsync),
        ["EnableDisableDatumAlignmentForFeatureCheck.feature_check"] = new("feature_check", "Feature Check", true, "Feature Check",
            (channel, number) => Gdt(channel).EnableDisableDatumAlignmentForFeatureCheckAsync(new()
            {
                FeatureCheck = ItemReference(number),
                Alignment = new Api.CollectionItemName { CollectionName = "A", ItemName = "AL1" }
            }, deadline: Deadline).ResponseAsync),
        ["EnableDisableDatumAlignmentForFeatureCheck.alignment"] = new("alignment", "Alignment", true, "Alignment",
            (channel, number) => Gdt(channel).EnableDisableDatumAlignmentForFeatureCheckAsync(new()
            {
                FeatureCheck = UntypedFeatureCheck(),
                Alignment = ItemReference(number),
                EnableCustomInitialAlignment = true
            }, deadline: Deadline).ResponseAsync),
        ["EvaluateFeatureCheck.feature_check"] = new("feature_check", "Feature Check", true, "Feature Check",
            (channel, number) => Gdt(channel).EvaluateFeatureCheckAsync(
                new() { FeatureCheck = ItemReference(number) }, deadline: Deadline).ResponseAsync),
        ["GetFeatureCheckCylinderEvalOptions.feature_check"] = new("feature_check", "Feature Check", true, "Feature Check",
            (channel, number) => Gdt(channel).GetFeatureCheckCylinderEvalOptionsAsync(
                new() { FeatureCheck = ItemReference(number) }, deadline: Deadline).ResponseAsync),
        ["GetFeatureCheckDatumReferences.feature_check"] = new("feature_check", "Feature Check", true, "Feature Check",
            (channel, number) => Gdt(channel).GetFeatureCheckDatumReferencesAsync(
                new() { FeatureCheck = ItemReference(number) }, deadline: Deadline).ResponseAsync),
        ["GetFeatureCheckReportingFrame.feature_check"] = new("feature_check", "Feature Check", true, "Feature Check",
            (channel, number) => Gdt(channel).GetFeatureCheckReportingFrameAsync(
                new() { FeatureCheck = ItemReference(number) }, deadline: Deadline).ResponseAsync),
        ["GetFeatureCheckReportingOptions.feature_check"] = new("feature_check", "Feature Check", true, "Feature Check",
            (channel, number) => Gdt(channel).GetFeatureCheckReportingOptionsAsync(
                new() { FeatureCheck = ItemReference(number) }, deadline: Deadline).ResponseAsync),
        ["MakeGdtDatumAnnotation.auxiliary_geometry_relationship"] = new(
            "auxiliary_geometry_relationship", "Auxiliary Geometry Relationship", true, "Relationship",
            (channel, number) => Gdt(channel).MakeGdtDatumAnnotationAsync(new()
            {
                DatumName = "D",
                Objects = { new Api.CollectionObjectName { CollectionName = "A", ObjectName = "O1" } },
                GeometryRelationships = { new Api.CollectionItemName { CollectionName = "A", ItemName = "R1", ItemType = Api.ItemType.Relationship } },
                AuxiliaryObject = new Api.CollectionObjectName { CollectionName = "A", ObjectName = "AO" },
                AuxiliaryGeometryRelationship = ItemReference(number),
                IsSlot = true
            }, deadline: Deadline).ResponseAsync),
        ["MakeGdtFeatureCheckAnnotation.auxiliary_geometry_relationship"] = new(
            "auxiliary_geometry_relationship", "Auxiliary Geometry Relationship", true, "Relationship",
            (channel, number) => Gdt(channel).MakeGdtFeatureCheckAnnotationAsync(new()
            {
                FeatureAnnotationName = "F",
                Objects = { new Api.CollectionObjectName { CollectionName = "A", ObjectName = "O1" } },
                GeometryRelationships = { new Api.CollectionItemName { CollectionName = "A", ItemName = "R1", ItemType = Api.ItemType.Relationship } },
                AuxiliaryObject = new Api.CollectionObjectName { CollectionName = "A", ObjectName = "AO" },
                AuxiliaryGeometryRelationship = ItemReference(number),
                Tolerance = "0.5"
            }, deadline: Deadline).ResponseAsync),
        ["MakeSurfaceFaceListFromSurface.surface"] = new("surface", "Surface Name", false, "Surface",
            (channel, number) => Gdt(channel).MakeSurfaceFaceListFromSurfaceAsync(
                new() { Surface = ObjectReference(number) }, deadline: Deadline).ResponseAsync),
        ["SetFeatureCheckCylinderEvalOptions.feature_check"] = new("feature_check", "Feature Check", true, "Feature Check",
            (channel, number) => Gdt(channel).SetFeatureCheckCylinderEvalOptionsAsync(
                new() { FeatureCheck = ItemReference(number), EnableActualDiameterOverride = true, ActualDiameterOverride = 2.5 },
                deadline: Deadline).ResponseAsync),
        ["SetFeatureCheckReportingFrame.feature_check"] = new("feature_check", "Feature Check", true, "Feature Check",
            (channel, number) => Gdt(channel).SetFeatureCheckReportingFrameAsync(new()
            {
                FeatureCheck = ItemReference(number),
                ReportingFrame = new Api.CollectionObjectName { CollectionName = "A", ObjectName = "F1" }
            }, deadline: Deadline).ResponseAsync),
        ["SetFeatureCheckReportingFrame.reporting_frame"] = new("reporting_frame", "Reporting Frame", false, "Frame",
            (channel, number) => Gdt(channel).SetFeatureCheckReportingFrameAsync(new()
            {
                FeatureCheck = UntypedFeatureCheck(),
                ReportingFrame = ObjectReference(number)
            }, deadline: Deadline).ResponseAsync),
        ["SetFeatureCheckReportingOptions.feature_check"] = new("feature_check", "Feature Check", true, "Feature Check",
            (channel, number) => Gdt(channel).SetFeatureCheckReportingOptionsAsync(
                new() { FeatureCheck = ItemReference(number), IncludeTitle = true }, deadline: Deadline).ResponseAsync)
    };

    /// <summary>
    /// Takes each command across the real private control frame, as the supervisor sends it to
    /// the worker, records what arrives, and completes it with one valid value per output.
    /// </summary>
    private sealed class DispatchRecorder : IWorkerCommandExecutor
    {
        public List<WorkerMpCommand> Commands { get; } = [];

        public async Task<WorkerExecutionOutcome> ExecuteAsync(
            WorkerMpCommand command, CancellationToken cancellationToken = default)
        {
            using var stream = new MemoryStream();
            using (var sender = new WorkerControlChannel(stream, leaveOpen: true))
            {
                await sender.SendAsync(WorkerControlMessage.Execute(Guid.NewGuid(), command), cancellationToken)
                    .ConfigureAwait(false);
            }

            stream.Position = 0;
            using var receiver = new WorkerControlChannel(stream, leaveOpen: true);
            var received = (await receiver.ReceiveAsync(cancellationToken).ConfigureAwait(false)).Command
                ?? throw new InvalidOperationException("The frame carried no command.");
            Commands.Add(received);

            WorkerMpOutputValue[] outputs = [.. received.OutputArguments.Select(static output =>
                new WorkerRetrievedOutput(output.Name, output.Kind, Sample(output.Kind)))];
            var execution = WorkerMpExecutionResult.FromEvidence(true, true, true, 2, 1, outputs, "completed");
            return new WorkerExecutionOutcome(
                WorkerExecutionStatus.Completed, WorkerExecutionDisposition.Completed, execution, null, "completed", 1);
        }

        private static WorkerMpValue Sample(WorkerMpValueKind kind) => kind switch
        {
            WorkerMpValueKind.Logical => new WorkerBooleanValue(true),
            WorkerMpValueKind.Text => new WorkerTextValue("T"),
            WorkerMpValueKind.FloatingPoint => new WorkerDoubleValue(1.5),
            WorkerMpValueKind.WholeNumber => new WorkerIntegerValue(1),
            WorkerMpValueKind.WorldTransform => new WorkerWorldTransformValue(
                new WorkerTransformValue([1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]), 1),
            WorkerMpValueKind.CollectionObjectName => new WorkerCollectionObjectNameValue("A", "F1", WorkerObjectTypeValue.Frame),
            WorkerMpValueKind.CollectionObjectNameList => new WorkerCollectionObjectNameListValue(
                [new WorkerCollectionObjectNameValue("A", "O1", WorkerObjectTypeValue.PointGroup)]),
            WorkerMpValueKind.CollectionItemNameList => new WorkerCollectionItemNameListValue(
                [new WorkerCollectionItemNameValue("A", "R1", WorkerItemTypeValue.Relationship)]),
            _ => throw new InvalidOperationException($"No sample output for {kind}.")
        };
    }
}
