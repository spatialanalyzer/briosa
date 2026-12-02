using Briosa.Cli.Engine;
using Briosa.Cli.Mcp;
using Google.Protobuf;
using Grpc.Core;
using static Briosa.Cli.Tests.ApplicationLifecycleCommandTests;
using static Briosa.Cli.Tests.SdkLifecycleCommandTests;

namespace Briosa.Cli.Tests.Mcp;

public sealed class McpApplicationLifecycleTests
{
    private const string LaunchTool = "briosa_launch_spatial_analyzer";
    private const string CloseTool = "briosa_close_owned_spatial_analyzer";
    private const string StatusTool = "briosa_lifecycle_status";
    private const string Expected = """{"expected_application_generation":7}""";

    [Theory]
    [InlineData(false, false, 6)]
    [InlineData(true, false, 11)]
    [InlineData(false, true, 8)]
    [InlineData(true, true, 13)]
    public async Task ToolVisibilityFollowsTheTwoIndependentGrants(bool sdk, bool application, int count)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var allowed = new List<string>();
        if (sdk)
        {
            allowed.Add("sdk-lifecycle");
        }

        if (application)
        {
            allowed.Add(Grant);
        }

        await using var run = McpRun.Start(server.Endpoint, allowed: [.. allowed]);
        await run.InitializeAsync();
        var listing = await run.RequestAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        var tools = listing["result"]!["tools"]!.AsArray();
        var names = tools.Select(tool => tool!["name"]!.GetValue<string>()).ToArray();
        Assert.Equal(count, names.Length);
        Assert.Equal(new[] { "briosa_status", "briosa_list_categories", "briosa_search_operations",
            "briosa_describe_operation", "briosa_query", StatusTool }, names[..6]);
        Assert.Equal(sdk, names.Contains("briosa_stop_spatial_analyzer_sdk", StringComparer.Ordinal));
        Assert.Equal(application, names.Contains(LaunchTool, StringComparer.Ordinal));
        Assert.Equal(application, names.Contains(CloseTool, StringComparer.Ordinal));
        if (application)
        {
            foreach (var tool in tools.TakeLast(2))
            {
                var hints = tool!["annotations"]!;
                Assert.False(hints["readOnlyHint"]!.GetValue<bool>());
                Assert.False(hints["idempotentHint"]!.GetValue<bool>());
                Assert.False(hints["openWorldHint"]!.GetValue<bool>());
                Assert.Equal(tool["name"]!.GetValue<string>() == CloseTool, hints["destructiveHint"]!.GetValue<bool>());
                Assert.Single(tool["inputSchema"]!["properties"]!.AsObject());
            }
        }
        else
        {
            var launch = await run.CallAsync(3, LaunchTool, "null");
            var close = await run.CallAsync(4, CloseTool, "null");
            Assert.Equal("Unknown tool.", launch["error"]!["message"]!.GetValue<string>());
            Assert.Equal("Unknown tool.", close["error"]!["message"]!.GetValue<string>());
        }

