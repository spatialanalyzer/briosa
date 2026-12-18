using Briosa.Cli.Engine;
using Briosa.Cli.Tests.Mcp;
using Google.Protobuf;
using Grpc.Core;

namespace Briosa.Cli.Tests;

/// <summary>
/// A reply whose only contradiction is in its output rows or result values, after every
/// other fact agreed with the server's mapper, stays unusable evidence (#630): completion
/// evidence unavailable, with no disposition, guidance or replay. The MP state and code it
/// reported, already checked against the rest of the reply, stay in
/// <c>execution.mp_execution</c> with nothing else, for inspection only. Any other
/// contradiction shows no MP details, and an OK reply with an MP result that is not a
/// success keeps showing its raw details.
/// </summary>
public sealed class OutputOnlyConflictTests
{
    private const string Query = "analysis_operations.query_point_to_objects";
    private const string AlongCurve = "analysis_operations.query_point_to_point_along_curve";
    private const string Variable = "variables.get_collection_object_name_variable";
    private const string IthPoint = "analysis_operations.get_ith_point_from_group";
    private const string Pipes = "relationship_operations.get_pipe_relationship_properties";
    private const string Average = "construction_operations.average_set_of_groups";
    private const string RuntimeSelect = "construction_operations.make_point_name_runtime_select";
    private const string Getter = "sdk-output-getter-rejected";
    private const string Missing = "result-output-missing";
    private const string Inconsistent = "operation-error-inconsistent";

    private static readonly string[] NullMembers =
        ["disposition", "disposition_source", "recovery_guidance", "replay_guidance", "replay_safety", "worker_generation"];

    private static readonly string[] ConflictWarnings = ["operation-evidence-conflict", "completion-evidence-unavailable"];

    internal static string Summary(string state, int code) =>
        $$"""{"state":"MP_EXECUTION_STATE_{{state}}","mp_result_code":{{code}}}""";

    internal static void AssertUnusable(BridgeEnvelope envelope, string code, string? mpExecution)
    {
        Assert.Equal(BridgeOutcome.CompletionEvidenceUnavailable, envelope.Outcome);
        Assert.Equal(code, envelope.Failure!["diagnostic_code"]!.GetValue<string>());
        Assert.Equal("cli", envelope.Failure["source"]!.GetValue<string>());
        var execution = envelope.Execution!;
        Assert.All(NullMembers, member => Assert.Null(execution[member]));
        Assert.True(execution["request_sent"]!.GetValue<bool>());
        Assert.Equal("unavailable", execution["completion_evidence"]!.GetValue<string>());
        Assert.Equal(mpExecution, execution["mp_execution"]?.ToJsonString());
        Assert.Equal(ConflictWarnings, envelope.Warnings.Select(warning => warning.Code));
    }

    private static BridgeEnvelope Classify(GenuineOperation operation, GenuineReply reply) =>
        GenuineResponses.Classify(operation, reply);

    private static BridgeEnvelope Classify(GenuineOperation operation, StatusCode status, OperationError error) =>
        GenuineResponses.Classify(operation, status, error);

    private static MpExecutionDetails Details(IMessage result) =>
        (MpExecutionDetails)ProtocolCatalog.FindExecutionField(result.Descriptor)!.Accessor.GetValue(result);

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void AnOkResultWhoseOnlyConflictIsAnOutputKeepsOnlyItsReportedStateAndCode(int code)
    {
        var expected = code == 2 ? BridgeOutcome.Succeeded : BridgeOutcome.PartialSuccess;
        var summary = Summary(code == 2 ? "SUCCEEDED" : "PARTIAL_SUCCESS", code);
        void Check(string operationId, Action<IMessage> change)
        {
            var operation = GenuineResponses.Operation(operationId);
            var reply = GenuineResponses.CompleteWithZeros(operation, code);
            Assert.Equal(expected, Classify(operation, reply).Outcome);
            change(reply.Result!);
            AssertUnusable(Classify(operation, reply), Missing, summary);
        }

        // An assigned zero cleared, beside a name and alone.
        Check(Query, result => ((QueryPointToObjectsResult)result).ClearDX());
        Check(AlongCurve, result => ((QueryPointToPointAlongCurveResult)result).ClearDistanceAlongCurve());
        // A message that dotted rows name, and the rows themselves.
        Check(Average, result => ((AverageSetOfGroupsResult)result).Statistics = null);
        Check(AlongCurve, result => Details(result).OutputRetrievals.Clear());
        // A second row for a message output.
        Check(RuntimeSelect, result => Details(result).OutputRetrievals.Add(Details(result).OutputRetrievals[0].Clone()));
    }

