using System.Text.Json.Nodes;
using Briosa.Cli.Engine;
using Briosa.Server.Services;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Action = Briosa.Cli.Engine.ApplicationLifecycleAction;
using Kind = Briosa.SpatialAnalyzerLifecycleFailureKind;
using Guidance = Briosa.LifecycleRecoveryGuidance;

namespace Briosa.Server.Tests;

[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task",
    Justification = "Tests retain xUnit synchronization behavior.")]
public sealed partial class SpatialAnalyzerLifecycleCoordinatorTests
{
    private const string LaunchMethod = "/briosa.SpatialAnalyzerLifecycle/LaunchSpatialAnalyzer";
    private const string CloseMethod = "/briosa.SpatialAnalyzerLifecycle/CloseOwnedSpatialAnalyzer";

    [Theory]
    [InlineData("running", StatusCode.FailedPrecondition, Kind.StateConflict, Guidance.RefreshState, "spatial-analyzer-already-running")]
    [InlineData("ambiguous", StatusCode.FailedPrecondition, Kind.ApplicationAmbiguous, Guidance.RefreshState, "spatial-analyzer-already-running")]
    [InlineData("sdk", StatusCode.FailedPrecondition, Kind.StateConflict, Guidance.StopSdkFirst, "sdk-state-prevents-spatial-analyzer-launch")]
    [InlineData("relative-job", StatusCode.InvalidArgument, Kind.Validation, Guidance.RefreshState, "spatial-analyzer-job-file-invalid")]
    [InlineData("missing-job", StatusCode.NotFound, Kind.LaunchFailed, Guidance.CorrectEnvironment, "spatial-analyzer-job-file-not-found")]
    [InlineData("instrument", StatusCode.InvalidArgument, Kind.Validation, Guidance.RefreshState, "spatial-analyzer-instrument-name-invalid")]
    [InlineData("missing-executable", StatusCode.NotFound, Kind.LaunchFailed, Guidance.CorrectEnvironment, "spatial-analyzer-installation-not-found")]
    [InlineData("installation", StatusCode.FailedPrecondition, Kind.LaunchFailed, Guidance.CorrectEnvironment, "spatial-analyzer-installation-not-found")]
    [InlineData("installation", StatusCode.FailedPrecondition, Kind.LaunchFailed, Guidance.CorrectEnvironment, "spatial-analyzer-installation-ambiguous")]
    [InlineData("installation", StatusCode.FailedPrecondition, Kind.LaunchFailed, Guidance.CorrectEnvironment, "spatial-analyzer-executable-invalid")]
    [InlineData("installation", StatusCode.FailedPrecondition, Kind.LaunchFailed, Guidance.CorrectEnvironment, "spatial-analyzer-file-version-mismatch")]
    [InlineData("recheck", StatusCode.FailedPrecondition, Kind.LaunchFailed, Guidance.CorrectEnvironment, "spatial-analyzer-executable-invalid")]
    [InlineData("start-failure", StatusCode.Unavailable, Kind.LaunchFailed, Guidance.CorrectEnvironment, "spatial-analyzer-launch-failed", true)]
    [InlineData("early-exit", StatusCode.Unavailable, Kind.LaunchFailed, Guidance.CorrectEnvironment, "spatial-analyzer-exited-during-startup", true)]
    public async Task LaunchErrorsComeFromTheRealCoordinator(string scenario, StatusCode status, Kind kind,
        Guidance guidance, string code, bool attempted = false)
    {
        using var executable = TemporaryFile.Create();
        var absent = executable.Path + ".absent";
        var platform = new FakeProcessPlatform
        {
            ExitAtStart = scenario == "early-exit",
            Starting = scenario == "start-failure" ? () => throw new InvalidOperationException("Fake start failure.") : null
        };
        if (scenario is "running" or "ambiguous")
        {
            platform.Observations.Add(new(new SpatialAnalyzerProcessIdentity(41, 4200)));
            if (scenario == "ambiguous")
            {
                platform.Observations.Add(new(new SpatialAnalyzerProcessIdentity(42, 4201)));
            }
        }

        var sdk = new FakeSdkStateProvider(scenario == "sdk" ? SpatialAnalyzerSdkState.Recovering : SpatialAnalyzerSdkState.Stopped);
        using var coordinator = CreateCoordinator(scenario == "missing-executable" ? absent : executable.Path, platform,
            sdk, installationDiagnostic: scenario == "installation" ? code : null, requireInstalledIdentity: scenario == "recheck");
        await using var host = await GrpcTestHost.StartApplicationLifecycleAsync(coordinator);
        var client = new SpatialAnalyzerLifecycle.SpatialAnalyzerLifecycleClient(host.Channel);
        var request = scenario switch
        {
            "relative-job" => new LaunchSpatialAnalyzerRequest { JobFilePath = "relative" },
            "missing-job" => new LaunchSpatialAnalyzerRequest { JobFilePath = absent },
            "instrument" => new LaunchSpatialAnalyzerRequest { QuickStartInstrumentName = " " },
            _ => new LaunchSpatialAnalyzerRequest()
        };

        var rpc = await ApplicationFailureAsync(client.LaunchSpatialAnalyzerAsync(request));
        var error = AssertApplicationError(Action.Launch, rpc, status, kind, guidance, code);
        var contradictoryInput = request.InitialContentCase != LaunchSpatialAnalyzerRequest.InitialContentOneofCase.None;
        var result = await AssertApplicationResultAsync(Action.Launch, 0, rpc.StatusCode, error,
            contradictoryInput ? 16 : attempted ? 14 : 13,
            contradictoryInput ? "unknown" : attempted ? "accepted" : "not_accepted",
            contradictoryInput ? "unknown" : attempted ? "ended" : null, "not_reached");
        Assert.Equal(attempted ? 1 : 0, platform.Starts);
        Assert.Contains($" ({(contradictoryInput ? "lifecycle-evidence-conflict" : code)})", result.CliError, StringComparison.Ordinal);

        var modified = error.Clone();
        modified.DiagnosticCode = "unlisted-refusal-code";
        var unknown = await AssertApplicationResultAsync(Action.Launch, 0, rpc.StatusCode, modified, 16, "unknown", "unknown", "not_reached");
        Assert.Contains(" (server-diagnostic)", unknown.CliError, StringComparison.Ordinal);
        Assert.Contains(" (server-diagnostic)", unknown.McpError, StringComparison.Ordinal);

        if (!contradictoryInput)
        {
            var conflicting = error.Clone();
            conflicting.State = scenario switch
            {
                "running" or "ambiguous" => WithoutApplication(),
                "sdk" => new SpatialAnalyzerLifecycleState
                {
                    ApplicationState = SpatialAnalyzerApplicationState.Starting,
                    Ownership = SpatialAnalyzerOwnership.None,
                    ApplicationGeneration = 1,
                    StateRevision = 2,
                    DiagnosticCode = "spatial-analyzer-starting"
                },
                _ => WithOwnedApplication(1)
            };
            var effect = conflicting.State.Ownership == SpatialAnalyzerOwnership.ServerLaunched ? "reached" : "not_reached";
            var conflict = await AssertApplicationResultAsync(Action.Launch, 0, rpc.StatusCode, conflicting,
                16, "unknown", "unknown", effect);
            AssertConflictWithObservation(conflict.Result, conflicting.State);
        }
    }

