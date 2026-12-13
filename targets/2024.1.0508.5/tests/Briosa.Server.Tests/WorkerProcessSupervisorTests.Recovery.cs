using Briosa.Server.Operations.FileOperations;
using Briosa.Server.Services;
using Briosa.Server.Workers;
using Grpc.Core;

namespace Briosa.Server.Tests;

public sealed partial class WorkerProcessSupervisorTests
{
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

    private static async Task AssertRecoverableRefusalAsync(
        WorkerProcessSupervisor supervisor, WorkerExecutionOutcome queued)
    {
        await AssertMpRefusalAsync(supervisor, SpatialAnalyzerSdkRecoveryState.RecoveryAvailable,
            "sdk-recovery-required", OperationFailureKind.SpatialAnalyzerUnavailable, RecoveryGuidance.WaitForReadiness);
        Assert.Equal("sdk-recovery-required", queued.DiagnosticCode);
        Assert.Equal(WorkerExecutionDisposition.NotStarted, queued.ExecutionDisposition);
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
        var refusal = await Assert.ThrowsAsync<RpcException>(async () =>
            await files.GetWorkingDirectoryAsync(new GetWorkingDirectoryRequest()));
        Assert.Equal(StatusCode.Unavailable, refusal.StatusCode);
        var trailer = Assert.Single(refusal.Trailers, entry => entry.Key == GrpcOperationOutcomeMapper.ErrorTrailerName);
        var error = OperationError.Parser.ParseFrom(trailer.ValueBytes);
        Assert.Equal(diagnostic, error.DiagnosticCode);
        Assert.Equal(kind, error.Kind);
        Assert.Equal(ExecutionDisposition.NotStarted, error.ExecutionDisposition);
        Assert.Equal(ReplayGuidance.MayReplay, error.ReplayGuidance);
        Assert.Equal(guidance, error.RecoveryGuidance);
        if (state.HasSdkGeneration)
            Assert.Equal(state.SdkGeneration, error.WorkerGeneration);
    }

    private sealed class NoApplication : ISpatialAnalyzerLifecycleStateProvider
    {
        public Task<SpatialAnalyzerLifecycleState> GetCurrentAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new SpatialAnalyzerLifecycleState());
    }
}
