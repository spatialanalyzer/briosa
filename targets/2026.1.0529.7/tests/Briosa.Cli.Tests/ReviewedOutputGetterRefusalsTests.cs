using System.Text.Json.Nodes;
using Briosa.Cli.Engine;
using Briosa.Cli.Tests.Mcp;
using Briosa.Worker.Control;
using Google.Protobuf;
using Grpc.Core;

namespace Briosa.Cli.Tests;

/// <summary>
/// The one OK reply with failed output rows that the CLI and the MCP server accept: the
/// server's reviewed Get Relationship Associated Data result, in which the SDK refused the
/// getters of the three object lists. The reply is the server's own, made by its real
/// outcome mapper and the operation's real result mapping, and it goes through the real
/// CLI entry point and the real MCP server. Each reply that differs from it in one respect,
/// in its rows, its values or its call, stays conflicting evidence, and the patterns the
/// server still fails arrive as the failure they were.
/// </summary>
public sealed class ReviewedOutputGetterRefusalsTests
{
    internal const string Operation = "relationship_operations.get_relationship_associated_data";
    internal const string Method = "/briosa.RelationshipOperations/GetRelationshipAssociatedData";
    private const string Relationship = """{"relationship_name":{"collection_name":"A","item_name":"R1"}""";
    private const string Omitted = Relationship + "}";
    private const string ExplicitFalse = Relationship + ""","allow_partial_results":false}""";
    private const string Request = Relationship + ""","allow_partial_results":true}""";
    internal static string QueryArguments => Query(Request);
    internal static string StrictQueryArguments => Query(Omitted);
    private static string Query(string request) =>
        """{"operation_id":"relationship_operations.get_relationship_associated_data","request":""" + request + "}";
    private static MpCallContext OptedIn => Reviewed.Context with { AllowPartialResults = true };

    internal const string RefusedCode = "sdk-output-getter-refused";
    internal const string WarningCode = "output-getters-refused";

    // Pinned here, not read from production: both texts are part of what a caller is told.
    internal const string WarningMessage =
        "The result holds the relationship type and the individual points. SpatialAnalyzer's SDK refused the " +
        "getters of point_groups, point_clouds, and objects (see execution.mp_execution.output_retrievals), so " +
        "those three lists are empty in the result because they were not delivered. That does not show that the " +
        "relationship has no such entries. The call is complete. Calling it again is a new call and is not known " +
        "to deliver them.";

    internal const string Notice =
        "DO NOT RETRY. The operation completed with MP code 2, and the relationship type and the individual points were " +
        "retrieved. The SDK refused the getters of point_groups, point_clouds, and objects, so those three lists " +
        "are empty in the result because they were not delivered. That does not show that the relationship has no " +
        "such entries. Calling it again is a new call and is not known to deliver them.";

    private static readonly (string Field, string State, string? Code)[] ReviewedRows =
    [
        ("relationship_type", "OUTPUT_RETRIEVAL_STATE_RETRIEVED", null),
        ("individual_points", "OUTPUT_RETRIEVAL_STATE_RETRIEVED", null),
        ("point_groups", "OUTPUT_RETRIEVAL_STATE_FAILED", RefusedCode),
        ("point_clouds", "OUTPUT_RETRIEVAL_STATE_FAILED", RefusedCode),
        ("objects", "OUTPUT_RETRIEVAL_STATE_FAILED", RefusedCode)
    ];

    [Fact]
    public async Task ValidatedOnlySearchOmitsTheReadUntilTheOptInIsVerified()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        await using var mcp = McpRun.Start(server.Endpoint);
        await mcp.InitializeAsync();

        var cli = await CliRun.RunAsync(["ops", "search", "--query", Operation, "--validated-only", "--endpoint", server.Endpoint]);
        var tool = await mcp.ToolAsync(10, "briosa_search_operations",
            """{"query":"relationship_operations.get_relationship_associated_data","validated_only":true}""");

