using Briosa.Cli.Engine;
using Grpc.Core;
using static Briosa.Cli.Tests.SdkLifecycleCommandTests;

namespace Briosa.Cli.Tests;

public sealed class ApplicationLifecycleCommandTests
{
    internal const string Launch = "/briosa.SpatialAnalyzerLifecycle/LaunchSpatialAnalyzer";
    internal const string Close = "/briosa.SpatialAnalyzerLifecycle/CloseOwnedSpatialAnalyzer";
    internal const string Grant = "application-lifecycle";
    internal const string LaunchCommand = "launch-spatial-analyzer";
    internal const string CloseCommand = "close-owned-spatial-analyzer";

    [Theory]
    [InlineData(LaunchCommand)]
    [InlineData(CloseCommand)]
    public async Task MissingApplicationGrantSendsNothing(string command)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var run = await CliRun.RunAsync(["lifecycle", command, "--endpoint", server.Endpoint, "--allow", "sdk-lifecycle"]);

        Assert.Equal(3, run.ExitCode);
        Assert.Equal("lifecycle-not-allowed", run.DiagnosticCode);
        Assert.False(RequestSent(run));
        Assert.Empty(run.Data["grpc_requests"]!.AsArray());
        Assert.Empty(server.Calls);
    }

    [Theory]
    [InlineData(LaunchCommand, "--job-file-path", "private-value")]
    [InlineData(LaunchCommand, "--quick-start-instrument-name", "private-value")]
    [InlineData(LaunchCommand, "--allow", Grant)]
    [InlineData(LaunchCommand, "--allow", "private-value")]
    [InlineData(CloseCommand, "--expected-sdk-generation", "7")]
    [InlineData(CloseCommand, "--expected-application-generation", "0")]
    public async Task InvalidOptionsSendNothing(string command, string option, string value)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var run = await CliRun.RunAsync(Arguments(command, server, option, value));
        Assert.Equal(2, run.ExitCode);
        Assert.False(RequestSent(run));
        Assert.Empty(server.Calls);
        Assert.DoesNotContain("private-value", run.StandardOutput + run.StandardError, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, 0, 40_000)]
    [InlineData(true, 22_000, 32_000)]
    [InlineData(true, 22_000, 2_000, 2)]
    public async Task LaunchSubmitsOnlyMinimizedAndUsesItsOwnDeadline(bool minimized, uint bound, long deadline, int seconds = 0)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.ServerInfo.LifecycleBounds = new LifecycleBounds
        {
            LaunchSpatialAnalyzerMilliseconds = bound,
            CloseOwnedSpatialAnalyzerMilliseconds = 65_000
        };
        server.Reply = call => call.Path switch
        {
            Launch => FakeReply.Ok(new LaunchSpatialAnalyzerResponse { State = Running() }),
            Read => SdkRead(State(SpatialAnalyzerSdkState.Stopped)),
            _ => throw new InvalidOperationException("Unexpected method.")
        };
        var options = new List<string>();
        if (minimized)
        {
            options.Add("--start-minimized");
        }

        if (seconds != 0)
        {
            options.AddRange(["--deadline-seconds", seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        }

        var run = await CliRun.RunAsync(Arguments(LaunchCommand, server, [.. options]));
        Assert.Equal(0, run.ExitCode);
        Assert.Equal(deadline, run.Data["request"]!["deadline_milliseconds"]!.GetValue<long>());
        Assert.Equal("after_request", run.Data["server_info_read"]!.GetValue<string>());
        Assert.Equal("reached", Fact(run, "effect"));
        var call = Assert.Single(server.Calls, candidate => candidate.Path == Launch);
        AssertLaunchPayload(call, minimized);
        Assert.Equal(["/briosa.DiscoveryService/GetServerInfo", "/briosa.DiscoveryService/ListCapabilities",
            Launch, "/briosa.DiscoveryService/GetServerInfo", Read], server.Calls.Select(candidate => candidate.Path));
        Assert.Equal(1, server.Connections);
    }

    [Fact]
    public async Task CloseSendsTheRequestedGenerationWithoutALifecyclePreread()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.ServerInfo.LifecycleBounds = new LifecycleBounds { CloseOwnedSpatialAnalyzerMilliseconds = 25_000 };
        server.Reply = call => call.Path == Close
            ? FakeReply.Ok(new CloseOwnedSpatialAnalyzerResponse { State = NotRunning() })
            : SdkRead(State(SpatialAnalyzerSdkState.Stopped));

        var run = await CliRun.RunAsync(Arguments(CloseCommand, server, "--expected-application-generation", "19"));
        Assert.Equal(0, run.ExitCode);
        Assert.Equal("reached", Fact(run, "effect"));
        Assert.Equal(35_000, run.Data["request"]!["deadline_milliseconds"]!.GetValue<long>());
        var call = Assert.Single(server.Calls, candidate => candidate.Path == Close);
        Assert.Equal(19, CloseOwnedSpatialAnalyzerRequest.Parser.ParseFrom(call.Payload).ExpectedApplicationGeneration);
        Assert.Equal([Close, Read], LifecyclePaths(server));
    }

    [Theory]
    [InlineData("absent")]
    [InlineData("external")]
    [InlineData("no-generation")]
    [InlineData("no-diagnostic")]
    [InlineData("wrong-diagnostic")]
    [InlineData("ownership")]
    [InlineData("generation")]
    public async Task ContradictoryOkEvidenceIsUnknown(string scenario)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var launch = scenario is "absent" or "external" or "no-generation" or "no-diagnostic" or "wrong-diagnostic";
        var state = launch ? Running() : NotRunning();
        switch (scenario)
        {
            case "external": state.Ownership = SpatialAnalyzerOwnership.External; break;
            case "no-generation": state.ClearApplicationGeneration(); break;
            case "no-diagnostic": state.ClearDiagnosticCode(); break;
            case "wrong-diagnostic": state.DiagnosticCode = "external-spatial-analyzer-running"; break;
            case "ownership": state.Ownership = SpatialAnalyzerOwnership.ServerLaunched; break;
            case "generation":
                state.ApplicationState = SpatialAnalyzerApplicationState.Exited;
                state.ApplicationGeneration = 1;
                state.DiagnosticCode = "owned-spatial-analyzer-exited";
                break;
        }

        server.Reply = call => call.Path switch
        {
            Launch => FakeReply.Ok(new LaunchSpatialAnalyzerResponse { State = scenario == "absent" ? null : state }),
            Close => FakeReply.Ok(new CloseOwnedSpatialAnalyzerResponse { State = state }),
            _ => SdkRead(State(SpatialAnalyzerSdkState.Stopped))
        };
        var run = await CliRun.RunAsync(launch ? Arguments(LaunchCommand, server) :
            Arguments(CloseCommand, server, "--expected-application-generation", "2"));
        Assert.Equal(16, run.ExitCode);
        Assert.Equal("lifecycle-evidence-conflict", run.DiagnosticCode);
        Assert.True(RequestSent(run));
        Assert.Single(server.Calls, call => call.Path == (launch ? Launch : Close));
    }

    [Theory]
    [InlineData("bare")]
    [InlineData("malformed")]
    [InlineData("dropped")]
    [InlineData("fault")]
    public async Task CloseFaultDoesNotReportTheRequestAsUnsent(string scenario)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => scenario switch
        {
            "bare" => FakeReply.Status(StatusCode.Cancelled),
            "malformed" => FakeReply.WithTrailers(StatusCode.Aborted, (ApplicationLifecycleResult.ErrorTrailer, "/w==")),
            "dropped" => FakeReply.Drop(),
            _ => FakeReply.Ok(new CloseOwnedSpatialAnalyzerResponse { State = NotRunning() })
        };
        var environment = scenario == "fault"
            ? BridgeEnvironment.Default with { AfterSend = () => throw new InvalidOperationException("private-value") }
            : null;
        var run = await CliRun.RunAsync(Arguments(CloseCommand, server, "--expected-application-generation", "1"), environment);

        Assert.Equal(16, run.ExitCode);
        Assert.True(RequestSent(run));
        Assert.Equal("unknown", Fact(run, "acceptance"));
        Assert.Equal("unknown", Fact(run, "completion"));
        Assert.Equal("unknown", Fact(run, "effect"));
        Assert.Null(run.Envelope["execution"]);
        Assert.Single(server.Calls, call => call.Path == Close);
        Assert.DoesNotContain("private-value", run.StandardOutput + run.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancellationBeforeHandOffSendsNoCloseRequest()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        Assert.True(LoopbackEndpoint.TryParse(server.Endpoint, out var endpoint));
        var engine = new BridgeEngine(endpoint!, BridgeEnvironment.Default);
        using var cancellation = new CancellationTokenSource();
        var request = new ApplicationLifecycleRequest(ApplicationLifecycleAction.Close, 7, [Grant],
            GenerationShown: async (_, _) =>
            {
                await cancellation.CancelAsync();
                return true;
            });

        var result = await engine.ChangeApplicationLifecycleAsync(request, cancellation.Token);
        Assert.Equal(BridgeOutcome.RejectedLocally, result.Outcome);
        Assert.Equal("client-cancelled-before-send", result.Failure!["diagnostic_code"]!.GetValue<string>());
        Assert.False(result.Data!["request"]!["request_sent"]!.GetValue<bool>());
        Assert.Empty(LifecyclePaths(server));
    }

    [Fact]
    public async Task DeadlineAfterDispatchAllowsNoRetry()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.Hang();
        var run = await CliRun.RunAsync(Arguments(CloseCommand, server, "--expected-application-generation", "7",
            "--deadline-seconds", "2"));

        Assert.Equal(16, run.ExitCode);
        Assert.True(RequestSent(run));
        Assert.Equal("DEADLINE_EXCEEDED", run.Envelope["transport"]!["status"]!.GetValue<string>());
        Assert.Equal("transport-deadline-exceeded", run.DiagnosticCode);
        Assert.Single(server.Calls, call => call.Path == Close);
        Assert.Contains(run.Envelope["guidance"]!.AsArray(),
            element => element!.GetValue<string>().Contains("state read alone", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FailedRefreshPreservesApplicationSuccess()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = call => call.Path == Launch
            ? FakeReply.Ok(new LaunchSpatialAnalyzerResponse { State = Running() })
            : FakeReply.Status(StatusCode.Unavailable);

        var run = await CliRun.RunAsync(Arguments(LaunchCommand, server));
        Assert.Equal(0, run.ExitCode);
        Assert.True(RequestSent(run));
        Assert.Equal("reached", Fact(run, "effect"));
        Assert.Equal("before_request", run.Data["server_info_read"]!.GetValue<string>());
        Assert.Contains(run.Envelope["warnings"]!.AsArray(),
            warning => warning!["code"]!.GetValue<string>() == "lifecycle-refresh-failed");
        Assert.Single(server.Calls, call => call.Path == Launch);
    }

    internal static string[] Arguments(string command, FakeBriosaServer server, params string[] options) =>
        ["lifecycle", command, "--endpoint", server.Endpoint, "--allow", Grant, .. options];

    private static string Fact(CliRun run, string name) => run.Data["request"]![name]!.GetValue<string>();

    internal static SpatialAnalyzerLifecycleState Running(int generation = 7) => new()
    {
        StateRevision = 3,
        ApplicationState = SpatialAnalyzerApplicationState.Running,
        Ownership = SpatialAnalyzerOwnership.ServerLaunched,
        ApplicationGeneration = generation,
        DiagnosticCode = "spatial-analyzer-running"
    };

    internal static SpatialAnalyzerLifecycleState NotRunning() => new()
    {
        StateRevision = 4,
        ApplicationState = SpatialAnalyzerApplicationState.NotRunning,
        Ownership = SpatialAnalyzerOwnership.None,
        DiagnosticCode = "spatial-analyzer-not-running"
    };

    internal static void AssertLaunchPayload(ReceivedCall call, bool minimized)
    {
        var request = LaunchSpatialAnalyzerRequest.Parser.ParseFrom(call.Payload);
        Assert.Equal(minimized, request.StartMinimized);
        Assert.Equal(LaunchSpatialAnalyzerRequest.InitialContentOneofCase.None, request.InitialContentCase);
        Assert.Empty(request.JobFilePath);
        Assert.Empty(request.QuickStartInstrumentName);
    }
}
