using System.Collections.Concurrent;
using Briosa.Server.Operations;
using Briosa.Server.Services;
using Briosa.Server.Workers;
using Briosa.Worker.Control;
using Microsoft.Extensions.Logging;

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
    [InlineData("execution")]
    [InlineData("execution-ready")]
    [InlineData("interaction-mode")]
    public async Task BlankReplyDiagnosticsKeepTheRetrievedResult(string path)
    {
        var process = new ScriptedWorkerProcess
        {
            TransformReply = reply => reply.ExecutionResponse is { } response
                ? RoundTrip(reply, path == "execution-ready"
                    ? new(response.Status, new WorkerMpResultAvailable(2, durationMilliseconds: 1, outputs: [],
                        diagnosticCode: " "), response.Connection, DiagnosticCode: "")
                    : new(response.Status, response.Execution, Contradict(response.Connection, "readiness"),
                        DiagnosticCode: ""))
                : reply
        };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process, new HeartbeatTestClock(),
            interactionMode: path == "interaction-mode"
                ? SpatialAnalyzerInteractionMode.Silent : SpatialAnalyzerInteractionMode.Unchanged);

        var started = await supervisor.StartAsync().WaitAsync(HangGuard);

        if (path == "interaction-mode")
        {
            Assert.False(started.Succeeded);
            Assert.Equal(WorkerLifecycleFailure.ReadinessFailed, started.Snapshot.LifecycleFailure);
            Assert.Equal("execution-readiness-control-failed", started.Snapshot.DiagnosticCode);
            Assert.DoesNotContain(supervisor.History, snapshot => snapshot.ReadyForExecution);
        }
        else
        {
            Assert.True(started.Succeeded);
            var outcome = await supervisor.ExecuteAsync(Command).WaitAsync(HangGuard);
            Assert.Equal(WorkerExecutionStatus.Completed, outcome.Status);
            Assert.Equal(WorkerExecutionDisposition.Completed, outcome.ExecutionDisposition);
            Assert.Equal(2, outcome.Execution?.MpResultCode);
            Assert.Equal("worker-execution-completed", outcome.DiagnosticCode);
        }

        if (path == "execution-ready")
        {
            // A healthy reply keeps its generation running.
            Assert.True(supervisor.Current.ReadyForExecution);
            Assert.Null(supervisor.Current.LastIncident);
            Assert.False(process.HasExited);
            return;
        }

        Assert.Equal(WorkerLifecycleState.Degraded, supervisor.Current.State);
        Assert.Equal(WorkerExecutionDisposition.Completed, supervisor.Current.LastIncident?.ExecutionDisposition);
        Assert.False(supervisor.Current.AdmissionOpen);
        Assert.True(process.HasExited);
    }

    [Fact]
    public async Task UnexpectedInteractionModeFailureQuarantinesTheGeneration()
    {
        var process = new ScriptedWorkerProcess
        {
            TransformReply = reply => reply.Kind == WorkerControlMessageKind.ExecutionResult
                ? throw new NotSupportedException("Scripted unexpected failure.")
                : reply
        };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(
            process, new HeartbeatTestClock(), interactionMode: SpatialAnalyzerInteractionMode.Silent);

        var result = await supervisor.StartAsync().WaitAsync(HangGuard);

        Assert.False(result.Succeeded);
        Assert.Equal(WorkerLifecycleState.Degraded, supervisor.Current.State);
        Assert.Equal(WorkerLifecycleFailure.ReadinessFailed, result.Snapshot.LifecycleFailure);
        Assert.Equal("execution-readiness-control-failed", result.Snapshot.DiagnosticCode);
        Assert.Equal(WorkerExecutionReadinessState.OperatorRecoveryRequired,
            supervisor.Current.Connection?.ExecutionReadinessState);
        Assert.DoesNotContain(supervisor.History, snapshot => snapshot.ReadyForExecution);
        Assert.True(process.HasExited);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReportedSdkProcessExitSurvivesRetirement(bool interactionMode)
    {
        var process = new ScriptedWorkerProcess
        {
            TransformReply = reply => reply.ExecutionResponse is { } response
                ? RoundTrip(reply, new(WorkerExecutionResponseStatus.Unavailable, Execution: null,
                    response.Connection with
                    {
                        State = WorkerConnectionState.Faulted,
                        ExecutionReadinessState = WorkerExecutionReadinessState.Unverified,
                        DiagnosticCode = "sdk-process-exited",
                        Failure = WorkerConnectionFailure.ProcessExited
                    }, "sdk-connection-not-ready"))
                : reply
        };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process, new HeartbeatTestClock(),
            interactionMode: interactionMode
                ? SpatialAnalyzerInteractionMode.Silent : SpatialAnalyzerInteractionMode.Unchanged);

        var started = await supervisor.StartAsync().WaitAsync(HangGuard);

        if (interactionMode)
        {
            Assert.False(started.Succeeded);
            Assert.Equal(WorkerLifecycleFailure.ReadinessFailed, started.Snapshot.LifecycleFailure);
            Assert.DoesNotContain(supervisor.History, snapshot => snapshot.ReadyForExecution);
        }
        else
        {
            Assert.True(started.Succeeded);
            var outcome = await supervisor.ExecuteAsync(Command).WaitAsync(HangGuard);
            Assert.Equal(WorkerExecutionStatus.Unavailable, outcome.Status);
            Assert.Equal(WorkerExecutionDisposition.NotStarted, outcome.ExecutionDisposition);
            Assert.Equal(WorkerConnectionFailure.ProcessExited, outcome.Connection?.Failure);
        }

        // The typed fault decides the incident, as it does for a heartbeat that reports it.
        var current = supervisor.Current;
        Assert.Equal(WorkerLifecycleState.Degraded, current.State);
        Assert.Equal("sdk-process-exited", current.DiagnosticCode);
        Assert.Equal(WorkerIncidentKind.SdkProcessExited, current.LastIncident?.Kind);
        Assert.Equal(WorkerExecutionDisposition.NotStarted, current.LastIncident?.ExecutionDisposition);
        Assert.Equal(WorkerConnectionState.Faulted, current.Connection?.State);
        Assert.Equal(WorkerConnectionFailure.ProcessExited, current.Connection?.Failure);
        var published = SpatialAnalyzerSdkLifecycleStateProjection.ToPublicState(current);
        Assert.Equal(SpatialAnalyzerSdkTerminationKind.SdkProcessExited, published.LastIncident.TerminationKind);
        Assert.Equal(SpatialAnalyzerConnectionState.Faulted, published.ConnectionState);
        // Only the failed interaction-mode step quarantines, which requires operator recovery.
        Assert.Equal(interactionMode
            ? SpatialAnalyzerExecutionReadinessState.OperatorRecoveryRequired
            : SpatialAnalyzerExecutionReadinessState.Unverified, published.ExecutionReadinessState);
        Assert.Equal(interactionMode
            ? SpatialAnalyzerSdkRecoveryState.OperatorActionRequired
            : SpatialAnalyzerSdkRecoveryState.RecoveryAvailable, published.RecoveryState);
        Assert.True(process.HasExited);
    }

    [Fact]
    public async Task ExplicitOperatorRecoverySurvivesExecutionRetirement()
    {
        var process = new ScriptedWorkerProcess
        {
            TransformReply = reply => reply.ExecutionResponse is { } response
                ? RoundTrip(reply, new(WorkerExecutionResponseStatus.Unavailable, Execution: null,
                    response.Connection with
                    {
                        ExecutionReadinessState = WorkerExecutionReadinessState.OperatorRecoveryRequired,
                        DiagnosticCode = "sdk-connection-not-ready"
                    }, "sdk-connection-not-ready"))
                : reply
        };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process, new HeartbeatTestClock());
        Assert.True((await supervisor.StartAsync().WaitAsync(HangGuard)).Succeeded);

        var outcome = await supervisor.ExecuteAsync(Command).WaitAsync(HangGuard);

        // This connection state is what gives the RPC its operator-intervention guidance.
        Assert.Equal(WorkerExecutionStatus.Unavailable, outcome.Status);
        Assert.Equal(WorkerExecutionDisposition.NotStarted, outcome.ExecutionDisposition);
        Assert.Equal(WorkerExecutionReadinessState.OperatorRecoveryRequired, outcome.Connection?.ExecutionReadinessState);
        var current = supervisor.Current;
        Assert.Equal(WorkerLifecycleState.Degraded, current.State);
        Assert.Equal("worker-execution-control-failed", current.DiagnosticCode);
        Assert.Equal(WorkerIncidentKind.ControlChannelLost, current.LastIncident?.Kind);
        Assert.Equal(WorkerExecutionDisposition.NotStarted, current.LastIncident?.ExecutionDisposition);
        Assert.Equal(WorkerConnectionFailure.None, current.Connection?.Failure);
        var published = SpatialAnalyzerSdkLifecycleStateProjection.ToPublicState(current);
        Assert.Equal(SpatialAnalyzerConnectionState.Faulted, published.ConnectionState);
        Assert.Equal(SpatialAnalyzerExecutionReadinessState.OperatorRecoveryRequired, published.ExecutionReadinessState);
        Assert.Equal(SpatialAnalyzerSdkRecoveryState.OperatorActionRequired, published.RecoveryState);
        Assert.True(process.HasExited);
    }

    [Theory]
    [InlineData("execution")]
    [InlineData("interaction-mode")]
    [InlineData("heartbeat")]
    [InlineData("connect")]
    public async Task TypedSdkFaultPublishesOnlyItsKnownDiagnostic(string path)
    {
        const string Sentinel = "review-sentinel";
        var failure = path == "connect" ? WorkerConnectionFailure.ConnectFailed : WorkerConnectionFailure.ProcessExited;
        var faulted = (WorkerConnectionSnapshot connection) => connection with
        {
            State = WorkerConnectionState.Faulted,
            ExecutionReadinessState = WorkerExecutionReadinessState.Unverified,
            DiagnosticCode = Sentinel,
            Failure = failure
        };
        var clock = new HeartbeatTestClock();
        var logger = new ScriptedLogger();
        var process = new ScriptedWorkerProcess(connectedAtReady: path != "connect")
        {
            TransformReply = reply => (path, reply) switch
            {
                ("execution" or "interaction-mode", { ExecutionResponse: { } response }) => RoundTrip(reply,
                    new(WorkerExecutionResponseStatus.Unavailable, Execution: null, faulted(response.Connection),
                        "sdk-connection-not-ready")),
                ("heartbeat", { Kind: WorkerControlMessageKind.Pong }) or
                    ("connect", { Kind: WorkerControlMessageKind.ConnectionResult }) =>
                    RoundTrip(reply with { Connection = faulted(reply.Connection!) }),
                _ => reply
            }
        };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process, clock, logger: logger,
            interactionMode: path == "interaction-mode"
                ? SpatialAnalyzerInteractionMode.Silent : SpatialAnalyzerInteractionMode.Unchanged);

        var started = await supervisor.StartAsync().WaitAsync(HangGuard);

        Assert.Equal(path != "interaction-mode", started.Succeeded);
        switch (path)
        {
            case "execution":
                await supervisor.ExecuteAsync(Command).WaitAsync(HangGuard);
                break;
            case "heartbeat":
                await clock.FireNextAsync(HeartbeatInterval).WaitAsync(HangGuard);
                break;
            case "connect":
                Assert.False((await supervisor.ConnectAsync(1).WaitAsync(HangGuard)).Succeeded);
                break;
        }

        await process.WaitForExitAsync().WaitAsync(HangGuard);
        var expected = path == "connect" ? "connect-ex-failed" : "sdk-process-exited";
        var current = supervisor.Current;
        Assert.Equal(WorkerLifecycleState.Degraded, current.State);
        Assert.Equal(expected, current.DiagnosticCode);
        Assert.Equal(expected, current.LastIncident?.DiagnosticCode);
        Assert.Equal(expected, current.Connection?.DiagnosticCode);
        Assert.Equal(failure, current.Connection?.Failure);
        Assert.Equal(path == "connect" ? WorkerIncidentKind.SdkConnectionLost : WorkerIncidentKind.SdkProcessExited,
            current.LastIncident?.Kind);
        Assert.DoesNotContain(supervisor.History, snapshot =>
            snapshot.DiagnosticCode == Sentinel || snapshot.LastIncident?.DiagnosticCode == Sentinel ||
            SpatialAnalyzerSdkLifecycleStateProjection.ToPublicState(snapshot).ToString().Contains(Sentinel,
                StringComparison.Ordinal));
        Assert.NotEmpty(logger.Messages);
        Assert.DoesNotContain(logger.Messages, message => message.Contains(Sentinel, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("format")]
    [InlineData("cancelled")]
    public async Task FailedInteractionModeAuditDoesNotDecideReadiness(string failure)
    {
        var thrown = 0;
        var logger = new ScriptedLogger((eventId, _) => eventId.Id == 1202 && Interlocked.Exchange(ref thrown, 1) == 0
            ? failure == "format" ? new FormatException("Scripted log failure.") : new OperationCanceledException()
            : null);
        var process = new ScriptedWorkerProcess();
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process, new HeartbeatTestClock(), logger: logger,
            interactionMode: SpatialAnalyzerInteractionMode.Silent);

        var result = await supervisor.StartAsync().WaitAsync(HangGuard);

        Assert.True(result.Succeeded);
        Assert.Equal(1, Volatile.Read(ref thrown));
        Assert.True(supervisor.Current.ReadyForExecution);
        Assert.Null(supervisor.Current.LastIncident);
        Assert.False(process.HasExited);
    }

    [Fact]
    public async Task FailedInteractionModeWarningStillQuarantines()
    {
        var logger = new ScriptedLogger((eventId, _) =>
            eventId.Id == 1202 ? new FormatException("Scripted log failure.") : null);
        var process = new ScriptedWorkerProcess(_ => ScriptedWorkerProcess.Completed(4));
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process, new HeartbeatTestClock(), logger: logger,
            interactionMode: SpatialAnalyzerInteractionMode.Silent);

        var result = await supervisor.StartAsync().WaitAsync(HangGuard);

        Assert.False(result.Succeeded);
        Assert.Equal(WorkerLifecycleState.Degraded, supervisor.Current.State);
        Assert.Equal(WorkerLifecycleFailure.ReadinessFailed, result.Snapshot.LifecycleFailure);
        Assert.Equal("interaction-mode-not-applied", result.Snapshot.DiagnosticCode);
        Assert.DoesNotContain(supervisor.History, snapshot => snapshot.ReadyForExecution);
        Assert.True(process.HasExited);
    }

    [Theory]
    [InlineData("execution", "connecting")]
    [InlineData("interaction-mode", "connecting")]
    [InlineData("execution", "stopping")]
    [InlineData("interaction-mode", "stopping")]
    public async Task RetirementNeverPublishesATransitionalConnection(string path, string state)
    {
        var connecting = state == "connecting";
        var process = new ScriptedWorkerProcess
        {
            TransformReply = reply => reply.ExecutionResponse is { } response
                ? RoundTrip(reply, new(WorkerExecutionResponseStatus.Unavailable, Execution: null,
                    response.Connection with
                    {
                        State = connecting ? WorkerConnectionState.Connecting : WorkerConnectionState.Stopping,
                        ExecutionReadinessState = WorkerExecutionReadinessState.Unverified,
                        Failure = connecting ? WorkerConnectionFailure.ProcessExited : WorkerConnectionFailure.None
                    }, "sdk-connection-not-ready"))
                : reply
        };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process, new HeartbeatTestClock(),
            interactionMode: path == "interaction-mode"
                ? SpatialAnalyzerInteractionMode.Silent : SpatialAnalyzerInteractionMode.Unchanged);

        var started = await supervisor.StartAsync().WaitAsync(HangGuard);
        if (path == "execution")
        {
            Assert.True(started.Succeeded);
            Assert.Equal(WorkerExecutionDisposition.NotStarted,
                (await supervisor.ExecuteAsync(Command).WaitAsync(HangGuard)).ExecutionDisposition);
        }

        var current = supervisor.Current;
        Assert.True(process.HasExited);
        Assert.Equal(WorkerLifecycleState.Degraded, current.State);
        Assert.Equal(WorkerConnectionState.Faulted, current.Connection?.State);
        Assert.Equal(SpatialAnalyzerConnectionState.Faulted,
            SpatialAnalyzerSdkLifecycleStateProjection.ToPublicState(current).ConnectionState);
        Assert.Equal(connecting ? WorkerConnectionFailure.ProcessExited : WorkerConnectionFailure.None,
            current.Connection?.Failure);
        Assert.Equal(WorkerExecutionDisposition.NotStarted, current.LastIncident?.ExecutionDisposition);
        Assert.Equal(connecting ? WorkerIncidentKind.SdkProcessExited : WorkerIncidentKind.ControlChannelLost,
            current.LastIncident?.Kind);
    }

    [Theory]
    [InlineData("start", 2)]
    [InlineData("start", 4)]
    [InlineData("connect", 2)]
    [InlineData("connect", 4)]
    public async Task ClockFailureAfterInteractionModeReplyDoesNotDecideReadiness(string lifecycle, int mpResultCode)
    {
        var clock = new FailingTimestampClock(new HeartbeatTestClock());
        var process = new ScriptedWorkerProcess(_ => ScriptedWorkerProcess.Completed(mpResultCode),
            connectedAtReady: lifecycle == "start")
        {
            TransformReply = reply => reply.ExecutionResponse is null ? reply : RoundTrip(reply),
            // The next timestamp read after the reply is written fails once.
            OnExecute = _ => clock.FailNextTimestamp()
        };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(
            process, clock, interactionMode: SpatialAnalyzerInteractionMode.Silent);

        var result = await supervisor.StartAsync().WaitAsync(HangGuard);
        if (lifecycle == "connect")
        {
            Assert.True(result.Succeeded);
            result = await supervisor.ConnectAsync(1).WaitAsync(HangGuard);
        }

        Assert.Equal(1, clock.Failures);
        Assert.Equal("utility_operations.set_interaction_mode", Assert.Single(process.Commands).OperationId);
        if (mpResultCode == 2)
        {
            Assert.True(result.Succeeded);
            Assert.True(supervisor.Current.ReadyForExecution);
            Assert.True(supervisor.Current.AdmissionOpen);
            Assert.False(process.HasExited);
            return;
        }

        Assert.False(result.Succeeded);
        Assert.Equal(WorkerLifecycleState.Degraded, supervisor.Current.State);
        Assert.Equal(WorkerLifecycleFailure.ReadinessFailed, result.Snapshot.LifecycleFailure);
        Assert.Equal("interaction-mode-not-applied", result.Snapshot.DiagnosticCode);
        Assert.Equal(WorkerExecutionReadinessState.OperatorRecoveryRequired,
            supervisor.Current.Connection?.ExecutionReadinessState);
        Assert.DoesNotContain(supervisor.History, snapshot => snapshot.ReadyForExecution);
        Assert.True(process.HasExited);
    }

    [Fact]
    public async Task ClockFailureAfterExecutionReplyKeepsTheGenerationAndResult()
    {
        var clock = new FailingTimestampClock(new HeartbeatTestClock());
        var process = new ScriptedWorkerProcess
        {
            TransformReply = reply => reply.ExecutionResponse is null ? reply : RoundTrip(reply),
            OnExecute = _ => clock.FailNextTimestamp()
        };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process, clock);
        Assert.True((await supervisor.StartAsync().WaitAsync(HangGuard)).Succeeded);

        var outcome = await supervisor.ExecuteAsync(Command).WaitAsync(HangGuard);

        Assert.Equal(1, clock.Failures);
        Assert.Equal(WorkerExecutionStatus.Completed, outcome.Status);
        Assert.Equal(WorkerExecutionDisposition.Completed, outcome.ExecutionDisposition);
        Assert.Equal(2, outcome.Execution?.MpResultCode);
        Assert.True(supervisor.Current.ReadyForExecution);
        Assert.Null(supervisor.Current.LastIncident);
        Assert.False(process.HasExited);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public async Task UnavailableReplyWithoutDiagnosticReportsNotReady(string? diagnosticCode)
    {
        var process = new ScriptedWorkerProcess
        {
            TransformReply = reply => reply.ExecutionResponse is { } response
                ? RoundTrip(reply, new(WorkerExecutionResponseStatus.Unavailable, Execution: null,
                    response.Connection, diagnosticCode))
                : reply
        };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process, new HeartbeatTestClock());
        Assert.True((await supervisor.StartAsync().WaitAsync(HangGuard)).Succeeded);

        var outcome = await supervisor.ExecuteAsync(Command).WaitAsync(HangGuard);

        Assert.Equal(WorkerExecutionStatus.Unavailable, outcome.Status);
        Assert.Equal(WorkerExecutionDisposition.NotStarted, outcome.ExecutionDisposition);
        Assert.Equal("sdk-connection-not-ready", outcome.DiagnosticCode);
    }

    [Fact]
    public async Task IncompleteQuarantineCleanupKeepsTheReportedSdkFault()
    {
        var process = new ScriptedWorkerProcess
        {
            RefuseTermination = true,
            TransformReply = reply => reply.ExecutionResponse is { } response
                ? RoundTrip(reply, new(WorkerExecutionResponseStatus.Unavailable, Execution: null,
                    response.Connection with
                    {
                        State = WorkerConnectionState.Faulted,
                        ExecutionReadinessState = WorkerExecutionReadinessState.Unverified,
                        DiagnosticCode = "sdk-process-exited",
                        Failure = WorkerConnectionFailure.ProcessExited
                    }, "sdk-connection-not-ready"))
                : reply
        };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process, new HeartbeatTestClock(),
            interactionMode: SpatialAnalyzerInteractionMode.Silent);

        Assert.False((await supervisor.StartAsync().WaitAsync(HangGuard)).Succeeded);

        var current = supervisor.Current;
        Assert.Equal(WorkerCleanupStatus.ExitUnconfirmed, current.CleanupStatus);
        Assert.Equal(WorkerLifecycleFailure.CleanupIncomplete, current.LifecycleFailure);
        Assert.Equal(WorkerConnectionState.Faulted, current.Connection?.State);
        Assert.Equal(WorkerConnectionFailure.ProcessExited, current.Connection?.Failure);
        Assert.Equal(WorkerExecutionReadinessState.OperatorRecoveryRequired, current.Connection?.ExecutionReadinessState);
        Assert.Equal(WorkerIncidentKind.SdkProcessExited, current.LastIncident?.Kind);
        Assert.Equal(WorkerExecutionDisposition.NotStarted, current.LastIncident?.ExecutionDisposition);
        Assert.False(process.HasExited);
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
                ? RoundTrip(reply, outcome switch
                {
                    "completed" => new(response.Status, ScriptedWorkerProcess.Completed(4),
                        Contradict(response.Connection, "readiness"), response.DiagnosticCode),
                    "unknown" => new(response.Status, new WorkerMpResultUnavailable(1, "scripted-result-unavailable"),
                        Contradict(response.Connection, "state"), response.DiagnosticCode),
                    _ => new(WorkerExecutionResponseStatus.Unavailable, null,
                        outcome == "unavailable-ready" ? response.Connection : Contradict(response.Connection, "state"),
                        "sdk-connection-not-ready")
                })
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
        // A partial success keeps its exact MP code through retirement.
        Assert.Equal(outcome == "completed" ? 4 : null, result.Execution?.MpResultCode);
        Assert.Equal("worker-execution-control-failed", supervisor.Current.DiagnosticCode);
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

    private static WorkerControlMessage RoundTrip(WorkerControlMessage reply, WorkerExecutionResponse response) =>
        RoundTrip(reply with { ExecutionResponse = response });

    // Each scripted reply passes the production encoder and decoder.
    private static WorkerControlMessage RoundTrip(WorkerControlMessage reply)
    {
        using var stream = new MemoryStream();
        using var channel = new WorkerControlChannel(stream, leaveOpen: true);
        channel.Send(reply);
        stream.Position = 0;
        return channel.Receive();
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
        TimeProvider clock,
        bool requireRuntimeIdentity = false,
        SpatialAnalyzerInteractionMode interactionMode = SpatialAnalyzerInteractionMode.Unchanged,
        ILogger<WorkerProcessSupervisor>? logger = null) =>
        new(new ScriptedWorkerProcessFactory(_ => process),
            new WorkerLifecyclePolicy(HeartbeatInterval, TimeSpan.FromSeconds(3),
                TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(3), readinessProbeTimeout: TimeSpan.FromSeconds(3)),
            TestDurationClasses.SyntheticQuickPolicy(), clock, logger,
            identityPolicy: requireRuntimeIdentity
                ? ExactTargetIdentityPolicy.CreateRuntimeOnly(SpatialAnalyzerApi.TargetVersion)
                : ExactTargetIdentityPolicy.CreateForTesting(SpatialAnalyzerApi.TargetVersion,
                    SpatialAnalyzerApi.TargetVersion, SpatialAnalyzerApi.TargetVersion),
            interactionMode: interactionMode);

    // Fails one timestamp read when armed; everything else is the virtual clock.
    private sealed class FailingTimestampClock(HeartbeatTestClock inner) : TimeProvider
    {
        private int _armed;
        private int _failures;

        public int Failures => Volatile.Read(ref _failures);

        public override long TimestampFrequency => inner.TimestampFrequency;

        public void FailNextTimestamp() => Volatile.Write(ref _armed, 1);

        public override long GetTimestamp()
        {
            if (Interlocked.Exchange(ref _armed, 0) == 0) return inner.GetTimestamp();
            Interlocked.Increment(ref _failures);
            throw new InvalidOperationException("Scripted clock failure.");
        }

        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            inner.CreateTimer(callback, state, dueTime, period);
    }

    // Records each formatted entry, or throws the exception the script returns for it.
    private sealed class ScriptedLogger(Func<EventId, LogLevel, Exception?>? fail = null)
        : ILogger<WorkerProcessSupervisor>
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (fail?.Invoke(eventId, logLevel) is { } failure) throw failure;
            Messages.Enqueue(formatter(state, exception));
        }
    }

    private sealed class AbsentApplication : ISpatialAnalyzerLifecycleStateProvider
    {
        public Task<SpatialAnalyzerLifecycleState> GetCurrentAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new SpatialAnalyzerLifecycleState());
    }
}
