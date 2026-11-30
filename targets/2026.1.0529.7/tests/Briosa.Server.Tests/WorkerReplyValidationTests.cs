using Briosa.Server.Operations;
using Briosa.Server.Services;
using Briosa.Server.Workers;
using Briosa.Worker.Control;

namespace Briosa.Server.Tests;

public sealed class WorkerReplyValidationTests
{
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(10);
    private static readonly WorkerMpCommand Command = new("reply-validation", "Reply validation", [], []);
    private static readonly WorkerRuntimeIdentityEvidence RuntimeMatch = new(
        SpatialAnalyzerApi.TargetVersion, WorkerRuntimeIdentityEvidenceSource.RuntimeVerified);

    [Theory]
    [InlineData("state", false)]
    [InlineData("readiness", false)]
    [InlineData("activated-sdk", false)]
    [InlineData("connected-sa", false)]
    [InlineData("state", true)]
    [InlineData("readiness", true)]
    [InlineData("activated-sdk", true)]
    [InlineData("connected-sa", true)]
    public async Task ContradictoryPongRetiresTheGenerationBeforeDispatch(string contradiction, bool afterHold)
    {
        var clock = new HeartbeatTestClock();
        var process = new ScriptedWorkerProcess(connectedAtReady: !afterHold)
        {
            TransformReply = reply => reply.Kind == WorkerControlMessageKind.Pong
                ? reply with { Connection = Contradict(reply.Connection!, contradiction) }
                : reply
        };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process, clock);
        Assert.True((await supervisor.StartAsync().WaitAsync(HangGuard)).Succeeded);

        if (afterHold)
        {
            var result = await supervisor.ConnectAsync(1, new LifecycleAcceptance(CancellationToken.None), _ =>
            {
                clock.Advance(HeartbeatInterval);
                return Task.FromResult<int?>(7);
            }).WaitAsync(HangGuard);
            Assert.False(result.Succeeded);
            Assert.Equal(WorkerLifecycleFailure.ConnectionFailed, result.Snapshot.LifecycleFailure);
            Assert.DoesNotContain(supervisor.History, snapshot => snapshot.ReadyForExecution);
        }
        else
        {
            Assert.True(supervisor.Current.ReadyForExecution);
            await clock.FireNextAsync(HeartbeatInterval).WaitAsync(HangGuard);
        }

