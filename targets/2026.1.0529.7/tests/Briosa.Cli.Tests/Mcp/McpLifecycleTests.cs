using Briosa.Cli.Engine;
using Briosa.Cli.Mcp;
using static Briosa.Cli.Tests.SdkLifecycleCommandTests;

namespace Briosa.Cli.Tests.Mcp;

public sealed class McpLifecycleTests
{
    private const string StartTool = "briosa_start_spatial_analyzer_sdk";
    private const string StopTool = "briosa_stop_spatial_analyzer_sdk";
    private const string StatusTool = "briosa_lifecycle_status";
    private const string Expected = """{"expected_sdk_generation":7}""";

    [Fact]
    public async Task AnUngrantedChangeIsUnlistedAndRefusedBeforeArgumentsAreRead()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        await using var run = McpRun.StartCommand(["mcp", "--endpoint", server.Endpoint]);
        await run.InitializeAsync();
        var tools = await run.RequestAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        Assert.DoesNotContain(tools["result"]!["tools"]!.AsArray(), tool => tool!["name"]!.GetValue<string>() == StopTool);

        var result = await run.CallAsync(3, StopTool, "null");
        Assert.Equal("Unknown tool.", result["error"]!["message"]!.GetValue<string>());
        Assert.Empty(server.Calls);
    }

    [Fact]
    public async Task GrantListsAnnotatedToolsAndStartAsFirstCallAttaches()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var sdk = State(SpatialAnalyzerSdkState.Stopped);
        server.Reply = call => call.Path switch
        {
            Read => SdkRead(sdk),
            Start => FakeReply.Ok(new StartSpatialAnalyzerSdkResponse { State = sdk = State() }),
            Stop => FakeReply.Ok(new StopSpatialAnalyzerSdkResponse { State = sdk = State(SpatialAnalyzerSdkState.Stopped) }),
            _ => throw new InvalidOperationException("Unexpected method.")
        };
        await using var run = McpRun.StartCommand(["mcp", "--endpoint", server.Endpoint, "--allow", "sdk-lifecycle"]);
        var initialized = await run.InitializeAsync();
        Assert.Contains("The sdk-lifecycle grant enables", initialized["result"]!["instructions"]!.GetValue<string>(),
            StringComparison.Ordinal);
        var listing = await run.RequestAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        var tools = listing["result"]!["tools"]!.AsArray();
        Assert.Equal(11, tools.Count);
        foreach (var tool in tools.Skip(6))
        {
            var name = tool!["name"]!.GetValue<string>();
            var hints = tool["annotations"]!;
            Assert.False(hints["readOnlyHint"]!.GetValue<bool>());
            Assert.False(hints["idempotentHint"]!.GetValue<bool>());
            Assert.False(hints["openWorldHint"]!.GetValue<bool>());
            Assert.Equal(name is StopTool or "briosa_recover_spatial_analyzer_sdk", hints["destructiveHint"]!.GetValue<bool>());
        }

        var started = await run.ToolAsync(3, StartTool, "{}");
        Assert.Equal("succeeded", started.Outcome);
        Assert.Equal("attached", started.Mcp["session"]!["state"]!.GetValue<string>());
        Assert.Equal("sdk-lifecycle", started.Data["allowed"]![0]!.GetValue<string>());
        var stopped = await run.ToolAsync(4, StopTool, Expected);
        Assert.Equal("succeeded", stopped.Outcome);
        Assert.False(stopped.IsError);
        Assert.Null(stopped.Structured["execution"]);
        Assert.Single(server.Calls, call => call.Path == Start);
        Assert.Single(server.Calls, call => call.Path == Stop);
    }

    [Fact]
    public async Task OnlyEarlierResultsAuthorizeTheSdkGeneration()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = call => call.Path switch
        {
            Read => SdkRead(State()),
            App => ApplicationRead(),
            Stop => FakeReply.Ok(new StopSpatialAnalyzerSdkResponse { State = State(SpatialAnalyzerSdkState.Stopped) }),
            _ => throw new InvalidOperationException("Unexpected method.")
        };
        await using var run = McpRun.Start(server.Endpoint, allowed: ["sdk-lifecycle"]);
        await run.InitializeAsync();

        var missing = await run.ToolAsync(2, StopTool, "{}");
        Assert.Equal("usage_error", missing.Outcome);
        Assert.Empty(server.Calls);

        var refused = await run.ToolAsync(3, StopTool, Expected);
        Assert.Equal("lifecycle-generation-not-read", refused.DiagnosticCode);
        Assert.True(refused.IsError);
        Assert.False(refused.Data["request"]!["request_sent"]!.GetValue<bool>());
        Assert.Equal([Read], LifecyclePaths(server));

        var status = await run.ToolAsync(4, StatusTool, "{}");
        Assert.Equal("succeeded", status.Outcome);
        var stopped = await run.ToolAsync(5, StopTool, Expected);
        Assert.Equal("succeeded", stopped.Outcome);
        Assert.Single(server.Calls, call => call.Path == Stop);
    }

    [Fact]
    public async Task AnApplicationGenerationDoesNotAuthorizeAnSdkChange()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var sdk = State();
        server.Reply = call => call.Path == App ? ApplicationRead() : SdkRead(sdk);
        await using var run = McpRun.Start(server.Endpoint, allowed: ["sdk-lifecycle"]);
        await run.InitializeAsync();

        var status = await run.ToolAsync(2, StatusTool, "{}");
        Assert.Equal(1, status.Data["spatial_analyzer_state"]!["application_generation"]!.GetValue<int>());
        Assert.Equal(7, status.Data["sdk_state"]!["sdk_generation"]!.GetValue<int>());
        sdk = State(generation: 1);
        var refused = await run.ToolAsync(3, StopTool, """{"expected_sdk_generation":1}""");
        Assert.Equal("lifecycle-generation-not-read", refused.DiagnosticCode);
        Assert.Equal([Read, App, Read], LifecyclePaths(server));
    }

    [Fact]
    public async Task ANewAttachmentForgetsPreviouslyShownGenerations()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var drop = false;
        server.Reply = call => call.Path switch
        {
            Read when drop => FakeReply.Drop(),
            Read => SdkRead(State()),
            App => ApplicationRead(),
            Stop => FakeReply.Ok(new StopSpatialAnalyzerSdkResponse { State = State(SpatialAnalyzerSdkState.Stopped) }),
            _ => throw new InvalidOperationException("Unexpected method.")
        };
        await using var run = McpRun.Start(server.Endpoint, allowed: ["sdk-lifecycle"]);
        await run.InitializeAsync();

        var first = await run.ToolAsync(2, StatusTool, "{}");
        Assert.Equal("attached", first.SessionState);
        drop = true;
        var lost = await run.ToolAsync(3, StatusTool, "{}");
        Assert.Equal("invalid", lost.SessionState);
        drop = false;
        var reattached = await run.ToolAsync(4, "briosa_status",
            $$"""{"reattach_attachment_id":"{{first.AttachmentId}}"}""");
        Assert.Equal("attached", reattached.SessionState);
        Assert.NotEqual(first.AttachmentId, reattached.AttachmentId);
        var refused = await run.ToolAsync(5, StopTool, Expected);
        Assert.Equal("lifecycle-generation-not-read", refused.DiagnosticCode);
        Assert.DoesNotContain(server.Calls, call => call.Path == Stop);

        var stopped = await run.ToolAsync(6, StopTool, Expected);
        Assert.Equal("succeeded", stopped.Outcome);
        Assert.Single(server.Calls, call => call.Path == Stop);
    }

    [Theory]
    [InlineData("after-send", "client-fault-after-send")]
    [InlineData("session-returning", "client-fault-after-send")]
    [InlineData("build-result", "result-report-failed")]
    public async Task FaultsAfterDispatchKeepTheLifecycleRequestSent(string fault, string diagnostic)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var sdk = State(SpatialAnalyzerSdkState.Stopped);
        server.Reply = call => call.Path switch
        {
            Read => SdkRead(sdk),
            App => ApplicationRead(),
            Start => FakeReply.Ok(new StartSpatialAnalyzerSdkResponse { State = sdk = State() }),
            _ => throw new InvalidOperationException("Unexpected method.")
        };
        var armed = false;
        var environment = BridgeEnvironment.Default with
        {
            AfterSend = () =>
            {
                if (fault == "after-send")
                {
                    throw new InvalidOperationException("private fault");
                }
            }
        };
        await using var run = McpRun.Start(server.Endpoint, environment, allowed: ["sdk-lifecycle"],
            hooks: new McpTestHooks(Fault: point =>
            {
                if (armed && point == fault)
                {
                    throw new InvalidOperationException("private fault");
                }
            }));
        await run.InitializeAsync();
        await run.ToolAsync(2, StatusTool, "{}");
        var statusCalls = server.Calls.Count;
        armed = true;
        var result = await run.ToolAsync(3, StartTool, "{}");

        Assert.Equal("lifecycle_outcome_unknown", result.Outcome);
        Assert.Equal(diagnostic, result.DiagnosticCode);
        Assert.False(result.IsError);
        Assert.True(result.DoNotRetry);
        Assert.True(result.Data["request"]!["request_sent"]!.GetValue<bool>());
        Assert.Null(result.Structured["execution"]);
        Assert.Single(server.Calls, call => call.Path == Start);
        var methods = result.Data["grpc_requests"]!.AsArray().Select(request => request!["method"]!.GetValue<string>());
        Assert.Equal(server.Calls.Skip(statusCalls).Select(call => call.Path), methods);
        Assert.DoesNotContain("private fault", run.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AbandoningALifecycleChangeInvalidatesTheAttachment()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var dispatched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Reply = call =>
        {
            if (call.Path == Read)
            {
                return SdkRead(State(SpatialAnalyzerSdkState.Stopped));
            }

            Assert.Equal(Start, call.Path);
            dispatched.TrySetResult();
            return FakeReply.Hang();
        };
        await using var run = McpRun.Start(server.Endpoint, allowed: ["sdk-lifecycle"]);
        await run.InitializeAsync();
        await run.SendAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"briosa_start_spatial_analyzer_sdk","arguments":{}}}""");
        await dispatched.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await run.SendAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":2}}""");
        await run.UntilStandardErrorContainsAsync("session invalid: a request was abandoned", TimeSpan.FromSeconds(5));
        var next = await run.ToolAsync(3, StatusTool, "{}");
        Assert.Equal("session-invalid", next.DiagnosticCode);
        Assert.Equal("invalid", next.Mcp["session"]!["state"]!.GetValue<string>());
        Assert.Single(server.Calls, call => call.Path == Start);
    }

    [Fact]
    public async Task CancellationGuideReadsStateBeforeConditionalReattachment()
    {
        var content = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Guides", "briosa-mcp.md"));
        var guide = string.Join(" ", content.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("Cancellation before the HTTP/2 stream opens can leave the attachment usable. " +
            "An abandoned stream or a lost connection invalidates it.", guide, StringComparison.Ordinal);
        Assert.Contains("After a cancelled changing call, read `briosa_lifecycle_status` first. " +
            "If it reports `session-invalid`, reattach with `briosa_status` using the reported attachment ID, " +
            "then read `briosa_lifecycle_status` again.", guide, StringComparison.Ordinal);
        Assert.DoesNotContain("The host gets no tool response and the attachment becomes invalid.", guide, StringComparison.Ordinal);
        Assert.DoesNotContain("If the host abandons a sent request, the attachment becomes invalid and must be reattached",
            guide, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancellingRefreshDropsTheToolResponseAndLeavesTheCompletedChange()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var sdk = State(SpatialAnalyzerSdkState.Stopped);
        var refresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var infoReads = 0;
        server.ServerInfoReply = () =>
        {
            if (Interlocked.Increment(ref infoReads) == 2)
            {
                refresh.TrySetResult();
                return FakeReply.Hang();
            }

            return FakeReply.Ok(server.ServerInfo);
        };
        server.Reply = call => call.Path switch
        {
            Start => FakeReply.Ok(new StartSpatialAnalyzerSdkResponse { State = sdk = State(revision: 18) }),
            Read => SdkRead(sdk),
            App => ApplicationRead(),
            _ => throw new InvalidOperationException("Unexpected RPC.")
        };

        await using var run = McpRun.Start(server.Endpoint, allowed: ["sdk-lifecycle"]);
        await run.InitializeAsync();
        var cancelledResponse = run.Expect("2");
        await run.SendAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"briosa_start_spatial_analyzer_sdk","arguments":{}}}""");
        await refresh.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await run.SendAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":2}}""");
        await run.UntilStandardErrorContainsAsync("session invalid: a request was abandoned", TimeSpan.FromSeconds(5));

        var blocked = await run.ToolAsync(3, StatusTool, "{}");
        Assert.Equal("session-invalid", blocked.DiagnosticCode);
        Assert.StartsWith("Briosa could not read lifecycle state.", blocked.Notice, StringComparison.Ordinal);
        Assert.Equal("invalid", blocked.Mcp["session"]!["state"]!.GetValue<string>());
        Assert.Equal([Read, Start], LifecyclePaths(server));

        var attachment = blocked.Mcp["session"]!["attachment_id"]!.GetValue<string>();
        var reattached = await run.ToolAsync(4, "briosa_status", $$"""{"reattach_attachment_id":"{{attachment}}"}""");
        Assert.Equal("succeeded", reattached.Outcome);
        var status = await run.ToolAsync(5, StatusTool, "{}");
        Assert.Equal("succeeded", status.Outcome);
        Assert.Equal(7, status.Data["sdk_state"]!["sdk_generation"]!.GetValue<int>());
        Assert.Equal("SPATIAL_ANALYZER_SDK_STATE_RUNNING", status.Data["sdk_state"]!["sdk_state"]!.GetValue<string>());
        Assert.False(cancelledResponse.IsCompleted);
        Assert.Equal([Read, Start, Read, App], LifecyclePaths(server));
        Assert.Single(server.Calls, call => call.Path == Start);
    }
}
