using Briosa.Cli.Engine;
using Google.Protobuf;
using Grpc.Core;
using static Briosa.Cli.Tests.SdkLifecycleCommandTests;

namespace Briosa.Cli.Tests;

public sealed class LifecycleStateContractTests
{
    public static TheoryData<string, string> GenerationlessStoppingCases
    {
        get
        {
            var cases = new TheoryData<string, string>();
            foreach (var rpc in new[] { "Start", "Connect", "Reconnect", "Recover", "Stop" })
            {
                foreach (var shape in new[]
                    { "coherent", "association", "associated-connection", "incident", "connection", "readiness", "mp-ready", "recovery" })
                {
                    cases.Add(rpc, shape);
                }
            }
            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(GenerationlessStoppingCases))]
    public async Task GenerationlessStoppingReadRequiresThePreStartupShape(string rpc, string field)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var sdk = State(SpatialAnalyzerSdkState.Stopping);
        sdk.ClearSdkGeneration();
        switch (field)
        {
            case "association": sdk.ApplicationGeneration = 2; break;
            case "associated-connection":
                sdk.ConnectionState = SpatialAnalyzerConnectionState.Connected;
                sdk.ExecutionReadinessState = SpatialAnalyzerExecutionReadinessState.ExecutionReady;
                sdk.ApplicationGeneration = 2;
                break;
            case "incident":
                sdk.LastIncident = new SpatialAnalyzerSdkIncident
                {
                    SdkGeneration = 7,
                    TerminationKind = SpatialAnalyzerSdkTerminationKind.WatchdogTerminated
                };
                break;
            case "connection": sdk.ConnectionState = SpatialAnalyzerConnectionState.Connected; break;
            case "readiness": sdk.ExecutionReadinessState = SpatialAnalyzerExecutionReadinessState.ExecutionReady; break;
            case "mp-ready": sdk.ReadyForMp = true; break;
            case "recovery": sdk.RecoveryState = SpatialAnalyzerSdkRecoveryState.RecoveryAvailable; break;
        }

