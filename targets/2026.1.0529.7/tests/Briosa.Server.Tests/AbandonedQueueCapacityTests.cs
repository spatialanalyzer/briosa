using Briosa.Server.Operations;
using Briosa.Server.Operations.FileOperations;
using Briosa.Server.Services;
using Briosa.Server.Workers;
using Grpc.Core;
using Api = global::Briosa;

namespace Briosa.Server.Tests;

/// <summary>
/// #562 through the public service and the fake worker process: while one exchange
/// hangs, a read that its caller cancels, or whose deadline passes, while it waits in
/// a one-slot queue gives its slot and retained bytes back at once. A fresh read is
/// admitted before the hung exchange ends, and the abandoned read is never dispatched.
/// </summary>
[Collection("Worker process lifecycle")]
public sealed class AbandonedQueueCapacityTests
{
    private static readonly TimeSpan ExecutionBudget = TimeSpan.FromSeconds(3);

    // Real time: the server cancels the call's token when its deadline passes. Long
    // enough for the read to be admitted and the full queue to refuse another first.
    private static readonly TimeSpan QueuedReadDeadline = TimeSpan.FromSeconds(2);

    // The retained-work charge of one GetWorkingDirectory request.
    private const long ReadCharge = 16 * 1024;

    // ExecutionDispatched.
    private const int DispatchedEventId = 1300;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AbandonedQueuedReadReleasesItsCapacityToAFreshRead(bool deadlinePassed)
    {
        var clock = new HeartbeatTestClock();
        var log = new InteractionModeApplicationTests.CapturingLogger();
        var executable = Path.Combine(AppContext.BaseDirectory, "worker-test-host", "Briosa.Worker.TestHost.exe");
        Assert.True(File.Exists(executable), $"The fake worker executable was not found at '{executable}'.");
        var supervisor = new WorkerProcessSupervisor(
            new NamedPipeWorkerProcessFactory(_ => new WorkerProcessLaunch(
                executable, ["--scenario", "hang-on-execute"], Path.GetDirectoryName(executable))),
            new WorkerLifecyclePolicy(TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(5),
                TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5)),
            TestDurationClasses.SyntheticQuickPolicy(ExecutionBudget, queueCapacity: 1),
            clock,
            log,
            ExactTargetIdentityPolicy.CreateForTesting(SpatialAnalyzerApi.TargetVersion,
                activatedSdkVersion: SpatialAnalyzerApi.TargetVersion,
                connectedSpatialAnalyzerVersion: SpatialAnalyzerApi.TargetVersion));
        await using var lifetime = supervisor.ConfigureAwait(true);
        Assert.True((await supervisor.StartAsync().ConfigureAwait(true)).Succeeded, supervisor.Current.DiagnosticCode);
        var host = await GrpcTestHost.StartAsync<FileOperationsService>(supervisor).ConfigureAwait(true);
        await using var hostLifetime = host.ConfigureAwait(true);
        var client = new Api.FileOperations.FileOperationsClient(host.Channel);

