using System.Collections;
using Briosa.Server.Operations;
using Briosa.Server.Operations.EventOperations;
using Briosa.Server.Operations.ReportingOperations;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Grpc.Core;
using Api = global::Briosa;
using Builder = Briosa.Server.Tests.OperationConditionalOptionTests.OperationBuilder;
using Pair = Briosa.Server.Tests.ItemReferenceInputs.Pair;
using Sweep = Briosa.Server.Tests.RequestValidationDetailTests;

namespace Briosa.Server.Tests;

public sealed class ItemReferenceInputTests
{
    private static readonly Lazy<IReadOnlyDictionary<string, Sweep.ImplementedOperation>> Operations =
        new(() => Sweep.ImplementedOperations().Where(operation =>
                ItemReferenceInputs.ByRpc.ContainsKey(operation.Descriptor.Rpc))
            .ToDictionary(operation => operation.Descriptor.Rpc, StringComparer.Ordinal));

    public static IEnumerable<object[]> Inputs =>
        ItemReferenceInputs.ByRpc.SelectMany(entry =>
            entry.Value.Select(pair => new object[] { entry.Key, pair.Item }));

    [Fact]
    public void TheSchemaDoesNotPairUnrelatedFields()
    {
        foreach (var operation in Sweep.ImplementedOperations())
        {
            var expected = ItemReferenceInputs.ByRpc.TryGetValue(operation.Descriptor.Rpc, out var pairs)
                ? pairs.SelectMany(pair => new[] { pair.Legacy, pair.Item }).Order(StringComparer.Ordinal)
                : Enumerable.Empty<string>();
            var explained = operation.Request.Fields.InFieldNumberOrder()
                .Where(field => Cli.Engine.ReferenceAlternatives.Describe(field) is not null)
                .Select(field => field.Name).Order(StringComparer.Ordinal);
            Assert.Equal(expected, explained);
        }
    }

    [Theory]
    [MemberData(nameof(Inputs))]
    public void BothToolsExplainTheExactPairAndItsConflict(string rpc, string field)
    {
        var pair = Assert.Single(ItemReferenceInputs.ByRpc[rpc], value => value.Item == field);
        var descriptor = Operations.Value[rpc].Request;
        var request = descriptor.Parser.ParseFrom(Array.Empty<byte>());
        var legacy = descriptor.FindFieldByName(pair.Legacy);
        var item = descriptor.FindFieldByName(pair.Item);
        var rule = pair.Optional
            ? $"Supply at most one of {pair.Legacy} and {pair.Item}. Both may be omitted."
            : pair.Repeated
                ? $"Supply entries in exactly one of {pair.Legacy} and {pair.Item}."
                : $"Supply exactly one of {pair.Legacy} and {pair.Item}.";
        var schema = Cli.Engine.RequestSchema.Build(descriptor);
        var fields = schema["$defs"]![descriptor.FullName]!["properties"]!;
        foreach (var name in new[] { pair.Legacy, pair.Item })
        {
            Assert.Equal(rule, fields[name]!["description"]?.GetValue<string>());
        }

        Assert.Null(Cli.Engine.ReferenceAlternatives.Conflict(request));
        Put(request, legacy, new Api.CollectionObjectName());
        Assert.Null(Cli.Engine.ReferenceAlternatives.Conflict(request));
        Put(request, item, new Api.CollectionItemName());
        Assert.Equal(rule, Cli.Engine.ReferenceAlternatives.Conflict(request));
        legacy.Accessor.Clear(request);
        Assert.Null(Cli.Engine.ReferenceAlternatives.Conflict(request));
    }

