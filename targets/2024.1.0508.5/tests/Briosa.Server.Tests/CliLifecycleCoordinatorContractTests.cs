using Briosa.Cli.CommandLine;
using Briosa.Cli.Engine;
using Briosa.Server.Operations;
using Briosa.Server.Services;
using Briosa.Server.Workers;
using Briosa.Worker.Control;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.Extensions.Logging;
using Action = Briosa.Cli.Engine.SdkLifecycleAction;

namespace Briosa.Server.Tests;

[Collection("Worker process lifecycle")]
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task",
    Justification = "xUnit tests intentionally retain their test synchronization behavior.")]
public sealed class CliLifecycleCoordinatorContractTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(5);
    private const string Refused = "lifecycle_refused";
    private const string Failed = "lifecycle_failed";
    private const string Unknown = "lifecycle_outcome_unknown";

    [Theory]
    [InlineData("start", "active", "sdk-already-active")]
    [InlineData("connect", "stopped", "sdk-not-running")]
    [InlineData("reconnect", "stopped", "sdk-not-running")]
    [InlineData("stop", "stopped", "sdk-not-running")]
    [InlineData("recover", "active", "sdk-recovery-not-required")]
    [InlineData("connect", "faulted", "sdk-recovery-required")]
    [InlineData("reconnect", "faulted", "sdk-recovery-required")]
    [InlineData("connect", "stale", "sdk-generation-stale")]
    [InlineData("reconnect", "stale", "sdk-generation-stale")]
    [InlineData("recover", "stale", "sdk-generation-stale")]
    [InlineData("stop", "stale", "sdk-generation-stale")]
    [InlineData("connect", "connected", "sdk-already-connected")]
    [InlineData("reconnect", "connected-exact", "sdk-already-connected")]
    [InlineData("reconnect", "ready", "sdk-reconnect-not-required")]
    [InlineData("connect", "sdk-mismatch", "activated-sdk-version-mismatch")]
    [InlineData("reconnect", "sdk-mismatch", "activated-sdk-version-mismatch")]
    [InlineData("reconnect", "connected", "runtime-identity-not-ready")]
    public async Task FreshStateRefusalsNeedTheSameRevision(string rpc, string scenario, string code)
    {
        var action = Parse(rpc);
        var supervisor = new LifecycleController(Before(scenario));
        await using var coordinator = Coordinator(supervisor);
        await using var host = await GrpcTestHost.StartSdkLifecycleAsync(coordinator);
        var generation = scenario == "stale" ? 2 : 1;
        var (status, error) = await ReceiveFailureAsync(host, action, generation);
        Assert.Equal(code, error.DiagnosticCode);
        Assert.Equal(0, supervisor.Calls);
        Assert.Multiple(
            await ReplayResultAsync(action, generation, status, error, error.State.StateRevision, Refused, 13,
                "not_accepted", completion: null, effect: Effect(action, scenario)),
            await ReplayResultAsync(action, generation, status, error, error.State.StateRevision - 1, Unknown, 16,
                "unknown", "unknown", Effect(action, scenario)),
            await ReplayUnexpectedDiagnosticAsync(action, generation, status, error, Effect(action, scenario)));
    }

    [Theory]
    [InlineData("connect", "sdk-generation-required", 0, true)]
    [InlineData("reconnect", "sdk-generation-required", 0, true)]
    [InlineData("recover", "sdk-generation-required", 0, true)]
    [InlineData("stop", "sdk-generation-required", 0, true)]
    [InlineData("connect", "spatial-analyzer-application-not-found", 1, false)]
    [InlineData("reconnect", "spatial-analyzer-application-not-found", 1, false)]
    public async Task FirstCheckOnlyRefusalsDoNotRequireAnUnchangedRevision(
        string rpc, string diagnostic, int generation, bool running)
    {
        var action = Parse(rpc);
        var supervisor = new LifecycleController(Before(action == Action.Recover ? "faulted" : "active"));
        await using var coordinator = Coordinator(supervisor, running);
        await using var host = await GrpcTestHost.StartSdkLifecycleAsync(coordinator);
        var (status, error) = await ReceiveFailureAsync(host, action, generation);
        Assert.Equal(diagnostic, error.DiagnosticCode);
        Assert.Equal(0, supervisor.Calls);
        Assert.Multiple(
            await ReplayResultAsync(action, generation, status, error, error.State.StateRevision - 1, Refused, 13,
                "not_accepted", completion: null, effect: "not_reached"),
            await ReplayUnexpectedDiagnosticAsync(action, generation, status, error, "not_reached"));
    }

    [Fact]
    public async Task PendingTransitionRefusalNeedsTheSameRevision()
    {
        var hold = new TaskCompletionSource<WorkerLifecycleResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var supervisor = new LifecycleController(Before("stopped")) { Transition = () => hold.Task };
        await using var coordinator = Coordinator(supervisor);
        var pending = coordinator.StartAsync(CancellationToken.None);
        try
        {
            await using var host = await GrpcTestHost.StartSdkLifecycleAsync(coordinator);
            var (status, error) = await ReceiveFailureAsync(host, Action.Start, 0);
            Assert.Equal("sdk-lifecycle-transition-in-progress", error.DiagnosticCode);
            Assert.Equal(1, supervisor.Calls);
            Assert.Multiple(
                await ReplayResultAsync(Action.Start, 0, status, error, error.State.StateRevision, Refused, 13,
                    "not_accepted", completion: null, effect: "not_reached"),
                await ReplayResultAsync(Action.Start, 0, status, error, error.State.StateRevision - 1, Unknown, 16,
                    "unknown", "unknown", "not_reached"),
                await ReplayUnexpectedDiagnosticAsync(Action.Start, 0, status, error, "not_reached"));
        }
        finally
        {
            hold.TrySetResult(new WorkerLifecycleSucceeded(Before("active")));
            await pending.WaitAsync(Bound);
        }
    }

    [Theory]
    [InlineData("start", "stopped", nameof(WorkerLifecycleFailure.StartupFailed), "faulted", "SDK_START_FAILED", false)]
    [InlineData("start", "stopped", nameof(WorkerLifecycleFailure.StartupTimeout), "faulted", "TIMEOUT", false)]
    [InlineData("connect", "active", nameof(WorkerLifecycleFailure.ConnectionFailed), "active", "SDK_CONNECTION_FAILED", false)]
    [InlineData("connect", "active", nameof(WorkerLifecycleFailure.ConnectionFailed), "faulted", "SDK_CONNECTION_FAILED", false)]
    [InlineData("connect", "active", nameof(WorkerLifecycleFailure.ReadinessFailed), "operator", "OPERATOR_ACTION_REQUIRED", false)]
    [InlineData("connect", "active", nameof(WorkerLifecycleFailure.ReadinessTimeout), "operator", "TIMEOUT", false)]
    [InlineData("connect", "active", nameof(WorkerLifecycleFailure.ConnectionTimeout), "active", "TIMEOUT", false)]
    [InlineData("connect", "active", nameof(WorkerLifecycleFailure.ConnectionTimeout), "faulted", "TIMEOUT", false)]
    [InlineData("connect", "active", nameof(WorkerLifecycleFailure.IdentityRejected), "connected", "IDENTITY_MISMATCH", false)]
    [InlineData("reconnect", "active", nameof(WorkerLifecycleFailure.IdentityRejected), "connected", "IDENTITY_MISMATCH", false)]
    [InlineData("recover", "faulted", nameof(WorkerLifecycleFailure.StartupFailed), "faulted", "SDK_RECOVERY_FAILED", false)]
    [InlineData("recover", "faulted", nameof(WorkerLifecycleFailure.StartupTimeout), "faulted", "TIMEOUT", false)]
    [InlineData("stop", "active", nameof(WorkerLifecycleFailure.StopFailed), "stopped", "SDK_STOP_FAILED", true)]
    [InlineData("stop", "active", nameof(WorkerLifecycleFailure.StopTimeout), "stopped", "TIMEOUT", true)]
    public async Task AcceptedFailuresAreBuiltByTheCoordinator(string rpc, string pre, string failureName,
        string post, string kind, bool reached)
    {
        var action = Parse(rpc);
        var failure = Enum.Parse<WorkerLifecycleFailure>(failureName);
        var supervisor = new LifecycleController(Before(pre))
        {
            Transition = () => Task.FromResult<WorkerLifecycleResult>(new WorkerLifecycleFailed(Before(post) with
            {
                StateRevision = 38,
                DiagnosticCode = "unlisted-worker-code",
                LifecycleFailure = failure
            }))
        };
        await using var coordinator = Coordinator(supervisor);
        await using var host = await GrpcTestHost.StartSdkLifecycleAsync(coordinator);
        var (status, error) = await ReceiveFailureAsync(host, action, action == Action.Start ? 0 : 1);
        Assert.Equal(1, supervisor.Calls);
        Assert.EndsWith("_" + kind, ProtocolJson.EnumNode(error.Kind).GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(failure == WorkerLifecycleFailure.IdentityRejected ? "runtime-identity-not-ready" :
            "unlisted-worker-code", error.DiagnosticCode);
        Assert.Multiple(await ReplayResultAsync(action, 1, status, error, 37, Failed, 14, "accepted", "ended",
            reached ? "reached" : "not_reached"));
    }

    [Theory]
    [InlineData(false, "sdk-lifecycle-state-changed")]
    [InlineData(true, "worker-supervisor-stopping")]
    public async Task AFailureBeforeAcceptanceDoesNotBecomeARefusalWithoutEvidence(bool disposed, string diagnostic)
    {
        var supervisor = new LifecycleController(Before("stopped"))
        {
            Transition = () => throw (disposed ? new ObjectDisposedException("test controller") :
                new InvalidOperationException("test fault before acceptance"))
        };
        await using var coordinator = Coordinator(supervisor);
        await using var host = await GrpcTestHost.StartSdkLifecycleAsync(coordinator);
        var (status, error) = await ReceiveFailureAsync(host, Action.Start, 0);
        Assert.Equal(diagnostic, error.DiagnosticCode);
        Assert.Multiple(await ReplayResultAsync(Action.Start, 0, status, error, error.State.StateRevision, Unknown, 16,
            "unknown", "unknown", "not_reached"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task TheServiceClassifiesLocalCallerInterruptionSeparatelyFromRemoteBareStatus(
        bool accepted, bool deadlinePassed)
    {
        // In-process only. A remote caller whose token or deadline won would receive
        // a bare status. The CLI transport tests exercise that separate path.
        var held = new TaskCompletionSource<WorkerLifecycleResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var supervisor = new LifecycleController(Before("stopped"))
        {
            MarkAccepted = accepted,
            Transition = () => held.Task
        };
        await using var coordinator = Coordinator(supervisor);
        using var caller = new CancellationTokenSource();
        var service = new SpatialAnalyzerSdkLifecycleService(coordinator);
        var context = new InMemoryServerCallContext("/briosa.SpatialAnalyzerSdkLifecycle/StartSpatialAnalyzerSdk",
            deadlinePassed ? DateTime.UtcNow.AddMinutes(-1) : null, caller.Token);
        if (!accepted)
        {
            await caller.CancelAsync();
        }

        var starting = service.StartSpatialAnalyzerSdk(new StartSpatialAnalyzerSdkRequest(), context);
        if (accepted)
        {
            await caller.CancelAsync();
        }

        try
        {
            var rpc = await Assert.ThrowsAsync<RpcException>(() => starting.WaitAsync(Bound));
            var (error, malformed) = SdkLifecycleResult.ReadError(rpc.Trailers, Action.Start);
            Assert.False(malformed);
            Assert.NotNull(error);
            Assert.Equal(deadlinePassed ? StatusCode.DeadlineExceeded : StatusCode.Cancelled, rpc.StatusCode);
            Assert.Equal(accepted ? "sdk-lifecycle-caller-stopped-waiting" : "sdk-lifecycle-request-withdrawn",
                error.DiagnosticCode);
            Assert.Equal(accepted ? 1 : 0, supervisor.Calls);
            Assert.Multiple(await ReplayResultAsync(Action.Start, 0, rpc.StatusCode, error, 36,
                accepted ? "lifecycle_continuing" : Unknown, accepted ? 15 : 16,
                accepted ? "accepted" : "unknown", accepted ? "continuing" : "unknown", "not_reached"));
        }
        finally
        {
            held.TrySetResult(new WorkerLifecycleSucceeded(Before("active")));
        }
    }

    [Fact]
    public async Task InvalidRecoveryModeNeverCallsTheSupervisor()
    {
        var supervisor = new LifecycleController(Before("faulted"));
        await using var coordinator = Coordinator(supervisor);
        await using var host = await GrpcTestHost.StartSdkLifecycleAsync(coordinator);
        var client = new SpatialAnalyzerSdkLifecycle.SpatialAnalyzerSdkLifecycleClient(host.Channel);
        var rpc = await Assert.ThrowsAsync<RpcException>(() => Observe(client.RecoverSpatialAnalyzerSdkAsync(
            new RecoverSpatialAnalyzerSdkRequest { ExpectedSdkGeneration = 1 })));
        var (error, malformed) = SdkLifecycleResult.ReadError(rpc.Trailers, Action.Recover);
        Assert.False(malformed);
        Assert.NotNull(error);
        Assert.Equal("sdk-recovery-mode-invalid", error.DiagnosticCode);
        Assert.Equal(0, supervisor.Calls);
        Assert.Multiple(
            await ReplayResultAsync(Action.Recover, 1, rpc.StatusCode, error, error.State.StateRevision, Refused, 13,
                "not_accepted", completion: null, effect: "not_reached"),
            await ReplayUnexpectedDiagnosticAsync(Action.Recover, 1, rpc.StatusCode, error, "not_reached"));
    }

    [Theory]
    [InlineData("start", false)]
    [InlineData("start", true)]
    [InlineData("connect", false)]
    [InlineData("connect", true)]
    public async Task AcceptedTransitionCanReturnWithdrawalRegardlessOfPublication(string rpc, bool deadlinePassed)
    {
        using var caller = new CancellationTokenSource();
        var action = Parse(rpc);
        var clock = new WithdrawalFaultClock();
        await using var worker = new ScriptedWorkerProcess(connectedAtReady: false);
        await using var supervisor = new WorkerProcessSupervisor(new ScriptedWorkerProcessFactory(_ => worker),
            Policy(), new WorkerExecutionPolicy(TimeSpan.FromSeconds(3), 4), clock);
        await using var coordinator = Coordinator(supervisor);
        if (action == Action.Connect)
        {
            await coordinator.StartAsync(CancellationToken.None);
        }

        var before = coordinator.Current;
        clock.Arm(caller, atTimer: action == Action.Start);
        var service = new SpatialAnalyzerSdkLifecycleService(coordinator);
        var context = new InMemoryServerCallContext(LifecycleTransport.ChangingMethod(action),
            deadlinePassed ? DateTime.UtcNow.AddMinutes(-1) : null, caller.Token);
        var exception = await Assert.ThrowsAsync<RpcException>(() => action == Action.Start
            ? (Task)service.StartSpatialAnalyzerSdk(new StartSpatialAnalyzerSdkRequest(), context).WaitAsync(Bound)
            : service.ConnectToSpatialAnalyzer(new ConnectToSpatialAnalyzerRequest
                { ExpectedSdkGeneration = before.SdkGeneration }, context).WaitAsync(Bound));
        var (error, malformed) = SdkLifecycleResult.ReadError(exception.Trailers, action);
        Assert.False(malformed);
        Assert.NotNull(error);
        Assert.Equal(deadlinePassed ? StatusCode.DeadlineExceeded : StatusCode.Cancelled, exception.StatusCode);
        Assert.Equal("sdk-lifecycle-request-withdrawn", error.DiagnosticCode);
        Assert.Equal(1, error.State.SdkGeneration);
        Assert.Equal(action == Action.Start ? SpatialAnalyzerSdkState.Starting : SpatialAnalyzerSdkState.Running,
            error.State.SdkState);
        Assert.Equal(action == Action.Start ? before.StateRevision + 1 : before.StateRevision, error.State.StateRevision);
        Assert.Multiple(await ReplayResultAsync(action, before.SdkGeneration, exception.StatusCode, error,
            before.StateRevision, Unknown, 16, "unknown", "unknown", "not_reached"));
    }

    [Theory]
    [InlineData("start")]
    [InlineData("connect")]
    [InlineData("reconnect")]
    [InlineData("recover")]
    [InlineData("stop")]
    public async Task TypedWithdrawalNeverEstablishesNonAcceptance(string rpc)
    {
        var action = Parse(rpc);
        var checks = new List<System.Action>();
        foreach (var (status, kind) in new[]
        {
            (StatusCode.Cancelled, SpatialAnalyzerSdkLifecycleFailureKind.CallerCancelled),
            (StatusCode.DeadlineExceeded, SpatialAnalyzerSdkLifecycleFailureKind.CallerDeadlineExceeded)
        })
        {
            var error = new SpatialAnalyzerSdkLifecycleError
            {
                Rpc = SdkLifecycleActions.Rpc(action), DiagnosticCode = "sdk-lifecycle-request-withdrawn",
                Kind = kind, RecoveryGuidance = LifecycleRecoveryGuidance.None,
                State = SpatialAnalyzerSdkLifecycleStateProjection.ToPublicState(Before("faulted"))
            };
            foreach (var revision in new[] { 36UL, 37UL, 38UL })
            {
                checks.Add(await ReplayResultAsync(action, 1, status, error, revision, Unknown, 16,
                    "unknown", "unknown", "not_reached"));
            }
        }
        Assert.Multiple([.. checks]);
    }

    [Fact]
    public async Task AcceptedStartThenSupervisorFaultReturnsTheOrdinaryRefusalShape()
    {
        var clock = new FaultAtFirstTimer();
        var workers = new ScriptedWorkerProcessFactory(_ => throw new InvalidOperationException("No launch expected."));
        await using var supervisor = new WorkerProcessSupervisor(workers, Policy(),
            new WorkerExecutionPolicy(TimeSpan.FromSeconds(3), 4), clock);
        await using var coordinator = Coordinator(supervisor);
        var before = coordinator.Current;
        await using var host = await GrpcTestHost.StartSdkLifecycleAsync(coordinator);
        var (status, error) = await ReceiveFailureAsync(host, Action.Start, 0);
        Assert.True(clock.FaultInjected);
        Assert.Equal(StatusCode.FailedPrecondition, status);
        Assert.Equal("sdk-already-active", error.DiagnosticCode);
        Assert.Equal(SpatialAnalyzerSdkState.Starting, error.State.SdkState);
        Assert.True(error.State.StateRevision > before.StateRevision);
        Assert.Equal(1, error.State.SdkGeneration);
        Assert.Multiple(
            await ReplayResultAsync(Action.Start, 0, status, error, before.StateRevision, Unknown, 16,
                "unknown", "unknown", "not_reached"),
            await ReplayResultAsync(Action.Start, 0, status, error, error.State.StateRevision, Refused, 13,
                "not_accepted", completion: null, effect: "not_reached"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealRecoveryMayEndRunningOrReady(bool ready)
    {
        await using var replacement = new ScriptedWorkerProcess(connectedAtReady: ready);
        var workers = new ScriptedWorkerProcessFactory(generation => generation == 1
            ? throw new IOException("Scripted start failure.") : replacement);
        await using var supervisor = new WorkerProcessSupervisor(workers, Policy(),
            new WorkerExecutionPolicy(TimeSpan.FromSeconds(3), 4),
            identityPolicy: ExactTargetIdentityPolicy.CreateForTesting(SpatialAnalyzerApi.TargetVersion,
                SpatialAnalyzerApi.TargetVersion, SpatialAnalyzerApi.TargetVersion));
        await using var coordinator = Coordinator(supervisor);
        var failure = await Assert.ThrowsAsync<SdkLifecycleException>(() => coordinator.StartAsync(CancellationToken.None));
        var generation = failure.Detail.State.SdkGeneration;

        var recovered = await coordinator.RecoverAsync(generation,
            SpatialAnalyzerSdkRecoveryMode.ReplaceWithoutReplay, CancellationToken.None);
        Assert.Equal(ready ? SpatialAnalyzerSdkState.Ready : SpatialAnalyzerSdkState.Running, recovered.SdkState);
        Assert.True(SdkLifecycleResult.Reached(new LifecycleRequest(Action.Recover, generation, []), recovered));
        Assert.NotEqual(generation, recovered.SdkGeneration);
    }

    [Theory]
    [InlineData("disconnected", SpatialAnalyzerSdkState.Running, SpatialAnalyzerConnectionState.Disconnected, SpatialAnalyzerExecutionReadinessState.Unverified)]
    [InlineData("identity-held", SpatialAnalyzerSdkState.Running, SpatialAnalyzerConnectionState.Connected, SpatialAnalyzerExecutionReadinessState.Unverified)]
    [InlineData("admission-closed", SpatialAnalyzerSdkState.Running, SpatialAnalyzerConnectionState.Connected, SpatialAnalyzerExecutionReadinessState.ExecutionReady)]
    [InlineData("ready", SpatialAnalyzerSdkState.Ready, SpatialAnalyzerConnectionState.Connected, SpatialAnalyzerExecutionReadinessState.ExecutionReady)]
    [InlineData("connect-refused", SpatialAnalyzerSdkState.Running, SpatialAnalyzerConnectionState.Faulted, SpatialAnalyzerExecutionReadinessState.Unverified)]
    public async Task StartRefusalAndAllGoalsUsePublishedWorkerState(string scenario, SpatialAnalyzerSdkState sdkState,
        SpatialAnalyzerConnectionState connectionState, SpatialAnalyzerExecutionReadinessState readinessState)
    {
        var holdAdmission = scenario == "admission-closed";
        using var logger = new HoldAfterPublication("worker-execution-ready");
        await using var first = new ScriptedWorkerProcess(connectedAtReady: false);
        await using var worker = new ScriptedWorkerProcess(connectedAtReady: scenario is not ("disconnected" or "connect-refused"))
        {
            TransformReply = reply => scenario == "connect-refused" && reply.Kind == WorkerControlMessageKind.ConnectionResult
                ? WorkerControlMessage.ConnectionResult(reply.CorrelationId, reply.Connection! with
                {
                    State = WorkerConnectionState.Faulted,
                    StatusCode = -1,
                    DiagnosticCode = "connect-ex-unavailable"
                })
                : reply
        };
        await using var supervisor = new WorkerProcessSupervisor(
            new ScriptedWorkerProcessFactory(generation => generation == 1 ? first : worker),
            Policy(), new WorkerExecutionPolicy(TimeSpan.FromSeconds(3), 4),
            logger: holdAdmission ? logger : null,
            identityPolicy: ExactTargetIdentityPolicy.CreateForTesting(SpatialAnalyzerApi.TargetVersion,
                SpatialAnalyzerApi.TargetVersion, scenario == "identity-held" ? null : SpatialAnalyzerApi.TargetVersion));
        await using var coordinator = Coordinator(supervisor);
        var firstStart = await coordinator.StartAsync(CancellationToken.None);
        var stopped = await coordinator.StopAsync(firstStart.SdkGeneration, CancellationToken.None);
        AssertGoals(stopped, running: false, ready: false, stopped: true);
        await using var host = await GrpcTestHost.StartSdkLifecycleAsync(coordinator);
        var starting = Task.Run(() => coordinator.StartAsync(CancellationToken.None));
        try
        {
            if (holdAdmission)
            {
                await logger.Published.WaitAsync(Bound);
            }
            else
            {
                await starting.WaitAsync(Bound);
            }

            if (scenario == "connect-refused")
            {
                var (_, connectError) = await ReceiveFailureAsync(host, Action.Connect, 2);
                Assert.Equal("connect-ex-unavailable", connectError.DiagnosticCode);
            }

            var before = coordinator.Current;
            var (status, error) = await ReceiveFailureAsync(host, Action.Start, 0);
            Assert.Equal(holdAdmission ? "sdk-lifecycle-transition-in-progress" : "sdk-already-active",
                error.DiagnosticCode);
            Assert.Equal(before, error.State);
            Assert.Equal(2, error.State.SdkGeneration);
            Assert.Equal(sdkState, error.State.SdkState);
            Assert.Equal(connectionState, error.State.ConnectionState);
            Assert.Equal(readinessState, error.State.ExecutionReadinessState);
            var mpReady = sdkState == SpatialAnalyzerSdkState.Ready;
            Assert.Equal(mpReady, error.State.ReadyForMp);
            Assert.Multiple(await ReplayResultAsync(Action.Start, 0, status, error, before.StateRevision, Refused, 13,
                "not_accepted", completion: null, effect: "reached"));
            AssertGoals(error.State, running: true, ready: mpReady, stopped: false);
        }
        finally
        {
            logger.Release();
            await starting.WaitAsync(Bound);
        }

        if (holdAdmission)
        {
            AssertGoals(await starting, running: true, ready: true, stopped: false);
        }
    }

    private static void AssertGoals(SpatialAnalyzerSdkLifecycleState snapshot, bool running, bool ready, bool stopped)
    {
        Assert.Equal(running, SdkLifecycleResult.Reached(new LifecycleRequest(Action.Start, 0, []), snapshot));
        Assert.Equal(running, SdkLifecycleResult.Reached(new LifecycleRequest(Action.Recover, 1, []), snapshot));
        Assert.False(SdkLifecycleResult.Reached(new LifecycleRequest(Action.Recover, 2, []), snapshot));
        foreach (var attach in new[] { Action.Connect, Action.Reconnect })
        {
            Assert.Equal(ready, SdkLifecycleResult.Reached(new LifecycleRequest(attach, 2, []), snapshot));
            Assert.False(SdkLifecycleResult.Reached(new LifecycleRequest(attach, 1, []), snapshot));
        }
        Assert.Equal(stopped, SdkLifecycleResult.Reached(new LifecycleRequest(Action.Stop, 2, []), snapshot));
    }

    [Fact]
    public async Task HostedShutdownBeforeFirstStartPublishesStoppingWithoutAGeneration()
    {
        using var logger = new HoldAfterPublication("worker-stopping");
        await using var supervisor = new WorkerProcessSupervisor(
            new ScriptedWorkerProcessFactory(_ => throw new InvalidOperationException("No launch expected.")),
            Policy(), logger: logger);
        await using var coordinator = Coordinator(supervisor);
        await using var host = await GrpcTestHost.StartSdkLifecycleAsync(coordinator);
        var stopping = Task.Run(() => supervisor.StopAsync(CancellationToken.None));
        try
        {
            await logger.Published.WaitAsync(Bound);
            var client = new SpatialAnalyzerSdkLifecycle.SpatialAnalyzerSdkLifecycleClient(host.Channel);
            using var read = client.GetSpatialAnalyzerSdkStateAsync(new GetSpatialAnalyzerSdkStateRequest());
            var state = (await read.ResponseAsync.WaitAsync(Bound)).State;
            Assert.Equal(SpatialAnalyzerSdkState.Stopping, state.SdkState);
            Assert.False(state.HasSdkGeneration);
            Assert.True(LifecycleStates.Understood(state));
            AssertGoals(state, running: false, ready: false, stopped: false);
        }
        finally
        {
            logger.Release();
            await stopping.WaitAsync(Bound);
        }

        AssertGoals(coordinator.Current, running: false, ready: false, stopped: true);
    }

    private sealed class HoldAfterPublication(string diagnosticCode) : ILogger<WorkerProcessSupervisor>, IDisposable
    {
        private readonly TaskCompletionSource _published = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _release = new();
        public Task Published => _published.Task;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            // The snapshot is already public when this event is emitted.
            if (eventId.Id == 1201 && state is IReadOnlyList<KeyValuePair<string, object?>> fields &&
                fields.Any(field => field.Key == "DiagnosticCode" && Equals(field.Value, diagnosticCode)) &&
                _published.TrySetResult())
            {
                _release.Wait(TimeSpan.FromSeconds(15));
            }
        }

        public void Release() => _release.Set();
        public void Dispose() => _release.Dispose();
    }

    [Theory]
    [InlineData(false, "worker-already-exited")]
    [InlineData(true, "worker-stop-exit-timeout")]
    public async Task RealStopFailureCanReturnStopped(bool timeout, string diagnostic)
    {
        var clock = new HeartbeatTestClock();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var worker = new ScriptedWorkerProcess(connectedAtReady: false) { ExitAfterStop = hold.Task };
        await using var supervisor = new WorkerProcessSupervisor(new ScriptedWorkerProcessFactory(_ => worker),
            Policy(), new WorkerExecutionPolicy(TimeSpan.FromSeconds(3), 4), clock);
        await using var coordinator = Coordinator(supervisor);
        var started = await coordinator.StartAsync(CancellationToken.None);
        await using var host = await GrpcTestHost.StartSdkLifecycleAsync(coordinator);
        if (!timeout)
        {
            await worker.DisposeAsync();
        }

        var stopping = ReceiveFailureAsync(host, Action.Stop, started.SdkGeneration);
        if (timeout)
        {
            await worker.WaitingForExit.WaitAsync(Bound);
            await clock.FireNextAsync(TimeSpan.FromSeconds(2)).WaitAsync(Bound);
        }

        var (status, error) = await stopping.WaitAsync(Bound);
        hold.TrySetResult();
        Assert.Equal(diagnostic, error.DiagnosticCode);
        Assert.Equal(SpatialAnalyzerSdkState.Stopped, error.State.SdkState);
        Assert.Multiple(await ReplayResultAsync(Action.Stop, started.SdkGeneration, status, error,
            started.StateRevision, Failed, 14, "accepted", "ended", "reached", started));
    }

    private static string Effect(Action action, string scenario) =>
        (action, scenario) is (Action.Start, "active") or (Action.Reconnect, "ready") or (Action.Stop, "stopped")
            ? "reached" : "not_reached";

    private static Action Parse(string rpc) => Enum.Parse<Action>(rpc, ignoreCase: true);

    private static WorkerLifecyclePolicy Policy() =>
        new(TimeSpan.FromHours(1), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(2));

    private static SpatialAnalyzerSdkLifecycleCoordinator Coordinator(IWorkerLifecycleController supervisor, bool running = true) =>
        new(supervisor, new SpatialAnalyzerSdkLifecycleStateProjection(supervisor), new Application(running));

    private static WorkerLifecycleSnapshot Before(string scenario)
    {
        var state = scenario switch
        {
            "stopped" => WorkerLifecycleState.Stopped,
            "faulted" or "operator" => WorkerLifecycleState.Degraded,
            _ => WorkerLifecycleState.Ready
        };
        var connection = scenario switch
        {
            "connected" or "connected-exact" => WorkerConnectionState.Connected,
            "ready" => WorkerConnectionState.Connected,
            "operator" or "faulted" => WorkerConnectionState.Faulted,
            _ => WorkerConnectionState.Disconnected
        };
        var readiness = scenario switch
        {
            "ready" => WorkerExecutionReadinessState.ExecutionReady,
            "operator" => WorkerExecutionReadinessState.OperatorRecoveryRequired,
            _ => WorkerExecutionReadinessState.Unverified
        };
        var policy = ExactTargetIdentityPolicy.CreateForTesting(SpatialAnalyzerApi.TargetVersion,
            scenario == "sdk-mismatch" ? "2026.1.0529.7" : SpatialAnalyzerApi.TargetVersion,
            scenario == "connected" ? null : SpatialAnalyzerApi.TargetVersion);
        return new WorkerLifecycleSnapshot(state, 1, state == WorkerLifecycleState.Stopped ? null : 123, 0,
            WorkerTerminationKind.None, "test-worker-state",
            new WorkerConnectionSnapshot(connection, readiness, 0, 1, 1, "test-worker-state", DateTimeOffset.UnixEpoch),
            DateTimeOffset.UnixEpoch, policy.Evaluate(null), StateRevision: 37, AdmissionOpen: scenario == "ready");
    }

    private static async Task<(StatusCode Status, SpatialAnalyzerSdkLifecycleError Error)> ReceiveFailureAsync(
        GrpcTestHost host, Action action, int generation)
    {
        var client = new SpatialAnalyzerSdkLifecycle.SpatialAnalyzerSdkLifecycleClient(host.Channel);
        var rpc = await Assert.ThrowsAsync<RpcException>(() => action switch
        {
            Action.Start => Observe(client.StartSpatialAnalyzerSdkAsync(new StartSpatialAnalyzerSdkRequest())),
            Action.Connect => Observe(client.ConnectToSpatialAnalyzerAsync(
                new ConnectToSpatialAnalyzerRequest { ExpectedSdkGeneration = generation })),
            Action.Reconnect => Observe(client.ReconnectToSpatialAnalyzerAsync(
                new ReconnectToSpatialAnalyzerRequest { ExpectedSdkGeneration = generation })),
            Action.Recover => Observe(client.RecoverSpatialAnalyzerSdkAsync(new RecoverSpatialAnalyzerSdkRequest
            {
                ExpectedSdkGeneration = generation, Mode = SpatialAnalyzerSdkRecoveryMode.ReplaceWithoutReplay
            })),
            Action.Stop => Observe(client.StopSpatialAnalyzerSdkAsync(
                new StopSpatialAnalyzerSdkRequest { ExpectedSdkGeneration = generation })),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        });
        var (error, malformed) = SdkLifecycleResult.ReadError(rpc.Trailers, action);
        Assert.False(malformed);
        Assert.NotNull(error);
        return (rpc.StatusCode, error);
    }

    private static async Task Observe<T>(AsyncUnaryCall<T> call)
    {
        using (call)
        {
            await call.ResponseAsync;
        }
    }

    private static async Task<System.Action> ReplayResultAsync(Action action, int generation, StatusCode status,
        SpatialAnalyzerSdkLifecycleError error, ulong previousRevision, string outcome, int exitCode, string acceptance,
        string? completion, string effect, SpatialAnalyzerSdkLifecycleState? before = null)
    {
        var pinned = action != Action.Start;
        // A public command requires a positive pin. Replay the coordinator's
        // missing-pin error as received evidence on a valid public request.
        var requestGeneration = pinned ? int.Max(1, generation) : 0;
        before ??= SpatialAnalyzerSdkLifecycleStateProjection.ToPublicState(Before(pinned ? "active" : "stopped"));
        before.StateRevision = previousRevision;
        if (pinned)
        {
            before.SdkGeneration = requestGeneration;
        }

        var command = SdkLifecycleActions.Command(action)["lifecycle ".Length..];
        var method = LifecycleTransport.ChangingMethod(action);
        var reply = new CliLifecycleReply(method, requestGeneration, new Status(status, error.DiagnosticCode),
            new Metadata { { SdkLifecycleResult.ErrorTrailer, error.ToByteArray() } }, before);
        await using var replay = await CliLifecycleReplyHost.StartAsync(reply);
        var cli = await CliLifecycleReplyHost.CliAsync(replay.Endpoint, BridgeGrants.SdkLifecycle, command,
            pinned ? SdkLifecycleActions.GenerationOption : null, requestGeneration);
        Assert.Equal(method, Assert.Single(reply.Arrivals));
        var mcp = await CliLifecycleReplyHost.McpAsync(replay.Endpoint, BridgeGrants.SdkLifecycle,
            "briosa_" + command.Replace('-', '_'), pinned ? "expected_sdk_generation" : null, requestGeneration);
        Assert.Equal(new[] { method, method }, reply.Arrivals.ToArray());
        Assert.Equal(exitCode, cli.ExitCode);
        Assert.Equal(outcome == Refused, mcp.IsError);
        Assert.Equal(outcome != Refused, mcp.Result["mcp"]!["do_not_retry"]!.GetValue<bool>());

        // Return the emitted-result assertions so every replay in the test runs
        // and both surfaces are checked even when a result assertion fails.
        return () => Assert.Multiple(
            () => Check(cli.Result, "CLI"),
            () => Check(mcp.Result, "MCP"));

        void Check(System.Text.Json.Nodes.JsonObject envelope, string surface)
        {
            var row = $"{surface} {method} / {status} / {error.DiagnosticCode} / revision {previousRevision}";
            var facts = envelope["data"]!["request"]!;
            Assert.Multiple(
                () => Assert.Equal(outcome, envelope["outcome"]!.GetValue<string>()),
                () => Assert.True(facts["request_sent"]!.GetValue<bool>(), $"Expected request_sent for {row}."),
                () => Assert.True(envelope["execution"] is null, $"Expected null execution for {row}."),
                () => Assert.Equal(acceptance, facts["acceptance"]!.GetValue<string>()),
                () => Assert.Equal(completion, facts["completion"]?.GetValue<string>()),
                () => Assert.Equal(effect, facts["effect"]!.GetValue<string>()),
                () => Assert.Null(envelope["failure"]!["kind"]));
        }
    }

    private static Task<System.Action> ReplayUnexpectedDiagnosticAsync(Action action, int generation, StatusCode status,
        SpatialAnalyzerSdkLifecycleError error, string effect)
    {
        var changed = error.Clone();
        changed.DiagnosticCode = "unlisted-refusal-code";
        return ReplayResultAsync(action, generation, status, changed, changed.State.StateRevision, Unknown, 16,
            "unknown", "unknown", effect);
    }

    private sealed class Application(bool running) : ISpatialAnalyzerLifecycleStateProvider
    {
        public Task<SpatialAnalyzerLifecycleState> GetCurrentAsync(CancellationToken cancellationToken) => Task.FromResult(
            new SpatialAnalyzerLifecycleState
            {
                StateRevision = 2,
                ApplicationState = running ? SpatialAnalyzerApplicationState.Running : SpatialAnalyzerApplicationState.NotRunning,
                Ownership = running ? SpatialAnalyzerOwnership.External : SpatialAnalyzerOwnership.None
            });
    }

    private sealed class LifecycleController(WorkerLifecycleSnapshot snapshot) : IWorkerLifecycleController
    {
        public WorkerLifecycleSnapshot Current { get; } = snapshot;
        public Func<Task<WorkerLifecycleResult>>? Transition { get; init; }
        public int Calls { get; private set; }
        public bool MarkAccepted { get; init; }

        public Task<WorkerLifecycleResult> StartAsync(LifecycleAcceptance acceptance)
        {
            if (MarkAccepted)
            {
                acceptance.Accept();
            }

            return Run();
        }
        public Task<WorkerLifecycleResult> ConnectAsync(int expectedGeneration, LifecycleAcceptance acceptance,
            Func<CancellationToken, Task<int?>>? applicationGeneration) => Run();
        public Task<WorkerLifecycleResult> RecoverSdkAsync(int expectedGeneration, LifecycleAcceptance acceptance) => Run();
        public Task<WorkerLifecycleResult> StopAsync(CancellationToken cancellationToken = default) => Run();

        private Task<WorkerLifecycleResult> Run()
        {
            Calls++;
            return Transition?.Invoke() ?? throw new InvalidOperationException("Unexpected supervisor call.");
        }
    }

    private sealed class FaultAtFirstTimer : TimeProvider
    {
        public bool FaultInjected { get; private set; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (!FaultInjected)
            {
                FaultInjected = true;
                // Start has accepted and published STARTING before it arms the startup timer.
                throw new InvalidOperationException("Scripted failure arming the startup timeout.");
            }

            return base.CreateTimer(callback, state, dueTime, period);
        }
    }

    private sealed class WithdrawalFaultClock : TimeProvider
    {
        private CancellationTokenSource? _caller;
        private bool _atTimer;

        public void Arm(CancellationTokenSource caller, bool atTimer) => (_caller, _atTimer) = (caller, atTimer);

        public override DateTimeOffset GetUtcNow()
        {
            FailIfArmed(atTimer: false);
            return base.GetUtcNow();
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            FailIfArmed(atTimer: true);
            return base.CreateTimer(callback, state, dueTime, period);
        }

        private void FailIfArmed(bool atTimer)
        {
            if (_atTimer == atTimer && _caller is { } caller)
            {
                _caller = null;
                caller.Cancel();
                throw new OperationCanceledException("Scripted independent cancellation after acceptance.");
            }
        }
    }
}