        using var first = client.GetWorkingDirectoryAsync(new Api.GetWorkingDirectoryRequest());
        // The hung exchange has armed its watchdog on the virtual clock.
        await clock.WaitForScheduledAsync(ExecutionBudget).ConfigureAwait(true);
        AsyncUnaryCall<Api.GetWorkingDirectoryResult> fresh;
        try
        {
            Assert.Equal(ReadCharge, supervisor.ExecutionSnapshot.ReservedWorkBytes);
            using var cancellation = new CancellationTokenSource();
            using var abandoned = deadlinePassed
                ? client.GetWorkingDirectoryAsync(new Api.GetWorkingDirectoryRequest(),
                    deadline: DateTime.UtcNow.Add(QueuedReadDeadline))
                : client.GetWorkingDirectoryAsync(new Api.GetWorkingDirectoryRequest(),
                    cancellationToken: cancellation.Token);
            var queued = await WaitForExecution(supervisor, snapshot => snapshot.QueuedRequests == 1)
                .ConfigureAwait(true);
            Assert.Equal(2, queued.AdmittedRequests);
            Assert.Equal(2 * ReadCharge, queued.ReservedWorkBytes);
            // The one slot is taken, so another read is refused before admission.
            using var refused = client.GetWorkingDirectoryAsync(new Api.GetWorkingDirectoryRequest());
            var refusal = await Assert.ThrowsAsync<RpcException>(() => refused.ResponseAsync).ConfigureAwait(true);
            Assert.Equal(StatusCode.ResourceExhausted, refusal.StatusCode);
            Assert.Equal("worker-admission-full", Detail(refusal).DiagnosticCode);

            if (!deadlinePassed) await cancellation.CancelAsync().ConfigureAwait(true);
            var stopped = await Assert.ThrowsAsync<RpcException>(() => abandoned.ResponseAsync).ConfigureAwait(true);
            Assert.Equal(deadlinePassed ? StatusCode.DeadlineExceeded : StatusCode.Cancelled, stopped.StatusCode);
            // The server observes the cancellation independently of the client.
            _ = await WaitForExecution(supervisor, snapshot => snapshot.AbandonedRequests == 1).ConfigureAwait(true);
            var released = supervisor.ExecutionSnapshot;
            Assert.Equal(0, released.QueuedRequests);
            Assert.Equal(ReadCharge, released.ReservedWorkBytes);
            Assert.Equal(1, released.ActiveExecutions);
            Assert.Equal(2, released.AdmittedRequests);

            fresh = client.GetWorkingDirectoryAsync(new Api.GetWorkingDirectoryRequest());
            var admitted = await WaitForExecution(supervisor, snapshot => snapshot.AdmittedRequests == 3)
                .ConfigureAwait(true);
            Assert.Equal(1, admitted.QueuedRequests);
            Assert.Equal(2 * ReadCharge, admitted.ReservedWorkBytes);
            Assert.False(first.ResponseAsync.IsCompleted);
            Assert.False(fresh.ResponseAsync.IsCompleted);
        }
        finally
        {
            // Ends the hung exchange at its watchdog budget.
            clock.Advance(ExecutionBudget);
        }

        using (fresh)
        {
            _ = await Assert.ThrowsAsync<RpcException>(() => first.ResponseAsync).ConfigureAwait(true);
            // The watchdog retired the worker, so the fresh read resolves before dispatch.
            var unavailable = await Assert.ThrowsAsync<RpcException>(() => fresh.ResponseAsync).ConfigureAwait(true);
            Assert.Equal(StatusCode.Unavailable, unavailable.StatusCode);
            Assert.Equal(Api.ExecutionDisposition.NotStarted, Detail(unavailable).ExecutionDisposition);
        }

        var drained = await WaitForExecution(supervisor, snapshot =>
            snapshot is { TerminalRequests: 3, QueuedRequests: 0, ReservedWorkBytes: 0 }).ConfigureAwait(true);
        Assert.Equal(1, drained.AbandonedRequests);
        Assert.Equal(1, drained.WatchdogTimeouts);
        // Only the hung read ever reached the worker.
        Assert.Single(log.Entries, entry => entry.EventId.Id == DispatchedEventId);
    }

    private static Api.OperationError Detail(RpcException exception) =>
        Api.OperationError.Parser.ParseFrom(Assert.Single(exception.Trailers,
            entry => entry.Key == GrpcOperationOutcomeMapper.ErrorTrailerName).ValueBytes);

    private static async Task<WorkerExecutionSnapshot> WaitForExecution(
        WorkerProcessSupervisor supervisor,
        Func<WorkerExecutionSnapshot, bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            var snapshot = supervisor.ExecutionSnapshot;
            if (predicate(snapshot)) return snapshot;
            await Task.Delay(TimeSpan.FromMilliseconds(10), timeout.Token).ConfigureAwait(true);
        }
    }
}