        Assert.Equal(0, await mcp.CloseAsync());
        Assert.Equal(0, cli.ExitCode);
        Assert.Equal("succeeded", tool.Outcome);
        Assert.Empty(cli.Data["operations"]!.AsArray());
        Assert.Empty(tool.Data["operations"]!.AsArray());
        Assert.Empty(server.MpCalls);
    }

    [Fact]
    public async Task BothDescriptionsIdentifyTheOptionalResultHandlingField()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        await using var mcp = McpRun.Start(server.Endpoint);
        await mcp.InitializeAsync();

        var cli = await CliRun.RunAsync(["ops", "describe", Operation, "--endpoint", server.Endpoint]);
        var tool = await mcp.ToolAsync(10, "briosa_describe_operation",
            """{"operation_id":"relationship_operations.get_relationship_associated_data"}""");

        Assert.Equal(0, await mcp.CloseAsync());
        Assert.Equal(0, cli.ExitCode);
        Assert.Equal("succeeded", tool.Outcome);
        Assert.Contains("validation-gap-recorded", CallOutcomeTests.Warnings(cli));
        Assert.Contains("validation-gap-recorded", tool.Warnings);
        Assert.Equal("OPERATION_VALIDATION_STATUS_FIXTURE_PENDING",
            cli.Data["operation"]!["validation_status"]!.GetValue<string>());
        var schema = cli.Data["request_schema"]!;
        Assert.True(JsonNode.DeepEquals(schema, tool.Data["request_schema"]));
        var properties = schema["$defs"]!["briosa.GetRelationshipAssociatedDataRequest"]!["properties"]!;
        Assert.Equal(["relationship_name", "allow_partial_results"], properties.AsObject().Select(pair => pair.Key));
        var option = properties["allow_partial_results"]!;
        Assert.Equal("boolean", option["type"]!.GetValue<string>());
        Assert.Contains("Omit or set false to require every output", option["description"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.DoesNotContain("allow_partial_results", cli.Data["request_options"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Empty(server.MpCalls);
    }

    [Theory]
    [InlineData(Omitted)]
    [InlineData(ExplicitFalse)]
    [InlineData(Request)] // An older server may ignore the field.
    public async Task StrictOutputFailuresStayTypedAndAreNeverRetried(string request)
    {
        var failure = GenuineResponses.Map(Reviewed,
            new WorkerMpResultAvailable(2, 1, ReviewedOutputs(), "sdk-output-retrieval-failed")).Error;
        Assert.NotNull(failure);
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.FromRpcException(failure);
        await using var mcp = McpRun.Start(server.Endpoint);
        await mcp.InitializeAsync();

        var run = await CliRun.RunAsync(CallArguments(server, request));
        var result = await mcp.ToolAsync(11, "briosa_query", Query(request));

        Assert.Equal(0, await mcp.CloseAsync());
        Assert.Equal((9, "outputs_incomplete"), (run.ExitCode, run.Outcome));
        McpQueryOutcomeTests.AssertResult(result, "outputs_incomplete", isError: false, doNotRetry: true);
        Assert.Equal("sdk-output-retrieval-failed", run.DiagnosticCode);
        Assert.Equal(run.DiagnosticCode, result.DiagnosticCode);
        Assert.Equal("EXECUTION_DISPOSITION_COMPLETED", run.Execution["disposition"]!.GetValue<string>());
        Assert.Equal(ReviewedRows.Select(row => (row.Field, row.State, row.Code is null ? null : "sdk-output-retrieval-failed")),
            Rows(run.Execution));
        Assert.Equal(Rows(run.Execution), Rows(result.Execution));
        Assert.Null(run.Data["result"]);
        Assert.Null(result.Data["result"]);
        Assert.DoesNotContain(WarningCode, CallOutcomeTests.Warnings(run));
        Assert.DoesNotContain(WarningCode, result.Warnings);
        Assert.Equal(2, server.MpCalls.Count);
    }

    [Theory]
    [InlineData(Omitted)]
    [InlineData(ExplicitFalse)]
    public async Task AStrictRequestRejectsAnUnsolicitedPartialReplyEvenAfterAnOptIn(string request)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var reply = Genuine();
        server.Reply = _ => FakeReply.Ok(reply);
        await using var mcp = McpRun.Start(server.Endpoint);
        await mcp.InitializeAsync();

        var optedIn = await mcp.ToolAsync(12, "briosa_query", QueryArguments);
        var strict = await mcp.ToolAsync(13, "briosa_query", Query(request));
        var cli = await CliRun.RunAsync(CallArguments(server, request));

        Assert.Equal(0, await mcp.CloseAsync());
        McpQueryOutcomeTests.AssertResult(optedIn, "succeeded", isError: false, doNotRetry: true);
        Assert.Contains(WarningCode, optedIn.Warnings);
        McpQueryOutcomeTests.AssertResult(strict, "completion_evidence_unavailable", isError: false, doNotRetry: true);
        Assert.Equal((10, "completion_evidence_unavailable"), (cli.ExitCode, cli.Outcome));
        Assert.Equal("result-execution-contract-violation", cli.DiagnosticCode);
        Assert.Equal(cli.DiagnosticCode, strict.DiagnosticCode);
        Assert.Null(cli.Execution["disposition"]);
        Assert.Null(strict.Execution["disposition"]);
        Assert.DoesNotContain(WarningCode, CallOutcomeTests.Warnings(cli));
        Assert.DoesNotContain(WarningCode, strict.Warnings);
        Assert.Equal(3, server.MpCalls.Count);
        Assert.All(server.MpCalls.Skip(1), call =>
        {
            var sent = GetRelationshipAssociatedDataRequest.Parser.ParseFrom(call.Payload);
            Assert.Equal(request == ExplicitFalse, sent.HasAllowPartialResults);
            Assert.False(sent.AllowPartialResults);
        });
    }

    [Fact]
    public async Task TheServersReviewedReplyIsACompletedCallThatKeepsItsRefusalsAndSaysWhatWasNotDelivered()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var genuine = Genuine();
        server.Reply = _ => FakeReply.Ok(genuine);

        var run = await CliRun.RunAsync(CallArguments(server));

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("succeeded", run.Outcome);
        Assert.Empty(run.StandardError);
        Assert.Null(run.Envelope["failure"]);
        Assert.Equal("OK", run.Envelope["transport"]!["status"]!.GetValue<string>());
        Assert.Equal(Method, run.Envelope["transport"]!["method"]!.GetValue<string>());

        // Completion is kept: the server's OK is the evidence, and the MP result is in it.
        Assert.Equal("EXECUTION_DISPOSITION_COMPLETED", run.Execution["disposition"]!.GetValue<string>());
        Assert.Equal("grpc_ok", run.Execution["disposition_source"]!.GetValue<string>());
        Assert.Equal("available", run.Execution["completion_evidence"]!.GetValue<string>());
        Assert.Equal("MP_EXECUTION_STATE_SUCCEEDED", run.Execution["mp_execution"]!["state"]!.GetValue<string>());
        Assert.Equal(2, run.Execution["mp_execution"]!["mp_result_code"]!.GetValue<int>());

        // Each output keeps its own row, and the refused getters their code.
        Assert.Equal(ReviewedRows, Rows(run.Execution));

        // The result is the server's: the type and the point as sent, and three empty lists.
        Assert.Equal("inline", run.Data["result_delivery"]!.GetValue<string>());
        var delivered = Parse(run.Data["result"]!);
        Assert.Equal(genuine.ToByteString(), delivered.ToByteString());
        Assert.Equal("A", delivered.AssociatedData.RelationshipType);
        var point = Assert.Single(delivered.AssociatedData.IndividualPoints);
        Assert.Equal(("A", "G", "P1"), (point.CollectionName, point.GroupName, point.TargetName));
        Assert.Empty(delivered.AssociatedData.PointGroups);
        Assert.Empty(delivered.AssociatedData.PointClouds);
        Assert.Empty(delivered.AssociatedData.Objects);

        // One warning says that the empty lists were not delivered. Nothing says the evidence is missing.
        var warning = Assert.Single(run.Envelope["warnings"]!.AsArray());
        Assert.Equal(WarningCode, warning!["code"]!.GetValue<string>());
        Assert.Equal(WarningMessage, warning["message"]!.GetValue<string>());
        Assert.Empty(CallOutcomeTests.Guidance(run));
        Assert.Equal(CallOutcomeTests.EnvelopeMembers, run.Envelope.Select(member => member.Key).ToArray());
        Assert.Equal(CallOutcomeTests.ExecutionMembers, run.Execution.Select(member => member.Key).ToArray());
        AssertOneRestrictedCall(server);
    }

    [Fact]
    public async Task TheQueryToolReportsTheReviewedReplyAsCompletedWithoutSayingEveryOutputWasRetrieved()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var genuine = Genuine();
        server.Reply = _ => FakeReply.Ok(genuine);
        await using var mcp = McpRun.Start(server.Endpoint);
        await mcp.InitializeAsync();

        var result = await mcp.ToolAsync(20, "briosa_query", QueryArguments);

        Assert.Equal(0, await mcp.CloseAsync());
        McpQueryOutcomeTests.AssertResult(result, "succeeded", isError: false, doNotRetry: true);
        Assert.Equal(Notice + " " + McpWire.DataStatement, result.Notice);
        Assert.DoesNotContain("every output was retrieved", result.Notice, StringComparison.Ordinal);
        Assert.Equal([WarningCode], result.Warnings);
        Assert.Equal("EXECUTION_DISPOSITION_COMPLETED", result.Execution["disposition"]!.GetValue<string>());
        Assert.Equal("available", result.Execution["completion_evidence"]!.GetValue<string>());
        Assert.Equal(ReviewedRows, Rows(result.Execution));
        Assert.Equal(genuine.ToByteString(), Parse(result.Data["result"]!).ToByteString());
        AssertOneRestrictedCall(server);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheCliKeepsTheWarningAndRowsForRequestedAndSpilledFiles(bool explicitFile)
    {
        using var environment = TestEnvironment.Create();
        await using var server = await FakeBriosaServer.StartAsync();
        var reply = Genuine();
        server.Reply = _ => FakeReply.Ok(reply);
        var input = Path.Combine(environment.Root, "request.json");
        await File.WriteAllTextAsync(input, Request);
        string[] options = explicitFile
            ? ["--output", Path.Combine(environment.Root, "result.json")]
            : ["--max-inline-bytes", "0"];

        var run = await CliRun.RunAsync(["call", Operation, "--input", input, "--endpoint", server.Endpoint, .. options],
            environment.Environment);

        Assert.Equal((0, "succeeded"), (run.ExitCode, run.Outcome));
        Assert.Contains(WarningCode, CallOutcomeTests.Warnings(run));
        Assert.Equal(ReviewedRows, Rows(run.Execution));
        Assert.Null(run.Data["result"]);
        var path = run.Data["result_file"]!["path"]!.GetValue<string>();
        CallOutcomeTests.AssertResultFile(reply, await File.ReadAllBytesAsync(path));
        AssertOneRestrictedCall(server);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheQueryToolKeepsTheNoticeWhenTheResultStaysInAFile(bool keepLocal)
    {
        using var environment = TestEnvironment.Create();
        await using var server = await FakeBriosaServer.StartAsync();
        var reply = Genuine();
        server.Reply = _ => FakeReply.Ok(reply);
        await using var mcp = McpRun.Start(server.Endpoint, environment.Environment, maximumInlineBytes: keepLocal ? null : 0);
        await mcp.InitializeAsync();

        var arguments = keepLocal ? QueryArguments[..^1] + ""","keep_result_local":true}""" : QueryArguments;
        var result = await mcp.ToolAsync(21, "briosa_query", arguments);

        Assert.Equal(0, await mcp.CloseAsync());
        McpQueryOutcomeTests.AssertResult(result, "succeeded", isError: false, doNotRetry: true);
        Assert.Equal(Notice + " " + McpWire.DataStatement, result.Notice);
        // The refused getters' code is one of the server's reviewed codes, so it is kept as it is.
        Assert.Contains(WarningCode, result.Warnings);
        Assert.Equal(ReviewedRows, Rows(result.Execution));
        Assert.Null(result.Data["result"]);
        var bytes = await File.ReadAllBytesAsync(result.Data["result_file"]!["path"]!.GetValue<string>());
        var stored = JsonNode.Parse(bytes)!;
        Assert.Equal(reply.ToByteString(), Parse(keepLocal ? stored["result"]! : stored).ToByteString());
        AssertOneRestrictedCall(server);
    }

    [Theory]
    [InlineData(Omitted, false)]
    [InlineData(Omitted, true)]
    [InlineData(ExplicitFalse, true)]
    [InlineData(Request, true)]
    [InlineData(Request, false)]
    public async Task AReplyWithEveryOutputRetrievedStaysAPlainSuccess(string request, bool empty)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var complete = Assert.IsType<GetRelationshipAssociatedDataResult>(GenuineResponses.Complete(Reviewed, 2).Result);
        if (empty)
        {
            complete.AssociatedData.PointGroups.Clear();
            complete.AssociatedData.PointClouds.Clear();
            complete.AssociatedData.Objects.Clear();
        }

        server.Reply = _ => FakeReply.Ok(complete);
        await using var mcp = McpRun.Start(server.Endpoint);
        await mcp.InitializeAsync();

        var run = await CliRun.RunAsync(CallArguments(server, request));
        var result = await mcp.ToolAsync(22, "briosa_query", Query(request));

        Assert.Equal(0, await mcp.CloseAsync());
        Assert.Equal((0, "succeeded"), (run.ExitCode, run.Outcome));
        Assert.Empty(CallOutcomeTests.Warnings(run));
        Assert.All(Rows(run.Execution), row => Assert.Equal(("OUTPUT_RETRIEVAL_STATE_RETRIEVED", null), (row.State, row.Code)));
        Assert.Equal(complete, Parse(run.Data["result"]!));
        Assert.Equal(complete, Parse(result.Data["result"]!));
        Assert.Equal(5, Rows(run.Execution).Length);
        Assert.Equal(Rows(run.Execution), Rows(result.Execution));
        McpQueryOutcomeTests.AssertResult(result, "succeeded", isError: false, doNotRetry: false);
        Assert.Equal(McpQueryOutcomeTests.QueryNotices["succeeded"] + " " + McpWire.DataStatement, result.Notice);
        Assert.Empty(result.Warnings);
    }

    // Each reply is the reviewed one with one difference in its values, its rows or its MP result.
    public static TheoryData<string> RepliesBesideTheReviewedOne() =>
    [
        "points-empty", "point-without-target", "type-empty", "type-blank", "associated-data-absent",
        "point-groups-not-empty", "point-clouds-not-empty", "objects-not-empty",
        "refused-code-absent", "refused-code-general", "refused-code-of-a-fault", "refused-code-empty",
        "retrieved-row-with-code", "refused-row-not-attempted", "refused-row-unspecified",
        "one-list-retrieved", "points-row-refused", "type-row-refused",
        "mp-code-4", "state-and-code-disagree", "mp-code-absent", "state-failed",
        "row-missing", "row-added", "rows-reordered", "row-renamed", "rows-absent"
    ];

    [Theory]
    [MemberData(nameof(RepliesBesideTheReviewedOne))]
    public void AReplyBesideTheReviewedOneIsConflictingEvidence(string difference)
    {
        ArgumentNullException.ThrowIfNull(difference);
        var reply = Genuine();
        var data = reply.AssociatedData;
        var rows = reply.Execution.OutputRetrievals;
        var other = new CollectionObjectName { CollectionName = "A", ObjectName = "O1", ObjectType = ObjectType.Plane };
        switch (difference)
        {
            case "points-empty":
                data.IndividualPoints.Clear();
                break;
            case "point-without-target":
                data.IndividualPoints.Add(new PointName { CollectionName = "A", GroupName = "G" });
                break;
            case "type-empty":
                data.RelationshipType = string.Empty;
                break;
            case "type-blank":
                data.RelationshipType = " \t";
                break;
            case "associated-data-absent":
                reply.AssociatedData = null;
                break;
            case "point-groups-not-empty":
                data.PointGroups.Add(other);
                break;
            case "point-clouds-not-empty":
                data.PointClouds.Add(other);
                break;
            case "objects-not-empty":
                data.Objects.Add(other);
                break;
            case "refused-code-absent":
                rows[3].ClearDiagnosticCode();
                break;
            case "refused-code-general":
                rows[2].DiagnosticCode = "sdk-output-retrieval-failed";
                break;
            case "refused-code-of-a-fault":
                rows[4].DiagnosticCode = "sdk-output-getter-faulted";
                break;
            case "refused-code-empty":
                rows[4].DiagnosticCode = string.Empty;
                break;
            case "retrieved-row-with-code":
                rows[1].DiagnosticCode = RefusedCode;
                break;
            case "refused-row-not-attempted":
                rows[2].State = OutputRetrievalState.NotAttempted;
                break;
            case "refused-row-unspecified":
                rows[3].State = OutputRetrievalState.Unspecified;
                break;
            case "one-list-retrieved":
                rows[4] = new OutputRetrievalDetails { FieldName = "objects", State = OutputRetrievalState.Retrieved };
                break;
            case "points-row-refused":
                rows[1] = Refused("individual_points");
                break;
            case "type-row-refused":
                rows[0] = Refused("relationship_type");
                break;
            case "mp-code-4":
                reply.Execution.State = MpExecutionState.PartialSuccess;
                reply.Execution.MpResultCode = 4;
                break;
            case "state-and-code-disagree":
                reply.Execution.MpResultCode = 4;
                break;
            case "mp-code-absent":
                reply.Execution.ClearMpResultCode();
                break;
            case "state-failed":
                reply.Execution.State = MpExecutionState.Failed;
                break;
            case "row-missing":
                rows.RemoveAt(4);
                break;
            case "row-added":
                rows.Add(Refused("objects"));
                break;
            case "rows-reordered":
                (rows[2], rows[3]) = (rows[3], rows[2]);
                break;
            case "row-renamed":
                rows[4].FieldName = "associated_data";
                break;
            case "rows-absent":
                rows.Clear();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(difference));
        }

        var envelope = new BridgeEnvelope("call", BridgeOutcome.Succeeded);
        envelope.Outcome = MpOutcome.Classify(
            new MpCallObservation(reply, StatusCode.OK, new Metadata(), false, false), OptedIn, envelope);
        AssertConflict(envelope,
            difference == "rows-absent" ? "result-output-missing" : "result-execution-contract-violation", detailsShown: true);
        if (difference == "rows-absent")
        {
            // Without rows, only the reported state and code are shown (#630).
            Assert.Equal(OutputOnlyConflictTests.Summary("SUCCEEDED", 2), envelope.Execution!["mp_execution"]!.ToJsonString());
        }
    }

    [Theory]
    [InlineData("another-operation")]
    [InlineData("another-method")]
    [InlineData("another-result")]
    public void TheReviewedReplyIsAcceptedOnlyForItsOwnCall(string difference)
    {
        var context = difference switch
        {
            "another-operation" => OptedIn with { OperationId = "relationship_operations.get_relationship_status" },
            "another-method" => OptedIn with { FullyQualifiedMethod = "/briosa.RelationshipOperations/GetRelationshipStatus" },
            _ => OptedIn with { ResultDescriptor = GetIthPointFromGroupResult.Descriptor }
        };
        var envelope = new BridgeEnvelope("call", BridgeOutcome.Succeeded);

        envelope.Outcome = MpOutcome.Classify(
            new MpCallObservation(Genuine(), StatusCode.OK, new Metadata(), false, false), context, envelope);

        Assert.Equal(BridgeOutcome.CompletionEvidenceUnavailable, envelope.Outcome);
        Assert.DoesNotContain(envelope.Warnings, warning => warning.Code == WarningCode);
        Assert.Null(envelope.Execution!["disposition"]);
    }

    [Fact]
    public void TheRefusedCodeDoesNotMakeAnotherOperationsReplyAcceptable()
    {
        // The operation whose result has the same kind of lists: one of its rows is failed with the code.
        var operation = GenuineResponses.Operation("relationship_operations.get_points_to_points_relationship_associated_data");
        var reply = GenuineResponses.Complete(operation, 2).Result!;
        var details = (MpExecutionDetails)ProtocolCatalog.FindExecutionField(reply.Descriptor)!.Accessor.GetValue(reply);
        details.OutputRetrievals[^1].State = OutputRetrievalState.Failed;
        details.OutputRetrievals[^1].DiagnosticCode = RefusedCode;

        AssertConflict(GenuineResponses.Classify(operation, new GenuineReply(reply, null)),
            "result-execution-contract-violation", detailsShown: true);
    }

    [Fact]
    public void AnErrorTrailerBesideTheReviewedReplyContradictsIt()
    {
        var envelope = new BridgeEnvelope("call", BridgeOutcome.Succeeded);
        var trailers = new Metadata { { Wire.OperationErrorTrailer, new OperationError { OperationId = Operation }.ToByteArray() } };

        envelope.Outcome = MpOutcome.Classify(
            new MpCallObservation(Genuine(), StatusCode.OK, trailers, false, false), OptedIn, envelope);

        AssertConflict(envelope, "ok-with-operation-error", detailsShown: false);
    }

    [Theory]
    [InlineData("point-groups-not-empty")]
    [InlineData("refused-code-general")]
    [InlineData("lists-without-rows")]
    [InlineData("retrieved-with-refusal-code")]
    [InlineData("retrieved-with-duplicate-row")]
    public async Task AConflictingReplyIsNotReportedAsCompletedByTheCliOrTheQueryTool(string difference)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var reply = Genuine();
        var rows = reply.Execution.OutputRetrievals;
        switch (difference)
        {
            case "point-groups-not-empty":
                reply.AssociatedData.PointGroups.Add(new CollectionObjectName { CollectionName = "A", ObjectName = "G1" });
                break;
            case "refused-code-general":
                rows[2].DiagnosticCode = "sdk-output-retrieval-failed";
                break;
            case "lists-without-rows":
                rows.RemoveAt(4);
                rows.RemoveAt(3);
                rows.RemoveAt(2);
                break;
            case "retrieved-with-refusal-code":
            case "retrieved-with-duplicate-row":
                foreach (var row in rows.Skip(2))
                {
                    row.State = OutputRetrievalState.Retrieved;
                    row.ClearDiagnosticCode();
                }

                if (difference == "retrieved-with-refusal-code")
                {
                    rows[4].DiagnosticCode = RefusedCode;
                }
                else
                {
                    rows[4].FieldName = rows[3].FieldName;
                }

                break;
        }

        server.Reply = _ => FakeReply.Ok(reply);
        await using var mcp = McpRun.Start(server.Endpoint);
        await mcp.InitializeAsync();

        var run = await CliRun.RunAsync(CallArguments(server));
        var result = await mcp.ToolAsync(23, "briosa_query", QueryArguments);

        Assert.Equal(0, await mcp.CloseAsync());
        Assert.Equal((10, "completion_evidence_unavailable"), (run.ExitCode, run.Outcome));
        Assert.Equal("result-execution-contract-violation", run.DiagnosticCode);
        if (difference == "retrieved-with-duplicate-row")
        {
            // This read has an exact five-row contract. Keep its original evidence on both paths.
            Assert.Equal(rows.Select(row => row.FieldName), Rows(run.Execution).Select(row => row.Field));
            Assert.Equal(Rows(run.Execution), Rows(result.Execution));
        }
        Assert.Null(run.Execution["disposition"]);
        Assert.Equal("unavailable", run.Execution["completion_evidence"]!.GetValue<string>());
        Assert.DoesNotContain(WarningCode, CallOutcomeTests.Warnings(run));
        Assert.Contains("operation-evidence-conflict", CallOutcomeTests.Warnings(run));
        McpQueryOutcomeTests.AssertResult(result, "completion_evidence_unavailable", isError: false, doNotRetry: true);
        Assert.Equal(McpQueryOutcomeTests.QueryNotices["completion_evidence_unavailable"] + " " + McpWire.DataStatement,
            result.Notice);
        Assert.DoesNotContain(WarningCode, result.Warnings);
        Assert.Null(result.Execution["disposition"]);
        Assert.Equal(2, server.MpCalls.Count);
    }

    // What the server itself still fails: a pattern beside the reviewed one keeps its error.
    [Theory]
    [InlineData("points-empty")]
    [InlineData("one-list-malformed")]
    [InlineData("mp-code-4")]
    public async Task APatternTheServerStillFailsArrivesAsTheOutputFailureItWas(string pattern)
    {
        var contracts = Reviewed.Contracts;
        var outputs = ReviewedOutputs();
        if (pattern == "points-empty")
        {
            outputs[1] = new WorkerRetrievedOutput(contracts[1].ArgumentName, contracts[1].Kind, new WorkerPointNameListValue([]));
        }
        else if (pattern == "one-list-malformed")
        {
            outputs[3] = GenuineResponses.Unavailable(contracts[3], WorkerUnavailableOutputReason.ValueMalformed);
        }

        var failure = GenuineResponses.Map(Reviewed,
            new WorkerMpResultAvailable(pattern == "mp-code-4" ? 4 : 2, 1, outputs, "sdk-output-retrieval-failed"),
            allowPartialResults: true).Error;
        Assert.NotNull(failure);
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.FromRpcException(failure!);

        var run = await CliRun.RunAsync(CallArguments(server));

        Assert.Equal((9, "outputs_incomplete"), (run.ExitCode, run.Outcome));
        Assert.Equal("DATA_LOSS", run.Envelope["transport"]!["status"]!.GetValue<string>());
        Assert.Equal("sdk-output-retrieval-failed", run.DiagnosticCode);
        Assert.Equal("OPERATION_FAILURE_KIND_OUTPUT_RETRIEVAL_FAILURE", run.Envelope["failure"]!["kind"]!.GetValue<string>());
        Assert.Equal("EXECUTION_DISPOSITION_COMPLETED", run.Execution["disposition"]!.GetValue<string>());
        Assert.DoesNotContain(Rows(run.Execution), row => row.Code == RefusedCode);
        Assert.Null(run.Data["result"]);
        Assert.DoesNotContain(WarningCode, CallOutcomeTests.Warnings(run));
        AssertOneRestrictedCall(server);
    }

    [Fact]
    public void TheOperationIsServedByCallAndItsRepeatIsSafe()
    {
        Assert.Equal(BridgeTier.ReadOnly, Reviewed.Tier);
        Assert.Equal(ReplaySafety.Safe, Reviewed.ReplaySafety);
        Assert.Equal(Method, Reviewed.FullyQualifiedMethod);
    }

    internal static GenuineOperation Reviewed => GenuineResponses.Operation(Operation);

    /// <summary>The server's own reply for the reviewed pattern, from its mapper and its result mapping.</summary>
    internal static GetRelationshipAssociatedDataResult Genuine()
    {
        var reply = GenuineResponses.Map(Reviewed,
            new WorkerMpResultAvailable(2, 1, ReviewedOutputs(), "sdk-output-retrieval-failed"), allowPartialResults: true);
        Assert.Null(reply.Error);
        return (GetRelationshipAssociatedDataResult)Assert.IsType<GetRelationshipAssociatedDataResult>(reply.Result).Clone();
    }

    // A type, one individual point, and three list getters the SDK refused.
    private static WorkerMpOutputValue[] ReviewedOutputs()
    {
        var contracts = Reviewed.Contracts;
        return
        [
            .. GenuineResponses.Retrieved(Reviewed).Take(2),
            .. contracts.Skip(2).Select(contract => GenuineResponses.Unavailable(contract, WorkerUnavailableOutputReason.GetterRefused))
        ];
    }

    private static OutputRetrievalDetails Refused(string fieldName) =>
        new() { FieldName = fieldName, State = OutputRetrievalState.Failed, DiagnosticCode = RefusedCode };

    internal static string[] CallArguments(FakeBriosaServer server, string request = Request) =>
        ["call", Operation, "--json", request, "--endpoint", server.Endpoint];

    internal static void AssertDeliveredWithRefusals(JsonObject envelope, GetRelationshipAssociatedDataResult expected)
    {
        Assert.Equal("succeeded", envelope["outcome"]!.GetValue<string>());
        var warning = Assert.Single(envelope["warnings"]!.AsArray());
        Assert.Equal(WarningCode, warning!["code"]!.GetValue<string>());
        Assert.Equal(WarningMessage, warning["message"]!.GetValue<string>());
        Assert.Equal(ReviewedRows, Rows(envelope["execution"]!.AsObject()));
        Assert.Equal(expected.ToByteString(), Parse(envelope["data"]!["result"]!).ToByteString());
    }

    private static (string Field, string State, string? Code)[] Rows(JsonObject execution) =>
        execution["mp_execution"]!["output_retrievals"]!.AsArray().Select(row => (
            row!["field_name"]!.GetValue<string>(),
            row["state"]!.GetValue<string>(),
            row["diagnostic_code"]?.GetValue<string>())).ToArray();

    private static GetRelationshipAssociatedDataResult Parse(JsonNode node) =>
        (GetRelationshipAssociatedDataResult)JsonParser.Default.Parse(node.ToJsonString(), GetRelationshipAssociatedDataResult.Descriptor);

    private static void AssertConflict(BridgeEnvelope envelope, string code, bool detailsShown)
    {
        Assert.Equal(BridgeOutcome.CompletionEvidenceUnavailable, envelope.Outcome);
        Assert.Equal(code, envelope.Failure!["diagnostic_code"]!.GetValue<string>());
        Assert.Equal("cli", envelope.Failure["source"]!.GetValue<string>());
        Assert.Null(envelope.Execution!["disposition"]);
        Assert.Null(envelope.Execution["disposition_source"]);
        Assert.Equal("unavailable", envelope.Execution["completion_evidence"]!.GetValue<string>());
        Assert.Equal(detailsShown, envelope.Execution["mp_execution"] is not null);
        Assert.Equal(["operation-evidence-conflict", "completion-evidence-unavailable"], envelope.Warnings.Select(warning => warning.Code));
    }

    private static void AssertOneRestrictedCall(FakeBriosaServer server)
    {
        var call = Assert.Single(server.MpCalls);
        Assert.Equal(Method, call.Path);
        Assert.Equal([Wire.ReadOnlyRestriction], call.RestrictionValues);
        Assert.False(call.BinaryRestrictionPresent);
        Assert.Equal(new GetRelationshipAssociatedDataRequest
        {
            RelationshipName = new() { CollectionName = "A", ItemName = "R1" },
            AllowPartialResults = true
        }.ToByteArray(), call.Payload);
    }
}
