using Briosa.Cli.Engine;
using Briosa.Cli.Tests.Mcp;
using Briosa.Worker.Control;
using Grpc.Core;

namespace Briosa.Cli.Tests;

/// <summary>
/// A call refused on a retired generation that SDK recovery can replace arrives as one
/// tuple of UNAVAILABLE, WORKER_UNAVAILABLE, <c>sdk-recovery-required</c>, NOT_STARTED,
/// MAY_REPLAY, and WORKER_REPLACEMENT, produced here by the server's own mapper. Call
/// and a local query publish that tuple whole. Its code with any other guidance, and
/// its guidance for any other refusal, is conflicting evidence, which publishes no
/// disposition and no guidance at all.
/// </summary>
public sealed class RecoveryRefusalEvidenceTests
{
    private const string Shape = "worker-unavailable-recovery-required";
    private const string Conflict = "completion_evidence_unavailable";
    private static readonly string LocalQuery = McpQueryOutcomeTests.Arguments[..^1] + ""","keep_result_local":true}""";

    private static readonly Dictionary<string, (string Shape, StatusCode? Status, Action<OperationError> Change)> Conflicts = new()
    {
        ["worker hold with a wait"] = ("worker-unavailable-operator-hold", null,
            error => error.RecoveryGuidance = RecoveryGuidance.WaitForReadiness),
        ["worker hold with replacement"] = ("worker-unavailable-operator-hold", null,
            error => error.RecoveryGuidance = RecoveryGuidance.WorkerReplacement),
        ["worker hold on a lost response"] = ("worker-unavailable-unknown", null,
            error => error.DiagnosticCode = ServerMapperShapes.OperatorActionRequired),
        ["worker hold on a disconnected connection"] = ("sa-unavailable-not-started", null,
            error => error.DiagnosticCode = ServerMapperShapes.OperatorActionRequired),
        ["recovery code that waits for readiness"] = (Shape, null,
            error => error.RecoveryGuidance = RecoveryGuidance.WaitForReadiness),
        ["recovery code that needs an operator"] = (Shape, null,
            error => error.RecoveryGuidance = RecoveryGuidance.OperatorInterventionRequired),
        ["recovery code without guidance"] = (Shape, null, error => error.RecoveryGuidance = RecoveryGuidance.None),
        ["recovery code blamed on SpatialAnalyzer"] = (Shape, null,
            error => error.Kind = OperationFailureKind.SpatialAnalyzerUnavailable),
        ["recovery code for a call that may have started"] = (Shape, null,
            error => error.ExecutionDisposition = ExecutionDisposition.StartedOutcomeUnknown),
        ["recovery code that may not be replayed"] = (Shape, null, error => error.ReplayGuidance = ReplayGuidance.DoNotReplay),
        ["recovery code that must be reconciled"] = (Shape, null,
            error => error.ReplayGuidance = ReplayGuidance.ReconcileBeforeReplay),
        ["recovery tuple under another status"] = (Shape, StatusCode.FailedPrecondition, _ => { }),
        ["worker replacement under another code"] = (Shape, null, error => error.DiagnosticCode = "worker-not-ready"),
        ["worker replacement for a worker that is not ready"] = ("worker-unavailable-not-started", null,
            error => error.RecoveryGuidance = RecoveryGuidance.WorkerReplacement),
        ["worker replacement for a lost response"] = ("worker-unavailable-unknown", null,
            error => error.RecoveryGuidance = RecoveryGuidance.WorkerReplacement),
        ["worker replacement for a disconnected SpatialAnalyzer"] = ("sa-unavailable-not-started", null,
            error => error.RecoveryGuidance = RecoveryGuidance.WorkerReplacement),
        ["recovery code on a lost response"] = ("worker-unavailable-unknown", null,
            error => error.DiagnosticCode = ServerMapperShapes.RecoveryRequired),
        ["recovery code on a disconnected SpatialAnalyzer"] = ("sa-unavailable-not-started", null,
            error => error.DiagnosticCode = ServerMapperShapes.RecoveryRequired),
        ["recovery code on a call that may have reached SpatialAnalyzer"] = ("sa-unavailable-unknown", null,
            error => error.DiagnosticCode = ServerMapperShapes.RecoveryRequired),
        ["recovery code on an operator hold"] = ("sa-operator-recovery", null,
            error => error.DiagnosticCode = ServerMapperShapes.RecoveryRequired)
    };

