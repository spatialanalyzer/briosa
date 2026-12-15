using System.Reflection;
using Briosa.Cli.Engine;
using Briosa.Cli.Tests.Mcp;
using Briosa.Worker.Control;

namespace Briosa.Cli.Tests;

public sealed class DiagnosticVocabularyTests
{
    public static TheoryData<string, string, bool> ExecutionDiagnostics() => new()
    {
        { "worker-execution-watchdog-timeout", "worker-execution-watchdog-timeout", true },
        { "sdk-connection-not-ready", "sdk-connection-not-ready", false },
        { "sdk-recovery-required", "sdk-recovery-required", false },
        { "sdk-operator-action-required", "sdk-operator-action-required", false },
        { "runtime-identity-not-ready", "runtime-identity-not-ready", false },
        { "sa-modal-dialog-open", "sa-modal-dialog-open", true },
        { "worker-watchdog-timeout", "server-diagnostic", true },
        { "unreviewed-server-code", "server-diagnostic", true }
    };

    [Theory]
    [MemberData(nameof(ExecutionDiagnostics))]
    public async Task CallStderrPrintsOnlyReviewedDiagnostics(string code, string printableCode, bool watchdog)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => ExecutionFailure(code, watchdog);

        var run = await CliRun.RunAsync(CallOutcomeTests.CallArguments(server));