        Assert.Empty(server.Calls);
    }

    [Theory]
    [InlineData("{}", false)]
    [InlineData("""{"start_minimized":true}""", true)]
    public async Task LaunchAsFirstCallAttachesAndShowsTheApplicationGeneration(string arguments, bool minimized)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = call => call.Path switch
        {
            Read => SdkRead(State(SpatialAnalyzerSdkState.Stopped)),
            Launch => FakeReply.Ok(new LaunchSpatialAnalyzerResponse { State = Running() }),
            Close => FakeReply.Ok(new CloseOwnedSpatialAnalyzerResponse { State = NotRunning() }),
            _ => throw new InvalidOperationException("Unexpected method.")
        };
        await using var run = McpRun.Start(server.Endpoint, allowed: [Grant]);
        await run.InitializeAsync();

        var started = await run.ToolAsync(2, LaunchTool, arguments);
        Assert.Equal("succeeded", started.Outcome);
        Assert.Equal("attached", started.SessionState);
        var stopped = await run.ToolAsync(3, CloseTool, Expected);
        Assert.Equal("succeeded", stopped.Outcome);
        Assert.False(stopped.IsError);
        Assert.Equal(started.AttachmentId, stopped.AttachmentId);
        AssertLaunchPayload(Assert.Single(server.Calls, call => call.Path == Launch), minimized);
        Assert.Equal(7, CloseOwnedSpatialAnalyzerRequest.Parser.ParseFrom(
            Assert.Single(server.Calls, call => call.Path == Close).Payload).ExpectedApplicationGeneration);
        Assert.Equal([Launch, Read, Close, Read], LifecyclePaths(server));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BothApplicationGenerationsAreRememberedAndSeparateFromTheSdk(bool showCurrent)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var sdk = State(generation: 19);
        sdk.ConnectionState = SpatialAnalyzerConnectionState.Connected;
        sdk.ApplicationGeneration = 7;
        server.Reply = call => call.Path switch
        {
            Read => SdkRead(sdk),
            App => FakeReply.Ok(new GetSpatialAnalyzerStateResponse { State = Running(8) }),
            Start => FakeReply.Ok(new StartSpatialAnalyzerSdkResponse { State = sdk }),
            Stop => FakeReply.Ok(new StopSpatialAnalyzerSdkResponse { State = sdk = State(SpatialAnalyzerSdkState.Stopped) }),
            Close => FakeReply.Ok(new CloseOwnedSpatialAnalyzerResponse { State = NotRunning() }),
            _ => throw new InvalidOperationException("Unexpected method.")
        };
        await using var run = McpRun.StartCommand(["mcp", "--endpoint", server.Endpoint, "--allow", Grant,
            "--allow", "sdk-lifecycle"]);
        await run.InitializeAsync();

        var shown = await run.ToolAsync(2, showCurrent ? StatusTool : "briosa_start_spatial_analyzer_sdk", "{}");
        Assert.Equal("succeeded", shown.Outcome);
        Assert.Equal(7, shown.Data["sdk_state"]!["application_generation"]!.GetValue<int>());
        Assert.Equal(showCurrent ? 8 : (int?)null,
            shown.Data["spatial_analyzer_state"]?["application_generation"]?.GetValue<int>());
        var stopped = await run.ToolAsync(3, "briosa_stop_spatial_analyzer_sdk", """{"expected_sdk_generation":19}""");
        Assert.Equal("succeeded", stopped.Outcome);
        var sdkOnly = await run.ToolAsync(4, CloseTool, """{"expected_application_generation":19}""");
        Assert.Equal("lifecycle-generation-not-read", sdkOnly.DiagnosticCode);
        Assert.Equal("succeeded", (await run.ToolAsync(5, CloseTool, Expected)).Outcome);
        var other = await run.ToolAsync(6, CloseTool, """{"expected_application_generation":8}""");
        Assert.Equal(showCurrent ? "succeeded" : "rejected_locally", other.Outcome);
        Assert.Equal(showCurrent ? 2 : 1, server.Calls.Count(call => call.Path == Close));
        Assert.Equal(showCurrent ? 1 : 0, server.Calls.Count(call => call.Path == App));
    }

    [Fact]
    public async Task OnlyEarlierUnderstoodApplicationEvidenceAuthorizesClose()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var application = Running();
        application.ClearDiagnosticCode();
        server.Reply = call => call.Path switch
        {
            Read => SdkRead(State()),
            App => FakeReply.Ok(new GetSpatialAnalyzerStateResponse { State = application }),
            Close => FakeReply.Ok(new CloseOwnedSpatialAnalyzerResponse { State = NotRunning() }),
            _ => throw new InvalidOperationException("Unexpected method.")
        };
        await using var run = McpRun.Start(server.Endpoint, allowed: [Grant]);
        await run.InitializeAsync();

        var missing = await run.ToolAsync(2, CloseTool, "{}");
        Assert.Equal("usage_error", missing.Outcome);
        Assert.Empty(server.Calls);

        var refused = await run.ToolAsync(3, CloseTool, Expected);
        Assert.Equal("lifecycle-generation-not-read", refused.DiagnosticCode);
        Assert.Empty(LifecyclePaths(server));
        var incomplete = await run.ToolAsync(4, StatusTool, "{}");
        Assert.Equal("lifecycle-state-not-understood", incomplete.DiagnosticCode);
        Assert.Equal(7, incomplete.Data["sdk_state"]!["sdk_generation"]!.GetValue<int>());
        var stillRefused = await run.ToolAsync(5, CloseTool, Expected);
        Assert.Equal("lifecycle-generation-not-read", stillRefused.DiagnosticCode);
        Assert.Equal([Read, App], LifecyclePaths(server));

        application = Running();
        Assert.Equal("succeeded", (await run.ToolAsync(6, StatusTool, "{}")).Outcome);
        Assert.Equal("succeeded", (await run.ToolAsync(7, CloseTool, Expected)).Outcome);
        Assert.Single(server.Calls, call => call.Path == Close);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AContradictoryLaunchSnapshotCannotAuthorizeClose(bool contradictory)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var state = Running();
        state.DiagnosticCode = "external-spatial-analyzer-running";
        if (!contradictory)
        {
            state.Ownership = SpatialAnalyzerOwnership.External;
        }

        server.Reply = call => call.Path switch
        {
            Read => SdkRead(State(SpatialAnalyzerSdkState.Stopped)),
            Launch => FakeReply.Ok(new LaunchSpatialAnalyzerResponse { State = state }),
            Close => FakeReply.Ok(new CloseOwnedSpatialAnalyzerResponse { State = NotRunning() }),
            _ => throw new InvalidOperationException("Unexpected method.")
        };
        await using var run = McpRun.StartCommand(["mcp", "--endpoint", server.Endpoint, "--allow", Grant]);
        await run.InitializeAsync();
        var launch = await run.ToolAsync(2, LaunchTool, "{}");
        Assert.Equal("lifecycle-evidence-conflict", launch.DiagnosticCode);
        var close = await run.ToolAsync(3, CloseTool, Expected);
        Assert.Equal(contradictory ? "lifecycle-generation-not-read" : null, close.DiagnosticCode);
        Assert.Equal(contradictory ? 0 : 1, server.Calls.Count(call => call.Path == Close));
        Assert.Equal(contradictory, launch.Data["spatial_analyzer_state"] is null);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData("spatial-analyzer-running", false)]
    [InlineData("spatial-analyzer-running", true)]
    [InlineData("external-spatial-analyzer-running", false)]
    [InlineData("external-spatial-analyzer-running", true)]
    public async Task StatusUsesTheSameApplicationEvidenceRulesWithOrWithoutTheGrant(string? code, bool granted)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var state = Running();
        if (code is null)
        {
            state.ClearDiagnosticCode();
        }
        else
        {
            state.DiagnosticCode = code;
            if (code == "spatial-analyzer-running")
            {
                state.Ownership = SpatialAnalyzerOwnership.None;
            }
        }
        server.Reply = call => call.Path == App
            ? FakeReply.Ok(new GetSpatialAnalyzerStateResponse { State = state })
            : SdkRead(State());
        await using var run = McpRun.StartCommand(granted
            ? ["mcp", "--endpoint", server.Endpoint, "--allow", Grant]
            : ["mcp", "--endpoint", server.Endpoint]);
        await run.InitializeAsync();
        var result = await run.ToolAsync(2, StatusTool, "{}");
        Assert.Equal("lifecycle-state-not-understood", result.DiagnosticCode);
        Assert.Null(result.Data["spatial_analyzer_state"]);
        if (granted)
        {
            var close = await run.ToolAsync(3, CloseTool, Expected);
            Assert.Equal("lifecycle-generation-not-read", close.DiagnosticCode);
            Assert.DoesNotContain(server.Calls, call => call.Path == Close);
        }
    }

    [Fact]
    public async Task ContradictorySdkReadinessCannotAuthorizeClose()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var sdk = State(SpatialAnalyzerSdkState.Ready, generation: 19);
        sdk.ConnectionState = SpatialAnalyzerConnectionState.Connected;
        sdk.ApplicationGeneration = 7;
        sdk.ExecutionReadinessState = SpatialAnalyzerExecutionReadinessState.Unverified;
        sdk.ReadyForMp = false;
        server.Reply = call => call.Path switch
        {
            Read => SdkRead(sdk),
            App => FakeReply.Ok(new GetSpatialAnalyzerStateResponse { State = NotRunning() }),
            Close => FakeReply.Ok(new CloseOwnedSpatialAnalyzerResponse { State = NotRunning() }),
            _ => throw new InvalidOperationException("Unexpected method.")
        };

        await using var run = McpRun.StartCommand(["mcp", "--endpoint", server.Endpoint, "--allow", Grant]);
        await run.InitializeAsync();
        var read = await run.ToolAsync(2, StatusTool, "{}");
        var close = await run.ToolAsync(3, CloseTool, Expected);
        Assert.Equal("lifecycle-state-not-understood", read.DiagnosticCode);
        Assert.Null(read.Data["sdk_state"]);
        Assert.Equal("lifecycle-generation-not-read", close.DiagnosticCode);
        Assert.Equal([Read], LifecyclePaths(server));
    }

    [Fact]
    public async Task ConnectKeepsAnUnconfirmedHoldWithoutPublishingAContradictorySnapshot()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var app = Running();
        app.DiagnosticCode = "external-spatial-analyzer-unconfirmed";
        server.Reply = call => call.Path switch
        {
            Read => SdkRead(State()),
            App => FakeReply.Ok(new GetSpatialAnalyzerStateResponse { State = app }),
            Close => FakeReply.Ok(new CloseOwnedSpatialAnalyzerResponse { State = NotRunning() }),
            _ => throw new InvalidOperationException("Unexpected method.")
        };

        await using var run = McpRun.StartCommand(["mcp", "--endpoint", server.Endpoint, "--allow", Grant,
            "--allow", "sdk-lifecycle"]);
        await run.InitializeAsync();
        var read = await run.ToolAsync(2, StatusTool, "{}");
        var connect = await run.ToolAsync(3, "briosa_connect_to_spatial_analyzer", """{"expected_sdk_generation":1}""");
        var close = await run.ToolAsync(4, CloseTool, Expected);
        Assert.Null(read.Data["spatial_analyzer_state"]);
        Assert.Equal("lifecycle-application-not-identified", connect.DiagnosticCode);
        Assert.Null(connect.Data["spatial_analyzer_state"]);
        Assert.Equal("lifecycle-generation-not-read", close.DiagnosticCode);
        Assert.Equal([Read, App, App, Read], LifecyclePaths(server));
    }

    [Theory]
    [InlineData(false, ApplicationLifecycleResult.ErrorTrailer)]
    [InlineData(false, SdkLifecycleResult.ErrorTrailer)]
    [InlineData(false, BridgeContract.OperationErrorTrailer)]
    [InlineData(true, ApplicationLifecycleResult.ErrorTrailer)]
    [InlineData(true, SdkLifecycleResult.ErrorTrailer)]
    [InlineData(true, BridgeContract.OperationErrorTrailer)]
    public async Task LifecycleReadWithAnErrorTrailerCannotAuthorizeClose(bool sdkRead, string trailer)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var sdk = State(generation: 19);
        sdk.ConnectionState = SpatialAnalyzerConnectionState.Connected;
        if (sdkRead)
        {
            sdk.ApplicationGeneration = 7;
        }
        var sdkReply = new GetSpatialAnalyzerSdkStateResponse { State = sdk };
        var appReply = new GetSpatialAnalyzerStateResponse { State = sdkRead ? NotRunning() : Running() };
        server.Reply = call => call.Path switch
        {
            Read => sdkRead ? FakeReply.OkWithTrailers(sdkReply, (trailer, "/w==")) : FakeReply.Ok(sdkReply),
            App => FakeReply.OkWithTrailers(appReply, (trailer, "/w==")),
            Close => FakeReply.Ok(new CloseOwnedSpatialAnalyzerResponse { State = NotRunning() }),
            _ => throw new InvalidOperationException("Unexpected method.")
        };

        await using var run = McpRun.StartCommand(["mcp", "--endpoint", server.Endpoint, "--allow", Grant]);
        await run.InitializeAsync();
        var read = await run.ToolAsync(2, StatusTool, "{}");
        var close = await run.ToolAsync(3, CloseTool, Expected);
        Assert.Equal("lifecycle-state-not-understood", read.DiagnosticCode);
        Assert.Null(read.Data[sdkRead ? "sdk_state" : "spatial_analyzer_state"]);
        Assert.Equal("lifecycle-generation-not-read", close.DiagnosticCode);
        Assert.Equal(sdkRead ? [Read] : [Read, App], LifecyclePaths(server));
    }

    [Theory]
    [InlineData("external-spatial-analyzer-exited")]
    [InlineData("spatial-analyzer-exited-during-startup")]
    [InlineData(null)]
    public async Task AnUnattributedCloseKeepsItsIndependentlyObservedEffect(string? exitDiagnostic)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var exited = Running();
        exited.ApplicationState = SpatialAnalyzerApplicationState.Exited;
        exited.Ownership = SpatialAnalyzerOwnership.None;
        exited.DiagnosticCode = exitDiagnostic ?? "owned-spatial-analyzer-exited";
        var error = new SpatialAnalyzerLifecycleError
        {
            Rpc = "CloseOwnedSpatialAnalyzer",
            Kind = SpatialAnalyzerLifecycleFailureKind.StateConflict,
            RecoveryGuidance = LifecycleRecoveryGuidance.RefreshState,
            State = exited
        };
        server.Reply = call => call.Path switch
        {
            Read => SdkRead(State(SpatialAnalyzerSdkState.Stopped)),
            App => FakeReply.Ok(new GetSpatialAnalyzerStateResponse { State = Running() }),
            Close => exitDiagnostic is null ? FakeReply.WithTrailers(StatusCode.Aborted,
                (ApplicationLifecycleResult.ErrorTrailer, Convert.ToBase64String(error.ToByteArray()))) :
                FakeReply.Ok(new CloseOwnedSpatialAnalyzerResponse { State = exited }),
            _ => throw new InvalidOperationException("Unexpected method.")
        };

        var cli = await CliRun.RunAsync(ApplicationLifecycleCommandTests.Arguments(CloseCommand, server,
            "--expected-application-generation", "7"));
        Assert.Equal(16, cli.ExitCode);
        Assert.Equal("lifecycle-evidence-conflict", cli.DiagnosticCode);
        Check(cli.Data);

        await using var run = McpRun.StartCommand(["mcp", "--endpoint", server.Endpoint, "--allow", Grant]);
        await run.InitializeAsync();
        Assert.Equal("succeeded", (await run.ToolAsync(2, StatusTool, "{}")).Outcome);
        var close = await run.ToolAsync(3, CloseTool, Expected);
        Assert.Equal("lifecycle_outcome_unknown", close.Outcome);
        Assert.Equal("lifecycle-evidence-conflict", close.DiagnosticCode);
        Check(close.Data);
        Assert.Equal(2, server.Calls.Count(call => call.Path == Close));

        static void Check(System.Text.Json.Nodes.JsonObject data)
        {
            Assert.True(data["request"]!["request_sent"]!.GetValue<bool>());
            Assert.Equal("unknown", data["request"]!["acceptance"]!.GetValue<string>());
            Assert.Equal("unknown", data["request"]!["completion"]!.GetValue<string>());
            Assert.Equal("reached", data["request"]!["effect"]!.GetValue<string>());
            Assert.Equal(7, data["spatial_analyzer_state"]!["application_generation"]!.GetValue<int>());
        }
    }

    [Theory]
    [InlineData(SdkLifecycleResult.ErrorTrailer)]
    [InlineData(BridgeContract.OperationErrorTrailer)]
    public async Task ForeignErrorTrailerContradictsAnOtherwiseSuccessfulClose(string trailer)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = call => call.Path switch
        {
            Read => SdkRead(State(SpatialAnalyzerSdkState.Stopped)),
            App => FakeReply.Ok(new GetSpatialAnalyzerStateResponse { State = Running() }),
            Close => FakeReply.OkWithTrailers(new CloseOwnedSpatialAnalyzerResponse { State = NotRunning() }, (trailer, "/w==")),
            _ => throw new InvalidOperationException("Unexpected method.")
        };

        var cli = await CliRun.RunAsync(ApplicationLifecycleCommandTests.Arguments(CloseCommand, server,
            "--expected-application-generation", "7"));
        Assert.Equal(16, cli.ExitCode);
        Assert.Equal("lifecycle-evidence-conflict", cli.DiagnosticCode);
        Assert.Equal("reached", cli.Data["request"]!["effect"]!.GetValue<string>());
        Assert.NotNull(cli.Data["spatial_analyzer_state"]);

        await using var run = McpRun.StartCommand(["mcp", "--endpoint", server.Endpoint, "--allow", Grant]);
        await run.InitializeAsync();
        Assert.Equal("succeeded", (await run.ToolAsync(2, StatusTool, "{}")).Outcome);
        var close = await run.ToolAsync(3, CloseTool, Expected);
        Assert.Equal("lifecycle_outcome_unknown", close.Outcome);
        Assert.Equal("lifecycle-evidence-conflict", close.DiagnosticCode);
        Assert.Equal("reached", close.Data["request"]!["effect"]!.GetValue<string>());
        Assert.NotNull(close.Data["spatial_analyzer_state"]);
        Assert.Equal(2, server.Calls.Count(call => call.Path == Close));
    }

    [Theory]
    [InlineData("build-result", "result-report-failed")]
    [InlineData("after-send", "client-fault-after-send")]
    public async Task PostDispatchFaultsPreserveTheApplicationRequest(string fault, string diagnostic)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = call => call.Path == Launch
            ? FakeReply.Ok(new LaunchSpatialAnalyzerResponse { State = Running() })
            : SdkRead(State(SpatialAnalyzerSdkState.Stopped));
        var environment = BridgeEnvironment.Default with
        {
            AfterSend = fault == "after-send" ? () => throw new InvalidOperationException("private-value") : null
        };
        var hooks = new McpTestHooks(Fault: point =>
        {
            if (point == fault)
            {
                throw new InvalidOperationException("private-value");
            }
        });
        await using var run = McpRun.Start(server.Endpoint, environment, hooks: hooks, allowed: [Grant]);
        await run.InitializeAsync();

        var result = await run.ToolAsync(2, LaunchTool, "{}");
        Assert.Equal("lifecycle_outcome_unknown", result.Outcome);
        Assert.Equal(diagnostic, result.DiagnosticCode);
        Assert.True(result.Data["request"]!["request_sent"]!.GetValue<bool>());
        Assert.True(result.Mcp["do_not_retry"]!.GetValue<bool>());
        Assert.False(result.IsError);
        Assert.Single(server.Calls, call => call.Path == Launch);
    }

    [Fact]
    public async Task CancellingAnOpenedCloseStreamRequiresReadingAgainAfterReattachment()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var dispatched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Reply = call =>
        {
            switch (call.Path)
            {
                case Read:
                    return SdkRead(State(SpatialAnalyzerSdkState.Stopped));
                case App:
                    return FakeReply.Ok(new GetSpatialAnalyzerStateResponse { State = Running() });
                case Close:
                    dispatched.TrySetResult();
                    return FakeReply.Hang();
                default:
                    throw new InvalidOperationException("Unexpected method.");
            }
        };
        await using var run = McpRun.Start(server.Endpoint, allowed: [Grant]);
        await run.InitializeAsync();
        var read = await run.ToolAsync(2, StatusTool, "{}");
        Assert.Equal("succeeded", read.Outcome);

        await run.SendAsync("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"briosa_close_owned_spatial_analyzer","arguments":{"expected_application_generation":7}}}""");
        await dispatched.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await run.SendAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":3}}""");
        await run.UntilStandardErrorContainsAsync("session invalid: a request was abandoned", TimeSpan.FromSeconds(5));
        var invalid = await run.ToolAsync(4, StatusTool, "{}");
        Assert.Equal("session-invalid", invalid.DiagnosticCode);

        var reattached = await run.ToolAsync(5, "briosa_status",
            $$"""{"reattach_attachment_id":"{{read.AttachmentId}}"}""");
        Assert.Equal("attached", reattached.SessionState);
        Assert.NotEqual(read.AttachmentId, reattached.AttachmentId);
        var refused = await run.ToolAsync(6, CloseTool, Expected);
        Assert.Equal("lifecycle-generation-not-read", refused.DiagnosticCode);
        var current = await run.ToolAsync(7, StatusTool, "{}");
        Assert.Equal("succeeded", current.Outcome);
        Assert.Single(server.Calls, call => call.Path == Close);
    }
}