    [Theory]
    [MemberData(nameof(Inputs))]
    public void EachInputPreservesItsFieldIdentityAndExactSdkValue(string rpc, string field)
    {
        var pair = Assert.Single(ItemReferenceInputs.ByRpc[rpc], value => value.Item == field);
        var operation = Operations.Value[rpc];
        var build = Builder.For(operation.Descriptor.OperationId).Create;
        var legacy = Field(operation.Request, pair.Legacy, pair.LegacyTag, typeof(Api.CollectionObjectName), pair.Repeated);
        var item = Field(operation.Request, field, pair.ItemTag, typeof(Api.CollectionItemName), pair.Repeated);
        var request = Sweep.Baseline(operation, out var problem);
        Assert.True(request is not null, $"{rpc}: {problem}");

        // Only the argument under test changes. In particular the other name
        // on RenameEvent, or a pipe, frame or point group, stays distinct.
        legacy.Accessor.Clear(request);
        if (pair.Optional)
        {
            Assert.DoesNotContain(build(request).InputArguments, arg => arg.Name == pair.Label);
        }
        else
        {
            var missing = Assert.Throws<RequestFieldViolation>(() => build(request));
            Assert.Equal(pair.Legacy, missing.FieldPath);
            Assert.Equal(pair.Repeated ? Api.RequestFieldConstraint.NotEmpty : Api.RequestFieldConstraint.Required,
                missing.Constraint);
        }

        var original = new Api.CollectionObjectName { CollectionName = "C", ObjectName = "One", ObjectType = (Api.ObjectType)17 };
        Put(request, legacy, original);
        var before = build(request);
        Check(before, pair, "Plane");
        original.ObjectType = Api.ObjectType.Unspecified;
        Check(build(request), pair, "Any");

        original.ObjectType = (Api.ObjectType)1234;
        Assert.Equal(pair.Legacy + ".object_type", Assert.Throws<RequestFieldViolation>(() => build(request)).FieldPath);
        original.ObjectType = (Api.ObjectType)5;
        // SA 2024 reserves the Enhanced Cloud numbers for both encodings.
        Assert.Equal(pair.Legacy + ".object_type", Assert.Throws<RequestFieldViolation>(() => build(request)).FieldPath);
        original.ObjectType = Api.ObjectType.Unspecified;
        if (pair.Repeated)
        {
            var second = new Api.CollectionObjectName { CollectionName = "D", ObjectType = Api.ObjectType.Plane };
            Put(request, legacy, second);
            Assert.Contains($"SetCollectionObjectNameRefListArg(\"{pair.Label}\", " +
                $"[\"C::One::Any\", \"D::::Plane\"])", ProductionWorkerAdapterRecorder.Record(build(request)));
            second.ObjectName = "X::Y";
            Assert.Equal(pair.Legacy + ".object_name", Assert.Throws<RequestFieldViolation>(() => build(request)).FieldPath);
            second.ObjectName = "";
        }

        // The old field's 17 is Plane. Item 17 is Ellipse. The two
        // encodings for one input must never be concatenated or preferred.
        var typed = Item("One", (Api.ItemType)17);
        Put(request, item, typed);
        Assert.Throws<ArgumentException>(() => build(request));
        legacy.Accessor.Clear(request);
        var after = build(request);
        Check(after, pair, "Ellipse");
        Assert.Equal(before.StepName, after.StepName);
        Assert.Equal(before.InputArguments.Select(arg => arg.Name), after.InputArguments.Select(arg => arg.Name));
        // A shared literal must produce exactly the same call sequence, including
        // every unrelated argument. Compare without ignoring any calls or strings.
        typed.ItemType = Api.ItemType.Plane;
        Assert.Equal(ProductionWorkerAdapterRecorder.Record(before),
            ProductionWorkerAdapterRecorder.Record(build(request)));

        typed.ClearItemType();
        Check(build(request), pair, "Any");
        foreach (var invalid in new[] { Api.ItemType.Unspecified, (Api.ItemType)1234 })
        {
            typed.ItemType = invalid;
            var violation = Assert.Throws<RequestFieldViolation>(() => build(request));
            Assert.Equal(field + ".item_type", violation.FieldPath);
            Assert.Equal(Api.RequestFieldConstraint.SupportedChoice, violation.Constraint);
        }

        typed.ItemType = (Api.ItemType)10;
        Assert.Equal(field + ".item_type", Assert.Throws<RequestFieldViolation>(() => build(request)).FieldPath);
        var (type, literal) = Sample(pair);
        typed.ItemType = type;
        Check(build(Sweep.Copy(request)), pair, literal);
        typed.ItemName = pair.Repeated ? "X::Y" : "  ";
        var badName = Assert.Throws<RequestFieldViolation>(() => build(request));
        Assert.Equal(field + ".item_name", badName.FieldPath);
        if (pair.Repeated)
        {
            typed.ItemName = "One";
            typed.CollectionName = "Parts:";
            Assert.Equal(field + ".collection_name", Assert.Throws<RequestFieldViolation>(() => build(request)).FieldPath);
            typed.CollectionName = "C";
            Put(request, item, Item("Two", Api.ItemType.Plane));
            Put(request, item, new Api.CollectionItemName { CollectionName = "D" });
            var command = build(Sweep.Copy(request));
            Assert.Contains($"SetCollectionObjectNameRefListArg(\"{pair.Label}\", " +
                $"[\"C::One::{literal}\", \"C::Two::Plane\", \"D::::Any\"])", ProductionWorkerAdapterRecorder.Record(command));
        }
    }