        await process.WaitForExitAsync().WaitAsync(HangGuard);
        Assert.Equal(WorkerLifecycleState.Degraded, supervisor.Current.State);
        Assert.False(supervisor.Current.AdmissionOpen);
        Assert.Equal(WorkerExecutionDisposition.NotStarted,
            (await supervisor.ExecuteAsync(Command).WaitAsync(HangGuard)).ExecutionDisposition);
        Assert.Equal("worker-invalid-heartbeat", supervisor.Current.DiagnosticCode);
        Assert.Single(process.Received, kind => kind == WorkerControlMessageKind.Ping);
        Assert.Empty(process.Commands);
    }

    [Theory]
    [InlineData("state")]
    [InlineData("readiness")]
    public async Task SuccessfulInteractionModeWithLostReadinessIsRejected(string contradiction)
    {
        var process = new ScriptedWorkerProcess
        {
            TransformReply = reply => reply.ExecutionResponse is { } response
                ? reply with { ExecutionResponse = new(response.Status, response.Execution,
                    Contradict(response.Connection, contradiction), response.DiagnosticCode) }
                : reply
        };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(
            process, new HeartbeatTestClock(), interactionMode: SpatialAnalyzerInteractionMode.Silent);

        var result = await supervisor.StartAsync().WaitAsync(HangGuard);

        Assert.False(result.Succeeded);
        Assert.Equal(WorkerLifecycleFailure.ReadinessFailed, result.Snapshot.LifecycleFailure);
        Assert.Equal("execution-readiness-control-failed", result.Snapshot.DiagnosticCode);
        Assert.Equal(WorkerExecutionDisposition.Completed, result.Snapshot.LastIncident?.ExecutionDisposition);
        Assert.DoesNotContain(supervisor.History, snapshot => snapshot.ReadyForExecution);
        Assert.True(process.HasExited);
        Assert.Equal("utility_operations.set_interaction_mode", Assert.Single(process.Commands).OperationId);
    }

    [Theory]
    [InlineData("completed")]
    [InlineData("unknown")]
    [InlineData("unavailable")]
    [InlineData("unavailable-ready")]
    public async Task ExecutionReplyRetiresTheWorkerAndPreservesTheCallDisposition(string outcome)
    {
        var process = new ScriptedWorkerProcess
        {
            TransformReply = reply => reply.ExecutionResponse is { } response
                ? reply with { ExecutionResponse = outcome switch
                {
                    "completed" => new(response.Status, response.Execution,
                        Contradict(response.Connection, "readiness"), response.DiagnosticCode),
                    "unknown" => new(response.Status, new WorkerMpResultUnavailable(1, "scripted-result-unavailable"),
                        Contradict(response.Connection, "state"), response.DiagnosticCode),
                    _ => new(WorkerExecutionResponseStatus.Unavailable, null,
                        outcome == "unavailable-ready" ? response.Connection : Contradict(response.Connection, "state"),
                        "sdk-connection-not-ready")
                } }
                : reply
        };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process, new HeartbeatTestClock());
        Assert.True((await supervisor.StartAsync().WaitAsync(HangGuard)).Succeeded);

        var result = await supervisor.ExecuteAsync(Command).WaitAsync(HangGuard);

        var expected = outcome switch
        {
            "completed" => WorkerExecutionDisposition.Completed,
            "unknown" => WorkerExecutionDisposition.StartedOutcomeUnknown,
            _ => WorkerExecutionDisposition.NotStarted
        };
        Assert.Equal(expected, result.ExecutionDisposition);
        Assert.Equal(outcome.StartsWith("unavailable", StringComparison.Ordinal)
            ? WorkerExecutionStatus.Unavailable : WorkerExecutionStatus.Completed, result.Status);
        Assert.Equal(expected, supervisor.Current.LastIncident?.ExecutionDisposition);
        Assert.Equal(Command.OperationId, supervisor.Current.LastIncident?.OperationId);
        Assert.False(supervisor.Current.AdmissionOpen);
        Assert.Equal(WorkerLifecycleState.Degraded, supervisor.Current.State);
        Assert.True(process.HasExited);
        Assert.Equal(WorkerExecutionDisposition.NotStarted,
            (await supervisor.ExecuteAsync(Command).WaitAsync(HangGuard)).ExecutionDisposition);
        Assert.Single(process.Commands);
    }

    [Theory]
    [InlineData("readiness")]
    [InlineData("activated-sdk")]
    public async Task InvalidConnectReplyIsRejectedBeforeTheReadinessProbe(string contradiction)
    {
        var process = new ScriptedWorkerProcess(connectedAtReady: false)
        {
            TransformReply = reply => reply.Kind == WorkerControlMessageKind.ConnectionResult
                ? reply with { Connection = contradiction == "readiness"
                    ? reply.Connection! with { ExecutionReadinessState = WorkerExecutionReadinessState.ExecutionReady }
                    : Contradict(reply.Connection!, contradiction) }
                : reply
        };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process, new HeartbeatTestClock());
        Assert.True((await supervisor.StartAsync().WaitAsync(HangGuard)).Succeeded);

        var result = await supervisor.ConnectAsync(1).WaitAsync(HangGuard);

        Assert.False(result.Succeeded);
        Assert.Equal(WorkerLifecycleFailure.ConnectionFailed, result.Snapshot.LifecycleFailure);
        Assert.Equal("sdk-connection-control-failed", result.Snapshot.DiagnosticCode);
        Assert.False(result.Snapshot.ReadyForExecution);
        Assert.True(process.HasExited);
        Assert.DoesNotContain(WorkerControlMessageKind.VerifyExecution, process.Received);
        Assert.Empty(process.Commands);
    }

    [Fact]
    public async Task PreConnectedIdentityRejectionSurvivesLoopStartupAndTheWorkerStaysSupervised()
    {
        var clock = new HeartbeatTestClock();
        var process = new ScriptedWorkerProcess();
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process, clock, requireRuntimeIdentity: true);
        var coordinator = new SpatialAnalyzerSdkLifecycleCoordinator(supervisor,
            new SpatialAnalyzerSdkLifecycleStateProjection(supervisor), new AbsentApplication());
        await using var coordinatorScope = coordinator.ConfigureAwait(true);

        var started = await coordinator.StartAsync(CancellationToken.None).WaitAsync(HangGuard);
        await clock.TickAsync().WaitAsync(HangGuard);

        Assert.False(started.ReadyForMp);
        Assert.Equal(WorkerLifecycleState.Ready, supervisor.Current.State);
        Assert.Equal(WorkerLifecycleFailure.IdentityRejected, supervisor.Current.LifecycleFailure);
        Assert.False(supervisor.Current.ReadyForExecution);
        Assert.Single(process.Received, kind => kind == WorkerControlMessageKind.Ping);
        Assert.DoesNotContain(WorkerControlMessageKind.VerifyExecution, process.Received);
        Assert.Empty(process.Commands);

        await supervisor.StopAsync().WaitAsync(HangGuard);
        Assert.Contains(WorkerControlMessageKind.Stop, process.Received);
    }

    private static WorkerConnectionSnapshot Contradict(WorkerConnectionSnapshot connection, string contradiction) =>
        contradiction switch
        {
            "state" => connection with
            {
                State = WorkerConnectionState.Disconnected,
                ExecutionReadinessState = WorkerExecutionReadinessState.Unverified
            },
            "readiness" => connection with { ExecutionReadinessState = WorkerExecutionReadinessState.Unverified },
            "activated-sdk" => connection with
            {
                RuntimeIdentity = connection.RuntimeIdentity! with { ActivatedSdk = RuntimeMatch }
            },
            "connected-sa" => connection with
            {
                RuntimeIdentity = connection.RuntimeIdentity! with { ConnectedSpatialAnalyzer = RuntimeMatch }
            },
            _ => throw new ArgumentOutOfRangeException(nameof(contradiction))
        };

    private static WorkerProcessSupervisor CreateSupervisor(
        ScriptedWorkerProcess process,
        HeartbeatTestClock clock,
        bool requireRuntimeIdentity = false,
        SpatialAnalyzerInteractionMode interactionMode = SpatialAnalyzerInteractionMode.Unchanged) =>
        new(new ScriptedWorkerProcessFactory(_ => process),
            new WorkerLifecyclePolicy(HeartbeatInterval, TimeSpan.FromSeconds(3),
                TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(3), readinessProbeTimeout: TimeSpan.FromSeconds(3)),
            TestDurationClasses.SyntheticQuickPolicy(), clock,
            identityPolicy: requireRuntimeIdentity
                ? ExactTargetIdentityPolicy.CreateRuntimeOnly(SpatialAnalyzerApi.TargetVersion)
                : ExactTargetIdentityPolicy.CreateForTesting(SpatialAnalyzerApi.TargetVersion,
                    SpatialAnalyzerApi.TargetVersion, SpatialAnalyzerApi.TargetVersion),
            interactionMode: interactionMode);

    private sealed class AbsentApplication : ISpatialAnalyzerLifecycleStateProvider
    {
        public Task<SpatialAnalyzerLifecycleState> GetCurrentAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new SpatialAnalyzerLifecycleState());
    }
}
