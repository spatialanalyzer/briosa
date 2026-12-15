using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Briosa.Cli.Engine;
using Grpc.Core;

namespace Briosa.Cli.Tests.Mcp;

/// <summary>
/// The slice A outcome matrix through <c>briosa_query</c>: for each outcome, the
/// envelope, the <c>isError</c> choice, the fixed notice and its do-not-retry rule, that
/// exactly one MP request was sent where one should be and none where the call must be
/// refused, and that it carried the restriction header exactly once.
/// </summary>
public sealed class McpQueryOutcomeTests
{
    internal const string Arguments =
        """{"operation_id":"analysis_operations.get_ith_point_from_group","request":""" + CallOutcomeTests.Request + "}";

    /// <summary>The fixed first part of each notice, before the data statement.</summary>
    internal static readonly IReadOnlyDictionary<string, string> QueryNotices = new Dictionary<string, string>
    {
        ["succeeded"] = "Completed: the operation returned MP code 2, and every output was retrieved.",
        ["partial_success"] = "DO NOT RETRY. The operation completed with MP code 4 (partial success): it did its work " +
            "without its full intended effect. Calling it again does not change that outcome.",
        ["outputs_incomplete"] = "DO NOT RETRY. The operation completed, but at least one output, or its whole result, " +
            "was not delivered. Calling it again to recover an output is not safe in general.",
        ["mp_failed"] = "DO NOT RETRY. The operation ran in SpatialAnalyzer and did not succeed (a completed MP " +
            "failure). Calling it again unchanged is a new call, not a recovery.",
        ["output_write_failed"] = "DO NOT RETRY. The operation completed, but its result could not be delivered; see " +
            "data.result_delivery_error and data.result_file. Do not call it again to fetch the result.",
        ["started_outcome_unknown"] = "DO NOT RETRY. The server reports that the operation may have started and that " +
            "its outcome is unknown. Briosa never resends a call. Check SpatialAnalyzer's state with explicit " +
            "read-only calls before you decide on a new call.",
        ["completion_evidence_unavailable"] = "DO NOT RETRY. Briosa began sending the request, and no trustworthy " +
            "evidence of how it ended came back: the operation may have run. Briosa never resends a call. Check SpatialAnalyzer's " +
            "state with explicit read-only calls before you decide on a new call.",
        ["not_started"] = "Nothing ran: the server did not start the operation. See failure.kind, " +
            "failure.policy_denial, and execution.recovery_guidance; calling it again unchanged is refused the same " +
            "way while the cause remains.",
        // The validation row names its field, so the notice says that it does.
        ["invalid_request"] = McpWire.ValidationNamesField,
        // Each refusal and incompatibility in the matrix comes after the discovery requests.
        ["rejected_locally"] = McpWire.OnlyDiscoverySent + ": Briosa refused the call; see failure.diagnostic_code " +
            "and failure.input.",
        ["server_incompatible"] = McpWire.OnlyDiscoverySent + ": the Briosa server is not one this tool can use; see " +
            "failure.diagnostic_code and server.verification_problems.",
        ["server_unreachable"] = "Nothing was sent: the Briosa server could not be reached. Briosa never starts a " +
            "server; start it with the Control Center or the application that owns it."
    };

    public static TheoryData<string, string, bool, bool, int> Matrix() => new()
    {
        // case, outcome, isError, do_not_retry, MP requests sent
        { "success", "succeeded", false, false, 1 },
        { "partial-success", "partial_success", false, true, 1 },
        { "outputs-incomplete", "outputs_incomplete", false, true, 1 },
        { "validation", "invalid_request", true, false, 1 },
        { "policy-denial", "not_started", true, false, 1 },
        { "caller-restriction-denial", "not_started", true, false, 1 },
        { "mp-failure", "mp_failed", false, true, 1 },
        { "outcome-unknown", "started_outcome_unknown", false, true, 1 },
        { "dropped", "completion_evidence_unavailable", false, true, 1 },
        { "no-trailer", "completion_evidence_unavailable", false, true, 1 },
        { "conflicting-evidence", "completion_evidence_unavailable", false, true, 1 },
        { "server-0.10.1", "server_incompatible", true, false, 0 },
        { "server-0.13.1", "server_incompatible", true, false, 0 },
        { "wrong-target", "server_incompatible", true, false, 0 },
        { "tier-not-served", "rejected_locally", true, false, 0 },
        { "strict-input", "rejected_locally", true, false, 0 }
    };

