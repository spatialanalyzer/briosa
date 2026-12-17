using Briosa.Cli.Engine;
using Briosa.Cli.Tests.Mcp;
using Google.Protobuf;

namespace Briosa.Cli.Tests;

public sealed class SingleNameEvidenceTests
{
    private const string Variable = "variables.get_collection_object_name_variable";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BothToolsRejectAnIncompleteVariableEvenWithARetrievedRow(bool missingValue)
    {
        var operation = GenuineResponses.Operation(Variable);
        var result = Assert.IsType<GetCollectionObjectNameVariableResult>(GenuineResponses.Complete(operation, 2).Result);
        if (missingValue)
        {
            result.Value = null;
        }
        else
        {
            result.Value.ObjectType = ObjectType.Unspecified;
        }

        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.Ok(result);
        await using var mcp = McpRun.Start(server.Endpoint);
        await mcp.InitializeAsync();

        var cli = await CliRun.RunAsync(["call", Variable, "--json", """{"name":"V"}""", "--endpoint", server.Endpoint]);
        var query = await mcp.ToolAsync(11, "briosa_query",
            """{"operation_id":"variables.get_collection_object_name_variable","request":{"name":"V"}}""");

        Assert.Equal(0, await mcp.CloseAsync());
        Assert.Equal((10, "completion_evidence_unavailable"), (cli.ExitCode, cli.Outcome));
        Assert.Equal("result-output-missing", cli.DiagnosticCode);
        McpQueryOutcomeTests.AssertResult(query, "completion_evidence_unavailable", isError: false, doNotRetry: true);
        Assert.Equal(cli.DiagnosticCode, query.DiagnosticCode);
        // Preserve the raw reply for inspection without certifying it.
        Assert.Null(cli.Execution["disposition"]);
        Assert.Null(query.Execution["disposition"]);
        Assert.Contains("operation-evidence-conflict", CallOutcomeTests.Warnings(cli));
        Assert.Contains("operation-evidence-conflict", query.Warnings);
        Assert.NotNull(cli.Data["result"]);
        Assert.NotNull(query.Data["result"]);
        Assert.Equal(2, server.MpCalls.Count);
    }