    public static TheoryData<string> ConflictLabels() => [.. Conflicts.Keys];

    [Fact]
    public void TheServerProducesExactlyTheRecoveryTuple()
    {
        var genuine = Genuine(Shape);
        var error = Parse(genuine);

        Assert.Equal(StatusCode.Unavailable, genuine.StatusCode);
        Assert.Equal(ServerMapperShapes.OperationId, error.OperationId);
        Assert.Equal(OperationFailureKind.WorkerUnavailable, error.Kind);
        Assert.Equal(ServerMapperShapes.RecoveryRequired, error.DiagnosticCode);
        Assert.Equal(ExecutionDisposition.NotStarted, error.ExecutionDisposition);
        Assert.Equal(RecoveryGuidance.WorkerReplacement, error.RecoveryGuidance);
        Assert.Equal(ReplayGuidance.MayReplay, error.ReplayGuidance);
        Assert.True(error.HasWorkerGeneration);
        Assert.Equal(3, error.WorkerGeneration);
        Assert.Null(error.MpExecution);
        Assert.Null(error.PolicyDenial);
        Assert.Null(error.RequestValidation);
    }

    // The refusal is no finding about SpatialAnalyzer, whatever the retired generation
    // last reported about its connection.
    [Fact]
    public void TheTupleDoesNotDependOnTheRetiredConnection()
    {
        var operation = GenuineResponses.Operation(ServerMapperShapes.OperationId);
        var expected = Parse(Genuine(Shape));
        foreach (var connection in new WorkerConnectionSnapshot?[] { null, ServerMapperShapes.Disconnected(), ServerMapperShapes.Retired() })
        {
            var reply = GenuineResponses.MapTransport(operation, "Unavailable", "NotStarted", connection,
                ServerMapperShapes.RecoveryRequired);

            Assert.NotNull(reply);
            Assert.Equal(StatusCode.Unavailable, reply.Error!.StatusCode);
            Assert.Equal(expected, Parse(reply.Error));
        }

        // An operator hold is never a recoverable refusal, so the server cannot say both.
        Assert.Null(GenuineResponses.MapTransport(operation, "Unavailable", "NotStarted",
            ServerMapperShapes.OperatorRecovery(), ServerMapperShapes.RecoveryRequired));
        Assert.Null(GenuineResponses.MapTransport(operation, "Unavailable", "StartedOutcomeUnknown", null,
            ServerMapperShapes.RecoveryRequired));
    }

    [Fact]
    public async Task CallPublishesTheRecoveryTuple()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.FromRpcException(Genuine(Shape));

        var run = await CliRun.RunAsync(CallOutcomeTests.CallArguments(server));