    [Fact]
    public void AnErrorWhoseOnlyConflictIsInItsRowsKeepsOnlyItsReportedStateAndCode()
    {
        void Check(string operationId, GenuineReply reply, string summary, Action<RepeatedFieldRows> change)
        {
            var operation = GenuineResponses.Operation(operationId);
            var (status, error) = GenuineResponses.Trailer(reply);
            Assert.Equal(AllOperationsGenuineResponseTests.Expected(error), Classify(operation, status, error).Outcome);
            change(new RepeatedFieldRows(error.MpExecution.OutputRetrievals));
            AssertUnusable(Classify(operation, status, error), Inconsistent, summary);
        }

        var variable = GenuineResponses.Operation(Variable);
        var alongCurve = GenuineResponses.Operation(AlongCurve);
        var runtimeSelect = GenuineResponses.Operation(RuntimeSelect);
        var pipes = GenuineResponses.Operation(Pipes);
        var query = GenuineResponses.Operation(Query);
        // An MP failure with a code on its row that was not attempted.
        Check(Variable, GenuineResponses.Complete(variable, 3), Summary("FAILED", 3), rows => rows[0].DiagnosticCode = Getter);
        Check(Variable, GenuineResponses.Complete(variable, 0), Summary("FAILED", 0), rows => rows[0].DiagnosticCode = "");
        // A failed getter beside a retrieved row for the same output, scalar or message.
        Check(AlongCurve, GenuineResponses.FirstOutputFailed(alongCurve), Summary("SUCCEEDED", 2),
            rows => rows.Add(rows[0].Clone(), OutputRetrievalState.Retrieved));
        Check(RuntimeSelect, GenuineResponses.FirstOutputFailed(runtimeSelect), Summary("SUCCEEDED", 2),
            rows => rows.Add(rows[0].Clone(), OutputRetrievalState.Retrieved));
        // Bounded delivery with a duplicate standing in for the last pipe row.
        Check(Pipes, GenuineResponses.Map(pipes, new Worker.Control.WorkerMpOutputsUnavailable(4, 1, null)),
            Summary("PARTIAL_SUCCESS", 4), rows => rows[^1] = rows[^2].Clone());
        // A faulted getter, and a result the server could not map, with a code on a retrieved row.
        Check(Query, Faulted(query), Summary("SUCCEEDED", 2), rows => rows[^1].DiagnosticCode = Getter);
        var success = GenuineResponses.Complete(query, 2);
        Check(Query, GenuineResponses.ResultMappingFailure(query, query.ReplaySafety, success.Details!), Summary("SUCCEEDED", 2),
            rows => rows[0].DiagnosticCode = Getter);
    }

    private static GenuineReply Faulted(GenuineOperation operation) => GenuineResponses.Map(operation,
        new Worker.Control.WorkerSdkCallFaulted(Worker.Control.WorkerSdkCallPhase.OutputGetter, 1,
            [GenuineResponses.Unavailable(operation.Contracts[0], Worker.Control.WorkerUnavailableOutputReason.SdkCallFaulted),
                .. GenuineResponses.Retrieved(operation).Skip(1)], "sdk-output-getter-faulted", 2));

    // The same row conflict as above, with one more fact that disagrees: the error shows no
    // MP details at all.
    [Theory]
    [InlineData("another-operation", "operation-error-unrelated")]
    [InlineData("another-replay-safety", "operation-error-unrelated")]
    [InlineData("unrelated-row", "operation-error-unrelated")]
    [InlineData("unknown-kind", "operation-error-kind-unrecognized")]
    [InlineData("unknown-disposition", "operation-error-enum-unrecognized")]
    [InlineData("another-status", Inconsistent)]
    [InlineData("replay-guidance", Inconsistent)]
    [InlineData("recovery-guidance", Inconsistent)]
    [InlineData("no-worker-generation", Inconsistent)]
    [InlineData("negative-worker-generation", Inconsistent)]
    [InlineData("started-outcome-unknown", Inconsistent)]
    [InlineData("mp-code-2", Inconsistent)]
    [InlineData("mp-state", Inconsistent)]
    [InlineData("row-state", Inconsistent)]
    public void AnErrorWithAnyOtherConflictShowsNoMpDetails(string difference, string code)
    {
        var operation = GenuineResponses.Operation(Variable);
        var (status, error) = GenuineResponses.Trailer(GenuineResponses.Complete(operation, 3));
        var row = Assert.Single(error.MpExecution.OutputRetrievals);
        row.DiagnosticCode = Getter;
        Assert.Equal(Summary("FAILED", 3), Classify(operation, status, error).Execution!["mp_execution"]!.ToJsonString());
        switch (difference)
        {
            case "another-operation":
                error.OperationId = Query;
                break;
            case "another-replay-safety":
                error.ReplaySafety = error.ReplaySafety == ReplaySafety.Safe ? ReplaySafety.Unsafe : ReplaySafety.Safe;
                break;
            case "unrelated-row":
                row.FieldName = "not_an_output";
                break;
            case "unknown-kind":
                error.Kind = (OperationFailureKind)99;
                break;
            case "unknown-disposition":
                error.ExecutionDisposition = (ExecutionDisposition)99;
                break;
            case "another-status":
                status = StatusCode.Internal;
                break;
            case "replay-guidance":
                error.ReplayGuidance = ReplayGuidance.MayReplay;
                break;
            case "recovery-guidance":
                error.RecoveryGuidance = RecoveryGuidance.WorkerReplacement;
                break;
            case "no-worker-generation":
                error.ClearWorkerGeneration();
                break;
            case "negative-worker-generation":
                error.WorkerGeneration = -1;
                break;
            case "started-outcome-unknown":
                error.ExecutionDisposition = ExecutionDisposition.StartedOutcomeUnknown;
                break;
            case "mp-code-2":
                error.MpExecution.MpResultCode = 2;
                break;
            case "mp-state":
                error.MpExecution.State = MpExecutionState.Succeeded;
                break;
            case "row-state":
                row.State = OutputRetrievalState.Retrieved;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(difference));
        }

