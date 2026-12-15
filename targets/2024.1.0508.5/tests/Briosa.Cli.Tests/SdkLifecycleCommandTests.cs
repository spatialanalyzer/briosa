using System.Text.Json.Nodes;
using Briosa.Cli.Engine;
using Grpc.Core;

namespace Briosa.Cli.Tests;

public sealed class SdkLifecycleCommandTests
{
    internal const string Sdk = "/briosa.SpatialAnalyzerSdkLifecycle/";
    internal const string App = "/briosa.SpatialAnalyzerLifecycle/GetSpatialAnalyzerState";
    internal const string Read = Sdk + "GetSpatialAnalyzerSdkState";
    internal const string Start = Sdk + "StartSpatialAnalyzerSdk";
    internal const string Connect = Sdk + "ConnectToSpatialAnalyzer";
    internal const string Reconnect = Sdk + "ReconnectToSpatialAnalyzer";
    internal const string Stop = Sdk + "StopSpatialAnalyzerSdk";

    [Theory]
    [InlineData("start-spatial-analyzer-sdk")]
    [InlineData("connect-to-spatial-analyzer")]
    [InlineData("reconnect-to-spatial-analyzer")]
    [InlineData("recover-spatial-analyzer-sdk")]
    [InlineData("stop-spatial-analyzer-sdk")]
    public async Task MissingGrantSendsNothing(string command)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var run = await CliRun.RunAsync(["lifecycle", command, "--endpoint", server.Endpoint]);
        Assert.Equal(3, run.ExitCode);
        Assert.Equal("lifecycle-not-allowed", run.DiagnosticCode);
        Assert.False(RequestSent(run));
        Assert.Empty(server.Calls);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("unknown")]
    public async Task InvalidGrammarSendsNothing(string condition)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        string[] arguments = condition switch
        {
            "missing" => [],
            "duplicate" => ["--allow", "sdk-lifecycle", "--expected-sdk-generation", "7"],
            _ => ["--allow", "hostile-value", "--expected-sdk-generation", "7"]
        };
        var run = await CliRun.RunAsync(["lifecycle", "stop-spatial-analyzer-sdk", "--allow", "sdk-lifecycle",
            "--endpoint", server.Endpoint, .. arguments]);
        Assert.Equal(2, run.ExitCode);
        Assert.False(RequestSent(run));
        Assert.DoesNotContain("hostile-value", run.StandardOutput + run.StandardError, StringComparison.Ordinal);
        Assert.Empty(server.Calls);
    }

    [Fact]
    public async Task StartAndRefreshUseOneVerifiedConnectionInOrder()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var sdk = State(SpatialAnalyzerSdkState.Stopped);
        server.Reply = call => call.Path switch
        {
            Read => SdkRead(sdk),
            Start => FakeReply.Ok(new StartSpatialAnalyzerSdkResponse { State = sdk = State() }),
            _ => throw new InvalidOperationException("Unexpected method.")
        };

        var run = await CliRun.RunAsync(Arguments("start-spatial-analyzer-sdk", server));
        Assert.Equal(0, run.ExitCode);
        Assert.True(RequestSent(run));
        Assert.Equal("accepted", Fact(run, "acceptance"));
        Assert.Equal("ended", Fact(run, "completion"));
        Assert.Equal("reached", Fact(run, "effect"));
        Assert.Equal("after_request", run.Data["server_info_read"]!.GetValue<string>());
        Assert.Equal(Start, run.Envelope["transport"]!["method"]!.GetValue<string>());
        Assert.Equal(55_000, run.Data["request"]!["deadline_milliseconds"]!.GetValue<long>());
        Assert.Single(server.Calls.Select(call => call.ConnectionId).Distinct(StringComparer.Ordinal));
        Assert.Equal(["/briosa.DiscoveryService/GetServerInfo", "/briosa.DiscoveryService/ListCapabilities",
            Read, Start, "/briosa.DiscoveryService/GetServerInfo", Read], server.Calls.Select(call => call.Path));
    }

    [Theory]
    [InlineData("bare")]
    [InlineData("malformed")]
    [InlineData("wrong-state")]
    [InlineData("dropped")]
    [InlineData("fault")]
    public async Task AChangingRequestThatMayHaveRunIsNeverReportedAsUnsent(string condition)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var reply = condition switch
        {
            "bare" => FakeReply.Status(StatusCode.Unavailable),
            "malformed" => FakeReply.WithTrailers(StatusCode.FailedPrecondition,
                (SdkLifecycleResult.ErrorTrailer, "/w==")),
            "wrong-state" => FakeReply.Ok(new StartSpatialAnalyzerSdkResponse { State = State(SpatialAnalyzerSdkState.Stopped) }),
            "dropped" => FakeReply.Drop(),
            _ => FakeReply.Ok(new StartSpatialAnalyzerSdkResponse { State = State() })
        };
        server.Reply = call => call.Path == Read ? SdkRead(State(SpatialAnalyzerSdkState.Stopped)) : reply;
        var environment = condition == "fault"
            ? BridgeEnvironment.Default with { AfterSend = _ => throw new InvalidOperationException("private-value") }
            : null;

        var run = await CliRun.RunAsync(Arguments("start-spatial-analyzer-sdk", server), environment);
        Assert.Equal(16, run.ExitCode);
        Assert.True(RequestSent(run));
        Assert.Equal("unknown", Fact(run, "acceptance"));
        Assert.Equal("unknown", Fact(run, "completion"));
        Assert.Equal("unknown", Fact(run, "effect"));
        Assert.Equal(Start, run.Envelope["transport"]!["method"]!.GetValue<string>());
        Assert.Null(run.Envelope["execution"]);
        Assert.Single(server.Calls, call => call.Path == Start);
        Assert.DoesNotContain("private-value", run.StandardError, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationOnEitherSideOfTransportHandOffPreservesTheSendFact(bool changing)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var heldMethod = changing ? Start : Read;
        server.Reply = call =>
        {
            if (call.Path == heldMethod)
            {
                entered.TrySetResult();
                return FakeReply.Hang();
            }

            return SdkRead(State(SpatialAnalyzerSdkState.Stopped));
        };
        var pending = CliRun.RunAsync(Arguments("start-spatial-analyzer-sdk", server),
            cancellationToken: cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cancellation.CancelAsync();

        var run = await pending;
        Assert.Equal(changing ? 16 : 3, run.ExitCode);
        Assert.Equal(changing ? "transport-cancelled" : "client-cancelled-before-send", run.DiagnosticCode);
        Assert.Equal(changing, RequestSent(run));
        Assert.Equal(changing ? "unknown" : "not_accepted", Fact(run, "acceptance"));
        Assert.Equal(heldMethod, run.Envelope["transport"]!["method"]!.GetValue<string>());
        Assert.Equal("CANCELLED", run.Envelope["transport"]!["status"]!.GetValue<string>());
        Assert.Equal(changing ? [Read, Start] : new[] { Read }, LifecyclePaths(server));
    }

    [Theory]
    [InlineData("entry")]
    [InlineData("generation-wait")]
    [InlineData("before-dispatch")]
    public async Task LocalCancellationUsesTheEstablishedPreSendDiagnostic(string point)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        Assert.True(LoopbackEndpoint.TryParse(server.Endpoint, out var endpoint));
        var engine = new BridgeEngine(endpoint!, BridgeEnvironment.Default);
        server.Reply = call => call.Path == Read ? SdkRead(State()) : FakeReply.Status(StatusCode.Unavailable);
        using var cancellation = new CancellationTokenSource();
        if (point == "entry")
        {
            await cancellation.CancelAsync();
        }

        var request = new LifecycleRequest(SdkLifecycleAction.Stop, 7, ["sdk-lifecycle"],
            GenerationShown: async (_, _) =>
            {
                await cancellation.CancelAsync();
                return point == "before-dispatch";
            });
        var result = await engine.ChangeLifecycleAsync(request, cancellation.Token);
        Assert.Equal(BridgeOutcome.RejectedLocally, result.Outcome);
        Assert.Equal("client-cancelled-before-send", result.Failure!["diagnostic_code"]!.GetValue<string>());
        Assert.False(result.Data!["request"]!["request_sent"]!.GetValue<bool>());
        Assert.Equal(point == "entry" ? [] : new[] { Read }, LifecyclePaths(server));
    }

    [Fact]
    public async Task ChangingDeadlineUsesOneRequestAndBareStatusLeavesItsOutcomeUnknown()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = call => call.Path == Read ? SdkRead(State(SpatialAnalyzerSdkState.Stopped)) : FakeReply.Hang();
        var run = await CliRun.RunAsync([.. Arguments("start-spatial-analyzer-sdk", server), "--deadline-seconds", "1"]);
        Assert.Equal(16, run.ExitCode);
        Assert.True(RequestSent(run));
        Assert.Equal("unknown", Fact(run, "acceptance"));
        Assert.Equal("DEADLINE_EXCEEDED", run.Envelope["transport"]!["status"]!.GetValue<string>());
        Assert.Equal("transport-deadline-exceeded", run.DiagnosticCode);
        Assert.Equal(1_000, run.Data["request"]!["deadline_milliseconds"]!.GetValue<long>());
        Assert.Equal([Read, Start], LifecyclePaths(server));
    }

    [Theory]
    [InlineData("Start", 55_000, 11_000)]
    [InlineData("Connect", 100_000, 53_000)]
    [InlineData("Reconnect", 100_000, 53_000)]
    [InlineData("Recover", 65_000, 19_000)]
    [InlineData("Stop", 55_000, 45_000)]
    public void DeadlineUsesThePublishedBoundsAndTheLargerApplicationWait(string name, long fallback, long published)
    {
        var action = Enum.Parse<SdkLifecycleAction>(name);
        var command = new LifecycleRequest(action, 7, []);
        Assert.Equal(fallback, LifecycleTransport.DeadlineMilliseconds(command, null));
        Assert.Equal(fallback, LifecycleTransport.DeadlineMilliseconds(command, new LifecycleBounds()));
        var bounds = new LifecycleBounds
        {
            StartSdkMilliseconds = 1_000,
            ConnectSpatialAnalyzerMilliseconds = 3_000,
            RecoverSdkMilliseconds = 9_000,
            StopSdkMilliseconds = 5_000,
            LaunchSpatialAnalyzerMilliseconds = 25_000,
            CloseOwnedSpatialAnalyzerMilliseconds = 40_000
        };
        Assert.Equal(published, LifecycleTransport.DeadlineMilliseconds(command, bounds));
        Assert.Equal(2_000, LifecycleTransport.DeadlineMilliseconds(command with { Deadline = TimeSpan.FromSeconds(2) }, bounds));
    }

    // Servers 0.10.0 and 0.10.1 could be read but not changed. Every release before
    // Server 0.14.0 is now refused for both, before either lifecycle read is sent.
    [Theory]
    [InlineData("0.10.0", 0U)]
    [InlineData("0.10.1", 1U)]
    [InlineData("0.13.1", 3U)]
    public async Task EarlierServersCanNeitherReadNorChangeLifecycle(string version, uint revision)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.ServerInfo = ServerCompatibilityTests.Release(version, 3, revision);
        server.Reply = call => call.Path == Read ? SdkRead(State()) : ApplicationRead();
        var status = await CliRun.RunAsync(["lifecycle", "status", "--endpoint", server.Endpoint]);
        Assert.Equal(5, status.ExitCode);
        Assert.Equal(Wire.UnsupportedMajorCode, status.DiagnosticCode);
        var run = await CliRun.RunAsync(Arguments("stop-spatial-analyzer-sdk", server, 7));
        Assert.Equal(5, run.ExitCode);
        Assert.False(RequestSent(run));
        Assert.Equal(Wire.UnsupportedMajorCode, run.DiagnosticCode);
        Assert.Empty(LifecyclePaths(server));
    }

    [Theory]
    [InlineData("connect-to-spatial-analyzer", true)]
    [InlineData("connect-to-spatial-analyzer", false)]
    [InlineData("reconnect-to-spatial-analyzer", true)]
    [InlineData("reconnect-to-spatial-analyzer", false)]
    public async Task TargetNotIdentifiedRefusesAfterReads(string command, bool ambiguous)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = call => call.Path == App
            ? ApplicationRead(ambiguous ? SpatialAnalyzerApplicationState.Ambiguous : SpatialAnalyzerApplicationState.Running,
                ambiguous ? null : "external-spatial-analyzer-unconfirmed")
            : SdkRead(State());
        var run = await CliRun.RunAsync(Arguments(command, server, 7));
        Assert.Equal(3, run.ExitCode);
        Assert.Equal("lifecycle-application-not-identified", run.DiagnosticCode);
        Assert.False(RequestSent(run));
        Assert.Equal([App, Read], LifecyclePaths(server));
    }

    [Theory]
    [InlineData("connect-to-spatial-analyzer", Connect)]
    [InlineData("reconnect-to-spatial-analyzer", Reconnect)]
    public async Task AttachmentIsSubmittedOnceAndWarnsIfTheApplicationWasNotAssociated(string command, string method)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var sdk = State();
        server.Reply = call =>
        {
            if (call.Path == App)
            {
                return ApplicationRead();
            }
            if (call.Path == Read)
            {
                return SdkRead(sdk);
            }

            Assert.Equal(method, call.Path);
            sdk = State(SpatialAnalyzerSdkState.Ready, revision: 18);
            if (method == Reconnect)
            {
                Assert.Equal(7, ReconnectToSpatialAnalyzerRequest.Parser.ParseFrom(call.Payload).ExpectedSdkGeneration);
                return FakeReply.Ok(new ReconnectToSpatialAnalyzerResponse { State = sdk });
            }

            Assert.Equal(7, ConnectToSpatialAnalyzerRequest.Parser.ParseFrom(call.Payload).ExpectedSdkGeneration);
            return FakeReply.Ok(new ConnectToSpatialAnalyzerResponse { State = sdk });
        };

        var run = await CliRun.RunAsync(Arguments(command, server, 7));
        Assert.Equal(0, run.ExitCode);
        Assert.True(RequestSent(run));
        Assert.Contains("application-not-associated", CallOutcomeTests.Warnings(run));
        Assert.Single(server.Calls, call => call.Path == method);
        Assert.Equal([App, Read, method, Read], LifecyclePaths(server));
    }

    internal static string[] Arguments(string action, FakeBriosaServer server, int? generation = null) =>
        ["lifecycle", action, "--endpoint", server.Endpoint, "--allow", "sdk-lifecycle",
            .. (generation is { } expected ? new[] { "--expected-sdk-generation",
                expected.ToString(System.Globalization.CultureInfo.InvariantCulture) } : [])];

    internal static string[] LifecyclePaths(FakeBriosaServer server) =>
        server.Calls.Select(call => call.Path).Where(path => path.StartsWith("/briosa.SpatialAnalyzer", StringComparison.Ordinal))
            .ToArray();

    internal static SpatialAnalyzerSdkLifecycleState State(SpatialAnalyzerSdkState state = SpatialAnalyzerSdkState.Running,
        ulong revision = 17, int generation = 7)
    {
        var result = new SpatialAnalyzerSdkLifecycleState
        {
            StateRevision = revision,
            SdkState = state,
            ConnectionState = state == SpatialAnalyzerSdkState.Ready ? SpatialAnalyzerConnectionState.Connected
                : SpatialAnalyzerConnectionState.Disconnected,
            ExecutionReadinessState = state == SpatialAnalyzerSdkState.Ready
                ? SpatialAnalyzerExecutionReadinessState.ExecutionReady : SpatialAnalyzerExecutionReadinessState.Unverified,
            RecoveryState = state == SpatialAnalyzerSdkState.Faulted ? SpatialAnalyzerSdkRecoveryState.RecoveryAvailable
                : SpatialAnalyzerSdkRecoveryState.NotRequired,
            ReadyForMp = state == SpatialAnalyzerSdkState.Ready
        };
        if (state != SpatialAnalyzerSdkState.Stopped)
        {
            result.SdkGeneration = generation;
        }
        return result;
    }

    internal static FakeReply SdkRead(SpatialAnalyzerSdkLifecycleState state) =>
        FakeReply.Ok(new GetSpatialAnalyzerSdkStateResponse { State = state });

    internal static FakeReply ApplicationRead(SpatialAnalyzerApplicationState state = SpatialAnalyzerApplicationState.Running,
        string? diagnostic = null)
    {
        var application = new SpatialAnalyzerLifecycleState
        {
            StateRevision = 2,
            ApplicationState = state,
            Ownership = state == SpatialAnalyzerApplicationState.Running ? SpatialAnalyzerOwnership.External : SpatialAnalyzerOwnership.None,
            DiagnosticCode = diagnostic ?? (state == SpatialAnalyzerApplicationState.Ambiguous
                ? "spatial-analyzer-selection-ambiguous" : "external-spatial-analyzer-running")
        };
        if (state == SpatialAnalyzerApplicationState.Running)
        {
            application.ApplicationGeneration = 1;
        }

        return FakeReply.Ok(new GetSpatialAnalyzerStateResponse { State = application });
    }

    internal static bool RequestSent(CliRun run) => run.Data["request"]!["request_sent"]!.GetValue<bool>();

    private static string Fact(CliRun run, string name) => run.Data["request"]![name]!.GetValue<string>();
}
