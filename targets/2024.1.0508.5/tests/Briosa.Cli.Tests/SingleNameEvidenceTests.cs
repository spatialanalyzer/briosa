using Briosa.Cli.Engine;
using Briosa.Cli.Tests.Mcp;
using Briosa.Worker.Control;
using Google.Protobuf;

namespace Briosa.Cli.Tests;

public sealed class SingleNameEvidenceTests
{
    private const string Variable = "variables.get_collection_object_name_variable";
    private const string Query = "analysis_operations.query_point_to_objects";
    private const string Pipes = "relationship_operations.get_pipe_relationship_properties";

    // The other outputs of every result with a top-level object or item reference.
    // Each CreateResult assigns all of them from the retrieved values (#630).
    private static readonly string[] AssignedSiblings =
    [
        Query + ".d_x", Query + ".d_y", Query + ".d_z", Query + ".d_mag",
        "relationship_operations.get_geom_relationship_auto_vectors.auto_vectors_nominal_enabled",
        "relationship_operations.get_geom_relationship_auto_vectors.auto_vectors_fit_enabled",
        "relationship_operations.get_geom_relationship_auto_vectors.points_type",
        Pipes + ".pipe_1_inner_diameter", Pipes + ".pipe_1_outer_diameter", Pipes + ".pipe_1_cut_begin",
        Pipes + ".pipe_1_cut_end", Pipes + ".pipe_2_inner_diameter", Pipes + ".pipe_2_outer_diameter",
        Pipes + ".pipe_2_cut_begin", Pipes + ".pipe_2_cut_end",
        "relationship_operations.get_point_to_point_relationship_statistics.delta_x",
        "relationship_operations.get_point_to_point_relationship_statistics.delta_y",
        "relationship_operations.get_point_to_point_relationship_statistics.delta_z",
        "relationship_operations.get_point_to_point_relationship_statistics.delta_magnitude",
        "utility_operations.get_working_frame_properties.frame_name",
        "utility_operations.get_working_frame_properties.collection_name",
        "vector_operations.get_ith_vector_from_vector_name_ref_list.vector_name",
        "vector_operations.get_ith_vector_from_vector_name_ref_list.begin_in_working",
        "vector_operations.get_ith_vector_from_vector_name_ref_list.end_in_working",
        "vector_operations.get_ith_vector_from_vector_name_ref_list.total_delta_in_working",
        "vector_operations.get_ith_vector_from_vector_name_ref_list.ijk_unit_vector_in_working",
        "vector_operations.get_ith_vector_from_vector_name_ref_list.magnitude"
    ];

    private static readonly string[] PipeRows =
    [
        "pipe_1_object_name", "pipe_1_inner_diameter", "pipe_1_outer_diameter", "pipe_1_cut_begin", "pipe_1_cut_end",
        "pipe_2_object_name", "pipe_2_inner_diameter", "pipe_2_outer_diameter", "pipe_2_cut_begin", "pipe_2_cut_end"
    ];

    private static IEnumerable<GenuineOperation> SingleNameOperations => GenuineResponses.Operations.Where(operation =>
        operation.Result == GetCurrentTrappingStatusResult.Descriptor ||
        operation.Result.Fields.InFieldNumberOrder().Any(SingleNameEvidence.IsSingleName));

    // The server's own mapping of a clean reply whose scalar outputs are zero, false or empty.
    private static GenuineReply ZeroReply(GenuineOperation operation, int code) =>
        GenuineResponses.Map(operation, new WorkerMpResultAvailable(code, 1,
            [.. GenuineResponses.Retrieved(operation).Select(output => output.Kind switch
            {
                WorkerMpValueKind.FloatingPoint => Retrieved(output, new WorkerDoubleValue(0)),
                WorkerMpValueKind.Logical => Retrieved(output, new WorkerBooleanValue(false)),
                WorkerMpValueKind.Text => Retrieved(output, new WorkerTextValue("")),
                WorkerMpValueKind.Vector => Retrieved(output, new WorkerVectorValue(0, 0, 0)),
                _ => output
            })], null));