        server.Reply = call => call.Path switch
        {
            App => ApplicationRead(),
            Read => SdkRead(sdk),
            _ => FakeReply.Status(StatusCode.Unavailable)
        };
        var action = Enum.Parse<SdkLifecycleAction>(rpc);
        var method = LifecycleTransport.ChangingMethod(action);
        var run = await CliRun.RunAsync(Arguments(SdkLifecycleActions.Command(action)["lifecycle ".Length..], server,
            action == SdkLifecycleAction.Start ? null : 7));
        if (field == "coherent")
        {
            Assert.True(RequestSent(run));
            Assert.Single(server.Calls, call => call.Path == method);
        }
        else
        {
            Assert.DoesNotContain(server.Calls, call => call.Path == method);
            Assert.False(RequestSent(run));
            Assert.Equal(3, run.ExitCode);
            Assert.Equal("lifecycle-state-not-understood", run.DiagnosticCode);
        }
    }

    [Theory]
    [InlineData("recover-spatial-analyzer-sdk", "watchdog", null)]
    [InlineData("stop-spatial-analyzer-sdk", "watchdog", null)]
    [InlineData("recover-spatial-analyzer-sdk", "watchdog", "")]
    [InlineData("stop-spatial-analyzer-sdk", "watchdog", "")]
    [InlineData("recover-spatial-analyzer-sdk", "recovery", null)]
    [InlineData("stop-spatial-analyzer-sdk", "recovery", null)]
    [InlineData("recover-spatial-analyzer-sdk", "competing", null)]
    [InlineData("stop-spatial-analyzer-sdk", "competing", null)]
    [InlineData("recover-spatial-analyzer-sdk", "readiness", null)]
    [InlineData("stop-spatial-analyzer-sdk", "readiness", null)]
    public async Task KnownFaultHoldWinsOverMissingIncidentDiagnostic(string command, string signal, string? diagnostic)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var sdk = State(SpatialAnalyzerSdkState.Faulted);
        sdk.LastIncident = new SpatialAnalyzerSdkIncident
        {
            SdkGeneration = 7,
            TerminationKind = signal == "watchdog" ? SpatialAnalyzerSdkTerminationKind.WatchdogTerminated
                : SpatialAnalyzerSdkTerminationKind.ControlChannelLost
        };
        if (diagnostic is not null) sdk.LastIncident.DiagnosticCode = diagnostic;
        switch (signal)
        {
            case "recovery": sdk.RecoveryState = SpatialAnalyzerSdkRecoveryState.OperatorActionRequired; break;
            case "competing": sdk.ExecutionReadinessState = SpatialAnalyzerExecutionReadinessState.CompetingClientSuspected; break;
            case "readiness": sdk.ExecutionReadinessState = SpatialAnalyzerExecutionReadinessState.OperatorRecoveryRequired; break;
        }
        server.Reply = call => call.Path == Read ? SdkRead(sdk) : FakeReply.Status(StatusCode.Unavailable);

        var run = await CliRun.RunAsync(Arguments(command, server, 7));
        Assert.Equal(3, run.ExitCode);
        Assert.Equal("lifecycle-operator-action-required", run.DiagnosticCode);
        Assert.Contains("Ask the operator to inspect SpatialAnalyzer and the SDK, then read lifecycle status.",
            run.Envelope["guidance"]!.AsArray().Select(item => item!.GetValue<string>()));
        Assert.False(RequestSent(run));
        Assert.Equal([Read], LifecyclePaths(server));
    }

    [Theory]
    [InlineData("connect-to-spatial-analyzer", SpatialAnalyzerApplicationState.Running, SpatialAnalyzerOwnership.ServerLaunched)]
    [InlineData("reconnect-to-spatial-analyzer", SpatialAnalyzerApplicationState.Running, SpatialAnalyzerOwnership.ServerLaunched)]
    [InlineData("connect-to-spatial-analyzer", SpatialAnalyzerApplicationState.Exited, SpatialAnalyzerOwnership.None)]
    [InlineData("reconnect-to-spatial-analyzer", SpatialAnalyzerApplicationState.Unspecified, SpatialAnalyzerOwnership.Unspecified)]
    public async Task ExplicitUnconfirmedTargetHoldsRegardlessOfOtherApplicationFields(
        string command, SpatialAnalyzerApplicationState state, SpatialAnalyzerOwnership ownership)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var application = new SpatialAnalyzerLifecycleState
        {
            StateRevision = 2,
            ApplicationState = state,
            Ownership = ownership,
            DiagnosticCode = "external-spatial-analyzer-unconfirmed"
        };
        if (state != SpatialAnalyzerApplicationState.Unspecified) application.ApplicationGeneration = 1;
        server.Reply = call => call.Path switch
        {
            App => FakeReply.Ok(new GetSpatialAnalyzerStateResponse { State = application }),
            Read => SdkRead(State()),
            _ => FakeReply.Status(StatusCode.Unavailable)
        };

        var run = await CliRun.RunAsync(Arguments(command, server, 7));
        Assert.Equal(3, run.ExitCode);
        Assert.Equal("lifecycle-application-not-identified", run.DiagnosticCode);
        Assert.False(RequestSent(run));
        Assert.Equal([App, Read], LifecyclePaths(server));
    }

    [Theory]
    [InlineData("recover-spatial-analyzer-sdk", null)]
    [InlineData("recover-spatial-analyzer-sdk", "")]
    [InlineData("stop-spatial-analyzer-sdk", null)]
    [InlineData("stop-spatial-analyzer-sdk", "")]
    public async Task CurrentFaultIncidentNeedsItsOwnDiagnostic(string command, string? diagnostic)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var sdk = State(SpatialAnalyzerSdkState.Faulted);
        sdk.DiagnosticCode = "worker-execution-consumer-failed";
        sdk.LastIncident = new SpatialAnalyzerSdkIncident
        {
            SdkGeneration = 7,
            TerminationKind = SpatialAnalyzerSdkTerminationKind.ControlChannelLost,
            ExecutionDisposition = ExecutionDisposition.StartedOutcomeUnknown
        };
        if (diagnostic is not null) sdk.LastIncident.DiagnosticCode = diagnostic;
        server.Reply = call => call.Path == Read ? SdkRead(sdk) : FakeReply.Status(StatusCode.Unavailable);

        var run = await CliRun.RunAsync(Arguments(command, server, 7));
        Assert.Equal(3, run.ExitCode);
        Assert.Equal("lifecycle-state-not-understood", run.DiagnosticCode);
        Assert.False(RequestSent(run));
        Assert.Equal([Read], LifecyclePaths(server));
    }

    [Theory]
    [InlineData("Recover", false)]
    [InlineData("Recover", true)]
    [InlineData("Stop", false)]
    [InlineData("Stop", true)]
    public async Task MissingOrHistoricalIncidentDoesNotBlockClearingFault(string rpc, bool historical)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var action = Enum.Parse<SdkLifecycleAction>(rpc);
        var method = LifecycleTransport.ChangingMethod(action);
        var sdk = State(SpatialAnalyzerSdkState.Faulted);
        if (historical)
        {
            sdk.LastIncident = new SpatialAnalyzerSdkIncident
            {
                SdkGeneration = 6,
                TerminationKind = SpatialAnalyzerSdkTerminationKind.WatchdogTerminated
            };
        }
        var after = action == SdkLifecycleAction.Stop
            ? State(SpatialAnalyzerSdkState.Stopped, revision: 18) : State(revision: 18, generation: 8);
        server.Reply = call => call.Path == Read ? SdkRead(sdk) : Ok(action, after);

        var run = await CliRun.RunAsync(Arguments(SdkLifecycleActions.Command(action)["lifecycle ".Length..], server, 7));
        Assert.Equal(0, run.ExitCode);
        Assert.True(RequestSent(run));
        Assert.Equal([Read, method, Read], LifecyclePaths(server));
    }

    [Theory]
    [InlineData("connect-to-spatial-analyzer", null)]
    [InlineData("connect-to-spatial-analyzer", "")]
    [InlineData("reconnect-to-spatial-analyzer", null)]
    [InlineData("reconnect-to-spatial-analyzer", "")]
    public async Task AttachmentNeedsTheApplicationDiagnostic(string command, string? diagnostic)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var application = new SpatialAnalyzerLifecycleState
        {
            StateRevision = 2,
            ApplicationState = SpatialAnalyzerApplicationState.Running,
            Ownership = SpatialAnalyzerOwnership.External,
            ApplicationGeneration = 1
        };
        if (diagnostic is not null) application.DiagnosticCode = diagnostic;
        server.Reply = call => call.Path switch
        {
            App => FakeReply.Ok(new GetSpatialAnalyzerStateResponse { State = application }),
            Read => SdkRead(State()),
            _ => FakeReply.Status(StatusCode.Unavailable)
        };

        var run = await CliRun.RunAsync(Arguments(command, server, 7));
        Assert.Equal(3, run.ExitCode);
        Assert.Equal("lifecycle-state-not-understood", run.DiagnosticCode);
        Assert.False(RequestSent(run));
        Assert.Equal([App], LifecyclePaths(server));
    }

    [Theory]
    [InlineData("recover-spatial-analyzer-sdk", "missing-generation")]
    [InlineData("stop-spatial-analyzer-sdk", "missing-generation")]
    [InlineData("recover-spatial-analyzer-sdk", "zero-generation")]
    [InlineData("stop-spatial-analyzer-sdk", "missing-readiness")]
    [InlineData("stop-spatial-analyzer-sdk", "missing-connection")]
    [InlineData("recover-spatial-analyzer-sdk", "missing-recovery")]
    [InlineData("stop-spatial-analyzer-sdk", "missing-termination")]
    [InlineData("recover-spatial-analyzer-sdk", "zero-incident-generation")]
    public async Task IncompleteFaultedSnapshotSendsNoChange(string command, string missing)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var state = State(SpatialAnalyzerSdkState.Faulted);
        state.LastIncident = new SpatialAnalyzerSdkIncident
        {
            SdkGeneration = 7,
            TerminationKind = SpatialAnalyzerSdkTerminationKind.WatchdogTerminated
        };
        switch (missing)
        {
            case "missing-generation": state.ClearSdkGeneration(); break;
            case "zero-generation": state.SdkGeneration = 0; break;
            case "missing-readiness": state.ExecutionReadinessState = SpatialAnalyzerExecutionReadinessState.Unspecified; break;
            case "missing-connection": state.ConnectionState = SpatialAnalyzerConnectionState.Unspecified; break;
            case "missing-recovery": state.RecoveryState = SpatialAnalyzerSdkRecoveryState.Unspecified; break;
            case "missing-termination": state.LastIncident.TerminationKind = SpatialAnalyzerSdkTerminationKind.Unspecified; break;
            case "zero-incident-generation": state.LastIncident.SdkGeneration = 0; break;
        }

        server.Reply = call => call.Path == Read ? SdkRead(state) : FakeReply.Status(StatusCode.Unavailable);
        var run = await CliRun.RunAsync(Arguments(command, server, 7));
        Assert.Equal(3, run.ExitCode);
        Assert.Equal("lifecycle-state-not-understood", run.DiagnosticCode);
        Assert.False(RequestSent(run));
        Assert.Equal([Read], LifecyclePaths(server));
    }

    [Theory]
    [InlineData("connect-to-spatial-analyzer", "generation")]
    [InlineData("reconnect-to-spatial-analyzer", "ownership")]
    public async Task IncompleteApplicationSnapshotSendsNoChange(string command, string missing)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var state = new SpatialAnalyzerLifecycleState
        {
            StateRevision = 2,
            ApplicationState = SpatialAnalyzerApplicationState.Running,
            Ownership = missing == "ownership" ? SpatialAnalyzerOwnership.Unspecified : SpatialAnalyzerOwnership.External
        };
        if (missing != "generation")
        {
            state.ApplicationGeneration = 1;
        }

        server.Reply = call => call.Path == App
            ? FakeReply.Ok(new GetSpatialAnalyzerStateResponse { State = state })
            : call.Path == Read ? SdkRead(State()) : FakeReply.Status(StatusCode.Unavailable);
        var run = await CliRun.RunAsync(Arguments(command, server, 7));
        Assert.Equal(3, run.ExitCode);
        Assert.Equal("lifecycle-state-not-understood", run.DiagnosticCode);
        Assert.False(RequestSent(run));
        Assert.Equal([App], LifecyclePaths(server));
    }

    [Theory]
    [InlineData("Start", "ready-flag")]
    [InlineData("Start", "connection")]
    [InlineData("Start", "readiness")]
    [InlineData("Start", "recovery")]
    [InlineData("Start", "association")]
    [InlineData("Connect", "state")]
    [InlineData("Connect", "connection")]
    [InlineData("Connect", "readiness")]
    [InlineData("Connect", "recovery")]
    [InlineData("Connect", "generation")]
    [InlineData("Reconnect", "state")]
    [InlineData("Reconnect", "connection")]
    [InlineData("Reconnect", "readiness")]
    [InlineData("Reconnect", "recovery")]
    [InlineData("Reconnect", "generation")]
    [InlineData("Recover", "ready-flag")]
    [InlineData("Recover", "connection")]
    [InlineData("Recover", "readiness")]
    [InlineData("Recover", "recovery")]
    [InlineData("Recover", "association")]
    [InlineData("Stop", "ready-flag")]
    [InlineData("Stop", "connection")]
    [InlineData("Stop", "readiness")]
    [InlineData("Stop", "recovery")]
    [InlineData("Stop", "generation")]
    [InlineData("Stop", "association")]
    public async Task AContradictoryOkCannotEstablishTheGoal(string rpc, string field)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var action = Enum.Parse<SdkLifecycleAction>(rpc);
        var before = State(action == SdkLifecycleAction.Start ? SpatialAnalyzerSdkState.Stopped : SpatialAnalyzerSdkState.Running);
        var after = State(action switch
        {
            SdkLifecycleAction.Stop => SpatialAnalyzerSdkState.Stopped,
            SdkLifecycleAction.Connect or SdkLifecycleAction.Reconnect => SpatialAnalyzerSdkState.Ready,
            _ => SpatialAnalyzerSdkState.Running
        }, revision: 18, generation: SdkLifecycleActions.IsAttach(action) ? 7 : 8);
        switch (field)
        {
            case "ready-flag": after.ReadyForMp = true; break;
            case "state": after.SdkState = SpatialAnalyzerSdkState.Faulted; break;
            case "connection":
                after.ConnectionState = SdkLifecycleActions.IsAttach(action) ? SpatialAnalyzerConnectionState.Disconnected :
                    action == SdkLifecycleAction.Stop ? SpatialAnalyzerConnectionState.Connected : SpatialAnalyzerConnectionState.Connecting;
                break;
            case "readiness":
                after.ExecutionReadinessState = SdkLifecycleActions.IsAttach(action)
                    ? SpatialAnalyzerExecutionReadinessState.Unverified : SpatialAnalyzerExecutionReadinessState.ExecutionReady;
                break;
            case "recovery": after.RecoveryState = SpatialAnalyzerSdkRecoveryState.RecoveryAvailable; break;
            case "generation": after.SdkGeneration = 6; break;
            case "association": after.ApplicationGeneration = 1; break;
        }

        var method = LifecycleTransport.ChangingMethod(action);
        server.Reply = call => call.Path switch
        {
            App => ApplicationRead(),
            Read => SdkRead(before),
            _ when call.Path == method => Ok(action, after),
            _ => throw new InvalidOperationException("Unexpected method.")
        };
        var run = await CliRun.RunAsync(Arguments(SdkLifecycleActions.Command(action)["lifecycle ".Length..],
            server, action == SdkLifecycleAction.Start ? null : 7));
        Assert.Equal(16, run.ExitCode);
        Assert.Equal("lifecycle-evidence-conflict", run.DiagnosticCode);
        Assert.True(RequestSent(run));
        Assert.Equal("unknown", run.Data["request"]!["effect"]!.GetValue<string>());
        Assert.Single(server.Calls, call => call.Path == method);
    }

    [Theory]
    [InlineData(6, false)]
    [InlineData(7, false)]
    [InlineData(8, false)]
    [InlineData(6, true)]
    [InlineData(7, true)]
    [InlineData(8, true)]
    public async Task RecoverRequiresANewerGeneration(int generation, bool typedError)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var after = State(revision: 18, generation: generation);
        var error = new SpatialAnalyzerSdkLifecycleError
        {
            Rpc = "RecoverSpatialAnalyzerSdk", DiagnosticCode = "sdk-generation-stale",
            Kind = SpatialAnalyzerSdkLifecycleFailureKind.StateConflict,
            RecoveryGuidance = LifecycleRecoveryGuidance.RefreshState, State = after
        };
        server.Reply = call => call.Path == Read ? SdkRead(State(revision: 18)) :
            typedError ? FakeReply.WithTrailers(StatusCode.Aborted,
                (SdkLifecycleResult.ErrorTrailer, Convert.ToBase64String(error.ToByteArray()))) :
                FakeReply.Ok(new RecoverSpatialAnalyzerSdkResponse { State = after });

        var run = await CliRun.RunAsync(Arguments("recover-spatial-analyzer-sdk", server, 7));
        Assert.Equal(typedError ? 13 : generation > 7 ? 0 : 16, run.ExitCode);
        Assert.Equal(generation > 7 ? "reached" : typedError ? "not_reached" : "unknown",
            run.Data["request"]!["effect"]!.GetValue<string>());
    }

    private static FakeReply Ok(SdkLifecycleAction action, SpatialAnalyzerSdkLifecycleState state) => action switch
    {
        SdkLifecycleAction.Start => FakeReply.Ok(new StartSpatialAnalyzerSdkResponse { State = state }),
        SdkLifecycleAction.Connect => FakeReply.Ok(new ConnectToSpatialAnalyzerResponse { State = state }),
        SdkLifecycleAction.Reconnect => FakeReply.Ok(new ReconnectToSpatialAnalyzerResponse { State = state }),
        SdkLifecycleAction.Recover => FakeReply.Ok(new RecoverSpatialAnalyzerSdkResponse { State = state }),
        SdkLifecycleAction.Stop => FakeReply.Ok(new StopSpatialAnalyzerSdkResponse { State = state }),
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };
}