    [Theory]
    [MemberData(nameof(Matrix))]
    public async Task EachOutcomeKeepsItsDimensionsAndItsRetryRule(string label, string outcome, bool isError,
        bool doNotRetry, int mpRequests)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var arguments = Arrange(label, server);
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();

        var result = await run.ToolAsync(10, "briosa_query", arguments);

        Assert.Equal(0, await run.CloseAsync());
        AssertResult(result, outcome, isError, doNotRetry);
        // A dropped stream was not read to its end: the call was abandoned, and the
        // session it attached is invalid at once.
        Assert.Equal(label == "dropped"
            ? QueryNotices[outcome] + " " + McpWire.AbandonedNotice(result.AttachmentId!) + " " + McpWire.DataStatement
            : QueryNotices[outcome] + " " + McpWire.DataStatement, result.Notice);
        Assert.Equal(mpRequests, server.MpCalls.Count);
        if (mpRequests == 1)
        {
            CallOutcomeTests.AssertOneRestrictedMpCall(server);
            Assert.True(result.Execution["request_sent"]!.GetValue<bool>());
            Assert.Equal(Wire.ReadOnlyRestriction, result.Execution["caller_restriction"]!.GetValue<string>());
        }
        else
        {
            Assert.Empty(server.MpCalls);
            Assert.False(result.Execution["request_sent"]!.GetValue<bool>());
        }

        switch (label)
        {
            case "success":
                Assert.Equal("inline", result.Data["result_delivery"]!.GetValue<string>());
                Assert.Equal(McpWire.DefaultInlineCap, result.Data["inline_cap_bytes"]!.GetValue<int>());
                Assert.Equal("EXECUTION_DISPOSITION_COMPLETED", result.Execution["disposition"]!.GetValue<string>());
                break;
            case "validation":
                Assert.Equal("group_name.object_name",
                    result.Structured["failure"]!["request_validation"]!["field_path"]!.GetValue<string>());
                Assert.Equal("REQUEST_FIELD_CONSTRAINT_NOT_BLANK",
                    result.Structured["failure"]!["request_validation"]!["constraint"]!.GetValue<string>());
                break;
            case "caller-restriction-denial":
                Assert.Contains("caller-restriction-denied", result.Warnings);
                Assert.Equal("POLICY_DENIAL_RULE_CALLER_FLAG",
                    result.Structured["failure"]!["policy_denial"]!["rule"]!.GetValue<string>());
                break;
            case "policy-denial":
                Assert.DoesNotContain("caller-restriction-denied", result.Warnings);
                break;
            case "outcome-unknown":
                Assert.Equal("EXECUTION_DISPOSITION_STARTED_OUTCOME_UNKNOWN",
                    result.Execution["disposition"]!.GetValue<string>());
                break;
            case "dropped" or "no-trailer" or "conflicting-evidence":
                Assert.Null(result.Execution["disposition"]);
                Assert.Equal("unavailable", result.Execution["completion_evidence"]!.GetValue<string>());
                break;
            case "server-0.10.1" or "server-0.13.1":
                Assert.Equal(Wire.UnsupportedMajorCode, result.DiagnosticCode);
                Assert.Equal(["/briosa.DiscoveryService/GetServerInfo"], server.Calls.Select(call => call.Path).ToArray());
                break;
            case "wrong-target":
                Assert.Equal("server-target-mismatch", result.DiagnosticCode);
                Assert.Equal("unattached", result.SessionState);
                break;
            case "strict-input":
                Assert.Equal(Codes.DuplicateField, result.DiagnosticCode);
                Assert.Equal("group_name", result.Structured["failure"]!["input"]!["field_path"]!.GetValue<string>());
                break;
        }