    private static WorkerRetrievedOutput Retrieved(WorkerMpOutputValue output, WorkerMpValue value) =>
        new WorkerRetrievedOutput(output.Name, output.Kind, value);

    private static (Grpc.Core.StatusCode Status, OperationError Error) Trailer(GenuineReply reply)
    {
        var exception = Assert.IsType<Grpc.Core.RpcException>(reply.Error);
        return (exception.StatusCode, OperationError.Parser.ParseFrom(Assert.Single(exception.Trailers).ValueBytes));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void EveryAssignedOutputBesideANameMustBePresentAndAZeroIsPresent(int code)
    {
        var expected = code == 2 ? BridgeOutcome.Succeeded : BridgeOutcome.PartialSuccess;
        var checkedFields = new List<string>();
        foreach (var operation in SingleNameOperations.Where(operation => operation.Result != GetCurrentTrappingStatusResult.Descriptor))
        {
            var reply = ZeroReply(operation, code);
            var result = Assert.IsAssignableFrom<IMessage>(reply.Result);
            BridgeEnvelope Classify() => GenuineResponses.Classify(operation, reply);
            Assert.Equal(expected, Classify().Outcome);
            foreach (var field in result.Descriptor.Fields.InFieldNumberOrder().Where(field =>
                field.FieldNumber != ProtocolCatalog.ExecutionFieldNumber && !SingleNameEvidence.IsSingleName(field)))
            {
                checkedFields.Add(operation.OperationId + "." + field.Name);
                Assert.True(field.HasPresence && field.Accessor.HasValue(result), field.FullName);
                var value = field.Accessor.GetValue(result);
                field.Accessor.Clear(result);
                var envelope = Classify();
                Assert.Equal((BridgeOutcome.CompletionEvidenceUnavailable, "result-output-missing"),
                    (envelope.Outcome, envelope.Failure?["diagnostic_code"]?.GetValue<string>()));
                field.Accessor.SetValue(result, value);
                Assert.Equal(expected, Classify().Outcome);
            }
        }

        Assert.Equal(AssignedSiblings.Order(StringComparer.Ordinal), checkedFields.Order(StringComparer.Ordinal));

        // Trapping's active flag has no presence, so false is the retrieved value itself.
        var trapping = GenuineResponses.Operation("instrument_operations.get_current_trapping_status");
        var status = ZeroReply(trapping, code);
        Assert.False(Assert.IsType<GetCurrentTrappingStatusResult>(status.Result).Status.Active);
        Assert.Equal(expected, GenuineResponses.Classify(trapping, status).Outcome);
    }

    // The server writes a diagnostic code only on a FAILED row. No row it did not
    // attempt carries one, whichever step stopped the sequence.
    [Theory]
    [InlineData("arguments-rejected")]
    [InlineData("execute-rejected")]
    [InlineData("result-unavailable")]
    [InlineData("mp-code-3")]
    public void ARowThatWasNotAttemptedCannotCarryAGetterCode(string shape)
    {
        var (execution, clean) = shape switch
        {
            "arguments-rejected" => ((WorkerMpExecutionResult)new WorkerArgumentsRejected(1, null), BridgeOutcome.NotStarted),
            "execute-rejected" => (new WorkerExecuteRejected(1, null), BridgeOutcome.StartedOutcomeUnknown),
            "result-unavailable" => (new WorkerMpResultUnavailable(1, null), BridgeOutcome.StartedOutcomeUnknown),
            _ => (new WorkerMpResultAvailable(3, 1, [], null), BridgeOutcome.MpFailed)
        };
        var operations = 0;
        foreach (var operation in SingleNameOperations)
        {
            operations++;
            var (status, error) = Trailer(GenuineResponses.Map(operation, execution));
            BridgeEnvelope Classify() => GenuineResponses.Classify(operation, status, error);
            var rows = error.MpExecution.OutputRetrievals;
            Assert.Equal(operation.Contracts.Select(contract => contract.FieldName), rows.Select(row => row.FieldName));
            Assert.All(rows, row => Assert.Equal((OutputRetrievalState.NotAttempted, false), (row.State, row.HasDiagnosticCode)));
            Assert.Equal(clean, Classify().Outcome);
            foreach (var row in rows)
            {
                foreach (var code in new[] { "sdk-output-getter-rejected", "" })
                {
                    row.DiagnosticCode = code;
                    var envelope = Classify();
                    Assert.Equal((BridgeOutcome.CompletionEvidenceUnavailable, "operation-error-inconsistent"),
                        (envelope.Outcome, envelope.Failure?["diagnostic_code"]?.GetValue<string>()));
                }

                row.ClearDiagnosticCode();
                Assert.Equal(clean, Classify().Outcome);
            }
        }

        Assert.Equal(19, operations);
    }

    // Bounded delivery withholds every reason. The ten rows still name the two pipe
    // names and their eight scalars, each exactly once.
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void BoundedDeliveryNamesBothPipesAndTheirEightScalarsExactlyOnce(int code)
    {
        var operation = GenuineResponses.Operation(Pipes);
        var (status, error) = Trailer(GenuineResponses.Map(operation, new WorkerMpOutputsUnavailable(code, 1, null)));
        Assert.Equal(Grpc.Core.StatusCode.DataLoss, status);
        Assert.Equal((OperationFailureKind.OutputRetrievalFailure, "worker-output-encoding-rejected", code),
            (error.Kind, error.DiagnosticCode, error.MpExecution.MpResultCode));
        var rows = error.MpExecution.OutputRetrievals;
        Assert.Equal(PipeRows, rows.Select(row => row.FieldName));
        Assert.All(rows, row => Assert.Equal((OutputRetrievalState.Failed, false), (row.State, row.HasDiagnosticCode)));
        BridgeEnvelope Classify() => GenuineResponses.Classify(operation, status, error);
        Assert.Equal(BridgeOutcome.OutputsIncomplete, Classify().Outcome);

        for (var index = 0; index < rows.Count; index++)
        {
            var original = rows[index];
            rows[index] = rows[(index + 1) % rows.Count].Clone();
            Assert.Equal(10, rows.Count);
            var envelope = Classify();
            Assert.Equal((BridgeOutcome.CompletionEvidenceUnavailable, "operation-error-inconsistent"),
                (envelope.Outcome, envelope.Failure?["diagnostic_code"]?.GetValue<string>()));
            rows[index] = original;
            Assert.Equal(BridgeOutcome.OutputsIncomplete, Classify().Outcome);
        }
    }

    [Fact]
    public async Task BothToolsReportAPresentZeroAndRefuseAResultWithoutIt()
    {
        var operation = GenuineResponses.Operation(Query);
        var result = Assert.IsType<QueryPointToObjectsResult>(ZeroReply(operation, 2).Result);
        const string request = """
            {"point_name":{"collection_name":"A","group_name":"G","target_name":"P"},"objects":[{"collection_name":"A","object_name":"O","object_type":"OBJECT_TYPE_PLANE"}]}
            """;
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.Ok(result);
        await using var mcp = McpRun.Start(server.Endpoint);
        await mcp.InitializeAsync();
        Task<CliRun> Cli() => CliRun.RunAsync(["call", Query, "--json", request, "--endpoint", server.Endpoint]);
        Task<McpToolResult> Tool(int id) => mcp.ToolAsync(id, "briosa_query",
            "{\"operation_id\":\"" + Query + "\",\"request\":" + request + "}");

        var cleanCli = await Cli();
        var cleanQuery = await Tool(11);
        result.ClearDX();
        var cli = await Cli();
        var query = await Tool(12);

        Assert.Equal(0, await mcp.CloseAsync());
        Assert.Equal((0, "succeeded"), (cleanCli.ExitCode, cleanCli.Outcome));
        Assert.Equal("EXECUTION_DISPOSITION_COMPLETED", cleanCli.Execution["disposition"]!.GetValue<string>());
        Assert.Equal(0d, cleanCli.Data["result"]!["d_x"]!.GetValue<double>());
        McpQueryOutcomeTests.AssertResult(cleanQuery, "succeeded", isError: false, doNotRetry: false);
        Assert.Equal(0d, cleanQuery.Data["result"]!["d_x"]!.GetValue<double>());

        EvidenceConsistencyTests.AssertConflict(cli, "result-output-missing");
        Assert.Contains("operation-evidence-conflict", CallOutcomeTests.Warnings(cli));
        McpQueryOutcomeTests.AssertResult(query, "completion_evidence_unavailable", isError: false, doNotRetry: true);
        Assert.Equal("result-output-missing", query.DiagnosticCode);
        Assert.Null(query.Execution["disposition"]);
        Assert.Null(query.Execution["replay_guidance"]);
        Assert.Contains("operation-evidence-conflict", query.Warnings);
        // The reply stays available for inspection and shows the missing value as missing.
        foreach (var data in new[] { cli.Data, query.Data })
        {
            var shown = data["result"]!.AsObject();
            Assert.False(shown.ContainsKey("d_x"));
            Assert.Equal(0d, shown["d_y"]!.GetValue<double>());
        }

        Assert.Equal(4, server.MpCalls.Count);
    }

    [Fact]
    public async Task BothToolsRefuseAGetterCodeOnAVariableRowThatWasNotAttempted()
    {
        var operation = GenuineResponses.Operation(Variable);
        var (status, error) = Trailer(GenuineResponses.Complete(operation, 3));
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.Error(status, error);
        await using var mcp = McpRun.Start(server.Endpoint);
        await mcp.InitializeAsync();
        Task<CliRun> Cli() => CliRun.RunAsync(["call", Variable, "--json", """{"name":"V"}""", "--endpoint", server.Endpoint]);
        Task<McpToolResult> Tool(int id) => mcp.ToolAsync(id, "briosa_query",
            """{"operation_id":"variables.get_collection_object_name_variable","request":{"name":"V"}}""");

        var cleanCli = await Cli();
        var cleanQuery = await Tool(11);
        Assert.Single(error.MpExecution.OutputRetrievals).DiagnosticCode = "sdk-output-getter-rejected";
        var cli = await Cli();
        var query = await Tool(12);

        Assert.Equal(0, await mcp.CloseAsync());
        Assert.Equal((8, "mp_failed", "mp-command-failed"), (cleanCli.ExitCode, cleanCli.Outcome, cleanCli.DiagnosticCode));
        Assert.Equal("EXECUTION_DISPOSITION_COMPLETED", cleanCli.Execution["disposition"]!.GetValue<string>());
        Assert.Equal("REPLAY_GUIDANCE_DO_NOT_REPLAY", cleanCli.Execution["replay_guidance"]!.GetValue<string>());
        Assert.Equal(3, cleanCli.Execution["mp_execution"]!["mp_result_code"]!.GetValue<int>());
        McpQueryOutcomeTests.AssertResult(cleanQuery, "mp_failed", isError: false, doNotRetry: true);
        Assert.Equal("mp-command-failed", cleanQuery.DiagnosticCode);

        EvidenceConsistencyTests.AssertConflict(cli, "operation-error-inconsistent");
        Assert.Contains("operation-evidence-conflict", CallOutcomeTests.Warnings(cli));
        Assert.Null(cli.Execution["mp_execution"]);
        McpQueryOutcomeTests.AssertResult(query, "completion_evidence_unavailable", isError: false, doNotRetry: true);
        Assert.Equal("operation-error-inconsistent", query.DiagnosticCode);
        Assert.Null(query.Execution["disposition"]);
        Assert.Null(query.Execution["replay_guidance"]);
        Assert.Null(query.Execution["mp_execution"]);
        Assert.Contains("operation-evidence-conflict", query.Warnings);
        Assert.Equal(4, server.MpCalls.Count);
    }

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