    [Theory]
    [InlineData("required", StatusCode.InvalidArgument, Kind.Validation, Guidance.RefreshState, "application-generation-required", "not_reached")]
    [InlineData("stale", StatusCode.Aborted, Kind.StateConflict, Guidance.RefreshState, "application-generation-stale", "not_reached")]
    [InlineData("stale-absent", StatusCode.Aborted, Kind.StateConflict, Guidance.RefreshState, "application-generation-stale", "reached")]
    [InlineData("external", StatusCode.FailedPrecondition, Kind.NotOwned, Guidance.None, "spatial-analyzer-not-owned", "not_reached")]
    [InlineData("exited", StatusCode.FailedPrecondition, Kind.NotOwned, Guidance.None, "spatial-analyzer-not-owned", "reached")]
    [InlineData("sdk", StatusCode.FailedPrecondition, Kind.SdkNotStopped, Guidance.StopSdkFirst, "sdk-must-be-stopped-first", "not_reached")]
    [InlineData("close-attempt", StatusCode.FailedPrecondition, Kind.StateConflict, Guidance.RefreshState, "spatial-analyzer-close-not-accepted", "not_reached")]
    public async Task CloseErrorsDistinguishPreconditionsFromAnAttemptAndReadTheGoal(string scenario, StatusCode status,
        Kind kind, Guidance guidance, string code, string effect)
    {
        using var executable = TemporaryFile.Create();
        var platform = new FakeProcessPlatform();
        var sdk = new FakeSdkStateProvider(SpatialAnalyzerSdkState.Stopped);
        using var coordinator = CreateCoordinator(executable.Path, platform, sdk);
        var expected = 1;
        FakeOwnedProcess? process = null;
        if (scenario == "external")
        {
            platform.Observations.Add(new(new SpatialAnalyzerProcessIdentity(41, 4200)));
            expected = (await coordinator.GetCurrentAsync(CancellationToken.None)).ApplicationGeneration;
        }
        else if (scenario != "stale-absent")
        {
            var launched = await coordinator.LaunchAsync(new LaunchSpatialAnalyzerRequest(), CancellationToken.None);
            expected = scenario switch
            {
                "required" => 0,
                "stale" => launched.ApplicationGeneration + 1,
                _ => launched.ApplicationGeneration
            };
            process = Assert.IsType<FakeOwnedProcess>(platform.StartedProcess);
            if (scenario == "exited")
            {
                process.Exit();
            }

            process.AcceptClose = scenario != "close-attempt";
        }

        if (scenario == "sdk")
        {
            sdk.Set(SpatialAnalyzerSdkState.Running);
        }

        await using var host = await GrpcTestHost.StartApplicationLifecycleAsync(coordinator);
        var client = new SpatialAnalyzerLifecycle.SpatialAnalyzerLifecycleClient(host.Channel);
        var rpc = await ApplicationFailureAsync(client.CloseOwnedSpatialAnalyzerAsync(
            new CloseOwnedSpatialAnalyzerRequest { ExpectedApplicationGeneration = expected }));
        var error = AssertApplicationError(Action.Close, rpc, status, kind, guidance, code);
        var attempted = scenario == "close-attempt";
        var required = scenario == "required";
        var publicGeneration = int.Max(1, expected);
        var envelope = await AssertApplicationResultAsync(Action.Close, publicGeneration, rpc.StatusCode, error,
            required ? 16 : attempted ? 14 : 13, required ? "unknown" : attempted ? "accepted" : "not_accepted",
            required ? "unknown" : attempted ? "ended" : null, effect);
        Assert.Equal(attempted, process?.CloseRequested ?? false);
        Assert.Equal(0, process?.CloseDeliveries ?? 0);
        if (attempted)
        {
            Assert.Contains("The server's normal close attempt failed.", Guide(envelope.Result));
        }

        var otherGuidance = error.Clone();
        otherGuidance.RecoveryGuidance = guidance == Guidance.None ? Guidance.RefreshState : Guidance.None;
        var unknown = await AssertApplicationResultAsync(Action.Close, publicGeneration, rpc.StatusCode, otherGuidance,
            16, "unknown", "unknown", effect);
        Assert.DoesNotContain("The server's normal close attempt failed.", Guide(unknown.Result));
        await AssertApplicationResultAsync(Action.Close, publicGeneration, StatusCode.Internal, error, 16, "unknown", "unknown", effect);

        var conflicting = error.Clone();
        conflicting.State = scenario is "sdk" or "close-attempt" ? WithoutApplication() : WithOwnedApplication(publicGeneration);
        var conflict = await AssertApplicationResultAsync(Action.Close, publicGeneration, rpc.StatusCode, conflicting,
            16, "unknown", "unknown", scenario is "sdk" or "close-attempt" ? "reached" : "not_reached");
        AssertConflictWithObservation(conflict.Result, conflicting.State);
        if (scenario == "stale")
        {
            foreach (var trailer in new[] { SdkLifecycleResult.ErrorTrailer, BridgeContract.OperationErrorTrailer })
            {
                var foreign = await AssertApplicationResultAsync(Action.Close, expected, rpc.StatusCode, error,
                    16, "unknown", "unknown", effect, foreignTrailer: trailer);
                AssertConflictWithObservation(foreign.Result, error.State);
            }
        }
    }