        AssertUnusable(Classify(operation, status, error), code, null);
    }

    // A reply that did not complete: a code on a row that was not attempted is a row
    // conflict too, but it shows no MP details.
    [Theory]
    [InlineData("arguments-rejected")]
    [InlineData("execute-rejected")]
    [InlineData("result-unavailable")]
    [InlineData("sdk-fault-result-retrieval")]
    public void AnErrorThatDidNotCompleteShowsNoMpDetails(string label)
    {
        var operation = GenuineResponses.Operation(Variable);
        var reply = AllOperationsGenuineResponseTests.Replies(operation).Single(entry => entry.Label == label).Reply;
        var (status, error) = GenuineResponses.Trailer(reply);
        Assert.Equal(AllOperationsGenuineResponseTests.Expected(error), Classify(operation, status, error).Outcome);
        Assert.Single(error.MpExecution.OutputRetrievals).DiagnosticCode = Getter;

        AssertUnusable(Classify(operation, status, error), Inconsistent, null);
    }

    [Fact]
    public void AMalformedTrailerShowsNoMpDetails()
    {
        var operation = GenuineResponses.Operation(Variable);
        var envelope = new BridgeEnvelope("call", BridgeOutcome.Succeeded);
        envelope.Outcome = MpOutcome.Classify(new MpCallObservation(null, StatusCode.FailedPrecondition,
            new Metadata { { Wire.OperationErrorTrailer, new byte[] { 0x0a, 0xff } } }, false, false), operation.Context, envelope);

        Assert.Equal(BridgeOutcome.CompletionEvidenceUnavailable, envelope.Outcome);
        Assert.Equal("operation-error-trailer-malformed", envelope.Failure!["diagnostic_code"]!.GetValue<string>());
        Assert.Null(envelope.Execution!["mp_execution"]);
    }

    // On OK: rows that name nothing in the result, or a trailer beside the result, show no
    // MP details even when an output is also missing. An MP result that is not a success,
    // or a code on a retrieved row, keeps the raw details as before.
    [Fact]
    public void AnOkResultWithAnyOtherConflictShowsNoMpDetailsOrItsRawDetails()
    {
        var operation = GenuineResponses.Operation(Query);
        GenuineReply Missing()
        {
            var reply = GenuineResponses.CompleteWithZeros(operation, 2);
            ((QueryPointToObjectsResult)reply.Result!).ClearDX();
            return reply;
        }

        var unrelated = Missing();
        Details(unrelated.Result!).OutputRetrievals[0].FieldName = "not_an_output";
        AssertUnusable(Classify(operation, unrelated), "result-output-unrelated", null);

        var withTrailer = new BridgeEnvelope("call", BridgeOutcome.Succeeded);
        withTrailer.Outcome = MpOutcome.Classify(new MpCallObservation(Missing().Result, StatusCode.OK,
            new Metadata { { Wire.OperationErrorTrailer, new OperationError { OperationId = Query }.ToByteArray() } }, false, false),
            operation.Context, withTrailer);
        AssertUnusable(withTrailer, "ok-with-operation-error", null);

        var failed = Missing();
        var details = Details(failed.Result!);
        details.State = MpExecutionState.Failed;
        details.MpResultCode = 3;
        AssertUnusable(Classify(operation, failed), "result-execution-contract-violation", ProtocolJson.ToNode(details).ToJsonString());

        // A single-name result reports a code on its retrieved row as a missing output instead.
        var alongCurve = GenuineResponses.Operation(AlongCurve);
        var coded = GenuineResponses.CompleteWithZeros(alongCurve, 2);
        details = Details(coded.Result!);
        details.OutputRetrievals[0].DiagnosticCode = Getter;
        AssertUnusable(Classify(alongCurve, coded), "result-execution-contract-violation",
            ProtocolJson.ToNode(details).ToJsonString());
    }

    // The CLI and MCP views of an output-only conflict on OK, on an MP failure and on
    // DATA_LOSS, and of the same MP failure with a status that also disagrees.
    [Fact]
    public async Task BothToolsShowOnlyTheReportedStateAndCodeOfAnOutputOnlyConflict()
    {
        var query = Assert.IsType<QueryPointToObjectsResult>(
            GenuineResponses.CompleteWithZeros(GenuineResponses.Operation(Query), 2).Result);
        query.ClearDX();
        var (failedStatus, failed) = GenuineResponses.Trailer(GenuineResponses.Complete(GenuineResponses.Operation(Variable), 3));
        Assert.Single(failed.MpExecution.OutputRetrievals).DiagnosticCode = Getter;
        var (lossStatus, loss) = GenuineResponses.Trailer(GenuineResponses.FirstOutputFailed(GenuineResponses.Operation(IthPoint)));
        var rows = loss.MpExecution.OutputRetrievals;
        Assert.Equal(("complete_point_name", OutputRetrievalState.Failed), (rows[0].FieldName, rows[0].State));
        rows.Add(new OutputRetrievalDetails { FieldName = rows[0].FieldName, State = OutputRetrievalState.Retrieved });
        const string queryRequest = """
            {"point_name":{"collection_name":"A","group_name":"G","target_name":"P"},"objects":[{"collection_name":"A","object_name":"O","object_type":"OBJECT_TYPE_PLANE"}]}
            """;
        var cases = new (string Operation, string Request, Func<FakeReply> Reply, string Code, string? Mp)[]
        {
            (Query, queryRequest, () => FakeReply.Ok(query), Missing, Summary("SUCCEEDED", 2)),
            (Variable, """{"name":"V"}""", () => FakeReply.Error(failedStatus, failed), Inconsistent, Summary("FAILED", 3)),
            (IthPoint, CallOutcomeTests.Request, () => FakeReply.Error(lossStatus, loss), Inconsistent, Summary("SUCCEEDED", 2)),
            (Variable, """{"name":"V"}""", () => FakeReply.Error(StatusCode.Internal, failed), Inconsistent, null)
        };
        var phase = 0;
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => cases[phase].Reply();
        await using var mcp = McpRun.Start(server.Endpoint);
        await mcp.InitializeAsync();
        for (; phase < cases.Length; phase++)
        {
            var (operation, request, _, code, mp) = cases[phase];
            var cli = await CliRun.RunAsync(["call", operation, "--json", request, "--endpoint", server.Endpoint]);
            var tool = await mcp.ToolAsync(21 + phase, "briosa_query",
                "{\"operation_id\":\"" + operation + "\",\"request\":" + request + "}");

            EvidenceConsistencyTests.AssertConflict(cli, code);
            Assert.Equal(ConflictWarnings, CallOutcomeTests.Warnings(cli));
            Assert.All(NullMembers, member => Assert.Null(cli.Execution[member]));
            Assert.Equal(mp, cli.Execution["mp_execution"]?.ToJsonString());
            Assert.Equal($"briosa-cli: completion_evidence_unavailable ({code})", cli.StandardError.Trim());
            McpQueryOutcomeTests.AssertResult(tool, "completion_evidence_unavailable", isError: false, doNotRetry: true);
            Assert.Equal(McpQueryOutcomeTests.QueryNotices["completion_evidence_unavailable"] + " " + McpWire.DataStatement,
                tool.Notice);
            Assert.Equal(code, tool.DiagnosticCode);
            Assert.Equal(ConflictWarnings, tool.Warnings);
            Assert.All(NullMembers, member => Assert.Null(tool.Execution[member]));
            Assert.Equal("unavailable", tool.Execution["completion_evidence"]!.GetValue<string>());
            Assert.Equal(mp, tool.Execution["mp_execution"]?.ToJsonString());
        }

        Assert.Equal(0, await mcp.CloseAsync());
        Assert.Equal(2 * cases.Length, server.MpCalls.Count);
    }

    // A view of an output-row list that can add a copy in another state.
    private sealed class RepeatedFieldRows(Google.Protobuf.Collections.RepeatedField<OutputRetrievalDetails> rows)
    {
        public OutputRetrievalDetails this[Index index]
        {
            get => rows[index.GetOffset(rows.Count)];
            set => rows[index.GetOffset(rows.Count)] = value;
        }

        public void Add(OutputRetrievalDetails row, OutputRetrievalState state)
        {
            row.State = state;
            row.ClearDiagnosticCode();
            rows.Add(row);
        }
    }
}
