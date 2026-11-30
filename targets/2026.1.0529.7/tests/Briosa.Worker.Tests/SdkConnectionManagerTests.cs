using Briosa.Worker.Control;
using Briosa.Worker.Sdk;
using Briosa.Worker.Testing;

namespace Briosa.Worker.Tests;

public sealed class SdkConnectionManagerTests
{
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ConnectRemainsUnverifiedUntilRedactedProbeSucceeds()
    {
        var plan = new ScriptedSdkPlan()
            .ConnectsSuccessfully(statusCode: 23)
            .Then(ScriptedExecution.Success())
            .Then(ScriptedExecution.Success());
        var manager = CreateManager("sa-lab", plan, maximumAttempts: 3);
        try
        {
            var started = await manager.StartAsync();
            var attached = await manager.ConnectAsync();
            var rejected = await manager.ExecuteAsync(
                new WorkerMpCommand("before-verification", "before-verification", [], []));
            var verified = await manager.VerifyExecutionAsync(VerificationRequests.Unattested);
            var request = await manager.ExecuteAsync(
                new WorkerMpCommand("connected-operation", "connected-operation", [], []));

            Assert.Equal(SdkConnectionState.Disconnected, started.State);
            Assert.Equal("sdk-started", started.DiagnosticCode);
            Assert.Equal(SdkConnectionState.Connected, attached.State);
            Assert.Equal(
                SdkExecutionReadinessState.Unverified,
                attached.ExecutionReadinessState);
            AssertUnavailable(rejected, SdkConnectionState.Connected);
            Assert.Equal(
                SdkExecutionReadinessState.ExecutionReady,
                verified.ExecutionReadinessState);
            Assert.Equal("execution-readiness-verified", verified.DiagnosticCode);
            Assert.Equal(SdkRequestStatus.Completed, request.Status);
            Assert.True(request.Execution!.MpSucceeded);
            Assert.Equal(
                [
                    SdkConnectionManager.VerificationOperationId,
                    SdkConnectionManager.VerificationOperationId,
                    "connected-operation",
                    "connected-operation"
                ],
                plan.Events.Select(item => item.OperationId));
            Assert.DoesNotContain(
                manager.History,
                snapshot => snapshot.DiagnosticCode.Contains(
                    "scripted-output",
                    StringComparison.Ordinal));
            Assert.Equal(["sa-lab"], plan.ConnectionHosts);
            Assert.Equal(1, plan.AdapterCreationCount);
            Assert.Equal(1, plan.MaximumActiveAdapterCount);
            Assert.Equal(ApartmentState.STA, plan.AdapterApartmentState);
        }
        finally
        {
            await manager.DisposeAsync();
        }

        Assert.Equal(1, plan.AdapterDisposalCount);
        Assert.Equal(ApartmentState.STA, plan.AdapterDisposalApartmentState);
    }

    [Fact]
    public async Task WorkIsRejectedWhileVerificationIsInProgress()
    {
        using var gate = new ManualResetEventSlim();
        var plan = new ScriptedSdkPlan()
            .ConnectsSuccessfully()
            .Then(ScriptedExecution.Hang(gate));
        await using var manager = CreateManager("localhost", plan, maximumAttempts: 1);
        await manager.StartAsync();
        await manager.ConnectAsync();

        var verification = manager.VerifyExecutionAsync(VerificationRequests.Unattested);
        try
        {
            Assert.True(SpinWait.SpinUntil(
                () => manager.Current.ExecutionReadinessState ==
                    SdkExecutionReadinessState.Verifying,
                TimeSpan.FromSeconds(2)));

            var rejected = await manager.ExecuteAsync(
                new WorkerMpCommand("while-verifying", "while-verifying", [], []));
            AssertUnavailable(rejected, SdkConnectionState.Connected);
        }
        finally
        {
            gate.Set();
        }

        Assert.Equal(
            SdkExecutionReadinessState.ExecutionReady,
            (await verification).ExecutionReadinessState);
    }