    [Fact]
    public async Task BusyErrorsBelongToThisAttemptWhileAnEarlierCloseWorks()
    {
        using var executable = TemporaryFile.Create();
        var platform = new FakeProcessPlatform();
        using var coordinator = CreateCoordinator(executable.Path, platform, shutdownTimeout: HangGuard);
        var launched = await coordinator.LaunchAsync(new LaunchSpatialAnalyzerRequest(), CancellationToken.None);
        var process = Assert.IsType<FakeOwnedProcess>(platform.StartedProcess);
        process.ExitOnClose = false;
        var expected = launched.ApplicationGeneration;
        var closing = coordinator.CloseOwnedAsync(expected, CancellationToken.None);
        try
        {
            await process.CloseWaitStarted.Task.WaitAsync(HangGuard);
            await using var host = await GrpcTestHost.StartApplicationLifecycleAsync(coordinator);
            var client = new SpatialAnalyzerLifecycle.SpatialAnalyzerLifecycleClient(host.Channel);
            var launch = await ApplicationFailureAsync(client.LaunchSpatialAnalyzerAsync(new LaunchSpatialAnalyzerRequest()));
            var close = await ApplicationFailureAsync(client.CloseOwnedSpatialAnalyzerAsync(
                new CloseOwnedSpatialAnalyzerRequest { ExpectedApplicationGeneration = expected }));
            foreach (var (action, rpc) in new[] { (Action.Launch, launch), (Action.Close, close) })
            {
                var error = AssertApplicationError(action, rpc, StatusCode.Aborted, Kind.StateConflict,
                    Guidance.RefreshState, "application-lifecycle-transition-in-progress");
                Assert.Equal(SpatialAnalyzerApplicationState.Closing, error.State.ApplicationState);
                await AssertApplicationResultAsync(action, expected, rpc.StatusCode, error, 13, "not_accepted", null, "not_reached");
            }

            Assert.Equal(1, platform.Starts);
            Assert.Equal(1, process.CloseDeliveries);
        }
        finally
        {
            process.Exit();
            var closed = await closing.WaitAsync(HangGuard);
            Assert.Equal(SpatialAnalyzerApplicationState.NotRunning, closed.ApplicationState);
        }
    }