        var outcome = watchdog ? "started_outcome_unknown" : "not_started";
        Assert.Equal(watchdog ? 11 : 6, run.ExitCode);
        Assert.Equal(outcome, run.Outcome);
        Assert.Equal(code, run.DiagnosticCode);
        Assert.Equal(FailureKind(code, watchdog), run.Envelope["failure"]!["kind"]!.GetValue<string>());
        Assert.Equal(Disposition(watchdog), run.Execution["disposition"]!.GetValue<string>());
        Assert.Equal(Recovery(code, watchdog), run.Execution["recovery_guidance"]!.GetValue<string>());
        Assert.Equal(watchdog, CallOutcomeTests.Warnings(run).Contains("outcome-unknown"));
        CallOutcomeTests.AssertOneRestrictedMpCall(server);
        Assert.Equal($"briosa-cli: {outcome} ({printableCode})", run.StandardError.Trim());
    }

    [Theory]
    [MemberData(nameof(ExecutionDiagnostics))]
    public async Task LocalQueryPrintsOnlyReviewedDiagnostics(string code, string printableCode, bool watchdog)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => ExecutionFailure(code, watchdog);
        await using var mcp = McpRun.Start(server.Endpoint);
        await mcp.InitializeAsync();

        const string arguments = McpQueryOutcomeTests.Arguments;
        var result = await mcp.ToolAsync(2, "briosa_query", arguments[..^1] + ""","keep_result_local":true}""");
        var ordinary = await mcp.ToolAsync(3, "briosa_query", arguments);
        Assert.Equal(0, await mcp.CloseAsync());

        var outcome = watchdog ? "started_outcome_unknown" : "not_started";
        McpQueryOutcomeTests.AssertResult(result, outcome, isError: !watchdog, doNotRetry: watchdog);
        Assert.Null(result.Data["result_file"]);
        Assert.Equal(code, ordinary.DiagnosticCode);
        Assert.Equal(FailureKind(code, watchdog), result.Structured["failure"]!["kind"]!.GetValue<string>());
        Assert.Equal(Disposition(watchdog), result.Execution["disposition"]!.GetValue<string>());
        Assert.Equal(Recovery(code, watchdog), result.Execution["recovery_guidance"]!.GetValue<string>());
        Assert.Equal(watchdog, result.Warnings.Contains("outcome-unknown"));
        Assert.Equal(printableCode, result.DiagnosticCode);
        Assert.Contains("server-text-withheld", result.Warnings);
        Assert.DoesNotContain("server-text-withheld", ordinary.Warnings);
        var diagnostics = mcp.StandardError.Split('\n')
            .Where(line => line.StartsWith("briosa-cli mcp: briosa_query:", StringComparison.Ordinal));
        Assert.Equal(Enumerable.Repeat($"briosa-cli mcp: briosa_query: {outcome} ({printableCode})", 2), diagnostics);
        Assert.Equal(2, server.MpCalls.Count);
    }

    [Fact]
    public void EveryPrintableServerCodeHasProductionEvidence()
    {
        // Review an emission site in this target before allowing another server code.
        // Only production sources back these entries. A CLI test trailer is no evidence.
        (string File, string[] Codes)[] producers =
        [
            ("Briosa.Server/Security/OperationCallerRestriction.cs", ["caller-restriction-invalid"]),
            ("Briosa.Server/Security/OperationPolicy.cs",
                ["caller-restriction-denied", "caller-restriction-option-denied", "operation-binding-mismatch",
                 "operation-isolation-unsupported", "operation-isolation-unreviewed", "operation-option-denied",
                 "operation-option-isolation-unsupported", "operation-policy-denied", "operation-request-unclassified",
                 "operation-risk-unreviewed", "operation-unsupported"]),
            ("Briosa.Server/Services/Outcomes/GrpcOperationOutcomeMapper.cs",
                ["execute-step-rejected", "internal-operation-failure", "mp-command-failed", "request-validation-failed",
                 "result-mapping-failed", "sdk-argument-rejected", "sdk-mp-result-retrieval-failed",
                 "sdk-output-retrieval-failed", "worker-execution-failed", "worker-output-encoding-rejected",
                 "worker-output-shape-invalid", "worker-result-missing"]),
            ("Briosa.Server/Services/Outcomes/OperationExecutor.cs", ["request-violation-after-mapping"]),
            ("Briosa.Server/Services/Outcomes/ReviewedOutputGetterRefusals.cs", ["sdk-output-getter-refused"]),
            ("Briosa.Server/Workers/WorkerProcessSupervisor.cs",
                ["client-wait-cancelled", "operation-duration-unreviewed", "queued-request-abandoned",
                 "request-encoding-rejected", "runtime-identity-not-ready", "sa-modal-dialog-open",
                 "sdk-connection-not-ready", "sdk-recovery-required", "sdk-operator-action-required", "worker-admission-full",
                 "worker-execution-watchdog-timeout"]),
            ("Briosa.Worker.Control/Execution/WorkerSdkFaultDiagnosticCodes.cs",
                ["sdk-call-faulted-before-execute", "sdk-execute-step-faulted",
                 "sdk-mp-result-retrieval-faulted", "sdk-output-getter-faulted"])
        ];
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Briosa.slnx")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        foreach (var (file, codes) in producers)
        {
            var source = File.ReadAllText(Path.Combine(root.FullName, "src", file));
            Assert.All(codes, code => Assert.Contains($"\"{code}\"", source, StringComparison.Ordinal));
        }

        var field = typeof(DiagnosticVocabulary).GetField("ServerCodes", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(field);
        var printable = Assert.IsAssignableFrom<IReadOnlySet<string>>(field.GetValue(null));
        Assert.NotEmpty(printable);
        Assert.Empty(printable.Except(producers.SelectMany(producer => producer.Codes), StringComparer.Ordinal).Order());
    }

    private static FakeReply ExecutionFailure(string code, bool watchdog)
    {
        var operation = GenuineResponses.Operation(ServerMapperShapes.OperationId);
        var connection = watchdog || code == "sdk-operator-action-required" ? null : ServerMapperShapes.Disconnected() with
        {
            State = code switch
            {
                "runtime-identity-not-ready" => WorkerConnectionState.Connected,
                "sdk-recovery-required" => WorkerConnectionState.Faulted,
                _ => WorkerConnectionState.Disconnected
            },
            DiagnosticCode = code
        };
        var reply = GenuineResponses.MapTransport(operation, watchdog ? "WatchdogTimeout" : "Unavailable",
            watchdog ? "StartedOutcomeUnknown" : "NotStarted", connection, code);
        return FakeReply.FromRpcException(reply!.Error!);
    }

    // A retired generation is the worker's failure, whatever its last connection reported.
    private static string FailureKind(string code, bool watchdog) => (code, watchdog) switch
    {
        (_, true) => "OPERATION_FAILURE_KIND_WORKER_WATCHDOG_TIMEOUT",
        ("sdk-recovery-required" or "sdk-operator-action-required", _) => "OPERATION_FAILURE_KIND_WORKER_UNAVAILABLE",
        _ => "OPERATION_FAILURE_KIND_SPATIAL_ANALYZER_UNAVAILABLE"
    };

    private static string Disposition(bool watchdog) => watchdog
        ? "EXECUTION_DISPOSITION_STARTED_OUTCOME_UNKNOWN"
        : "EXECUTION_DISPOSITION_NOT_STARTED";

    private static string Recovery(string code, bool watchdog) => (code, watchdog) switch
    {
        ("sa-modal-dialog-open" or "sdk-operator-action-required", _) => "RECOVERY_GUIDANCE_OPERATOR_INTERVENTION_REQUIRED",
        (_, true) or ("sdk-recovery-required", _) => "RECOVERY_GUIDANCE_WORKER_REPLACEMENT",
        _ => "RECOVERY_GUIDANCE_WAIT_FOR_READINESS"
    };
}
