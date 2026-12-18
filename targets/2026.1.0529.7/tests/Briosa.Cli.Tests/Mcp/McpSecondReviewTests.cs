using System.Text;
using System.Text.Json.Nodes;
using Briosa.Cli.Mcp;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;

namespace Briosa.Cli.Tests.Mcp;

/// <summary>
/// Regression tests for the second review of the MCP server: a verified first attachment
/// is never lost after a send, the handshake exception needs a handshake-free revision,
/// method names on a refused local-result query are verified, and an empty diagnostic
/// stays out of the tool response whether or not a local result file is available.
/// </summary>
public sealed class McpSecondReviewTests
{
    public static TheoryData<string, string> Faults() => new()
    {
        // what the first call met, and where the session's bookkeeping failed
        { "unreadable", "after-command" },
        { "succeeded", "after-command" },
        { "succeeded", "attach-returning" },
        { "unreadable", "attach-returning" }
    };

    [Theory]
    [MemberData(nameof(Faults))]
    public async Task AVerifiedFirstAttachmentIsNeverLostWhenItsBookkeepingFails(string reply, string point)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var count = 0;
        server.Reply = _ => reply == "unreadable" && Interlocked.Increment(ref count) == 1
            ? FakeReply.Ok(new BytesValue { Value = ByteString.CopyFrom(0x0A, 0x7F) })
            : FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2));
        var armed = 1;
        var hooks = new McpTestHooks(Fault: at =>
        {
            if (at == point && Interlocked.Exchange(ref armed, 0) == 1)
            {
                throw new InvalidOperationException("A fault injected by the test.");
            }
        });
        await using var run = McpRun.Start(server.Endpoint, hooks: hooks);
        await run.InitializeAsync();

        var first = await run.ToolAsync(160, "briosa_query", McpQueryOutcomeTests.Arguments);
        var callsBefore = server.Calls.Count;
        var refused = await run.ToolAsync(161, "briosa_status", "{}");

        // The call was sent, whatever its result says, and the session stays bound to the
        // server it verified: invalid, under the ID prepared for it.
        Assert.True(first.Execution["request_sent"]!.GetValue<bool>());
        Assert.Equal("invalid", first.SessionState);
        Assert.Matches(McpWire.AttachmentIdPattern, first.AttachmentId!);
        Assert.Equal("rejected_locally", refused.Outcome);
        Assert.Equal("session-invalid", refused.DiagnosticCode);
        Assert.Equal(first.AttachmentId, refused.AttachmentId);
        Assert.Equal(callsBefore, server.Calls.Count);

        var reattached = await run.ToolAsync(162, "briosa_status",
            "{\"reattach_attachment_id\":\"" + first.AttachmentId + "\"}");
        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal("attached", reattached.SessionState);
        Assert.Equal(2, server.Connections);
    }

    [Fact]
    public async Task AFailureBeforeAnyServerWasVerifiedLeavesTheSessionUnattached()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.CapabilitiesReply = () => FakeReply.Status(Grpc.Core.StatusCode.Unavailable);
        await using var run = McpRun.Start(server.Endpoint,
            hooks: new McpTestHooks(Fault: at => throw new InvalidOperationException(at)));
        await run.InitializeAsync();

        var first = await run.ToolAsync(163, "briosa_status", "{}");

        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal("unattached", first.SessionState);
        Assert.Null(first.AttachmentId);
    }

    public static TheoryData<string, int> RefusedVersions() => new()
    {
        // A revision with a handshake, or a value that is not a revision string, is refused
        // here before the SDK sees it; a string the SDK does not know at all it refuses itself,
        // as an unsupported protocol version, before this server's checks run.
        { "null", -32600 },
        { "7", -32600 },
        { "true", -32600 },
        { "{}", -32600 },
        { "\"2025-11-25\"", -32600 },
        { "\"2024-11-05\"", -32600 },
        { "\"\"", -32022 },
        { "\"zz\"", -32022 },
        { "\"2026-07-27\"", -32022 },
        { "\"2026-7-28\"", -32022 }
    };

    [Theory]
    [MemberData(nameof(RefusedVersions))]
    public async Task OnlyAHandshakeFreeRevisionIsServedBeforeInitialize(string version, int code)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        await using var run = McpRun.Start(server.Endpoint);

        var response = await run.RequestAsync("{\"jsonrpc\":\"2.0\",\"id\":164,\"method\":\"tools/list\",\"params\":{\"_meta\":" +
            "{\"io.modelcontextprotocol/protocolVersion\":" + version + ",\"io.modelcontextprotocol/clientCapabilities\":{}}}}");

        Assert.Equal(0, await run.CloseAsync());
        Assert.Null(response["result"]);
        Assert.Equal(code, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal(code == -32600 ? McpWire.NotInitialized : "Unsupported protocol version.",
            response["error"]!["message"]!.GetValue<string>());
        Assert.Empty(server.Calls);
    }

    [Fact]
    public async Task AHandshakeFreeRevisionIsServedAndALaterOneIsLeftToTheSdk()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        await using var run = McpRun.Start(server.Endpoint);

        var served = await run.RequestAsync("""{"jsonrpc":"2.0","id":165,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{}}}}""");
        var later = await run.RequestAsync("""{"jsonrpc":"2.0","id":166,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2099-01-01","io.modelcontextprotocol/clientCapabilities":{}}}}""");

        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal(McpWire.ToolNames.Length, served["result"]!["tools"]!.AsArray().Count);
        // The SDK decides a later revision; nothing it echoes reaches standard output.
        Assert.True(later["result"] is not null || later["error"]!["code"]!.GetValue<int>() != -32600, later.ToJsonString());
        Assert.DoesNotContain(run.Lines, line => Encoding.UTF8.GetString(line).Contains("2099-01-01", StringComparison.Ordinal));
        Assert.Empty(server.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARefusedLocalResultQueryReturnsOnlyExactMethodNames(bool keepLocal)
    {
        using var environment = TestEnvironment.Create();
        await using var server = await FakeBriosaServer.StartAsync();
        // The listing names the method with a changed case: the listing check accepts it,
        // and the exact descriptor lookup does not, so the call is refused before sending.
        var capabilities = ServerProjection.AllCapabilities.Clone();
        var row = capabilities.Operations.Single(operation => operation.OperationId == CallOutcomeTests.Operation);
        row.Rpc = "GetIthPointFROMGroup";
        row.FullyQualifiedMethod = "/" + row.GrpcService + "/" + row.Rpc;
        server.AllCapabilities = capabilities;
        await using var run = McpRun.Start(server.Endpoint, environment.Environment);
        await run.InitializeAsync();

        var result = await run.ToolAsync(167, "briosa_query", keepLocal
            ? McpQueryOutcomeTests.Arguments[..^1] + ""","keep_result_local":true}"""
            : McpQueryOutcomeTests.Arguments);

        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal("rejected_locally", result.Outcome);
        Assert.Equal("operation-schema-unavailable", result.DiagnosticCode);
        Assert.Empty(server.MpCalls);
        McpQueryOutcomeTests.AssertShape(result);
        var operation = result.Data["operation"]!;
        if (!keepLocal)
        {
            Assert.Equal("GetIthPointFROMGroup", operation["rpc"]!.GetValue<string>());
            return;
        }

        foreach (var member in new[] { "grpc_service", "rpc", "fully_qualified_method" })
        {
            Assert.Null(operation[member]);
        }

        Assert.Equal(CallOutcomeTests.Operation, operation["operation_id"]!.GetValue<string>());
        Assert.DoesNotContain(run.Lines, line => Encoding.UTF8.GetString(line).Contains("FROMGroup", StringComparison.Ordinal));
        Assert.Contains(McpWire.ServerTextWithheld, result.Warnings);
    }

    [Fact]
    public async Task ARefusedLocalResultQueryKeepsMethodNamesThatAreExact()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var mutating = ServerProjection.AllCapabilities.Operations.First(operation =>
            operation.Effect == OperationEffect.Mutating && operation.RiskFlags.Count == 0 &&
            operation.ExecutionScope == OperationExecutionScope.GlobalStateMutation);
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();

        var result = await run.ToolAsync(168, "briosa_query",
            "{\"operation_id\":\"" + mutating.OperationId + "\",\"request\":{},\"keep_result_local\":true}");

        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal("rejected_locally", result.Outcome);
        Assert.Equal(mutating.GrpcService, result.Data["operation"]!["grpc_service"]!.GetValue<string>());
        Assert.Equal(mutating.Rpc, result.Data["operation"]!["rpc"]!.GetValue<string>());
        Assert.Equal(mutating.FullyQualifiedMethod, result.Data["operation"]!["fully_qualified_method"]!.GetValue<string>());
        Assert.Equal("/briosa.DiscoveryService/ListCapabilities", result.Structured["transport"]!["method"]!.GetValue<string>());
    }

    [Fact]
    public async Task AnEmptyDiagnosticOnARetrievedRowIsKeptLocallyButCannotEstablishSuccess()
    {
        using var environment = TestEnvironment.Create();
        await using var server = await FakeBriosaServer.StartAsync();
        var reply = CallOutcomeTests.Result(MpExecutionState.Succeeded, 2);
        reply.Execution.OutputRetrievals[1].DiagnosticCode = "";
        server.Reply = _ => FakeReply.Ok(reply);
        await using var run = McpRun.Start(server.Endpoint, environment.Environment);
        await run.InitializeAsync();

        var result = await run.ToolAsync(168, "briosa_query", McpQueryOutcomeTests.Arguments[..^1] + ""","keep_result_local":true}""");

        Assert.Equal(0, await run.CloseAsync());
        Assert.Single(server.MpCalls);
        McpQueryOutcomeTests.AssertResult(result, "completion_evidence_unavailable", isError: false, doNotRetry: true);
        Assert.Equal("result-execution-contract-violation", result.DiagnosticCode);
        Assert.Contains("operation-evidence-conflict", result.Warnings);
        var row = result.Execution["mp_execution"]!["output_retrievals"]![1]!;
        Assert.Equal("server-diagnostic", row["diagnostic_code"]!.GetValue<string>());
        var stored = JsonNode.Parse(await File.ReadAllBytesAsync(result.Data["result_file"]!["path"]!.GetValue<string>()))!;
        Assert.Equal("", stored["server_text"]!["execution.mp_execution.output_retrievals[1].diagnostic_code"]!.GetValue<string>());
        Assert.Contains(McpWire.ServerTextKept, result.Warnings);
    }

    [Fact]
    public async Task AnEmptyServerDiagnosticIsWithheldAndReplacedLikeAnyOtherUnreviewedCode()
    {
        using var environment = TestEnvironment.Create();
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.Error(StatusCode.DataLoss, CallOutcomeTests.Error(
            OperationFailureKind.OutputRetrievalFailure, "sdk-output-retrieval-failed", ExecutionDisposition.Completed,
            ReplayGuidance.DoNotReplay, new MpExecutionDetails
            {
                State = MpExecutionState.Succeeded,
                MpResultCode = 2,
                OutputRetrievals =
                {
                    new OutputRetrievalDetails { FieldName = "complete_point_name", State = OutputRetrievalState.Retrieved },
                    new OutputRetrievalDetails { FieldName = "point_name_only", State = OutputRetrievalState.Failed, DiagnosticCode = "" },
                    new OutputRetrievalDetails { FieldName = "vector_in_working", State = OutputRetrievalState.Retrieved }
                }
            }));
        await using var run = McpRun.Start(server.Endpoint, environment.Environment);
        await run.InitializeAsync();

        var result = await run.ToolAsync(169, "briosa_query", McpQueryOutcomeTests.Arguments[..^1] + ""","keep_result_local":true}""");

        Assert.Equal(0, await run.CloseAsync());
        Assert.Single(server.MpCalls);
        McpQueryOutcomeTests.AssertResult(result, "outputs_incomplete", isError: false, doNotRetry: true);
        var row = result.Execution["mp_execution"]!["output_retrievals"]![1]!;
        Assert.Equal("server-diagnostic", row["diagnostic_code"]!.GetValue<string>());
        Assert.Contains(McpWire.ServerTextWithheld, result.Warnings);
        Assert.DoesNotContain(McpWire.ServerTextKept, result.Warnings);
    }
}
