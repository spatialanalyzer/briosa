using Briosa.Server.Operations.FileOperations;
using Briosa.Server.Services;
using Briosa.Server.Workers;
using Grpc.Core;

namespace Briosa.Server.Tests;

public sealed partial class WorkerProcessSupervisorTests
{
    private const string GetWorkingDirectoryOperationId = "file_operations.get_working_directory";
    private const string RecoveryRequired = "sdk-recovery-required";

    [Fact]
    public async Task StoppedAndDisconnectedGenerationsDoNotRequireRecovery()
    {
        await using var supervisor = CreateSupervisor(_ => CreateLaunch("disconnected"), CreatePolicy());
        await AssertMpRefusalAsync(supervisor, SpatialAnalyzerSdkRecoveryState.NotRequired,
            "worker-not-ready", OperationFailureKind.WorkerUnavailable, RecoveryGuidance.WaitForReadiness);

        Assert.True((await StartWithinProcessBound(supervisor)).Succeeded, supervisor.Current.DiagnosticCode);
        await AssertMpRefusalAsync(supervisor, SpatialAnalyzerSdkRecoveryState.NotRequired,
            "sdk-connection-not-ready", OperationFailureKind.SpatialAnalyzerUnavailable, RecoveryGuidance.WaitForReadiness);

        await supervisor.StopAsync();
        await AssertMpRefusalAsync(supervisor, SpatialAnalyzerSdkRecoveryState.NotRequired,
            "worker-not-ready", OperationFailureKind.WorkerUnavailable, RecoveryGuidance.WaitForReadiness);
    }

    // After a watchdog or a crash retires generation 1, waiting cannot make it ready.
    // Every later call names worker replacement and the generation to recover. The
    // interrupted call keeps its own unknown outcome, and nothing restarts it or sends
    // it again.
    [Theory]
    [InlineData("drop-execution-response", OperationFailureKind.WorkerWatchdogTimeout)]
    [InlineData("crash-on-execute", OperationFailureKind.WorkerFailure)]
    public async Task ARetiredGenerationRefusesMpCallsUntilGenerationCheckedRecovery(
        string scenario, OperationFailureKind interruptedKind)
    {
        var watchdog = TimeSpan.FromMilliseconds(150);
        var clock = new HeartbeatTestClock();
        await using var supervisor = CreateSupervisor(
            generation => CreateLaunch(generation == 1 ? scenario : "disconnected"),
            CreatePolicy(heartbeatInterval: TimeSpan.FromSeconds(10)),
            CreateExecutionPolicy(watchdogTimeout: watchdog),
            timeProvider: clock);
        Assert.True((await StartWithinProcessBound(supervisor)).Succeeded, supervisor.Current.DiagnosticCode);
        await using var coordinator = new SpatialAnalyzerSdkLifecycleCoordinator(supervisor,
            new SpatialAnalyzerSdkLifecycleStateProjection(supervisor), new RunningApplication());
        await using var lifecycleHost = await GrpcTestHost.StartSdkLifecycleAsync(coordinator);
        var lifecycle = new SpatialAnalyzerSdkLifecycle.SpatialAnalyzerSdkLifecycleClient(lifecycleHost.Channel);
        await using var host = await GrpcTestHost.StartAsync<FileOperationsService>(supervisor);
        var files = new FileOperations.FileOperationsClient(host.Channel);

        // 1. The call that loses the worker may have started. Its outcome stays unknown.
        var interrupting = RefusalAsync(files);
        if (interruptedKind == OperationFailureKind.WorkerWatchdogTimeout)
            await clock.FireNextAsync(watchdog);
        var interrupted = await interrupting.WaitAsync(ProcessBound);
        Assert.Equal(StatusCode.Unavailable, interrupted.Status);
        Assert.Equal(interruptedKind, interrupted.Error.Kind);
        Assert.Equal(ExecutionDisposition.StartedOutcomeUnknown, interrupted.Error.ExecutionDisposition);
        Assert.Equal(RecoveryGuidance.WorkerReplacement, interrupted.Error.RecoveryGuidance);
        Assert.Equal(ReplaySafety.Safe, interrupted.Error.ReplaySafety);
        Assert.Equal(ReplayGuidance.MayReplay, interrupted.Error.ReplayGuidance);
        Assert.Equal(1, interrupted.Error.WorkerGeneration);

        // 2. Nothing recovers by itself. The lifecycle state offers recovery.
        var faulted = (await lifecycle.GetSpatialAnalyzerSdkStateAsync(new GetSpatialAnalyzerSdkStateRequest())).State;
        Assert.Equal(SpatialAnalyzerSdkState.Faulted, faulted.SdkState);
        Assert.Equal(SpatialAnalyzerSdkRecoveryState.RecoveryAvailable, faulted.RecoveryState);
        Assert.False(faulted.ReadyForMp);
        Assert.Equal(1, faulted.SdkGeneration);
        Assert.Equal(GetWorkingDirectoryOperationId, faulted.LastIncident.OperationId);
        Assert.Equal(ExecutionDisposition.StartedOutcomeUnknown, faulted.LastIncident.ExecutionDisposition);

        // 3. Each later call is refused the same way and changes nothing.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var refusal = await RefusalAsync(files).WaitAsync(ProcessBound);
            AssertRecoverableRefusal(refusal.Status, refusal.Error, faulted.SdkGeneration);
        }