    [Theory]
    [InlineData(true, false, SpatialAnalyzerApplicationState.Exited)]
    [InlineData(false, false, SpatialAnalyzerApplicationState.Running)]
    [InlineData(false, true, SpatialAnalyzerApplicationState.Closing)]
    public async Task CloseBoundRechecksTheRequestedProcess(bool exited, bool dropWindow, SpatialAnalyzerApplicationState state)
    {
        using var executable = TemporaryFile.Create();
        var platform = new FakeProcessPlatform();
        using var coordinator = CreateCoordinator(executable.Path, platform, shutdownTimeout: TimeSpan.FromMilliseconds(100));
        var launched = await coordinator.LaunchAsync(new LaunchSpatialAnalyzerRequest(), CancellationToken.None);
        var process = Assert.IsType<FakeOwnedProcess>(platform.StartedProcess);
        process.ExitOnClose = false;
        process.ExitOnWaitCancellation = exited;
        process.DropWindowOnClose = dropWindow;
        var expected = launched.ApplicationGeneration;

        await using var host = await GrpcTestHost.StartApplicationLifecycleAsync(coordinator);
        var client = new SpatialAnalyzerLifecycle.SpatialAnalyzerLifecycleClient(host.Channel);
        var rpc = await ApplicationFailureAsync(client.CloseOwnedSpatialAnalyzerAsync(
            new CloseOwnedSpatialAnalyzerRequest { ExpectedApplicationGeneration = expected }));
        var error = AssertApplicationError(Action.Close, rpc, StatusCode.DeadlineExceeded, Kind.Timeout,
            Guidance.RefreshState, "spatial-analyzer-shutdown-timeout");
        Assert.Equal(state, error.State.ApplicationState);
        Assert.Equal(expected, error.State.ApplicationGeneration);
        Assert.Equal(1, process.CloseDeliveries);
        var envelope = await AssertApplicationResultAsync(Action.Close, expected, rpc.StatusCode, error, exited ? 14 : 15,
            "accepted", exited ? "ended" : "server_stopped_waiting", exited ? "reached" : "unknown");
        const string noExit = "The server's close request returned true. The server stopped waiting without observing exit.";
        Assert.Equal(!exited, Guide(envelope.Result).Contains(noExit, StringComparer.Ordinal));
        var other = await AssertApplicationResultAsync(Action.Close, expected + 1, rpc.StatusCode, error, 15,
            "accepted", "server_stopped_waiting", "unknown");
        Assert.Contains(noExit, Guide(other.Result));
        var absent = error.Clone();
        absent.State = WithoutApplication();
        var absentResult = await AssertApplicationResultAsync(Action.Close, expected, rpc.StatusCode, absent, 15,
            "accepted", "server_stopped_waiting", "unknown");
        Assert.Contains(noExit, Guide(absentResult.Result));

        var future = error.Clone();
        future.DiagnosticCode = "future-bound";
        var futureResult = await AssertApplicationResultAsync(Action.Close, expected, rpc.StatusCode, future, exited ? 14 : 15,
            "accepted", exited ? "ended" : "server_stopped_waiting", exited ? "reached" : "unknown");
        Assert.Contains(" (server-diagnostic)", futureResult.CliError, StringComparison.Ordinal);
        Assert.Contains(" (server-diagnostic)", futureResult.McpError, StringComparison.Ordinal);
        Assert.Equal(!exited, Guide(futureResult.Result).Contains(noExit, StringComparer.Ordinal));
    }