    [Fact]
    public async Task ConcurrentVerificationUsesTheFirstProbeResult()
    {
        using var release = new ManualResetEventSlim();
        var plan = new ScriptedSdkPlan().Then(ScriptedExecution.Hang(release));
        await using var manager = CreateManager("localhost", plan, maximumAttempts: 1);
        await manager.StartAsync();
        await manager.ConnectAsync();

        var first = manager.VerifyExecutionAsync(VerificationRequests.Unattested);
        Task<SdkConnectionSnapshot> second;
        try
        {
            Assert.Equal(SdkExecutionReadinessState.Verifying, manager.Current.ExecutionReadinessState);
            second = manager.VerifyExecutionAsync(VerificationRequests.Unattested);
            Assert.False(second.IsCompleted);
        }
        finally
        {
            release.Set();
        }

        var results = await Task.WhenAll(first, second).WaitAsync(HangGuard);
        Assert.Equal(SdkExecutionReadinessState.ExecutionReady, results[0].ExecutionReadinessState);
        Assert.Same(results[0], results[1]);
        var call = Assert.Single(plan.Events, item => item.Phase == ScriptedCallPhase.Started);
        Assert.Equal(SdkConnectionManager.VerificationOperationId, call.OperationId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkWaitingForTheGateObservesTheLivenessFault(bool verified)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var plan = new ScriptedSdkPlan
        {
            GetLiveness = () =>
            {
                entered.SetResult();
                release.Wait();
                return SdkLivenessStatus.ProcessExited;
            }
        };
        await using var manager = CreateManager("localhost", plan, maximumAttempts: 1);
        await manager.StartAsync();
        await manager.ConnectAsync();
        if (verified)
        {
            await manager.VerifyExecutionAsync(VerificationRequests.Unattested);
        }

        var liveness = manager.ProbeLivenessAsync();
        try
        {
            await entered.Task.WaitAsync(HangGuard);
            if (verified)
            {
                var execute = manager.ExecuteAsync(new WorkerMpCommand("after-liveness", "After liveness", [], []));
                Assert.False(execute.IsCompleted);
                release.Set();
                var rejected = await execute.WaitAsync(HangGuard);
                AssertUnavailable(rejected, SdkConnectionState.Faulted);
                Assert.Equal(WorkerConnectionFailure.ProcessExited, rejected.Connection.Failure);
            }
            else
            {
                var verify = manager.VerifyExecutionAsync(VerificationRequests.Unattested);
                Assert.False(verify.IsCompleted);
                release.Set();
                Assert.Same(await liveness.WaitAsync(HangGuard), await verify.WaitAsync(HangGuard));
            }
        }
        finally
        {
            release.Set();
        }

        var faulted = await liveness.WaitAsync(HangGuard);
        Assert.Same(faulted, manager.Current);
        Assert.Equal(SdkConnectionState.Faulted, faulted.State);
        Assert.Equal(WorkerConnectionFailure.ProcessExited, faulted.Failure);
        Assert.Equal(verified ? 1 : 0, plan.Events.Count(item => item.Phase == ScriptedCallPhase.Started));
    }

    [Theory]
    [InlineData("execute-rejected", "execution-readiness-probe-rejected")]
    [InlineData("mp-failure", "execution-readiness-probe-mp-failed")]
    [InlineData("malformed-output", "execution-readiness-probe-output-invalid")]
    [InlineData("adapter-failure", "execution-readiness-probe-failed")]
    public async Task FailedProbeRequiresOperatorRecovery(
        string behavior,
        string expectedDiagnosticCode)
    {
        var execution = behavior switch
        {
            "execute-rejected" => ScriptedExecution.ExecuteRejected(),
            "mp-failure" => ScriptedExecution.MpFailure(),
            "malformed-output" => ScriptedExecution.MalformedOutput(),
            "adapter-failure" => ScriptedExecution.Crash(),
            _ => throw new ArgumentOutOfRangeException(nameof(behavior))
        };
        var plan = new ScriptedSdkPlan()
            .ConnectsSuccessfully()
            .Then(execution);
        await using var manager = CreateManager("localhost", plan, maximumAttempts: 1);
        await manager.StartAsync();
        await manager.ConnectAsync();

        var connection = await manager.VerifyExecutionAsync(VerificationRequests.Unattested);
        var rejected = await manager.ExecuteAsync(new WorkerMpCommand("after-failed-probe", "after-failed-probe", [], []));

        Assert.Equal(
            SdkExecutionReadinessState.OperatorRecoveryRequired,
            connection.ExecutionReadinessState);
        Assert.Equal(expectedDiagnosticCode, connection.DiagnosticCode);
        AssertUnavailable(rejected, SdkConnectionState.Connected);
    }

    [Fact]
    public async Task WorkIsRejectedWithStableOutcomeInEveryNonConnectedState()
    {
        using var gate = new ManualResetEventSlim();
        var failedConnection = new SdkConnectionResult(
            SdkConnectionStatus.Unavailable,
            StatusCode: 17,
            "scripted-connection-failure");
        var plan = new ScriptedSdkPlan().DelaysConnection(gate, failedConnection);
        var manager = CreateManager("localhost", plan, maximumAttempts: 1);
        try
        {
            await manager.StartAsync();
            AssertUnavailable(
                await manager.ExecuteAsync(new WorkerMpCommand("while-disconnected", "while-disconnected", [], [])),
                SdkConnectionState.Disconnected);

            var connecting = manager.ConnectAsync();
            Assert.True(SpinWait.SpinUntil(
                () => manager.Current.State == SdkConnectionState.Connecting &&
                    plan.ConnectionCallCount == 1,
                TimeSpan.FromSeconds(2)));
            AssertUnavailable(
                await manager.ExecuteAsync(new WorkerMpCommand("while-connecting", "while-connecting", [], [])),
                SdkConnectionState.Connecting);

            gate.Set();
            var faulted = await connecting;
            Assert.Equal(SdkConnectionState.Faulted, faulted.State);
            AssertUnavailable(
                await manager.ExecuteAsync(new WorkerMpCommand("while-faulted", "while-faulted", [], [])),
                SdkConnectionState.Faulted);

            await manager.DisposeAsync();
            AssertUnavailable(
                await manager.ExecuteAsync(new WorkerMpCommand("while-stopping", "while-stopping", [], [])),
                SdkConnectionState.Stopping);
            Assert.Empty(plan.Events);
        }
        finally
        {
            gate.Set();
            await manager.DisposeAsync();
        }
    }

    [Fact]
    public async Task OnlyReviewedTransientStatusCodesAreRetried()
    {
        var plan = new ScriptedSdkPlan()
            .FailsConnection(statusCode: 11)
            .ConnectsSuccessfully(statusCode: 0);
        await using var manager = CreateManager(
            "192.0.2.10",
            plan,
            maximumAttempts: 3,
            transientStatusCodes: [11]);

        await manager.StartAsync();
        var connection = await manager.ConnectAsync();

        Assert.Equal(SdkConnectionState.Connected, connection.State);
        Assert.Equal(SdkExecutionReadinessState.Unverified, connection.ExecutionReadinessState);
        Assert.Equal(2, connection.Attempt);
        Assert.Equal(2, plan.ConnectionCallCount);
    }

    [Fact]
    public async Task UnknownConnectionStatusFailsClosedWithoutRetrying()
    {
        var plan = new ScriptedSdkPlan()
            .FailsConnection(statusCode: 31)
            .ConnectsSuccessfully(statusCode: 0);
        await using var manager = CreateManager("localhost", plan, maximumAttempts: 3);

        await manager.StartAsync();
        var connection = await manager.ConnectAsync();

        Assert.Equal(SdkConnectionState.Faulted, connection.State);
        Assert.Equal(31, connection.StatusCode);
        Assert.Equal(1, connection.Attempt);
        Assert.Equal(1, plan.ConnectionCallCount);
    }

    [Fact]
    public async Task FaultedConnectionRequiresAnExplicitNewCycle()
    {
        var plan = new ScriptedSdkPlan()
            .FailsConnection(statusCode: 31)
            .ConnectsSuccessfully(statusCode: 0);
        await using var manager = CreateManager("localhost", plan, maximumAttempts: 2);

        await manager.StartAsync();
        var firstCycle = await manager.ConnectAsync();
        var secondCycle = await manager.ConnectAsync();

        Assert.Equal(SdkConnectionState.Faulted, firstCycle.State);
        Assert.Equal(SdkConnectionState.Connected, secondCycle.State);
        Assert.Equal(SdkExecutionReadinessState.Unverified, secondCycle.ExecutionReadinessState);
        Assert.Equal(2, plan.ConnectionCallCount);
    }

    [Fact]
    public async Task ConcurrentConnectCallersShareOneUnverifiedConnectionOwner()
    {
        using var gate = new ManualResetEventSlim();
        var connected = new SdkConnectionResult(SdkConnectionStatus.Connected, 0, null);
        var plan = new ScriptedSdkPlan().DelaysConnection(gate, connected);
        await using var manager = CreateManager("localhost", plan, maximumAttempts: 1);

        await manager.StartAsync();
        var first = manager.ConnectAsync();
        Assert.True(SpinWait.SpinUntil(
            () => manager.Current.State == SdkConnectionState.Connecting &&
                plan.ConnectionCallCount == 1,
            TimeSpan.FromSeconds(2)));
        var second = manager.ConnectAsync();

        Assert.False(second.IsCompleted);
        gate.Set();
        var results = await Task.WhenAll(first, second);

        Assert.All(results, item =>
        {
            Assert.Equal(SdkConnectionState.Connected, item.State);
            Assert.Equal(
                SdkExecutionReadinessState.Unverified,
                item.ExecutionReadinessState);
        });
        Assert.Equal(1, plan.ConnectionCallCount);
        Assert.Equal(1, plan.AdapterCreationCount);
    }

    [Fact]
    public async Task AdapterActivationFailureIsNotRetriedWithoutReviewedEvidence()
    {
        var activations = 0;
        await using var manager = new SdkConnectionManager(
            "localhost",
            new SdkConnectionPolicy(maximumAttempts: 2, retryDelay: TimeSpan.Zero),
            () =>
            {
                Interlocked.Increment(ref activations);
                throw new InvalidOperationException("scripted activation failure");
            });

        var connection = await manager.StartAsync();

        Assert.Equal(SdkConnectionState.Faulted, connection.State);
        Assert.Equal(0, connection.Attempt);
        Assert.Equal("sdk-client-activation-failed", connection.DiagnosticCode);
        Assert.Equal(WorkerConnectionFailure.ActivationFailed, connection.Failure);
        Assert.Equal(1, activations);
    }

    private static SdkConnectionManager CreateManager(
        string host,
        ScriptedSdkPlan plan,
        int maximumAttempts,
        IEnumerable<int>? transientStatusCodes = null) =>
        new(
            host,
            new SdkConnectionPolicy(
                maximumAttempts,
                TimeSpan.Zero,
                transientStatusCodes),
            plan.CreateSdk);

    private static void AssertUnavailable(
        SdkRequestResult result,
        SdkConnectionState expectedState)
    {
        Assert.Equal(SdkRequestStatus.Unavailable, result.Status);
        Assert.Null(result.Execution);
        Assert.Equal(SdkConnectionManager.NotReadyDiagnosticCode, result.DiagnosticCode);
        Assert.Equal(expectedState, result.Connection.State);
    }
}