        Assert.Equal(faulted,
            (await lifecycle.GetSpatialAnalyzerSdkStateAsync(new GetSpatialAnalyzerSdkStateRequest())).State);
        Assert.Equal(1, supervisor.ExecutionSnapshot.AdmittedRequests);
        Assert.Equal(1, supervisor.ExecutionSnapshot.TerminalRequests);

        // 4. Recovery replaces only the generation the refusal named.
        var stale = await Assert.ThrowsAsync<RpcException>(async () =>
            await lifecycle.RecoverSpatialAnalyzerSdkAsync(new RecoverSpatialAnalyzerSdkRequest
            {
                ExpectedSdkGeneration = faulted.SdkGeneration + 1,
                Mode = SpatialAnalyzerSdkRecoveryMode.ReplaceWithoutReplay
            }));
        Assert.Equal(StatusCode.Aborted, stale.StatusCode);
        Assert.Equal("sdk-generation-stale", SpatialAnalyzerSdkLifecycleError.Parser.ParseFrom(Assert.Single(
            stale.Trailers, entry => entry.Key == "briosa-spatial-analyzer-sdk-lifecycle-error-bin").ValueBytes)
            .DiagnosticCode);
        Assert.Equal(faulted,
            (await lifecycle.GetSpatialAnalyzerSdkStateAsync(new GetSpatialAnalyzerSdkStateRequest())).State);

        var recovered = (await lifecycle.RecoverSpatialAnalyzerSdkAsync(new RecoverSpatialAnalyzerSdkRequest
        {
            ExpectedSdkGeneration = faulted.SdkGeneration,
            Mode = SpatialAnalyzerSdkRecoveryMode.ReplaceWithoutReplay
        }).ResponseAsync.WaitAsync(ProcessBound)).State;
        Assert.Equal(2, recovered.SdkGeneration);
        Assert.Equal(SpatialAnalyzerSdkRecoveryState.NotRequired, recovered.RecoveryState);
        Assert.False(recovered.ReadyForMp);

        // The replacement starts disconnected, so waiting for readiness is correct again.
        var disconnected = await RefusalAsync(files).WaitAsync(ProcessBound);
        Assert.Equal(StatusCode.Unavailable, disconnected.Status);
        Assert.Equal(OperationFailureKind.SpatialAnalyzerUnavailable, disconnected.Error.Kind);
        Assert.Equal("sdk-connection-not-ready", disconnected.Error.DiagnosticCode);
        Assert.Equal(ExecutionDisposition.NotStarted, disconnected.Error.ExecutionDisposition);
        Assert.Equal(RecoveryGuidance.WaitForReadiness, disconnected.Error.RecoveryGuidance);
        Assert.Equal(2, disconnected.Error.WorkerGeneration);

        // 5. After Connect, the first call generation 2 runs is the caller's new one.
        var connected = (await lifecycle.ConnectToSpatialAnalyzerAsync(new ConnectToSpatialAnalyzerRequest
        {
            ExpectedSdkGeneration = recovered.SdkGeneration
        }).ResponseAsync.WaitAsync(ProcessBound)).State;
        Assert.True(connected.ReadyForMp);
        Assert.Equal(1, supervisor.ExecutionSnapshot.AdmittedRequests);
        Assert.Equal(1, connected.LastIncident.SdkGeneration);
        Assert.Equal(GetWorkingDirectoryOperationId, connected.LastIncident.OperationId);
        Assert.Equal(ExecutionDisposition.StartedOutcomeUnknown, connected.LastIncident.ExecutionDisposition);