        Assert.Equal(6, run.ExitCode);
        Assert.Equal("not_started", run.Outcome);
        Assert.Equal("server", run.Envelope["failure"]!["source"]!.GetValue<string>());
        Assert.Equal("OPERATION_FAILURE_KIND_WORKER_UNAVAILABLE", run.Envelope["failure"]!["kind"]!.GetValue<string>());
        Assert.Equal(ServerMapperShapes.RecoveryRequired, run.DiagnosticCode);
        Assert.Equal("EXECUTION_DISPOSITION_NOT_STARTED", run.Execution["disposition"]!.GetValue<string>());
        Assert.Equal("operation_error", run.Execution["disposition_source"]!.GetValue<string>());
        Assert.Equal("available", run.Execution["completion_evidence"]!.GetValue<string>());
        Assert.Equal("RECOVERY_GUIDANCE_WORKER_REPLACEMENT", run.Execution["recovery_guidance"]!.GetValue<string>());
        Assert.Equal("REPLAY_GUIDANCE_MAY_REPLAY", run.Execution["replay_guidance"]!.GetValue<string>());
        Assert.Equal(3, run.Execution["worker_generation"]!.GetValue<int>());
        Assert.Null(run.Execution["mp_execution"]);
        Assert.DoesNotContain("outcome-unknown", CallOutcomeTests.Warnings(run));
        Assert.DoesNotContain("completion-evidence-unavailable", CallOutcomeTests.Warnings(run));
        Assert.Equal("briosa-cli: not_started (sdk-recovery-required)", run.StandardError.Trim());
        CallOutcomeTests.AssertOneRestrictedMpCall(server);
    }

    [Fact]
    public async Task ALocalQueryPublishesTheRecoveryTuple()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.FromRpcException(Genuine(Shape));
        await using var mcp = McpRun.Start(server.Endpoint);
        await mcp.InitializeAsync();

        var local = await mcp.ToolAsync(2, "briosa_query", LocalQuery);
        var ordinary = await mcp.ToolAsync(3, "briosa_query", McpQueryOutcomeTests.Arguments);
        Assert.Equal(0, await mcp.CloseAsync());

        foreach (var result in new[] { local, ordinary })
        {
            McpQueryOutcomeTests.AssertResult(result, "not_started", isError: true, doNotRetry: false);
            Assert.Equal(ServerMapperShapes.RecoveryRequired, result.DiagnosticCode);
            Assert.Equal("OPERATION_FAILURE_KIND_WORKER_UNAVAILABLE", result.Structured["failure"]!["kind"]!.GetValue<string>());
            Assert.Equal("EXECUTION_DISPOSITION_NOT_STARTED", result.Execution["disposition"]!.GetValue<string>());
            Assert.Equal("RECOVERY_GUIDANCE_WORKER_REPLACEMENT", result.Execution["recovery_guidance"]!.GetValue<string>());
            Assert.Equal("REPLAY_GUIDANCE_MAY_REPLAY", result.Execution["replay_guidance"]!.GetValue<string>());
            Assert.Equal(3, result.Execution["worker_generation"]!.GetValue<int>());
            Assert.DoesNotContain("outcome-unknown", result.Warnings);
        }

        Assert.Null(local.Data["result_file"]);
        Assert.Equal(Enumerable.Repeat("briosa-cli mcp: briosa_query: not_started (sdk-recovery-required)", 2), QueryLines(mcp));
        Assert.Equal(2, server.MpCalls.Count);
    }

    [Theory]
    [MemberData(nameof(ConflictLabels))]
    public async Task CallPublishesNoGuidanceFromAConflictingRecoveryRefusal(string label)
    {
        var (status, error) = Conflicting(label);
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.Error(status, error);

        var run = await CliRun.RunAsync(CallOutcomeTests.CallArguments(server));

        EvidenceConsistencyTests.AssertConflict(run, Codes.ErrorInconsistent);
        Assert.Null(run.Envelope["failure"]!["kind"]);
        Assert.Equal("briosa-cli: completion_evidence_unavailable (operation-error-inconsistent)", run.StandardError.Trim());
        CallOutcomeTests.AssertOneRestrictedMpCall(server);
    }

    [Theory]
    [MemberData(nameof(ConflictLabels))]
    public async Task ALocalQueryPublishesNoGuidanceFromAConflictingRecoveryRefusal(string label)
    {
        var (status, error) = Conflicting(label);
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.Error(status, error);
        await using var mcp = McpRun.Start(server.Endpoint);
        await mcp.InitializeAsync();

        var result = await mcp.ToolAsync(2, "briosa_query", LocalQuery);
        Assert.Equal(0, await mcp.CloseAsync());

        McpQueryOutcomeTests.AssertResult(result, Conflict, isError: false, doNotRetry: true);
        Assert.Equal(Codes.ErrorInconsistent, result.DiagnosticCode);
        Assert.Null(result.Structured["failure"]!["kind"]);
        Assert.Null(result.Execution["disposition"]);
        Assert.Null(result.Execution["recovery_guidance"]);
        Assert.Null(result.Execution["replay_guidance"]);
        Assert.Equal("unavailable", result.Execution["completion_evidence"]!.GetValue<string>());
        Assert.Equal("briosa-cli mcp: briosa_query: completion_evidence_unavailable (operation-error-inconsistent)",
            Assert.Single(QueryLines(mcp)));
        CallOutcomeTests.AssertOneRestrictedMpCall(server);
    }

    private static (StatusCode Status, OperationError Error) Conflicting(string label)
    {
        var (shape, status, change) = Conflicts[label];
        var genuine = Genuine(shape);
        var error = Parse(genuine);
        change(error);
        return (status ?? genuine.StatusCode, error);
    }

    private static RpcException Genuine(string shape) =>
        ServerMapperShapes.All.Single(candidate => candidate.Label == shape).Exception;

    private static OperationError Parse(RpcException exception) =>
        OperationError.Parser.ParseFrom(exception.Trailers.Single().ValueBytes);

    private static IEnumerable<string> QueryLines(McpRun mcp) => mcp.StandardError.Split('\n')
        .Where(line => line.StartsWith("briosa-cli mcp: briosa_query:", StringComparison.Ordinal));
}