        // An attachment is made only when the server was verified in full, which includes
        // its capability list. A release before Server 0.14.0, or a server for another
        // target, is not attached.
        Assert.Equal(label switch
        {
            "wrong-target" or "server-0.10.1" or "server-0.13.1" => "unattached",
            "dropped" => "invalid",
            _ => "attached"
        }, result.SessionState);
        Assert.Equal(label == "dropped", result.Warnings.Contains(McpWire.SessionInvalidated));
    }

    // Every strict input rule the CLI tests whose request is a JSON object; a request that
    // is not an object is a protocol error before the engine sees it.
    public static TheoryData<string, string, string?, string?> StrictRejections()
    {
        var rows = new TheoryData<string, string, string?, string?>();
        foreach (var row in StrictInputCommandTests.Rejections())
        {
            // A lone surrogate escape never reaches the engine over MCP; see
            // ALoneSurrogateEscapeIsRefusedBeforeTheToolRuns.
            if ((string)row[1] is not (Codes.MalformedJson or Codes.RootNotObject or Codes.InvalidString))
            {
                rows.Add((string)row[0], (string)row[1], (string?)row[2], (string?)row[3]);
            }
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(StrictRejections))]
    public async Task TheStrictInputRulesApplyToTheRequestAndNothingIsSent(string request, string code, string? path,
        string? suggestion)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();

        var result = await run.ToolAsync(15, "briosa_query",
            """{"operation_id":"analysis_operations.get_ith_point_from_group","request":""" + request + "}");

        Assert.Equal(0, await run.CloseAsync());
        AssertResult(result, "rejected_locally", isError: true, doNotRetry: false);
        Assert.Equal(code, result.DiagnosticCode);
        var input = result.Structured["failure"]!["input"]!;
        Assert.Equal(path, input["field_path"]?.GetValue<string>());
        Assert.Equal(suggestion, input["suggested_field_name"]?.GetValue<string>());
        Assert.Equal("EXECUTION_DISPOSITION_NOT_STARTED", result.Execution["disposition"]!.GetValue<string>());
        Assert.Empty(server.MpCalls);
        Assert.DoesNotContain(run.Lines, line => Encoding.UTF8.GetString(line).Contains("MARKER", StringComparison.Ordinal));
        Assert.DoesNotContain("MARKER", run.StandardError, StringComparison.Ordinal);
    }

    // A tools/call whose JSON holds a lone surrogate escape is refused as invalid
    // parameters, with a fixed message, before the tool runs; the SDK alone would answer it
    // with an internal error.
    [Fact]
    public async Task ALoneSurrogateEscapeIsRefusedBeforeTheToolRuns()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();

        var response = await run.CallAsync(16, "briosa_query",
            """{"operation_id":"analysis_operations.get_ith_point_from_group","request":{"group_name":{"object_name":"\uD800"}}}""");

        Assert.Equal(0, await run.CloseAsync());
        Assert.Null(response["result"]);
        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal(McpWire.MalformedToolCall, response["error"]!["message"]!.GetValue<string>());
        Assert.Null(response["error"]!["data"]);
        Assert.Empty(server.Calls);
    }

    [Fact]
    public async Task AResultOverTheDefaultModelCapIsSpilledAndOnlyItsSummaryIsReturned()
    {
        using var environment = TestEnvironment.Create();
        await using var server = await FakeBriosaServer.StartAsync();
        // About 20 KB of JSON: over the MCP default of 16 KiB, under the CLI's 64 KiB.
        var result = CallOutcomeTests.Result(MpExecutionState.Succeeded, 2);
        result.PointNameOnly = "spilled-" + new string('q', 20_000);
        server.Reply = _ => FakeReply.Ok(result);
        await using var run = McpRun.Start(server.Endpoint, environment.Environment);
        await run.InitializeAsync();

        var answer = await run.ToolAsync(11, "briosa_query", Arguments);

        Assert.Equal(0, await run.CloseAsync());
        AssertResult(answer, "succeeded", isError: false, doNotRetry: false);
        Assert.Equal("file", answer.Data["result_delivery"]!.GetValue<string>());
        Assert.Equal(McpWire.DefaultInlineCap, answer.Data["inline_cap_bytes"]!.GetValue<int>());
        Assert.Null(answer.Data["result"]);
        Assert.Contains("result-spilled", answer.Warnings);
        var file = answer.Data["result_file"]!;
        Assert.Equal("inline_cap_exceeded", file["reason"]!.GetValue<string>());
        Assert.Equal("matched", file["verification"]!.GetValue<string>());
        var path = file["path"]!.GetValue<string>();
        Assert.Equal(environment.SpillDirectory, Path.GetDirectoryName(path));
        var bytes = await File.ReadAllBytesAsync(path);
        Assert.InRange(bytes.Length, McpWire.DefaultInlineCap + 1, Wire.DefaultInlineCap);
        CallOutcomeTests.AssertResultFile(result, bytes);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), file["sha256"]!.GetValue<string>());
        Assert.NotNull(answer.Data["result_summary"]);
        // The data never reaches the model: no line the server wrote carries it.
        Assert.DoesNotContain(run.Lines, line => Encoding.UTF8.GetString(line).Contains("spilled-qqqq", StringComparison.Ordinal));
        Assert.Single(environment.SpilledFiles());
        CallOutcomeTests.AssertOneRestrictedMpCall(server);
    }

    [Fact]
    public async Task TheConfiguredCapReplacesTheDefault()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var result = CallOutcomeTests.Result(MpExecutionState.Succeeded, 2);
        result.PointNameOnly = "inline-" + new string('q', 20_000);
        server.Reply = _ => FakeReply.Ok(result);
        await using var run = McpRun.Start(server.Endpoint, maximumInlineBytes: 65_536);
        await run.InitializeAsync();

        var answer = await run.ToolAsync(12, "briosa_query", Arguments);

        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal("inline", answer.Data["result_delivery"]!.GetValue<string>());
        Assert.Equal(65_536, answer.Data["inline_cap_bytes"]!.GetValue<int>());
        Assert.Equal(result.PointNameOnly, answer.Data["result"]!["point_name_only"]!.GetValue<string>());
    }

    [Fact]
    public async Task KeepResultLocalSpillsEvenASmallResult()
    {
        using var environment = TestEnvironment.Create();
        await using var server = await FakeBriosaServer.StartAsync();
        var result = CallOutcomeTests.Result(MpExecutionState.Succeeded, 2);
        server.Reply = _ => FakeReply.Ok(result);
        await using var run = McpRun.Start(server.Endpoint, environment.Environment);
        await run.InitializeAsync();

        var answer = await run.ToolAsync(13, "briosa_query", Arguments[..^1] + ""","keep_result_local":true}""");

        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal("file", answer.Data["result_delivery"]!.GetValue<string>());
        Assert.Equal(0, answer.Data["inline_cap_bytes"]!.GetValue<int>());
        Assert.Null(answer.Data["result"]);
        // The file holds the result and, under server_text, the text the server supplied.
        var stored = JsonNode.Parse(await File.ReadAllBytesAsync(answer.Data["result_file"]!["path"]!.GetValue<string>()))!.AsObject();
        Assert.Equal(["result", "server_text"], stored.Select(member => member.Key).ToArray());
        CallOutcomeTests.AssertResultFile(result, Encoding.UTF8.GetBytes(stored["result"]!.ToJsonString()));
        // Not even the hostile text in the result reaches the model.
        Assert.DoesNotContain(run.Lines, line => Encoding.UTF8.GetString(line).Contains("passwd", StringComparison.Ordinal));
        CallOutcomeTests.AssertOneRestrictedMpCall(server);
    }

    [Fact]
    public async Task ASpillThatFailsAfterCompletionSaysDoNotRetry()
    {
        using var environment = TestEnvironment.Create(new FailingWriteFileSystem(_ => true));
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2));
        await using var run = McpRun.Start(server.Endpoint, environment.Environment);
        await run.InitializeAsync();

        var answer = await run.ToolAsync(14, "briosa_query", Arguments[..^1] + ""","keep_result_local":true}""");

        Assert.Equal(0, await run.CloseAsync());
        AssertResult(answer, "output_write_failed", isError: false, doNotRetry: true);
        Assert.Equal(QueryNotices["output_write_failed"] + " " + McpWire.DataStatement, answer.Notice);
        Assert.Equal("lost", answer.Data["result_delivery"]!.GetValue<string>());
        Assert.Equal("spill-write-failed", answer.DiagnosticCode);
        Assert.Equal("EXECUTION_DISPOSITION_COMPLETED", answer.Execution["disposition"]!.GetValue<string>());
        Assert.Contains("result-lost", answer.Warnings);
        CallOutcomeTests.AssertOneRestrictedMpCall(server);
    }

    // Sets up the fake for one row of the matrix and returns the tool arguments.
    internal static string Arrange(string label, FakeBriosaServer server)
    {
        switch (label)
        {
            case "success":
                server.Reply = _ => FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2));
                break;
            case "partial-success":
                server.Reply = _ => FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.PartialSuccess, 4));
                break;
            case "outputs-incomplete":
                server.Reply = _ => FakeReply.Error(StatusCode.DataLoss, CallOutcomeTests.Error(
                    OperationFailureKind.OutputRetrievalFailure, "sdk-output-retrieval-failed", ExecutionDisposition.Completed,
                    ReplayGuidance.DoNotReplay, new MpExecutionDetails
                    {
                        State = MpExecutionState.Succeeded,
                        MpResultCode = 2,
                        OutputRetrievals =
                        {
                            new OutputRetrievalDetails { FieldName = "complete_point_name", State = OutputRetrievalState.Retrieved },
                            new OutputRetrievalDetails
                            {
                                FieldName = "point_name_only",
                                State = OutputRetrievalState.Failed,
                                DiagnosticCode = "sdk-output-retrieval-failed"
                            },
                            new OutputRetrievalDetails { FieldName = "vector_in_working", State = OutputRetrievalState.Retrieved }
                        }
                    }));
                break;
            case "validation":
                var invalid = CallOutcomeTests.Error(OperationFailureKind.Validation, "request-validation-failed",
                    ExecutionDisposition.NotStarted, ReplayGuidance.DoNotReplay);
                invalid.RequestValidation = new RequestValidationDetails
                {
                    FieldPath = "group_name.object_name",
                    Constraint = RequestFieldConstraint.NotBlank
                };
                server.Reply = _ => FakeReply.Error(StatusCode.InvalidArgument, invalid);
                break;
            case "policy-denial":
                var denied = CallOutcomeTests.Error(OperationFailureKind.PolicyDenied, "operation-policy-denied",
                    ExecutionDisposition.NotStarted, ReplayGuidance.DoNotReplay);
                denied.PolicyDenial = new PolicyDenialDetails { Rule = PolicyDenialRule.Override };
                server.Reply = _ => FakeReply.Error(StatusCode.PermissionDenied, denied);
                break;
            case "caller-restriction-denial":
                var restricted = CallOutcomeTests.Error(OperationFailureKind.PolicyDenied, "caller-restriction-option-denied",
                    ExecutionDisposition.NotStarted, ReplayGuidance.DoNotReplay);
                restricted.PolicyDenial = new PolicyDenialDetails
                {
                    Rule = PolicyDenialRule.CallerFlag,
                    CallerDeniedFlag = "interactive_ui",
                    RequestOptionField = "show_results_dialog"
                };
                server.Reply = _ => FakeReply.Error(StatusCode.PermissionDenied, restricted);
                break;
            case "mp-failure":
                server.Reply = _ => FakeReply.Error(StatusCode.FailedPrecondition, CallOutcomeTests.Error(
                    OperationFailureKind.MpFailure, "mp-command-failed", ExecutionDisposition.Completed,
                    ReplayGuidance.DoNotReplay,
                    CallOutcomeTests.Details(MpExecutionState.Failed, 0, OutputRetrievalState.NotAttempted)));
                break;
            case "outcome-unknown":
                var unknown = CallOutcomeTests.Error(OperationFailureKind.WorkerWatchdogTimeout, "worker-execution-watchdog-timeout",
                    ExecutionDisposition.StartedOutcomeUnknown, ReplayGuidance.MayReplay);
                unknown.RecoveryGuidance = RecoveryGuidance.WorkerReplacement;
                server.Reply = _ => FakeReply.Error(StatusCode.Unavailable, unknown);
                break;
            case "dropped":
                server.Reply = _ => FakeReply.Drop();
                break;
            case "no-trailer":
                server.Reply = _ => FakeReply.Status(StatusCode.Internal);
                break;
            case "conflicting-evidence":
                server.Reply = _ => FakeReply.Error(StatusCode.Internal, CallOutcomeTests.Error(OperationFailureKind.Internal,
                    "internal-operation-failure", ExecutionDisposition.Unspecified, ReplayGuidance.Unspecified));
                break;
            case "server-0.10.1":
                server.ServerInfo = ServerCompatibilityTests.Release("0.10.1", 3, 1);
                break;
            case "server-0.13.1":
                server.ServerInfo = ServerCompatibilityTests.Release("0.13.1", 3, 3);
                break;
            case "wrong-target":
                var info = FakeBriosaServer.DefaultServerInfo();
                info.Version.SpatialAnalyzerTarget = "2024.1.0508.5";
                server.ServerInfo = info;
                break;
            case "tier-not-served":
                var mutating = ServerProjection.AllCapabilities.Operations.First(operation =>
                    operation.Effect == OperationEffect.Mutating && operation.RiskFlags.Count == 0 &&
                    operation.ExecutionScope == OperationExecutionScope.GlobalStateMutation);
                return """{"operation_id":""" + "\"" + mutating.OperationId + "\"" + ""","request":{}}""";
            case "strict-input":
                return """{"operation_id":"analysis_operations.get_ith_point_from_group","request":{"group_name":{"collection_name":"A"},"group_name":{"collection_name":"B"}}}""";
        }

        return Arguments;
    }

    internal static void AssertResult(McpToolResult result, string outcome, bool isError, bool doNotRetry)
    {
        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(isError, result.IsError);
        Assert.Equal(isError, result.Mcp["is_error"]!.GetValue<bool>());
        Assert.Equal(doNotRetry, result.DoNotRetry);
        Assert.Equal(doNotRetry, result.Notice.StartsWith(McpWire.DoNotRetry, StringComparison.Ordinal));
        Assert.EndsWith(" " + McpWire.DataStatement, result.Notice, StringComparison.Ordinal);
        Assert.Equal(result.Notice, result.Mcp["notice"]!.GetValue<string>());
        Assert.Equal("call", result.Structured["command"]!.GetValue<string>());
        Assert.Equal("briosa_query", result.Mcp["tool"]!.GetValue<string>());
        AssertShape(result);
    }

    // The structured content is the envelope without exit_code plus mcp, and the second
    // text block is the same JSON.
    internal static void AssertShape(McpToolResult result)
    {
        Assert.Equal(McpWire.StructuredMembers, result.Structured.Select(member => member.Key).ToArray());
        Assert.Equal(McpWire.McpMembers, result.Mcp.Select(member => member.Key).ToArray());
        Assert.Equal(McpWire.SessionMembers, result.Session.Select(member => member.Key).ToArray());
        Assert.Equal(2, result.Content.Count);
        Assert.All(result.Content, block => Assert.Equal("text", block!["type"]!.GetValue<string>()));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(result.Text), result.Structured));
        if (result.AttachmentId is { } id)
        {
            Assert.Matches(McpWire.AttachmentIdPattern, id);
        }
    }
}