    [Fact]
    public async Task LaunchBoundReportsItsLastObservationAndReleasesTheGate()
    {
        using var executable = TemporaryFile.Create();
        var platform = new FakeProcessPlatform { WindowReadyAtStart = false };
        var clock = new HeartbeatTestClock();
        using var coordinator = CreateCoordinator(executable.Path, platform, timeProvider: clock, startupTimeout: ApplicationStartupTimeout);
        using var expiry = new LaunchBoundExpiry(clock);
        await using var host = await GrpcTestHost.StartApplicationLifecycleAsync(coordinator);
        var client = new SpatialAnalyzerLifecycle.SpatialAnalyzerLifecycleClient(host.Channel);
        var launching = ApplicationFailureAsync(client.LaunchSpatialAnalyzerAsync(new LaunchSpatialAnalyzerRequest()));
        await clock.FireNextAsync(ApplicationStartupTimeout);
        var rpc = await launching;
        var error = AssertApplicationError(Action.Launch, rpc, StatusCode.DeadlineExceeded, Kind.Timeout,
            Guidance.RefreshState, "spatial-analyzer-startup-timeout");
        Assert.Equal(SpatialAnalyzerApplicationState.Starting, error.State.ApplicationState);
        var envelope = await AssertApplicationResultAsync(Action.Launch, 0, rpc.StatusCode, error, 15, "accepted",
            "server_stopped_waiting", "not_reached");
        Assert.Contains(Guide(envelope.Result), line => line.Contains("or it may already be ready or have exited", StringComparison.Ordinal));
        var future = error.Clone();
        future.DiagnosticCode = "future-bound";
        var futureResult = await AssertApplicationResultAsync(Action.Launch, 0, rpc.StatusCode, future, 15,
            "accepted", "server_stopped_waiting", "not_reached");
        Assert.Contains(" (server-diagnostic)", futureResult.CliError, StringComparison.Ordinal);
        Assert.Contains(" (server-diagnostic)", futureResult.McpError, StringComparison.Ordinal);
        var conflict = error.Clone();
        conflict.State = WithOwnedApplication(error.State.ApplicationGeneration);
        var conflictResult = await AssertApplicationResultAsync(Action.Launch, 0, rpc.StatusCode, conflict, 16,
            "unknown", "unknown", "reached");
        AssertConflictWithObservation(conflictResult.Result, conflict.State);
        var process = Assert.IsType<FakeOwnedProcess>(platform.StartedProcess);
        Assert.Equal(1, platform.Starts);
        process.WindowReady = true;
        Assert.Equal(SpatialAnalyzerApplicationState.Running,
            (await coordinator.GetCurrentAsync(CancellationToken.None).WaitAsync(HangGuard)).ApplicationState);
    }