    private static FieldDescriptor Field(MessageDescriptor message, string name, int tag, Type type, bool repeated)
    {
        var field = message.FindFieldByNumber(tag);
        Assert.NotNull(field);
        Assert.Equal(name, field.Name);
        Assert.Equal(type, field.MessageType.ClrType);
        Assert.Equal(repeated, field.IsRepeated);
        Assert.Equal(!repeated, field.HasPresence);
        return field;
    }

    private static void Put(IMessage request, FieldDescriptor field, IMessage reference)
    {
        if (field.IsRepeated)
        {
            ((IList)field.Accessor.GetValue(request)).Add(reference);
        }
        else
        {
            field.Accessor.SetValue(request, reference);
        }
    }

    private static (Api.ItemType, string) Sample(Pair pair) => pair.Legacy switch
    {
        "dimension_name" => (Api.ItemType.Dimension, "Dimension"),
        "scale_bar_name" => (Api.ItemType.ScaleBar, "Scale Bar"),
        "chart_name" => (Api.ItemType.Chart, "Chart"),
        "requested_tcp_fixture" or "tcp_fixture" => (Api.ItemType.TcpFixture, "TCP Fixture"),
        "relationship_name" or "geometry_relationships" => (Api.ItemType.Relationship, "Relationship"),
        "calibration_appliance_node" or "calibration_appliance_node_to_delete" or "calibration_appliance_node_to_add" =>
            (Api.ItemType.CalibrationApplianceNode, "Calibration Appliance Node"),
        "report_name" or "new_sa_report_name" or "output_sa_report_name" => (Api.ItemType.SaReport, "SA Report"),
        "report_template_name" or "sa_report_template" or "report_template" =>
            (Api.ItemType.SaReportTemplate, "SA Report Template"),
        "relationship_watch_window_properties" => (Api.ItemType.Table, "Table"),
        "event_name" or "new_event_name" or "original_event_name" or "item_name" or "items_to_report" =>
            (Api.ItemType.Event, "Event"),
        _ => throw new InvalidOperationException(pair.Legacy)
    };

    private static void Check(WorkerMpCommand command, Pair pair, string literal)
    {
        var input = Assert.Single(command.InputArguments, argument => argument.Name == pair.Label);
        var setter = pair.Repeated ? "SetCollectionObjectNameRefListArg" : "SetCollectionObjectNameArg2";
        Assert.Equal(setter, input.SdkBinding);
        Assert.Equal(pair.Repeated ? WorkerMpValueKind.CollectionItemNameList : WorkerMpValueKind.CollectionItemName,
            input.Kind);
        var calls = ProductionWorkerAdapterRecorder.Record(command);
        Assert.Equal("ExecuteStep()", calls[^1]);
        var expected = pair.Repeated
            ? $"SetCollectionObjectNameRefListArg(\"{pair.Label}\", [\"C::One::{literal}\"])"
            : $"SetCollectionObjectNameArg2(\"{pair.Label}\", \"C\", \"One\", \"{literal}\")";
        Assert.Equal(expected, Assert.Single(calls, call => call.StartsWith($"{setter}(\"{pair.Label}\",", StringComparison.Ordinal)));
    }