    [Fact]
    public void AnErrorMustNameTheFailedGetterExactly()
    {
        var op = GenuineResponses.Operation(Variable);
        var reply = GenuineResponses.FirstOutputFailed(op);
        var exception = Assert.IsType<Grpc.Core.RpcException>(reply.Error);
        var error = OperationError.Parser.ParseFrom(Assert.Single(exception.Trailers).ValueBytes);
        var row = Assert.Single(error.MpExecution.OutputRetrievals);
        BridgeOutcome Outcome() => GenuineResponses.Classify(op, exception.StatusCode, error).Outcome;

        Assert.Equal("value", row.FieldName);
        Assert.Equal(BridgeOutcome.OutputsIncomplete, Outcome());
        row.FieldName = "value.object_type";
        Assert.Equal(BridgeOutcome.CompletionEvidenceUnavailable, Outcome());
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void AValidNameCannotHideAFailureDiagnosticOnAnotherRetrievedOutput(int code)
    {
        var op = GenuineResponses.Operation("analysis_operations.query_point_to_objects");
        var reply = GenuineResponses.Complete(op, code);
        var row = Assert.Single(reply.Details!.OutputRetrievals, row => row.FieldName == "d_x");
        BridgeOutcome Outcome() => GenuineResponses.Classify(op, reply).Outcome;

        Assert.Equal(code == 2 ? BridgeOutcome.Succeeded : BridgeOutcome.PartialSuccess, Outcome());
        row.DiagnosticCode = "sdk-output-getter-rejected";
        Assert.Equal(BridgeOutcome.CompletionEvidenceUnavailable, Outcome());
    }

    [Fact]
    public void TrappingErrorsRequireTheThreeDistinctGetterRows()
    {
        var op = GenuineResponses.Operation("instrument_operations.get_current_trapping_status");
        var reply = GenuineResponses.FirstOutputFailed(op);
        var exception = Assert.IsType<Grpc.Core.RpcException>(reply.Error);
        var error = OperationError.Parser.ParseFrom(Assert.Single(exception.Trailers).ValueBytes);
        var instrument = Assert.Single(error.MpExecution.OutputRetrievals, row => row.FieldName == "status.instrument");
        BridgeOutcome Outcome() => GenuineResponses.Classify(op, exception.StatusCode, error).Outcome;

        Assert.Equal(BridgeOutcome.OutputsIncomplete, Outcome());
        instrument.FieldName = "status.instrument.instrument_id";
        Assert.Equal(BridgeOutcome.CompletionEvidenceUnavailable, Outcome());
        instrument.FieldName = "status.focused_item";
        Assert.Equal(BridgeOutcome.CompletionEvidenceUnavailable, Outcome());
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void TrappingReportsInstrumentFieldsWithoutApplyingRequestValidation(int code)
    {
        var op = GenuineResponses.Operation("instrument_operations.get_current_trapping_status");
        var reply = GenuineResponses.Complete(op, code);
        var status = Assert.IsType<GetCurrentTrappingStatusResult>(reply.Result).Status;
        var instrument = status.Instrument;
        var expected = code == 2 ? BridgeOutcome.Succeeded : BridgeOutcome.PartialSuccess;
        BridgeOutcome Outcome() => GenuineResponses.Classify(op, reply).Outcome;

        instrument.InstrumentId = 0;
        Assert.Equal(expected, Outcome());
        // This preserves the reported fields. A blank collection is unusable
        // as a subsequent request, even when its retrieval was successful.
        status.Instrument = instrument.Clone();
        status.Instrument.CollectionName = "";
        Assert.Equal(expected, Outcome());
        status.Instrument = null;
        Assert.Equal(BridgeOutcome.CompletionEvidenceUnavailable, Outcome());
        status.Instrument = instrument.Clone();
        status.Instrument.ClearInstrumentId();
        Assert.Equal(BridgeOutcome.CompletionEvidenceUnavailable, Outcome());
        status.Instrument = instrument.Clone();
        status.Instrument.ClearCollectionName();
        Assert.Equal(BridgeOutcome.CompletionEvidenceUnavailable, Outcome());
    }

    [Fact]
    public void FocusedItemCannotSubstituteForAnotherTrappingOutput()
    {
        var op = GenuineResponses.Operation("instrument_operations.get_current_trapping_status");
        var reply = GenuineResponses.Complete(op, 2);
        var row = Assert.Single(reply.Details!.OutputRetrievals, entry => entry.FieldName == "status.active");
        row.FieldName = "status.focused_item.item_type";
        Assert.Equal(BridgeOutcome.CompletionEvidenceUnavailable, GenuineResponses.Classify(op, reply).Outcome);
    }

    // One row per single-name getter. The selector is included as a control.
    [Theory]
    [InlineData(Variable, "value", true)]
    [InlineData("analysis_operations.get_object_reporting_frame", "reporting_frame", false)]
    [InlineData("analysis_operations.query_point_to_objects", "resultant_object", false)]
    [InlineData("construction_operations.make_collection_object_name_ensure_unique", "collection_object_name", true)]
    [InlineData("construction_operations.make_collection_object_name_runtime_select", "resultant_collection_object_name", false)]
    [InlineData("event_operations.get_ith_event_from_event_ref_list", "resultant_item", true)]
    [InlineData("gdt_operations.get_feature_check_reporting_frame", "reporting_frame", false)]
    [InlineData("instrument_operations.construct_mirror_from_two_points", "mirror_plane", false)]
    [InlineData("instrument_operations.construct_tcp_fixture", "resulting_tcp_fixture_item", true)]
    [InlineData("instrument_operations.get_current_trapping_status", "status.focused_item", true)]
    [InlineData("relationship_operations.get_geom_relationship_auto_vectors", "auto_vectors_nominal_name", true)]
    [InlineData("relationship_operations.get_geom_relationship_auto_vectors", "auto_vectors_fit_name", true)]
    [InlineData("relationship_operations.get_geom_relationship_measured_geometry", "measured_geometry", false)]
    [InlineData("relationship_operations.get_geom_relationship_nominal_geometry", "nominal_geometry", false)]
    [InlineData("relationship_operations.get_geom_relationship_projection_plane", "projection_plane_name", true)]
    [InlineData("relationship_operations.get_pipe_relationship_properties", "pipe_1_object_name", false)]
    [InlineData("relationship_operations.get_pipe_relationship_properties", "pipe_2_object_name", false)]
    [InlineData("relationship_operations.get_point_to_point_relationship_statistics", "reference_frame", false)]
    [InlineData("relationship_operations.get_relationship_reporting_frame", "reporting_frame", false)]
    [InlineData("utility_operations.get_working_frame_properties", "working_frame", true)]
    [InlineData("vector_operations.get_ith_vector_from_vector_name_ref_list", "vector_group_name", true)]
    public void CheckTheNameAndItsOwnRetrievalRow(string id, string path, bool allowsAny)
    {
        ArgumentNullException.ThrowIfNull(path);
        var op = GenuineResponses.Operation(id);
        foreach (var code in new[] { 2, 4 })
        {
            var reply = GenuineResponses.Complete(op, code);
            var result = Assert.IsAssignableFrom<IMessage>(reply.Result);
            var owner = result is GetCurrentTrappingStatusResult trap ? (IMessage)trap.Status : result;
            var field = owner.Descriptor.FindFieldByName(path.Split('.')[^1]);
            var original = field.Accessor.GetValue(owner);
            var expected = code == 2 ? BridgeOutcome.Succeeded : BridgeOutcome.PartialSuccess;
            const BridgeOutcome rejected = BridgeOutcome.CompletionEvidenceUnavailable;
            BridgeOutcome Outcome() => GenuineResponses.Classify(op, reply).Outcome;
            Assert.Equal(expected, Outcome());

            field.Accessor.Clear(owner);
            Assert.Equal(rejected, Outcome());
            field.Accessor.SetValue(owner, original);
            if (original is CollectionItemName item)
            {
                var valid = item.Clone();
                item.ClearItemType();
                Assert.Equal(rejected, Outcome());
                item.ItemType = (ItemType)4242;
                Assert.Equal(rejected, Outcome());
                item.ItemType = ItemType.Any;
                Assert.Equal(allowsAny ? expected : rejected, Outcome());
                item.ItemName = " ";
                Assert.Equal(rejected, Outcome());
                item.ItemName = valid.ItemName;
                item.ClearCollectionName();
                Assert.Equal(rejected, Outcome());
                field.Accessor.SetValue(owner, valid);
            }
            else
            {
                var value = Assert.IsType<CollectionObjectName>(original);
                var valid = value.Clone();
                value.ObjectType = ObjectType.Unspecified;
                Assert.Equal(rejected, Outcome());
                value.ObjectType = (ObjectType)4242;
                Assert.Equal(rejected, Outcome());
                value.ObjectType = ObjectType.Any;
                Assert.Equal(allowsAny ? expected : rejected, Outcome());
                value.ObjectType = valid.ObjectType;
                value.ObjectName = " ";
                Assert.Equal(rejected, Outcome());
                value.ObjectName = valid.ObjectName;
                value.ClearCollectionName();
                Assert.Equal(rejected, Outcome());
                field.Accessor.SetValue(owner, valid);
            }

            Assert.Equal(expected, Outcome());
            var rows = reply.Details!.OutputRetrievals;
            var row = Assert.Single(rows, entry => entry.FieldName == path);
            row.DiagnosticCode = "sdk-output-getter-refused";
            Assert.Equal(rejected, Outcome());
            row.DiagnosticCode = "";
            Assert.Equal(rejected, Outcome());
            row.ClearDiagnosticCode();
            rows.Add(row.Clone());
            Assert.Equal(rejected, Outcome());
            rows[rows.Count - 1].FieldName = path + ".collection_name";
            Assert.Equal(rejected, Outcome());
            rows.RemoveAt(rows.Count - 1);
            row.FieldName = path + ".collection_name";
            Assert.Equal(rejected, Outcome());
            row.FieldName = path;
            Assert.Equal(expected, Outcome());
        }
    }
}