        var result = await files.GetWorkingDirectoryAsync(new GetWorkingDirectoryRequest())
            .ResponseAsync.WaitAsync(ProcessBound);
        Assert.Equal(MpExecutionState.Succeeded, result.Execution.State);
        Assert.Equal(2, supervisor.ExecutionSnapshot.AdmittedRequests);
        Assert.Equal(2, supervisor.ExecutionSnapshot.TerminalRequests);
    }

    [Fact]
    public async Task RecoveryClosingTheQueuePreservesTheRefusalForAnAdmittedCall()
    {
        var clock = new HeartbeatTestClock();
        var events = new DispatchSignal();
        var watchdog = TimeSpan.FromMilliseconds(150);
        await using var supervisor = CreateSupervisor(
            generation => CreateLaunch(generation == 1 ? "drop-execution-response" : "normal"),
            CreatePolicy(heartbeatInterval: TimeSpan.FromSeconds(10)),
            CreateExecutionPolicy(watchdogTimeout: watchdog, queueCapacity: 2),
            timeProvider: clock, logger: events);
        Assert.True((await StartWithinProcessBound(supervisor)).Succeeded, supervisor.Current.DiagnosticCode);

        // The consumer has released the gate and retired generation 1, but has
        // not read the next admitted item. Start recovery here to close the queue
        // before that item tries to enter the gate. Never wait on the consumer.
        Task<WorkerLifecycleResult>? recovery = null;
        events.FirstResolution = () => recovery = supervisor.RecoverSdkAsync(1);
        var active = supervisor.ExecuteAsync(CreateCommand("watchdog-active"));
        await events.Dispatched.WaitAsync(ProcessBound);
        var queued = supervisor.ExecuteAsync(CreateCommand("watchdog-queued"));
        Assert.Equal(1, supervisor.ExecutionSnapshot.QueuedRequests);
        await clock.FireNextAsync(watchdog);

        var lost = await active.WaitAsync(ProcessBound);
        Assert.NotNull(recovery);
        var refused = await queued.WaitAsync(ProcessBound);
        Assert.True((await recovery.WaitAsync(ProcessBound)).Succeeded, supervisor.Current.DiagnosticCode);
        Assert.Equal(2, supervisor.Current.Generation);
        Assert.Equal(WorkerExecutionDisposition.StartedOutcomeUnknown, lost.ExecutionDisposition);
        Assert.Equal(WorkerExecutionStatus.WatchdogTimeout, lost.Status);
        Assert.Equal(WorkerExecutionStatus.Unavailable, refused.Status);
        var error = Assert.Throws<RpcException>(() => GrpcOperationOutcomeMapper.RequireSuccess(
            refused, GetWorkingDirectoryOperationId, ReplaySafety.Unsafe, [], callerDeadlineExceeded: false));
        AssertRecoverableRefusal(error.StatusCode, OperationError.Parser.ParseFrom(Assert.Single(
            error.Trailers, entry => entry.Key == GrpcOperationOutcomeMapper.ErrorTrailerName).ValueBytes), 1);
        Assert.Equal(2, supervisor.ExecutionSnapshot.AdmittedRequests);
        Assert.Equal(2, supervisor.ExecutionSnapshot.TerminalRequests);
    }

    private static async Task AssertRecoverableRefusalAsync(
        WorkerProcessSupervisor supervisor, WorkerExecutionOutcome queued)
    {
        await AssertMpRefusalAsync(supervisor, SpatialAnalyzerSdkRecoveryState.RecoveryAvailable,
            RecoveryRequired, OperationFailureKind.WorkerUnavailable, RecoveryGuidance.WorkerReplacement);

        // The call that was queued behind the interrupted one maps to the same refusal.
        Assert.Equal(WorkerExecutionStatus.Unavailable, queued.Status);
        var refused = Assert.Throws<RpcException>(() => GrpcOperationOutcomeMapper.RequireSuccess(
            queued, GetWorkingDirectoryOperationId, ReplaySafety.Unsafe, [], callerDeadlineExceeded: false));
        AssertRecoverableRefusal(refused.StatusCode, OperationError.Parser.ParseFrom(Assert.Single(
            refused.Trailers, entry => entry.Key == GrpcOperationOutcomeMapper.ErrorTrailerName).ValueBytes),
            supervisor.Current.Generation);
    }

    private static void AssertRecoverableRefusal(StatusCode status, OperationError error, int generation)
    {
        Assert.Equal(StatusCode.Unavailable, status);
        Assert.Equal(OperationFailureKind.WorkerUnavailable, error.Kind);
        Assert.Equal(RecoveryRequired, error.DiagnosticCode);
        Assert.Equal(ExecutionDisposition.NotStarted, error.ExecutionDisposition);
        Assert.Equal(ReplayGuidance.MayReplay, error.ReplayGuidance);
        Assert.Equal(RecoveryGuidance.WorkerReplacement, error.RecoveryGuidance);
        Assert.Equal(generation, error.WorkerGeneration);
        Assert.Null(error.MpExecution);
    }

    internal static async Task AssertMpRefusalAsync(
        WorkerProcessSupervisor supervisor, SpatialAnalyzerSdkRecoveryState recovery,
        string diagnostic, OperationFailureKind kind, RecoveryGuidance guidance)
    {
        await using var coordinator = new SpatialAnalyzerSdkLifecycleCoordinator(supervisor,
            new SpatialAnalyzerSdkLifecycleStateProjection(supervisor), new NoApplication());
        await using var lifecycleHost = await GrpcTestHost.StartSdkLifecycleAsync(coordinator);
        var lifecycle = new SpatialAnalyzerSdkLifecycle.SpatialAnalyzerSdkLifecycleClient(lifecycleHost.Channel);
        var state = (await lifecycle.GetSpatialAnalyzerSdkStateAsync(new GetSpatialAnalyzerSdkStateRequest())).State;
        Assert.False(state.ReadyForMp);
        Assert.Equal(recovery, state.RecoveryState);

        await using var host = await GrpcTestHost.StartAsync<FileOperationsService>(supervisor);
        var files = new FileOperations.FileOperationsClient(host.Channel);
        var (status, error) = await RefusalAsync(files);
        Assert.Equal(StatusCode.Unavailable, status);
        Assert.Equal(diagnostic, error.DiagnosticCode);
        Assert.Equal(kind, error.Kind);
        Assert.Equal(ExecutionDisposition.NotStarted, error.ExecutionDisposition);
        Assert.Equal(ReplayGuidance.MayReplay, error.ReplayGuidance);
        Assert.Equal(guidance, error.RecoveryGuidance);
        // Worker replacement and its diagnostic appear exactly when the lifecycle
        // state offers recovery. An operator hold and a wait for readiness never do.
        var recoverable = state.RecoveryState == SpatialAnalyzerSdkRecoveryState.RecoveryAvailable;
        Assert.Equal(recoverable, error.RecoveryGuidance == RecoveryGuidance.WorkerReplacement);
        Assert.Equal(recoverable, error.DiagnosticCode == RecoveryRequired);
        Assert.Equal(state.RecoveryState == SpatialAnalyzerSdkRecoveryState.OperatorActionRequired,
            error.RecoveryGuidance == RecoveryGuidance.OperatorInterventionRequired);
        if (state.HasSdkGeneration)
            Assert.Equal(state.SdkGeneration, error.WorkerGeneration);
    }

    private static async Task<(StatusCode Status, OperationError Error)> RefusalAsync(
        FileOperations.FileOperationsClient files)
    {
        var refusal = await Assert.ThrowsAsync<RpcException>(async () =>
            await files.GetWorkingDirectoryAsync(new GetWorkingDirectoryRequest()));
        var trailer = Assert.Single(refusal.Trailers, entry => entry.Key == GrpcOperationOutcomeMapper.ErrorTrailerName);
        return (refusal.StatusCode, OperationError.Parser.ParseFrom(trailer.ValueBytes));
    }

    private sealed class NoApplication : ISpatialAnalyzerLifecycleStateProvider
    {
        public Task<SpatialAnalyzerLifecycleState> GetCurrentAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new SpatialAnalyzerLifecycleState());
    }

    private sealed class RunningApplication : ISpatialAnalyzerLifecycleStateProvider
    {
        public Task<SpatialAnalyzerLifecycleState> GetCurrentAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new SpatialAnalyzerLifecycleState
            {
                StateRevision = 1,
                ApplicationState = SpatialAnalyzerApplicationState.Running,
                Ownership = SpatialAnalyzerOwnership.External,
                ApplicationGeneration = 1
            });
    }
}