    [Theory]
    [InlineData("pre-cancelled", false)]
    [InlineData("pre-cancelled", true)]
    [InlineData("after-handle", false)]
    [InlineData("after-handle", true)]
    [InlineData("detached", false)]
    [InlineData("detached", true)]
    public async Task TypedLaunchCancellationIsClassifiedSeparatelyFromRemoteStatuses(string when, bool deadlinePassed)
    {
        using var executable = TemporaryFile.Create();
        using var caller = new CancellationTokenSource();
        var platform = new FakeProcessPlatform { WindowReadyAtStart = false };
        var clock = new HeartbeatTestClock();
        using var coordinator = CreateCoordinator(executable.Path, platform,
            timeProvider: when == "after-handle" ? new ApplicationWithdrawalClock(caller) : clock,
            startupTimeout: ApplicationStartupTimeout);
        using var expiry = new LaunchBoundExpiry(clock);
        if (when == "pre-cancelled")
        {
            await caller.CancelAsync();
        }

        // A caller that cancels over the wire sees a bare status. This invokes the real
        // service directly to exercise the detail it constructs for audit and local callers.
        var service = new SpatialAnalyzerLifecycleService(coordinator);
        var launch = service.LaunchSpatialAnalyzer(new LaunchSpatialAnalyzerRequest(),
            new InMemoryServerCallContext(LaunchMethod, CallDeadline(deadlinePassed), caller.Token));
        var detached = when == "detached";
        if (detached)
        {
            await clock.WaitForScheduledAsync(ApplicationStartupTimeout);
            await caller.CancelAsync();
        }

        var rpc = await Assert.ThrowsAsync<RpcException>(() => launch.WaitAsync(HangGuard));
        var error = AssertApplicationError(Action.Launch, rpc,
            deadlinePassed ? StatusCode.DeadlineExceeded : StatusCode.Cancelled,
            deadlinePassed ? Kind.CallerDeadlineExceeded : Kind.CallerCancelled,
            detached ? Guidance.RefreshState : Guidance.None,
            detached ? "application-lifecycle-caller-stopped-waiting" : "application-lifecycle-request-withdrawn");
        Assert.Equal(when == "pre-cancelled" ? 0 : 1, platform.Starts);
        Assert.Equal(when == "pre-cancelled" ? SpatialAnalyzerApplicationState.NotRunning : SpatialAnalyzerApplicationState.Starting,
            error.State.ApplicationState);
        if (when != "pre-cancelled")
        {
            Assert.Equal(SpatialAnalyzerOwnership.ServerLaunched, error.State.Ownership);
            Assert.True(error.State.ApplicationGeneration > 0);
        }

        await AssertApplicationResultAsync(Action.Launch, 0, rpc.StatusCode, error, detached ? 15 : 16,
            detached ? "accepted" : "unknown", detached ? "continuing" : "unknown", "not_reached");
        if (detached)
        {
            var process = Assert.IsType<FakeOwnedProcess>(platform.StartedProcess);
            process.WindowReady = true;
            await clock.FireNextAsync();
            Assert.Equal(SpatialAnalyzerApplicationState.Running,
                (await coordinator.GetCurrentAsync(CancellationToken.None).WaitAsync(HangGuard)).ApplicationState);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RemoteCloseInterruptionHasNoTypedEvidenceBeforeOrAfterDelivery(bool delivered, bool deadline)
    {
        using var executable = TemporaryFile.Create();
        var platform = new FakeProcessPlatform();
        using var coordinator = CreateCoordinator(executable.Path, platform, shutdownTimeout: HangGuard);
        var launched = await coordinator.LaunchAsync(new LaunchSpatialAnalyzerRequest(), CancellationToken.None);
        var owned = Assert.IsType<FakeOwnedProcess>(platform.StartedProcess);
        owned.ExitOnClose = false;
        using var caller = new CancellationTokenSource();
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var preDispatchCancellation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrivals = 0;
        await using var host = await GrpcTestHost.StartApplicationLifecycleAsync(coordinator, app =>
            app.Use(async (context, next) =>
            {
                if (context.Request.Path.Value != CloseMethod)
                {
                    await next(context);
                    return;
                }

                Interlocked.Increment(ref arrivals);
                arrived.TrySetResult();
                if (delivered)
                {
                    await next(context);
                    return;
                }

                // Hold the real transport before it hands the call to the service.
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    preDispatchCancellation.TrySetResult();
                }
            }));
        var client = new SpatialAnalyzerLifecycle.SpatialAnalyzerLifecycleClient(host.Channel);
        using var closing = client.CloseOwnedSpatialAnalyzerAsync(
            new CloseOwnedSpatialAnalyzerRequest { ExpectedApplicationGeneration = launched.ApplicationGeneration },
            deadline: deadline ? DateTime.UtcNow.AddSeconds(3) : null, cancellationToken: caller.Token);

        await arrived.Task.WaitAsync(HangGuard);
        if (delivered)
        {
            await owned.CloseWaitStarted.Task.WaitAsync(HangGuard);
        }

        if (!deadline)
        {
            await caller.CancelAsync();
        }

        var rpc = await Assert.ThrowsAsync<RpcException>(() => closing.ResponseAsync.WaitAsync(HangGuard));
        Assert.Equal(deadline ? StatusCode.DeadlineExceeded : StatusCode.Cancelled, rpc.StatusCode);
        Assert.DoesNotContain(rpc.Trailers, entry => entry.Key == ApplicationLifecycleResult.ErrorTrailer);
        await (delivered ? owned.CloseWaitCancelled : preDispatchCancellation).Task.WaitAsync(HangGuard);
        Assert.Equal(1, arrivals);
        Assert.Equal(delivered ? 1 : 0, owned.CloseDeliveries);
        Assert.Equal(delivered, owned.CloseRequested);
        Assert.False(owned.HasExited);
    }

    [Fact]
    public async Task ASecondEligibleProcessIsUnobservedWhileTheServerHoldsItsOwn()
    {
        using var executable = TemporaryFile.Create();
        var platform = new FakeProcessPlatform();
        using var coordinator = CreateCoordinator(executable.Path, platform);
        var launched = await coordinator.LaunchAsync(new LaunchSpatialAnalyzerRequest(), CancellationToken.None);
        var scans = platform.Scans;
        platform.Observations.Add(new(new SpatialAnalyzerProcessIdentity(41, 4200)));

        Assert.Equal(launched, await coordinator.GetCurrentAsync(CancellationToken.None));
        Assert.Equal(scans, platform.Scans);
        Assert.Equal(0, platform.PresenceChecks);
        Assert.Equal(1, platform.Starts);
    }

    private static async Task<RpcException> ApplicationFailureAsync<T>(AsyncUnaryCall<T> call)
    {
        using (call)
        {
            return await Assert.ThrowsAsync<RpcException>(() => call.ResponseAsync.WaitAsync(HangGuard));
        }
    }

    private static SpatialAnalyzerLifecycleError AssertApplicationError(Action action, RpcException rpc, StatusCode status,
        Kind kind, Guidance guidance, string code)
    {
        var (error, malformed) = ApplicationLifecycleResult.ReadError(rpc.Trailers, action);
        Assert.False(malformed);
        Assert.NotNull(error);
        Assert.Equal(status, rpc.StatusCode);
        Assert.Equal(kind, error.Kind);
        Assert.Equal(guidance, error.RecoveryGuidance);
        Assert.Equal(code, error.DiagnosticCode);
        Assert.Equal(code, rpc.Status.Detail);
        return error;
    }

    private static async Task<(JsonObject Result, string CliError, string McpError)> AssertApplicationResultAsync(Action action,
        int generation, StatusCode status, SpatialAnalyzerLifecycleError error, int exitCode, string acceptance,
        string? completion, string effect, string? foreignTrailer = null)
    {
        var close = action == Action.Close;
        var method = close ? CloseMethod : LaunchMethod;
        var trailers = new Metadata { { ApplicationLifecycleResult.ErrorTrailer, error.ToByteArray() } };
        if (foreignTrailer is not null)
        {
            trailers.Add(foreignTrailer, [255]);
        }
        var reply = new CliLifecycleReply(method, generation, new Status(status, error.DiagnosticCode), trailers);
        await using var host = await CliLifecycleReplyHost.StartAsync(reply);
        var cli = await CliLifecycleReplyHost.CliAsync(host.Endpoint, "application-lifecycle",
            close ? "close-owned-spatial-analyzer" : "launch-spatial-analyzer",
            close ? "--expected-application-generation" : null, generation);
        Assert.Equal(exitCode, cli.ExitCode);
        Assert.Equal(method, Assert.Single(reply.Arrivals));
        AssertEmittedFacts(cli.Result);

        var mcp = await CliLifecycleReplyHost.McpAsync(host.Endpoint, "application-lifecycle",
            close ? "briosa_close_owned_spatial_analyzer" : "briosa_launch_spatial_analyzer",
            close ? "expected_application_generation" : null, generation);
        Assert.Equal(new[] { method, method }, reply.Arrivals.ToArray());
        Assert.Equal(exitCode == 13, mcp.IsError);
        Assert.Equal(exitCode is >= 14 and <= 16, mcp.Result["mcp"]!["do_not_retry"]!.GetValue<bool>());
        AssertEmittedFacts(mcp.Result);
        Assert.Equal(Guide(cli.Result), Guide(mcp.Result));
        return (cli.Result, cli.Error, mcp.Error);

        void AssertEmittedFacts(JsonObject envelope)
        {
            var outcome = exitCode switch
            {
                13 => "lifecycle_refused",
                14 => "lifecycle_failed",
                15 => "lifecycle_continuing",
                16 => "lifecycle_outcome_unknown",
                _ => throw new ArgumentOutOfRangeException(nameof(exitCode))
            };
            Assert.Equal(outcome, envelope["outcome"]!.GetValue<string>());
            Assert.Equal(method, envelope["transport"]!["method"]!.GetValue<string>());
            var facts = envelope["data"]!["request"]!.AsObject();
            Assert.True(facts["request_sent"]!.GetValue<bool>());
            Assert.Equal(acceptance, facts["acceptance"]!.GetValue<string>());
            Assert.Equal(completion, facts["completion"]?.GetValue<string>());
            Assert.Equal(effect, facts["effect"]!.GetValue<string>());
            Assert.Null(envelope["execution"]);
            Assert.Null(envelope["failure"]!["kind"]);
        }
    }

    private static string[] Guide(JsonObject result) =>
        result["guidance"]!.AsArray().Select(line => line!.GetValue<string>()).ToArray();

    private static void AssertConflictWithObservation(JsonObject result, SpatialAnalyzerLifecycleState state)
    {
        Assert.Equal("lifecycle-evidence-conflict", result["failure"]!["diagnostic_code"]!.GetValue<string>());
        Assert.Equal(state.StateRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
            result["data"]!["spatial_analyzer_state"]!["state_revision"]!.GetValue<string>());
    }

    private static SpatialAnalyzerLifecycleState WithoutApplication() => new()
    {
        ApplicationState = SpatialAnalyzerApplicationState.NotRunning,
        Ownership = SpatialAnalyzerOwnership.None,
        StateRevision = 2,
        DiagnosticCode = "spatial-analyzer-not-running"
    };

    private static SpatialAnalyzerLifecycleState WithOwnedApplication(int generation) => new()
    {
        ApplicationState = SpatialAnalyzerApplicationState.Running,
        Ownership = SpatialAnalyzerOwnership.ServerLaunched,
        ApplicationGeneration = generation,
        StateRevision = 2,
        DiagnosticCode = "spatial-analyzer-running"
    };

    private sealed class ApplicationWithdrawalClock(CancellationTokenSource caller) : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            caller.Cancel();
            throw new OperationCanceledException("Fake startup timer cancelled after process handle capture.");
        }
    }
}