    private static Api.CollectionItemName Item(string name, Api.ItemType type) =>
        new() { CollectionName = "C", ItemName = name, ItemType = type };

    private static DateTime Deadline => DateTime.UtcNow.AddSeconds(20);

    [Fact]
    public async Task ReturnedEventCanBeRenamedThenDeletedWithoutLosingItsType()
    {
        var script = new SdkScript();
        script.MethodGetters[("GetObjectNameArg", "Resultant Item")] = SdkGetter.Delivers("C,First,Event,");
        var worker = new ScriptedAdapterWorker(script);
        var host = await GrpcTestHost.StartAsync<EventOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var client = new Api.EventOperations.EventOperationsClient(host.Channel);
        var first = (await client.GetIthEventFromEventRefListAsync(
            new() { EventList = { Item("First", Api.ItemType.Event) } }, deadline: Deadline)).ResultantItem;
        var second = Item("Next", Api.ItemType.Event);
        await client.RenameEventAsync(new() { OriginalEventItem = first, NewEventItem = second }, deadline: Deadline);
        await client.DeleteEventAsync(new() { EventItem = second }, deadline: Deadline);
        Assert.Equal(3, worker.Commands.Count);
        Assert.Equal(
            [
                "SetStep(\"Rename Event\")",
                "SetCollectionObjectNameArg2(\"Original Event Name\", \"C\", \"First\", \"Event\")",
                "SetCollectionObjectNameArg2(\"New Event Name\", \"C\", \"Next\", \"Event\")",
                "SetBoolArg(\"Overwrite if exists?\", false)", "ExecuteStep()", "GetMPStepResult()"
            ], worker.SdkCalls[1]);
        Assert.Contains("SetCollectionObjectNameArg2(\"Event Name\", \"C\", \"Next\", \"Event\")", worker.SdkCalls[2]);
    }

    [Fact]
    public async Task ReportRequiresOneListAndKeepsTheOrderAndTypeOfEachItem()
    {
        var script = new SdkScript { ReferenceListSettersRefuseEmptyOrBareArrays = true };
        var worker = new ScriptedAdapterWorker(script);
        var host = await GrpcTestHost.StartAsync<ReportingOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var client = new Api.ReportingOperations.ReportingOperationsClient(host.Channel);
        var request = new Api.AppendItemsToSaReportRequest { ReportItem = Item("Report", Api.ItemType.SaReport) };
        await Refused();
        request.ReportItems.Add(Item("D", Api.ItemType.Dimension));
        request.ItemsToReport.Add(new Api.CollectionObjectName { ObjectName = "Other" });
        await Refused();
        request.ItemsToReport.Clear();
        request.ReportItems.Add(Item("Bad::Name", Api.ItemType.Event));
        await Refused();
        Assert.Empty(worker.Commands);
        request.ReportItems[1].ItemName = "E";
        await client.AppendItemsToSaReportAsync(request, deadline: Deadline);
        Assert.Equal(new SdkReferenceListSetterCall("SetCollectionObjectNameRefListArg", "Items To Report", true, 2, true),
            Assert.Single(script.ReferenceListSetterCalls));
        var calls = Assert.Single(worker.SdkCalls);
        Assert.Contains("SetCollectionObjectNameArg2(\"Report Name\", \"C\", \"Report\", \"SA Report\")", calls);
        Assert.Contains("SetCollectionObjectNameRefListArg(\"Items To Report\", [\"C::D::Dimension\", \"C::E::Event\"])", calls);

        async Task Refused()
        {
            var exception = await Assert.ThrowsAsync<RpcException>(() =>
                client.AppendItemsToSaReportAsync(request, deadline: Deadline).ResponseAsync).ConfigureAwait(true);
            Assert.Equal(StatusCode.InvalidArgument, exception.StatusCode);
            var error = Api.OperationError.Parser.ParseFrom(Assert.Single(exception.Trailers,
                entry => entry.Key == GrpcOperationOutcomeMapper.ErrorTrailerName).ValueBytes);
            Assert.Equal(Api.ExecutionDisposition.NotStarted, error.ExecutionDisposition);
        }
    }
}
