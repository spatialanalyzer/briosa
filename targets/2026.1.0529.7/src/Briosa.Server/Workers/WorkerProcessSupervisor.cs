using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Briosa.Server.Operations;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Microsoft.Extensions.Logging.Abstractions;

namespace Briosa.Server.Workers;

internal sealed partial class WorkerProcessSupervisor :
    IWorkerCommandExecutor, IWorkerCommandDispatcher, IWorkerLifecycleController, IAsyncDisposable
{
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<WorkerLifecycleSnapshot> _history = [];
    private readonly Lock _historyLock = new();
    private readonly WorkerExecutionPolicy _executionPolicy;
    private readonly ExactTargetIdentityPolicy _identityPolicy;
    private readonly IWorkerProcessFactory _processFactory;
    private readonly WorkerLifecyclePolicy _policy;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<WorkerProcessSupervisor> _logger;
    private readonly BriosaTelemetry? _telemetry;
    private readonly SpatialAnalyzerInteractionMode _interactionMode;
    private readonly ISpatialAnalyzerModalDialogProbe? _modalDialogProbe;
    private WorkerExecutionQueue? _executionQueue;
    private WorkerHeartbeatMonitor? _heartbeatMonitor;
    private WorkerProcessLifetime? _processLifetime;
    private IWorkerProcess? Worker => _processLifetime?.Process;
    private WorkerLifecycleSnapshot _current;
    private int _generation;
    private int _reportedProcessId;
    private int _recoveryCount;
    private int _disposeState;
    private int _queuedRequestCount;
    private int _activeExecutionCount;
    private int _peakQueuedRequestCount;
    private long _admittedRequestCount;
    private long _terminalRequestCount;
    private long _clientCancellationBeforeAdmissionCount;
    private long _clientCancellationAfterAdmissionCount;
    private long _abandonedRequestCount;
    private long _watchdogTimeoutCount;
    private long _workerFailureCount;
    private long _stateRevision = 1;
    private long _lastSuccessfulExchange;

    public WorkerProcessSupervisor(
        IWorkerProcessFactory processFactory,
        WorkerLifecyclePolicy policy,
        WorkerExecutionPolicy? executionPolicy = null,
        TimeProvider? timeProvider = null,
        ILogger<WorkerProcessSupervisor>? logger = null,
        ExactTargetIdentityPolicy? identityPolicy = null,
        BriosaTelemetry? telemetry = null,
        SpatialAnalyzerInteractionMode interactionMode = SpatialAnalyzerInteractionMode.Unchanged,
        ISpatialAnalyzerModalDialogProbe? modalDialogProbe = null)
    {
        ArgumentNullException.ThrowIfNull(processFactory);
        ArgumentNullException.ThrowIfNull(policy);
        _processFactory = processFactory;
        _policy = policy;
        _executionPolicy = executionPolicy ?? new WorkerExecutionPolicy(
            WorkerProcessOptions.DefaultExecutionWatchdogTimeout,
            queueCapacity: 64);
        _identityPolicy = identityPolicy ?? ExactTargetIdentityPolicy.CreateRuntimeOnly(
            SpatialAnalyzerApi.TargetVersion);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<WorkerProcessSupervisor>.Instance;
        _telemetry = telemetry;
        _interactionMode = interactionMode;
        _modalDialogProbe = modalDialogProbe;
        _current = new WorkerLifecycleSnapshot(
            WorkerLifecycleState.Stopped,
            Generation: 0,
            ProcessId: null,
            RecoveryCount: 0,
            WorkerTerminationKind.None,
            "not-started",
            Connection: null,
            _timeProvider.GetUtcNow(), StateRevision: _stateRevision);
        _history.Add(_current);
        // Gauges sample Current, so telemetry attaches only after the initial snapshot.
        telemetry?.Attach(this);
    }

    public WorkerLifecycleSnapshot Current
    {
        get
        {
            lock (_historyLock)
            {
                return _current;
            }
        }
    }

    public IReadOnlyList<WorkerLifecycleSnapshot> History
    {
        get
        {
            lock (_historyLock)
            {
                return [.. _history];
            }
        }
    }

    internal WorkerLifecyclePolicy LifecyclePolicy => _policy;

    internal WorkerExecutionPolicy ExecutionPolicy => _executionPolicy;

    internal SpatialAnalyzerInteractionMode InteractionMode => _interactionMode;

    internal ISpatialAnalyzerModalDialogProbe? ModalDialogProbe => _modalDialogProbe;

    internal const string ModalDialogDiagnosticCode = "sa-modal-dialog-open";

    // Only this supervisor writes it, and only for a call refused on its own retired
    // generation while explicit SDK recovery can replace that generation.
    internal const string SdkRecoveryRequiredDiagnosticCode = "sdk-recovery-required";

    // Cleanup can block before startup publishes any connection evidence.
    internal const string SdkOperatorActionRequiredDiagnosticCode = "sdk-operator-action-required";

    // Test seam only: runs after a consumer failure has closed admission and before
    // retirement waits for the supervisor gate. Production never sets it.
    internal Func<Task>? ConsumerFailureRetirementHold { get; init; }

    public WorkerExecutionSnapshot ExecutionSnapshot => new(
        _executionPolicy.QueueCapacity,
        Volatile.Read(ref _queuedRequestCount),
        WaitingForAdmission: 0,
        Volatile.Read(ref _activeExecutionCount),
        Volatile.Read(ref _peakQueuedRequestCount),
        Interlocked.Read(ref _admittedRequestCount),
        Interlocked.Read(ref _terminalRequestCount),
        Interlocked.Read(ref _clientCancellationBeforeAdmissionCount),
        Interlocked.Read(ref _clientCancellationAfterAdmissionCount),
        Interlocked.Read(ref _watchdogTimeoutCount),
        Interlocked.Read(ref _workerFailureCount))
    {
        ReservedWorkBytes = _executionQueue?.ReservedBytes ?? 0,
        MaxRetainedWorkBytes = _executionPolicy.MaxRetainedWorkBytes,
        AbandonedRequests = Interlocked.Read(ref _abandonedRequestCount)
    };

    // A direct caller that stops waiting after acceptance receives WorkerLifecycleDetached
    // at once; the accepted exchange keeps the lifecycle gate until it finishes.
    public Task<WorkerLifecycleResult> StartAsync(CancellationToken cancellationToken = default) =>
        WaitAsCallerAsync(StartAsync, cancellationToken);

    public Task<WorkerLifecycleResult> StartAsync(LifecycleAcceptance acceptance) =>
        RunLifecycleAsync(StartCoreAsync, acceptance);

    public Task<WorkerLifecycleResult> ConnectAsync(int expectedGeneration, CancellationToken cancellationToken = default) =>
        WaitAsCallerAsync(acceptance => ConnectAsync(expectedGeneration, acceptance, null), cancellationToken);

    public Task<WorkerLifecycleResult> ConnectAsync(int expectedGeneration, LifecycleAcceptance acceptance,
        Func<CancellationToken, Task<int?>>? applicationGeneration) =>
        RunLifecycleAsync(accepted => ConnectCoreAsync(expectedGeneration, accepted, applicationGeneration), acceptance);

    public Task<WorkerLifecycleResult> RecoverSdkAsync(int expectedGeneration, CancellationToken cancellationToken = default) =>
        WaitAsCallerAsync(acceptance => RecoverSdkAsync(expectedGeneration, acceptance), cancellationToken);

    public Task<WorkerLifecycleResult> RecoverSdkAsync(int expectedGeneration, LifecycleAcceptance acceptance) =>
        RunLifecycleAsync(accepted => RecoverSdkCoreAsync(expectedGeneration, accepted), acceptance);

    private Task<WorkerLifecycleResult> WaitAsCallerAsync(
        Func<LifecycleAcceptance, Task<WorkerLifecycleResult>> exchange, CancellationToken cancellationToken)
    {
        var acceptance = new LifecycleAcceptance(cancellationToken);
        return acceptance.WaitAsync(exchange(acceptance), () => new WorkerLifecycleDetached(Current));
    }

    private async Task<WorkerLifecycleResult> RunLifecycleAsync(
        Func<LifecycleAcceptance, Task<WorkerLifecycleResult>> action, LifecycleAcceptance acceptance)
    {
        ArgumentNullException.ThrowIfNull(acceptance);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeState) != 0, this);
        // Waiting to begin is not acceptance: the caller may still withdraw here.
        await _lifecycleGate.WaitAsync(acceptance.CallerToken).ConfigureAwait(false);
        try
        {
            return await action(acceptance).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    // Called under _gate: neither another lifecycle action nor a monitor/execution
    // transition can replace the snapshot between deciding the result and capturing it.
    // Only a failed consumer's CloseAdmission publishes outside the gate, and it changes
    // nothing but closing admission (with its diagnostic) for that queue's generation.
    private WorkerLifecycleResult CaptureLifecycleResult(bool succeeded) =>
        succeeded ? new WorkerLifecycleSucceeded(Current) : new WorkerLifecycleFailed(Current);

    // Callers hold _gate while checking and acting on this generation.
    private WorkerLifecycleSnapshot RequireExpectedGeneration(int expectedGeneration)
    {
        var current = Current;
        if (expectedGeneration <= 0 || current.Generation != expectedGeneration)
            throw new WorkerGenerationConflictException(expectedGeneration, current.Generation);
        return current;
    }

    // Called after acceptance: worker launch, COM activation, Ready, and any readiness
    // probe run under the startup and probe bounds only, never the caller's token.
    private async Task<bool> StartGenerationAsync()
    {
        // A retained worker can be supervised even when its attachment fails identity policy.
        var workerRetained = await StartWorkerAsync().ConfigureAwait(false);
        if (workerRetained) StartRuntimeLoops();
        return workerRetained;
    }

    private async Task<WorkerLifecycleResult> StartCoreAsync(LifecycleAcceptance acceptance)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeState) != 0, this);
        await _gate.WaitAsync(acceptance.CallerToken).ConfigureAwait(false);
        try
        {
            if (Current.State != WorkerLifecycleState.Stopped)
            {
                throw new InvalidOperationException("The worker supervisor is already active.");
            }

            acceptance.Accept();
            _recoveryCount = 0;
            return CaptureLifecycleResult(await StartGenerationAsync().ConfigureAwait(false));
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<WorkerLifecycleResult> ConnectCoreAsync(
        int expectedGeneration,
        LifecycleAcceptance acceptance,
        Func<CancellationToken, Task<int?>>? applicationGeneration)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeState) != 0, this);
        await _gate.WaitAsync(acceptance.CallerToken).ConfigureAwait(false);
        try
        {
            var current = RequireExpectedGeneration(expectedGeneration);

            var worker = Worker;
            if (current.State != WorkerLifecycleState.Ready || worker is null)
            {
                throw new InvalidOperationException(
                    "A live SDK worker generation is required before connection.");
            }

            if (current.Connection?.State == WorkerConnectionState.Connected)
            {
                throw new InvalidOperationException(
                    "The SDK worker generation is already connected.");
            }

            acceptance.Accept();
            var connecting = current.Connection! with
            {
                State = WorkerConnectionState.Connecting,
                ExecutionReadinessState = WorkerExecutionReadinessState.Unverified,
                DiagnosticCode = "connect-ex-started",
                Failure = WorkerConnectionFailure.None,
                TransitionedAt = _timeProvider.GetUtcNow()
            };
            Transition(
                WorkerLifecycleState.Starting,
                _reportedProcessId,
                current.LastTermination,
                "connect-ex-started",
                connecting);

            // The accepted ConnectEx exchange runs under the startup bound only. A caller
            // that stops waiting cannot interrupt it or retire the generation.
            var correlationId = Guid.NewGuid();
            WorkerControlMessage response;
            using (var timeout = new CancellationTokenSource(_policy.StartupTimeout, _timeProvider))
            {
                try
                {
                    await worker.SendAsync(
                        WorkerControlMessage.Connect(correlationId),
                        timeout.Token).ConfigureAwait(false);
                    response = await worker.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                    // Each Connect reply preserves the generation's Ready claim, including after a
                    // failed attempt. A fresh attachment has not been probed, so it cannot carry a
                    // connected-SA version yet.
                    if (response.Kind != WorkerControlMessageKind.ConnectionResult ||
                        response.CorrelationId != correlationId ||
                        response.Connection is not { } connection ||
                        !ExactTargetIdentityPolicy.IsWellFormed(connection.RuntimeIdentity) ||
                        connection.RuntimeIdentity?.ActivatedSdk != connecting.RuntimeIdentity?.ActivatedSdk ||
                        !IsUnprobed(connection) ||
                        connection.State == WorkerConnectionState.Connected &&
                        connection.ExecutionReadinessState != WorkerExecutionReadinessState.Unverified)
                    {
                        throw new InvalidDataException(
                            "The worker returned an invalid connection response.");
                    }
                }
                catch (OperationCanceledException)
                {
                    // Only the startup bound can cancel this exchange.
                    await RetireWorkerAsync(
                        "connect-ex-timeout",
                        connecting, lifecycleFailure: WorkerLifecycleFailure.ConnectionTimeout).ConfigureAwait(false);
                    return CaptureLifecycleResult(false);
                }
                catch (Exception exception) when (IsRecoverableProcessFailure(exception))
                {
                    await RetireWorkerAsync(
                        worker.HasExited
                            ? "worker-exited-during-connect"
                            : "sdk-connection-control-failed",
                        connecting, lifecycleFailure: WorkerLifecycleFailure.ConnectionFailed).ConfigureAwait(false);
                    return CaptureLifecycleResult(false);
                }
            }

            return await ApplyConnectionResultAsync(response.Connection!, current, applicationGeneration)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    // Called with _gate held; the returned result captures the transition it describes.
    private async Task<WorkerLifecycleResult> ApplyConnectionResultAsync(
        WorkerConnectionSnapshot connection,
        WorkerLifecycleSnapshot beforeConnection,
        Func<CancellationToken, Task<int?>>? applicationGeneration)
    {
        if (connection.State != WorkerConnectionState.Connected)
        {
            if (RequiresSdkRecovery(connection))
            {
                await RetireWorkerAsync(
                    SdkFailureDiagnostic(connection.Failure, "sdk-connection-control-failed"),
                    connection, lifecycleFailure: WorkerLifecycleFailure.ConnectionFailed).ConfigureAwait(false);
            }
            else
            {
                Transition(
                    WorkerLifecycleState.Ready,
                    _reportedProcessId,
                    beforeConnection.LastTermination,
                    connection.DiagnosticCode,
                    connection, lifecycleFailure: WorkerLifecycleFailure.ConnectionFailed);
            }

            return CaptureLifecycleResult(false);
        }

        // Only the activated SDK claim gates the probe. Without an exact SDK match no
        // probe is sent; with one, the probe runs whatever the connected-SA
        // attestation says, because the version it reads takes precedence.
        if (!_identityPolicy.Evaluate(connection.RuntimeIdentity).PermitsReadinessProbe)
        {
            PublishIdentityRejected(connection, "runtime-identity-not-ready");
            return CaptureLifecycleResult(false);
        }

        Transition(
            WorkerLifecycleState.Starting,
            _reportedProcessId,
            beforeConnection.LastTermination,
            "execution-readiness-probe-started",
            connection with
            {
                ExecutionReadinessState = WorkerExecutionReadinessState.Verifying,
                DiagnosticCode = "execution-readiness-probe-started",
                TransitionedAt = _timeProvider.GetUtcNow()
            });
        var verification = await VerifyWorkerExecutionAsync(connection, applicationGeneration)
            .ConfigureAwait(false);
        return CaptureLifecycleResult(verification == ReadinessVerification.Ready);
    }

    // Called with _gate held. A healthy attachment the identity rule holds back is not
    // a fault: the worker stays alive, supervised and stoppable, admission rejects
    // work with runtime-identity-not-ready, and the observed evidence stays published
    // for discovery. A new SDK generation is required before another verification.
    private void PublishIdentityRejected(WorkerConnectionSnapshot connection, string diagnosticCode) =>
        Transition(
            WorkerLifecycleState.Ready,
            _reportedProcessId,
            Current.LastTermination,
            diagnosticCode,
            connection with
            {
                ExecutionReadinessState = WorkerExecutionReadinessState.Unverified,
                DiagnosticCode = "runtime-identity-not-ready",
                TransitionedAt = ReportingTime(connection.TransitionedAt)
            }, lifecycleFailure: WorkerLifecycleFailure.IdentityRejected);

    private async Task<WorkerLifecycleResult> RecoverSdkCoreAsync(
        int expectedGeneration,
        LifecycleAcceptance acceptance)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeState) != 0, this);
        await _gate.WaitAsync(acceptance.CallerToken).ConfigureAwait(false);
        try
        {
            var current = RequireExpectedGeneration(expectedGeneration);

            if (current.State != WorkerLifecycleState.Degraded)
            {
                throw new InvalidOperationException(
                    "SDK recovery is available only for a faulted generation.");
            }

            acceptance.Accept();
        }
        finally
        {
            _gate.Release();
        }

        // Validation must succeed before admission or runtime loops are changed.
        // The lifecycle gate excludes competing start/stop/recovery transitions.
        await StopRuntimeLoopsAsync().ConfigureAwait(false);
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (!await CleanupWorkerAsync(force: true).ConfigureAwait(false)) return CaptureLifecycleResult(false);
            _recoveryCount++;
            return CaptureLifecycleResult(await StartGenerationAsync().ConfigureAwait(false));
        }
        finally
        {
            _gate.Release();
        }
    }


    // The caller keeps waiting for an accepted teardown, which its shutdown bounds limit.
    public Task<WorkerLifecycleResult> StopAsync(CancellationToken cancellationToken = default) =>
        RunLifecycleAsync(StopCoreAsync, new LifecycleAcceptance(cancellationToken));

    private async Task<WorkerLifecycleResult> StopCoreAsync(LifecycleAcceptance acceptance)
    {
        // Cancellation may abandon waiting to begin, but never leave an accepted
        // teardown half complete. Acquire ownership before closing admission.
        await _gate.WaitAsync(acceptance.CallerToken).ConfigureAwait(false);
        try
        {
            acceptance.Accept();
            var current = Current;
            Transition(WorkerLifecycleState.Stopping, current.ProcessId,
                current.LastTermination, "worker-stopping", current.Connection);
        }
        finally
        {
            _gate.Release();
        }

        await StopRuntimeLoopsAsync().ConfigureAwait(false);

        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await StopWorkerAsync().ConfigureAwait(false);
            return CaptureLifecycleResult(Current.State == WorkerLifecycleState.Stopped &&
                Current.LifecycleFailure == WorkerLifecycleFailure.None);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task StopRuntimeLoopsAsync()
    {
        var executionQueue = _executionQueue;
        _executionQueue = null;
        if (executionQueue is not null)
        {
            await executionQueue.CloseAsync().ConfigureAwait(false);
        }

        var monitor = _heartbeatMonitor;
        _heartbeatMonitor = null;
        try
        {
            if (monitor is not null)
                await monitor.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            // A monitor fault cannot strand the generation's queued work.
            if (executionQueue is not null)
                await executionQueue.Completion.ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeState, 1) != 0)
        {
            return;
        }

        // Disposal has already closed the public lifecycle entry points.
        await _lifecycleGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await StopCoreAsync(new LifecycleAcceptance(CancellationToken.None)).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
        _gate.Dispose();
        _lifecycleGate.Dispose();
    }


    public Task<WorkerExecutionOutcome> ExecuteAsync(
        WorkerMpCommand command,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(command, Guid.NewGuid(), cancellationToken);

    public Task<WorkerExecutionOutcome> ExecuteAsync(
        WorkerMpCommand command,
        Guid correlationId,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(new WorkerCommandSubmission(command.OperationId, () => command),
            correlationId, cancellationToken);

    public async Task<WorkerExecutionOutcome> ExecuteAsync(
        WorkerCommandSubmission submission,
        Guid correlationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(submission);
        var effectiveCorrelationId = correlationId != Guid.Empty
            ? correlationId
            : Guid.NewGuid();
        if (cancellationToken.IsCancellationRequested)
        {
            Interlocked.Increment(ref _clientCancellationBeforeAdmissionCount);
            return ClientCancelled(
                effectiveCorrelationId,
                WorkerExecutionDisposition.NotStarted);
        }

        // The host chooses the execution budget before admission from the request's
        // effective duration class, set by admission policy (for example interactive
        // when the request turns on operator UI), or else the reviewed class. It is
        // never shorter than the reviewed class's budget. An operation without a
        // reviewed class never executes.
        if (!_executionPolicy.TryGetExecutionBudget(submission.OperationId,
                submission.DurationClass, out var durationClass, out var executionBudget))
        {
            return new WorkerExecutionOutcome(WorkerExecutionStatus.PolicyDenied,
                WorkerExecutionDisposition.NotStarted, null, Current.Connection,
                "operation-duration-unreviewed", Current.Generation, effectiveCorrelationId,
                OperationPolicyDenial.DurationUnreviewed);
        }

        var queue = _executionQueue;
        var snapshot = Current;
        if (queue is null || queue.IsClosed || queue.Generation != snapshot.Generation ||
            !snapshot.ReadyForExecution)
        {
            return ExecutionNotReady(snapshot, effectiveCorrelationId);
        }

        // A reservation covers both mapping and queue handoff. There are no
        // capacity waiters retaining requests outside the bounded queue.
        if (!queue.TryReserve(submission.RetainedBytes))
        {
            return new WorkerExecutionOutcome(WorkerExecutionStatus.Overloaded,
                WorkerExecutionDisposition.NotStarted, null, Current.Connection,
                "worker-admission-full", Current.Generation, effectiveCorrelationId);
        }

        ExecutionWorkItem? item = null;
        var handedOff = false;
        var admissionStarted = _timeProvider.GetTimestamp();
        using var admissionActivity = BriosaTelemetry.Start("briosa.admission", submission.OperationId);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            queue.CancellationToken.ThrowIfCancellationRequested();
            var command = submission.CreateCommand();
            if (command.OperationId != submission.OperationId)
                throw new ArgumentException("The operation command does not match its submission.");
            cancellationToken.ThrowIfCancellationRequested();
            queue.CancellationToken.ThrowIfCancellationRequested();
            item = new ExecutionWorkItem(command, effectiveCorrelationId, queue.Generation,
                Activity.Current?.Context ?? default, submission.RetainedBytes,
                durationClass, executionBudget);
            if (!queue.TryWrite(item))
            {
                return QueueClosed(queue.Generation, effectiveCorrelationId);
            }

            handedOff = true;
            item.AdmissionMilliseconds = _timeProvider.GetElapsedTime(admissionStarted).TotalMilliseconds;
            MarkAdmitted(item);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Interlocked.Increment(ref _clientCancellationBeforeAdmissionCount);
            return ClientCancelled(
                effectiveCorrelationId,
                WorkerExecutionDisposition.NotStarted);
        }
        catch (OperationCanceledException) when (queue.IsClosed)
        {
            return QueueClosed(queue.Generation, effectiveCorrelationId);
        }
        finally
        {
            if (!handedOff) queue.ReleaseReservation(submission.RetainedBytes);
            _telemetry?.Admission(submission.OperationId,
                _timeProvider.GetElapsedTime(admissionStarted).TotalMilliseconds);
            admissionActivity?.Stop();
        }
        try
        {
            return await item.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Interlocked.Increment(ref _clientCancellationAfterAdmissionCount);
            if (item.TryAbandon())
            {
                // Abandonment won before the consumer claimed the item, so it is
                // never sent to the worker. Only this caller can prove NotStarted.
                // Dequeue owns the slot if it won removal. The command and its
                // bytes can still be released while the consumer waits for the gate.
                if (queue.TryRemove(item))
                {
                    Interlocked.Decrement(ref _queuedRequestCount);
                    queue.ReleaseCountReservation();
                }
                item.ReleasePayload(queue);

                Interlocked.Increment(ref _abandonedRequestCount);
                var abandoned = new WorkerExecutionOutcome(
                    WorkerExecutionStatus.ClientCancelled,
                    WorkerExecutionDisposition.NotStarted,
                    Execution: null,
                    Current.Connection,
                    "queued-request-abandoned",
                    item.Generation,
                    effectiveCorrelationId);
                Complete(item, abandoned);
                return abandoned;
            }

            // The consumer claimed the item first; it drains under its execution budget.
            return ClientCancelled(
                effectiveCorrelationId,
                WorkerExecutionDisposition.StartedOutcomeUnknown)
                .WithGeneration(item.Generation);
        }
    }

    private async Task ProcessExecutionsAsync(WorkerExecutionQueue queue)
    {
        var cancellationToken = queue.CancellationToken;
        try
        {
            await foreach (var item in queue.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                await item.WaitUntilAdmitted().ConfigureAwait(false);
                Interlocked.Decrement(ref _queuedRequestCount);
                queue.ReleaseCountReservation();
                if (item.IsAbandoned)
                {
                    // Its caller abandoned it just as this read took it out of the queue;
                    // that caller resolves it as NotStarted, so never dispatch it.
                    continue;
                }

                Interlocked.Increment(ref _activeExecutionCount);
                try
                {
                    WorkerExecutionOutcome? outcome;
                    try
                    {
                        outcome = await ExecuteWorkerAsync(item, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _activeExecutionCount);
                    }
                    // A null outcome means the caller abandoned the item before the claim.
                    if (outcome is not null) Complete(item, outcome);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    // The consumer owns resolution even if a programming or
                    // observer error escapes the exchange path. Never replay it.
                    await FailConsumerAsync(queue, item).ConfigureAwait(false);
                    break;
                }
                finally
                {
                    item.ReleasePayload(queue);
                }

            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            // An OutOfMemoryException bypasses the consumer failure catch above.
            // Close admission with the queue so readiness can never report ready
            // for a closed queue (#413).
            CloseAdmission(queue, "worker-execution-consumer-failed");
            await queue.CloseAsync().ConfigureAwait(false);
            while (queue.TryRead(out var item))
            {
                await item.WaitUntilAdmitted().ConfigureAwait(false);
                Interlocked.Decrement(ref _queuedRequestCount);
                queue.ReleaseCountReservation();
                item.ReleasePayload(queue);
                // Shutdown and abandonment race for a queued item; exactly one resolves it.
                if (item.TryClaim())
                    Complete(item, QueueClosed(item.Generation, item.CorrelationId));
            }
        }
    }

    private async Task FailConsumerAsync(WorkerExecutionQueue queue, ExecutionWorkItem item)
    {
        const string diagnostic = "worker-execution-consumer-failed";
        CloseAdmission(queue, diagnostic);
        await queue.CloseAsync().ConfigureAwait(false);
        if (ConsumerFailureRetirementHold is { } hold) await hold().ConfigureAwait(false);
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (Current.Generation == queue.Generation)
            {
                await RetireWorkerAsync(diagnostic, operationId: item.OperationId,
                    executionDisposition: item.ResolvedOutcome?.ExecutionDisposition ??
                        item.DispatchDisposition).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
            if (item.TryClaim() && !item.Task.IsCompleted)
                Complete(item, item.ResolvedOutcome ?? new WorkerExecutionOutcome(
                    WorkerExecutionStatus.WorkerFailure, item.DispatchDisposition,
                    null, null, diagnostic, item.Generation, item.CorrelationId));
        }
    }

    // Runs on the failed consumer, outside the gate, which another lifecycle action may
    // hold for its whole bound. Dispatch rejects from the moment the queue closes, so the
    // queue closes and the not-ready snapshot is published in one history-lock step:
    // health, discovery and status never report admission open for the closed queue.
    // It logs nothing: no reporting failure may stop the retirement that follows, and the
    // retirement's fault transition logs this diagnostic.
    private void CloseAdmission(WorkerExecutionQueue queue, string diagnosticCode)
    {
        lock (_historyLock)
        {
            queue.CloseAdmission();
            if (_current is { AdmissionOpen: true } current && current.Generation == queue.Generation)
            {
                Record(current with
                {
                    DiagnosticCode = diagnosticCode,
                    TransitionedAt = ReportingTime(current.TransitionedAt),
                    StateRevision = Interlocked.Increment(ref _stateRevision),
                    AdmissionOpen = false
                });
            }
        }
    }

    private void MarkAdmitted(ExecutionWorkItem item)
    {
        item.AdmittedAt = _timeProvider.GetTimestamp();
        item.AdmittedUtc = _timeProvider.GetUtcNow();
        Interlocked.Increment(ref _admittedRequestCount);
        var queueDepth = Interlocked.Increment(ref _queuedRequestCount);
        var observedPeak = Volatile.Read(ref _peakQueuedRequestCount);
        while (queueDepth > observedPeak)
        {
            var previous = Interlocked.CompareExchange(
                ref _peakQueuedRequestCount,
                queueDepth,
                observedPeak);
            if (previous == observedPeak)
            {
                break;
            }

            observedPeak = previous;
        }

        item.MarkAdmitted();
    }

    private void Complete(ExecutionWorkItem item, WorkerExecutionOutcome outcome)
    {
        Interlocked.Increment(ref _terminalRequestCount);
        if (outcome.Status == WorkerExecutionStatus.WatchdogTimeout)
        {
            Interlocked.Increment(ref _watchdogTimeoutCount);
        }
        else if (outcome.Status == WorkerExecutionStatus.WorkerFailure)
        {
            Interlocked.Increment(ref _workerFailureCount);
        }

        try
        {
        // The queue owns this event even after the RPC caller has stopped waiting.
        // Restore only correlation context, never request objects or ambient scopes.
        using var resolution = BriosaTelemetry.Start("briosa.execution.resolved",
            item.OperationId, item.ParentContext);
        _telemetry?.Resolved(item.OperationId, outcome);
        var summary = OperationAuditSummary.Create(outcome, item.OperationId);
        var level = outcome.Status is WorkerExecutionStatus.WorkerFailure or WorkerExecutionStatus.WatchdogTimeout
            ? LogLevel.Error
            : summary.MpOutcome is "succeeded" or "partial_success" && summary.OutputRetrievalOutcome == "retrieved"
                ? LogLevel.Information : LogLevel.Warning;
        if (_logger.IsEnabled(level))
        {
            var replaySafety = BriosaTelemetry.ReplaySafety(item.OperationId);
            LogExecutionResolved(level, item.CorrelationId, item.OperationId,
            outcome.Generation == 0 ? item.Generation : outcome.Generation, summary.ExecutionDisposition,
            outcome.Execution?.MpResultRetrieved, summary.MpResultCode, summary.MpOutcome,
            summary.OutputRetrievalOutcome, summary.SdkDurationMilliseconds,
            item.AdmissionMilliseconds, item.QueueMilliseconds, item.ExchangeMilliseconds,
            replaySafety,
                outcome.DiagnosticCode);
        }
        }
        finally
        {
            item.TrySetResult(outcome);
        }
    }

    private void StartRuntimeLoops()
    {
        var queue = new WorkerExecutionQueue(_generation, _executionPolicy.QueueCapacity,
            _executionPolicy.MaxRetainedWorkBytes);
        _executionQueue = queue;
        queue.Completion = ProcessExecutionsAsync(queue);
        _lastSuccessfulExchange = _timeProvider.GetTimestamp();
        _heartbeatMonitor = new WorkerHeartbeatMonitor(_policy.HeartbeatInterval, _timeProvider, ProbeIdleWorkerAsync);
        var current = Current;
        Transition(current.State, current.ProcessId, current.LastTermination,
            current.DiagnosticCode, current.Connection, lifecycleFailure: current.LifecycleFailure);
    }

    // Returns null when the caller abandoned the item before the consumer claimed it:
    // that caller already resolved it as NotStarted, and it never reaches the worker.
    private async Task<WorkerExecutionOutcome?> ExecuteWorkerAsync(
        ExecutionWorkItem item,
        CancellationToken cancellationToken)
    {
        var correlationId = item.CorrelationId;
        var acquired = false;
        var requestMayHaveStarted = false;
        long? exchangeStarted = null;
        Activity? exchange = null;
        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            acquired = true;
            // The claim ends the caller's chance to abandon. From here the consumer
            // resolves the item, either before dispatch or by draining its exchange.
            if (!item.TryClaim()) return null;
            var command = item.Command;
            item.QueueMilliseconds = _timeProvider.GetElapsedTime(item.AdmittedAt).TotalMilliseconds;
            _telemetry?.Queue(command.OperationId, item.QueueMilliseconds);
            using (var queueActivity = BriosaTelemetry.Activities.StartActivity(
                "briosa.queue", ActivityKind.Internal, item.ParentContext,
                startTime: item.AdmittedUtc))
            {
                queueActivity?.SetTag("briosa.operation", BriosaTelemetry.OperationId(command.OperationId));
            }
            var snapshot = Current;
            var generation = snapshot.Generation;
            var worker = Worker;
            if (worker is null || item.Generation != generation || !snapshot.ReadyForExecution)
            {
                return ExecutionNotReady(snapshot, correlationId, workerMissing: worker is null);
            }

            // A cancelled length-prefixed exchange cannot safely share its pipe with Stop.
            // Runtime-loop cancellation stops admission; this operation's watchdog owns
            // cancellation once the consumer has claimed the request. Its budget was
            // chosen at admission from the operation's reviewed duration class.
            using var watchdog = new CancellationTokenSource(
                item.ExecutionBudget, _timeProvider);
            (WorkerExecutionResponse Response, bool CanContinueExecuting) reply;
            try
            {
                exchangeStarted = _timeProvider.GetTimestamp();
                exchange = BriosaTelemetry.Start("briosa.worker.exchange", command.OperationId, item.ParentContext);
                LogExecutionDispatched(correlationId, command.OperationId, generation,
                    item.DurationClass, item.ExecutionBudget.TotalMilliseconds);
                requestMayHaveStarted = true;
                item.DispatchDisposition = WorkerExecutionDisposition.StartedOutcomeUnknown;
                reply = await WorkerCommandExchange.RunAsync(
                    worker, command, correlationId, Current.Connection?.RuntimeIdentity,
                    watchdog.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (watchdog.IsCancellationRequested)
            {
                var diagnosticCode = StalledExchangeDiagnostic("worker-execution-watchdog-timeout");
                await RetireWorkerAsync(
                    diagnosticCode,
                    incidentKind: WorkerIncidentKind.WatchdogTerminated,
                    operationId: command.OperationId,
                    executionDisposition:
                        WorkerExecutionDisposition.StartedOutcomeUnknown)
                    .ConfigureAwait(false);
                return new WorkerExecutionOutcome(
                    WorkerExecutionStatus.WatchdogTimeout,
                    WorkerExecutionDisposition.StartedOutcomeUnknown,
                    Execution: null,
                    Connection: null,
                    diagnosticCode,
                    generation,
                    correlationId);
            }

            catch (WorkerMessageRejectedException)
            {
                // The channel guarantees no header/payload bytes were written.
                item.DispatchDisposition = WorkerExecutionDisposition.NotStarted;
                return new WorkerExecutionOutcome(
                    WorkerExecutionStatus.RequestRejected,
                    WorkerExecutionDisposition.NotStarted,
                    Execution: null,
                    Current.Connection,
                    "request-encoding-rejected",
                    generation,
                    correlationId);
            }
            catch (Exception exception) when (IsRecoverableProcessFailure(exception))
            {
                var diagnosticCode = worker.HasExited
                    ? "worker-exited-during-execution"
                    : "worker-execution-control-failed";
                await RetireWorkerAsync(
                    diagnosticCode,
                    operationId: command.OperationId,
                    executionDisposition:
                        WorkerExecutionDisposition.StartedOutcomeUnknown)
                    .ConfigureAwait(false);
                return new WorkerExecutionOutcome(
                    WorkerExecutionStatus.WorkerFailure,
                    WorkerExecutionDisposition.StartedOutcomeUnknown,
                    Execution: null,
                    Connection: null,
                    diagnosticCode,
                    generation,
                    correlationId);
            }

            // The MP result and the generation's eligibility to run more work are independent.
            var outcome = WorkerExecutionOutcome.FromWorkerResponse(reply.Response, generation, correlationId);
            item.ResolvedOutcome = outcome;
            if (reply.CanContinueExecuting)
            {
                // Heartbeat scheduling only; a failing clock keeps the previous proof of life.
                _lastSuccessfulExchange = BestEffortDiagnostics.Timestamp(_timeProvider) ?? _lastSuccessfulExchange;
            }
            else
            {
                // The reply's connection is the worker's latest account of the SDK.
                var connection = reply.Response.Connection;
                await RetireWorkerAsync(ReplyRetirementDiagnostic(connection, "worker-execution-control-failed"),
                    connection, operationId: command.OperationId,
                    executionDisposition: outcome.ExecutionDisposition).ConfigureAwait(false);
            }

            return outcome;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Recovery also closes the old queue. A call waiting at the gate
            // still belongs to the generation that accepted it.
            if (!item.TryClaim()) return null;
            return requestMayHaveStarted
                ? new WorkerExecutionOutcome(WorkerExecutionStatus.Unavailable,
                    WorkerExecutionDisposition.StartedOutcomeUnknown, null, Current.Connection,
                    "worker-supervisor-stopping", item.Generation, correlationId)
                : RefusedBeforeDispatch(Current, item.Generation, correlationId, "worker-supervisor-stopping");
        }
        finally
        {
            // A failing measurement must still release the gate: the consumer failure
            // it causes waits for this permit before it retires the worker.
            try
            {
                if (exchangeStarted is { } started)
                {
                    item.ExchangeMilliseconds = _timeProvider.GetElapsedTime(started).TotalMilliseconds;
                    _telemetry?.Exchange(item.OperationId, item.ExchangeMilliseconds);
                }
                exchange?.Dispose();
            }
            finally
            {
                if (acquired)
                {
                    _gate.Release();
                }
            }
        }
    }

    private WorkerExecutionOutcome ClientCancelled(
        Guid correlationId,
        WorkerExecutionDisposition disposition) =>
        new(
            WorkerExecutionStatus.ClientCancelled,
            disposition,
            Execution: null,
            Current.Connection,
            "client-wait-cancelled",
            Current.Generation,
            correlationId);

    private async Task<bool> ProbeIdleWorkerAsync(CancellationToken cancellationToken)
    {
        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false)) return true;
        try
        {
            var current = Current;
            if (current.State is WorkerLifecycleState.Degraded or WorkerLifecycleState.Stopped or WorkerLifecycleState.Stopping)
                return false;
            if (current.State != WorkerLifecycleState.Ready ||
                Volatile.Read(ref _activeExecutionCount) != 0 ||
                _executionQueue is { Reservations: > 0 } ||
                _timeProvider.GetElapsedTime(_lastSuccessfulExchange) < _policy.HeartbeatInterval)
                return true;

            cancellationToken.ThrowIfCancellationRequested();
            (bool healthy, string diagnosticCode, WorkerConnectionSnapshot? connection) probe;
            try
            {
                probe = await ProbeWorkerAsync(current.Connection).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException &&
                (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
            {
                // An unexpected monitor failure must not silently leave a ready
                // generation without supervision. The controller owns retirement.
                await RetireWorkerAsync("worker-heartbeat-monitor-failed").ConfigureAwait(false);
                return false;
            }
            var (healthy, diagnosticCode, connection) = probe;
            if (!healthy)
                await RetireWorkerAsync(diagnosticCode, connection).ConfigureAwait(false);
            return healthy;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> StartWorkerAsync()
    {
        if (_processLifetime is not null)
            throw new InvalidOperationException("The previous worker has not been released.");
        _generation++;
        Transition(
            WorkerLifecycleState.Starting,
            processId: null,
            Current.LastTermination,
            "worker-starting");

        // Launch, COM activation, and Ready run under the startup bound only; a caller
        // that stops waiting cannot terminate the child it has asked for. Each phase is
        // logged with the time since the start began, so a startup timeout shows which
        // phase used the bound. The phase records are best effort and never throw, so
        // they cannot skip the cleanup and the transition below.
        WorkerControlMessage ready;
        var startStarted = BestEffortDiagnostics.Timestamp(_timeProvider);
        using (var timeout = new CancellationTokenSource(_policy.StartupTimeout, _timeProvider))
        {
            try
            {
                var worker = await _processFactory.StartAsync(_generation, timeout.Token)
                    .ConfigureAwait(false);
                _processLifetime = new WorkerProcessLifetime(worker, _timeProvider);
                LogStartPhase(LogLevel.Information, "process-created", startStarted);
                await worker.WaitForControlConnectionAsync(timeout.Token).ConfigureAwait(false);
                LogStartPhase(LogLevel.Information, "control-pipe-connected", startStarted);
                ready = await worker.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                if (ready.Kind != WorkerControlMessageKind.Ready ||
                    ready.ProcessId is not > 0 ||
                    ready.Connection is null ||
                    !ExactTargetIdentityPolicy.IsWellFormed(
                        ready.Connection.RuntimeIdentity) ||
                    !IsUnprobed(ready.Connection) ||
                    ready.Connection.State == WorkerConnectionState.Connected &&
                    ready.Connection.ExecutionReadinessState !=
                        WorkerExecutionReadinessState.Unverified)
                {
                    throw new InvalidDataException(
                        "The worker did not provide a valid ready message.");
                }

                // Only a valid Ready message counts; an invalid one ends in start-failed.
                LogStartPhase(LogLevel.Information, "ready-received", startStarted);
            }
            catch (OperationCanceledException)
            {
                // Only the startup bound can cancel this exchange.
                LogStartPhase(LogLevel.Warning, "startup-bound-expired", startStarted);
                if (!await CleanupWorkerAsync(force: true).ConfigureAwait(false)) return false;
                Transition(
                    WorkerLifecycleState.Degraded,
                    processId: null,
                    WorkerTerminationKind.Forced,
                    "worker-startup-timeout",
                    incident: new WorkerIncidentSnapshot(_generation, WorkerTerminationKind.Forced,
                        null, null, "worker-startup-timeout", WorkerIncidentKind.StartFailed),
                    lifecycleFailure: WorkerLifecycleFailure.StartupTimeout);
                return false;
            }
            catch (Exception exception) when (IsRecoverableProcessFailure(exception))
            {
                LogStartPhase(LogLevel.Warning, "start-failed", startStarted);
                var termination = Worker?.HasExited == true
                    ? WorkerTerminationKind.Crash
                    : WorkerTerminationKind.Forced;
                if (!await CleanupWorkerAsync(force: true).ConfigureAwait(false)) return false;
                Transition(
                    WorkerLifecycleState.Degraded,
                    processId: null,
                    termination,
                    "worker-startup-failed",
                    incident: new WorkerIncidentSnapshot(_generation, termination,
                        null, null, "worker-startup-failed", WorkerIncidentKind.StartFailed),
                    lifecycleFailure: WorkerLifecycleFailure.StartupFailed);
                return false;
            }
        }

        _reportedProcessId = ready.ProcessId!.Value;
        var connection = ready.Connection!;
        if (connection.State == WorkerConnectionState.Faulted)
        {
            var diagnosticCode = connection.DiagnosticCode;
            if (!await CleanupWorkerAsync(force: true).ConfigureAwait(false)) return false;
            Transition(
                WorkerLifecycleState.Degraded,
                processId: null,
                WorkerTerminationKind.Forced,
                diagnosticCode,
                connection,
                new WorkerIncidentSnapshot(
                    Current.Generation,
                    WorkerTerminationKind.Forced,
                    ExecutionDisposition: null,
                    OperationId: null,
                    diagnosticCode, WorkerIncidentKind.StartFailed),
                lifecycleFailure: WorkerLifecycleFailure.StartupFailed);
            return false;
        }

        if (connection.State != WorkerConnectionState.Connected)
        {
            Transition(
                WorkerLifecycleState.Ready,
                _reportedProcessId,
                Current.LastTermination,
                "worker-ready-without-sdk",
                connection);
            return true;
        }

        // Only the activated SDK claim gates the probe (see ApplyConnectionResultAsync).
        if (!_identityPolicy.Evaluate(connection.RuntimeIdentity).PermitsReadinessProbe)
        {
            PublishIdentityRejected(connection, "worker-ready-identity-not-ready");
            return true;
        }

        var verifying = connection with
        {
            ExecutionReadinessState = WorkerExecutionReadinessState.Verifying,
            DiagnosticCode = "execution-readiness-probe-started",
            TransitionedAt = _timeProvider.GetUtcNow()
        };
        Transition(
            WorkerLifecycleState.Starting,
            _reportedProcessId,
            Current.LastTermination,
            "execution-readiness-probe-started",
            verifying);
        // A worker whose attachment the identity rule holds back is still retained and
        // supervised; only a failed verification ends the generation.
        return await VerifyWorkerExecutionAsync(connection)
            .ConfigureAwait(false) != ReadinessVerification.Failed;
    }

    // Ready: execution is armed and readiness published. IdentityRejected: the probe
    // proved the channel but the identity rule holds the attachment back; the worker
    // stays retained. Failed: the generation was quarantined.
    private enum ReadinessVerification
    {
        Ready,
        IdentityRejected,
        Failed
    }

    private async Task<ReadinessVerification> VerifyWorkerExecutionAsync(
        WorkerConnectionSnapshot attachedConnection,
        Func<CancellationToken, Task<int?>>? applicationGeneration = null)
    {
        var worker = Worker ?? throw new InvalidOperationException("The worker is missing.");
        var correlationId = Guid.NewGuid();
        var request = _identityPolicy.CreateVerificationRequest();
        WorkerConnectionSnapshot verified;
        bool heldBack;
        // The probe has its own bound; duration-class execution budgets never apply.
        // It belongs to an accepted exchange, so caller cancellation cannot quarantine.
        // A configured interaction mode step shares the bound, so the lifecycle and
        // client budgets count one readiness bound per verification (PR #355 review).
        using (var timeout = new CancellationTokenSource(_policy.ReadinessProbeTimeout, _timeProvider))
        {
            try
            {
                await worker.SendAsync(
                    WorkerControlMessage.VerifyExecution(correlationId, request),
                    timeout.Token).ConfigureAwait(false);
                var response = await worker.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                if (response.Kind != WorkerControlMessageKind.ExecutionVerificationResult ||
                    response.CorrelationId != correlationId ||
                    response.Connection is not { } reply ||
                    reply.State != WorkerConnectionState.Connected ||
                    !ExactTargetIdentityPolicy.IsWellFormed(reply.RuntimeIdentity) ||
                    !ContinuesAttachment(reply.RuntimeIdentity, attachedConnection.RuntimeIdentity))
                {
                    throw new InvalidDataException(
                        "The worker returned an invalid execution-verification response.");
                }

                if (reply.ExecutionReadinessState == WorkerExecutionReadinessState.OperatorRecoveryRequired)
                {
                    await QuarantineExecutionTargetAsync(
                        reply,
                        WorkerTerminationKind.Forced,
                        reply.DiagnosticCode,
                        competingClientSuspected: false).ConfigureAwait(false);
                    return ReadinessVerification.Failed;
                }

                // The worker decided under its own lock with the same rule; the host
                // re-evaluates the evidence it returned. An armed reply the policy does
                // not accept, or a held-back reply it would accept, is invalid data
                // and quarantines the generation.
                heldBack = reply.ExecutionReadinessState == WorkerExecutionReadinessState.Unverified;
                if (reply.ExecutionReadinessState is not
                        (WorkerExecutionReadinessState.ExecutionReady or WorkerExecutionReadinessState.Unverified) ||
                    _identityPolicy.Evaluate(reply.RuntimeIdentity).AllowsExecution == heldBack)
                {
                    throw new InvalidDataException(
                        "The worker's readiness decision contradicts the exact-target identity policy.");
                }

                verified = reply;
            }
            catch (OperationCanceledException)
            {
                // Only the probe bound can cancel this exchange. An open SpatialAnalyzer
                // dialog explains the stall, so it does not suggest a competing client.
                var stalled = StalledExchangeDiagnostic("execution-readiness-probe-timeout");
                await QuarantineExecutionTargetAsync(
                    attachedConnection,
                    WorkerTerminationKind.Forced,
                    stalled,
                    competingClientSuspected: stalled != ModalDialogDiagnosticCode,
                    failure: WorkerLifecycleFailure.ReadinessTimeout).ConfigureAwait(false);
                return ReadinessVerification.Failed;
            }
            catch (Exception exception) when (IsRecoverableProcessFailure(exception))
            {
                var termination = worker.HasExited
                    ? WorkerTerminationKind.Crash
                    : WorkerTerminationKind.Forced;
                await QuarantineExecutionTargetAsync(
                    attachedConnection,
                    termination,
                    worker.HasExited
                        ? "execution-readiness-worker-exited"
                        : "execution-readiness-control-failed",
                    competingClientSuspected: true).ConfigureAwait(false);
                return ReadinessVerification.Failed;
            }

            // After a valid reply nothing here can quarantine: a completed probe is
            // proof of life for the heartbeat schedule, which a failing clock keeps,
            // and the log entry is best effort.
            _lastSuccessfulExchange = BestEffortDiagnostics.Timestamp(_timeProvider) ?? _lastSuccessfulExchange;
            if (verified.RuntimeIdentity?.ConnectedSpatialAnalyzer.Source ==
                WorkerRuntimeIdentityEvidenceSource.Unavailable)
            {
                // MP code 2 and a retrieved text the worker did not recognize. Only
                // that fact is logged; the text itself never left the worker.
                var generation = Current.Generation;
                var attested = request.MatchingConnectedSpatialAnalyzerAttestation;
                BestEffortDiagnostics.Record(() => LogConnectedVersionUnrecognized(generation, attested));
            }

            if (heldBack)
            {
                // No interaction-mode command and no MP work reach this attachment. Both
                // entry points publish the same diagnostic for a held-back attachment.
                PublishIdentityRejected(verified, "runtime-identity-not-ready");
                return ReadinessVerification.IdentityRejected;
            }

            if (!await ApplyInteractionModeAsync(worker, verified, timeout.Token).ConfigureAwait(false))
            {
                return ReadinessVerification.Failed;
            }
        }

        if (applicationGeneration is null)
        {
            Transition(
                WorkerLifecycleState.Ready,
                _reportedProcessId,
                Current.LastTermination,
                "worker-execution-ready",
                verified);
            return ReadinessVerification.Ready;
        }

        // Readiness opens MP admission, so the Connect's application association is
        // resolved first and published in the same snapshot. Admitted MP work can then
        // never hold the gate ahead of the association (PR #315 review).
        var associated = await ResolveApplicationGenerationAsync(applicationGeneration).ConfigureAwait(false);

        // The lookup can hold the gate for up to its bound, and heartbeats skip that
        // interval. Before readiness opens admission, apply the heartbeat's own checks
        // and retire a dead worker exactly as the heartbeat would (PR #315 review).
        var (alive, diagnosticCode, faultedConnection) =
            await RecheckLivenessAfterHoldAsync(verified).ConfigureAwait(false);
        if (!alive)
        {
            await RetireWorkerAsync(diagnosticCode, faultedConnection,
                lifecycleFailure: WorkerLifecycleFailure.ConnectionFailed).ConfigureAwait(false);
            return ReadinessVerification.Failed;
        }

        Transition(
            WorkerLifecycleState.Ready,
            _reportedProcessId,
            Current.LastTermination,
            associated.HasValue ? "worker-execution-ready" : "worker-execution-ready-application-unconfirmed",
            verified,
            associateApplication: true,
            applicationGeneration: associated);
        return ReadinessVerification.Ready;
    }

    // The worker keeps one activated-SDK observation for its generation, so a
    // verification reply must repeat it. Ready and Connect replies are unprobed, so
    // the verification reply is the first to carry a connected-SA version.
    private static bool ContinuesAttachment(
        WorkerRuntimeIdentitySnapshot? reply, WorkerRuntimeIdentitySnapshot? attached) =>
        reply?.ActivatedSdk == attached?.ActivatedSdk &&
        (reply?.ConnectedSpatialAnalyzer == attached?.ConnectedSpatialAnalyzer ||
            attached?.ConnectedSpatialAnalyzer.Source == WorkerRuntimeIdentityEvidenceSource.Unavailable);

    // The connected SA version describes one live attachment. A retired generation, one
    // that is stopping or stopped, or a connection that is no longer Connected, has none,
    // so the published state drops it; earlier snapshots in the history and the incident
    // keep what was observed. Stopping counts because the worker disposes its SDK
    // connection before it acknowledges Stop, and the supervisor then waits for the
    // process to exit: discovery must not report the ended attachment meanwhile. The
    // activated SDK observation belongs to the generation and stays.
    private static WorkerConnectionSnapshot? WithoutEndedAttachmentVersion(
        WorkerLifecycleState state, WorkerConnectionSnapshot? connection) =>
        connection is
        {
            RuntimeIdentity:
            {
                ConnectedSpatialAnalyzer.Source: WorkerRuntimeIdentityEvidenceSource.RuntimeVerified
            } identity
        } &&
        (state is WorkerLifecycleState.Degraded or WorkerLifecycleState.Stopping or WorkerLifecycleState.Stopped ||
            connection.State != WorkerConnectionState.Connected)
            ? connection with
            {
                RuntimeIdentity = identity with
                {
                    ConnectedSpatialAnalyzer = new(Version: null, WorkerRuntimeIdentityEvidenceSource.Unavailable)
                }
            }
            : connection;

    // Only the readiness probe reads the connected SA version, so a Ready or Connect
    // reply, which describes an attachment that has not been probed, reports it
    // unavailable. A claim there would be published before any probe ran.
    private static bool IsUnprobed(WorkerConnectionSnapshot connection) =>
        connection.RuntimeIdentity?.ConnectedSpatialAnalyzer.Source is null or
            WorkerRuntimeIdentityEvidenceSource.Unavailable;

    // Called with _gate held after a verified readiness probe, before readiness is
    // published (#313). The worker accepts MP work only after the probe, and no admitted
    // MP can run before this step. SA has no getter for the mode, so the MP code is the
    // only evidence. A configured mode that is not applied keeps readiness closed:
    // without it, a state-triggered dialog can hold the STA until the watchdog fires.
    private async Task<bool> ApplyInteractionModeAsync(
        IWorkerProcess worker, WorkerConnectionSnapshot verified, CancellationToken readinessBound)
    {
        if (SpatialAnalyzerInteractionModeCommand.Create(_interactionMode) is not { } command) return true;
        WorkerExecutionResponse? response = null;
        var canContinueExecuting = false;
        int? mpResultCode = null;
        WorkerExecutionDisposition? disposition = null;
        var quarantined = verified;
        var diagnosticCode = "execution-readiness-control-failed";
        var failure = WorkerLifecycleFailure.ReadinessFailed;
        // The step runs within the readiness probe's bound; duration-class budgets never apply.
        // Only the exchange is guarded, so its audit record can never decide readiness.
        try
        {
            (response, canContinueExecuting) = await WorkerCommandExchange.RunAsync(
                worker, command, Guid.NewGuid(), verified.RuntimeIdentity, readinessBound).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Only the bound can cancel this exchange.
            diagnosticCode = StalledExchangeDiagnostic("interaction-mode-apply-timeout");
            failure = WorkerLifecycleFailure.ReadinessTimeout;
        }
        catch (WorkerMessageRejectedException)
        {
            diagnosticCode = "interaction-mode-not-applied";
        }
        catch (Exception exception) when (IsRecoverableProcessFailure(exception))
        {
            diagnosticCode = worker.HasExited
                ? "execution-readiness-worker-exited"
                : "execution-readiness-control-failed";
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Any other exchange failure still quarantines, so the generation never stays verifying.
        }

        if (response is not null)
        {
            mpResultCode = response.Execution?.MpResultCode;
            if (!canContinueExecuting)
            {
                // The reply's connection is the worker's latest account of the SDK.
                disposition = WorkerExecutionOutcome.DispositionFor(response);
                quarantined = response.Connection;
                diagnosticCode = ReplyRetirementDiagnostic(quarantined, "execution-readiness-control-failed");
            }
            else
            {
                // The readiness probe already recorded a proof of life, which a failing clock keeps.
                _lastSuccessfulExchange = BestEffortDiagnostics.Timestamp(_timeProvider) ?? _lastSuccessfulExchange;
                // Only code 2 shows the mode in place; a partial success does not.
                if (response.Execution is { MpSucceeded: true, MpResultCode: 2 })
                {
                    LogInteractionMode(LogLevel.Information, mpResultCode, "interaction-mode-applied");
                    return true;
                }

                diagnosticCode = "interaction-mode-not-applied";
            }
        }

        LogInteractionMode(LogLevel.Warning, mpResultCode, diagnosticCode);
        var termination = worker.HasExited ? WorkerTerminationKind.Crash : WorkerTerminationKind.Forced;
        var incident = disposition.HasValue
            ? new WorkerIncidentSnapshot(Current.Generation, termination, disposition,
                command.OperationId, diagnosticCode, ClassifyIncident(termination, quarantined.Failure))
            : null;
        await QuarantineExecutionTargetAsync(
            quarantined,
            termination,
            diagnosticCode,
            competingClientSuspected: false,
            failure,
            incident).ConfigureAwait(false);
        return false;
    }

    // Called with _gate held when an exchange's bound has elapsed (#313). A blocking
    // SpatialAnalyzer dialog is reported as such; the probe only reads window state,
    // and the dialog is left for the operator. The check is advisory, so its failure
    // keeps the timeout code and never replaces the timeout's handling.
    private string StalledExchangeDiagnostic(string timeoutDiagnosticCode)
    {
        try
        {
            return _modalDialogProbe?.Observe() == SpatialAnalyzerModalDialogState.ModalDialogOpen
                ? ModalDialogDiagnosticCode
                : timeoutDiagnosticCode;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return timeoutDiagnosticCode;
        }
    }

    // An audit record only; a failing logger never changes the readiness outcome.
    private void LogInteractionMode(LogLevel level, int? mpResultCode, string diagnosticCode)
    {
        var generation = Current.Generation;
        BestEffortDiagnostics.Record(() => LogInteractionModeApplied(level, _interactionMode,
            SpatialAnalyzerInteractionModeCommand.MpInteractionMode,
            SpatialAnalyzerInteractionModeCommand.MpDialogInteractionMode,
            generation, mpResultCode, diagnosticCode));
    }

    // Called with _gate held, inside the accepted Connect, before readiness is
    // published. The startup bound limits it: the association is evidence about the
    // application, not a readiness condition, so a generation that is not confirmed
    // in time, or whose lookup fails, stays unassociated.
    private async Task<int?> ResolveApplicationGenerationAsync(
        Func<CancellationToken, Task<int?>> applicationGeneration)
    {
        using var bound = new CancellationTokenSource(_policy.StartupTimeout, _timeProvider);
        try
        {
            return await applicationGeneration(bound.Token).WaitAsync(bound.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }

    // Called with _gate held after a section in which heartbeats could not run. A
    // missing or exited worker fails at once. If a heartbeat fell due during the hold,
    // the heartbeat exchange runs now, under its own timeout, so a broken channel, an
    // unresponsive worker, or a lost SDK process is found before admission opens.
    private async Task<(bool Healthy, string DiagnosticCode, WorkerConnectionSnapshot? Connection)>
        RecheckLivenessAfterHoldAsync(WorkerConnectionSnapshot verified)
    {
        if (Worker is { HasExited: false } &&
            _timeProvider.GetElapsedTime(_lastSuccessfulExchange) < _policy.HeartbeatInterval)
            return (true, "worker-responsive", null);
        try
        {
            return await ProbeWorkerAsync(verified).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return (false, "worker-heartbeat-monitor-failed", null);
        }
    }

    private async Task QuarantineExecutionTargetAsync(
        WorkerConnectionSnapshot connection,
        WorkerTerminationKind termination,
        string diagnosticCode,
        bool competingClientSuspected,
        WorkerLifecycleFailure failure = WorkerLifecycleFailure.ReadinessFailed,
        WorkerIncidentSnapshot? incident = null)
    {
        // The quarantined worker is terminated, so no transitional SDK state outlives it.
        if (connection.State is WorkerConnectionState.Connecting or WorkerConnectionState.Stopping)
        {
            connection = connection with { State = WorkerConnectionState.Faulted };
        }

        if (competingClientSuspected)
        {
            Transition(
                WorkerLifecycleState.Degraded,
                _reportedProcessId == 0 ? null : _reportedProcessId,
                termination,
                diagnosticCode,
                connection with
                {
                    ExecutionReadinessState =
                        WorkerExecutionReadinessState.CompetingClientSuspected,
                    DiagnosticCode = diagnosticCode,
                    TransitionedAt = _timeProvider.GetUtcNow()
                }, lifecycleFailure: failure);
        }

        if (!await CleanupWorkerAsync(force: true, incident, connection).ConfigureAwait(false)) return;
        Transition(
            WorkerLifecycleState.Degraded,
            processId: null,
            termination,
            diagnosticCode,
            connection with
            {
                ExecutionReadinessState =
                    WorkerExecutionReadinessState.OperatorRecoveryRequired,
                DiagnosticCode = diagnosticCode,
                TransitionedAt = _timeProvider.GetUtcNow()
            }, incident, lifecycleFailure: failure);
    }

    // Both callers hold _gate. During the post-hold check the verified connection
    // has yet to be published, so the caller supplies the expected state.
    private async Task<(bool Healthy, string DiagnosticCode, WorkerConnectionSnapshot? Connection)> ProbeWorkerAsync(
        WorkerConnectionSnapshot? expectedConnection)
    {
        var worker = Worker;
        if (worker is null)
        {
            return (false, "worker-missing", null);
        }

        if (worker.HasExited)
        {
            return (false, "worker-exited", null);
        }

        // Let an entered ping/pong exchange finish under its own deadline. Cancelling it
        // from StopRuntimeLoopsAsync could leave a partial frame before Stop reuses the pipe.
        using var timeout = new CancellationTokenSource(_policy.HeartbeatTimeout, _timeProvider);
        var correlationId = Guid.NewGuid();
        try
        {
            await worker.SendAsync(
                WorkerControlMessage.Ping(correlationId),
                timeout.Token).ConfigureAwait(false);
            var response = await worker.ReceiveAsync(timeout.Token).ConfigureAwait(false);
            if (response.Kind != WorkerControlMessageKind.Pong ||
                response.CorrelationId != correlationId ||
                response.Connection is not { } connection ||
                expectedConnection is null)
            {
                return (false, "worker-invalid-heartbeat", null);
            }

            // A lost attachment ends its connected-SA evidence in the worker, so a
            // typed SDK fault may report it unavailable; it retires under that fault.
            if (connection.State == WorkerConnectionState.Faulted && RequiresSdkRecovery(connection) &&
                WorkerCommandExchange.ContinuesIdentity(connection, expectedConnection.RuntimeIdentity))
            {
                return (false, SdkFailureDiagnostic(connection.Failure, "worker-invalid-heartbeat"), connection);
            }

            if (connection.RuntimeIdentity != expectedConnection.RuntimeIdentity ||
                connection.State != expectedConnection.State ||
                connection.ExecutionReadinessState != expectedConnection.ExecutionReadinessState)
            {
                return (false, "worker-invalid-heartbeat", null);
            }

            _lastSuccessfulExchange = _timeProvider.GetTimestamp();
            return (true, "worker-responsive", connection);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return (false, "worker-heartbeat-timeout", null);
        }
        catch (Exception exception) when (IsRecoverableProcessFailure(exception))
        {
            return (false, worker.HasExited ? "worker-exited" : "worker-control-failed", null);
        }
    }

    private async Task RetireWorkerAsync(
        string diagnosticCode,
        WorkerConnectionSnapshot? connection = null,
        string? operationId = null,
        WorkerExecutionDisposition? executionDisposition = null,
        WorkerIncidentKind? incidentKind = null,
        WorkerLifecycleFailure lifecycleFailure = WorkerLifecycleFailure.None)
    {
        var termination = _processLifetime is { ReleaseStarted: false } && Worker?.HasExited == true
            ? WorkerTerminationKind.Crash
            : WorkerTerminationKind.Forced;
        var faultedConnection = connection ?? Current.Connection;
        if (faultedConnection is not null &&
            faultedConnection.State != WorkerConnectionState.Faulted)
        {
            faultedConnection = faultedConnection with
            {
                State = WorkerConnectionState.Faulted,
                // A reported need for operator recovery outlives the worker.
                ExecutionReadinessState = faultedConnection.ExecutionReadinessState ==
                    WorkerExecutionReadinessState.OperatorRecoveryRequired
                        ? WorkerExecutionReadinessState.OperatorRecoveryRequired
                        : WorkerExecutionReadinessState.Unverified,
                DiagnosticCode = diagnosticCode,
                TransitionedAt = ReportingTime(faultedConnection.TransitionedAt)
            };
        }
        else if (faultedConnection is not null)
        {
            // A faulted connection keeps its typed evidence, under the retirement's diagnostic.
            faultedConnection = faultedConnection with { DiagnosticCode = diagnosticCode };
        }

        Transition(
            WorkerLifecycleState.Degraded,
            _reportedProcessId == 0 ? null : _reportedProcessId,
            termination,
            diagnosticCode,
            faultedConnection,
            new WorkerIncidentSnapshot(
                Current.Generation,
                termination,
                executionDisposition,
                operationId,
                diagnosticCode, incidentKind ?? ClassifyIncident(termination, faultedConnection?.Failure)),
            lifecycleFailure: lifecycleFailure);
        await CleanupWorkerAsync(force: true).ConfigureAwait(false);
    }

    private async Task StopWorkerAsync()
    {
        if (_processLifetime is { ReleaseStarted: true } &&
            !await CleanupWorkerAsync(force: true).ConfigureAwait(false)) return;

        var worker = Worker;
        if (worker is null)
        {
            Transition(
                WorkerLifecycleState.Stopped,
                processId: null,
                Current.LastTermination,
                "worker-stopped");
            return;
        }

        var failure = WorkerLifecycleFailure.None;
        var termination = WorkerTerminationKind.Graceful;
        var diagnosticCode = "worker-stopped";
        if (worker.HasExited)
        {
            termination = WorkerTerminationKind.Crash;
            diagnosticCode = "worker-already-exited";
            failure = WorkerLifecycleFailure.StopFailed;
        }
        else
        {
            using var timeout = new CancellationTokenSource(_policy.ShutdownTimeout, _timeProvider);
            var correlationId = Guid.NewGuid();
            var stopPhase = WorkerStopPhase.Send;
            try
            {
                await worker.SendAsync(
                    WorkerControlMessage.Stop(correlationId),
                    timeout.Token).ConfigureAwait(false);
                stopPhase = WorkerStopPhase.Acknowledgement;
                var response = await worker.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                if (response.Kind != WorkerControlMessageKind.Stopped ||
                    response.CorrelationId != correlationId)
                {
                    throw new InvalidDataException(
                        "The worker returned an invalid stop acknowledgement.");
                }

                stopPhase = WorkerStopPhase.ProcessExit;
                await worker.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                termination = WorkerTerminationKind.Forced;
                diagnosticCode = StopDiagnosticCode(stopPhase, "timeout");
                failure = WorkerLifecycleFailure.StopTimeout;
            }
            catch (Exception exception) when (IsRecoverableProcessFailure(exception))
            {
                termination = worker.HasExited
                    ? WorkerTerminationKind.Crash
                    : WorkerTerminationKind.Forced;
                diagnosticCode = StopDiagnosticCode(stopPhase, "failed");
                failure = WorkerLifecycleFailure.StopFailed;
            }
        }

        if (!await CleanupWorkerAsync(force: termination != WorkerTerminationKind.Graceful)
            .ConfigureAwait(false)) return;
        Transition(
            WorkerLifecycleState.Stopped,
            processId: null,
            termination,
            diagnosticCode, lifecycleFailure: failure);
    }

    // A caller that has not yet published its connection evidence passes it, so an
    // incomplete cleanup keeps that evidence.
    private async Task<bool> CleanupWorkerAsync(
        bool force, WorkerIncidentSnapshot? incident = null, WorkerConnectionSnapshot? evidence = null)
    {
        var lifetime = _processLifetime;
        if (lifetime is null) return true;

        var status = await lifetime.ReleaseAsync(force, _policy.ShutdownTimeout).ConfigureAwait(false);
        if (status != WorkerCleanupStatus.Complete)
        {
            var diagnostic = status == WorkerCleanupStatus.ExitUnconfirmed
                ? "worker-termination-unconfirmed" : "worker-resources-unreleased";
            Transition(WorkerLifecycleState.Degraded,
                _reportedProcessId == 0 ? null : _reportedProcessId,
                WorkerTerminationKind.Forced, diagnostic,
                (evidence ?? Current.Connection) is { } connection ? connection with
                {
                    State = WorkerConnectionState.Faulted,
                    ExecutionReadinessState = WorkerExecutionReadinessState.OperatorRecoveryRequired,
                    DiagnosticCode = diagnostic,
                    TransitionedAt = _timeProvider.GetUtcNow()
                } : null, incident, cleanupStatus: status, lifecycleFailure: WorkerLifecycleFailure.CleanupIncomplete);
            return false;
        }

        _processLifetime = null;
        _reportedProcessId = 0;
        return true;
    }

    private void Transition(
        WorkerLifecycleState state,
        int? processId,
        WorkerTerminationKind termination,
        string diagnosticCode,
        WorkerConnectionSnapshot? connection = null,
        WorkerIncidentSnapshot? incident = null,
        WorkerCleanupStatus? cleanupStatus = null,
        WorkerLifecycleFailure lifecycleFailure = WorkerLifecycleFailure.None,
        bool associateApplication = false,
        int? applicationGeneration = null)
    {
        connection = WithoutEndedAttachmentVersion(state, connection);
        var queue = _executionQueue;
        var snapshot = new WorkerLifecycleSnapshot(
            state,
            _generation,
            processId,
            _recoveryCount,
            termination,
            diagnosticCode,
            connection,
            ReportingTime(Current.TransitionedAt),
            _identityPolicy.Evaluate(connection?.RuntimeIdentity),
            StateRevision: 0,
            incident ?? Current.LastIncident,
            AdmissionOpen: state == WorkerLifecycleState.Ready &&
                queue is { IsClosed: false } && queue.Generation == _generation,
            ApplicationGeneration: connection?.State == WorkerConnectionState.Connected
                ? associateApplication
                    ? applicationGeneration
                    : Current.Generation == _generation ? Current.ApplicationGeneration : null
                : null,
            CleanupStatus: cleanupStatus, LifecycleFailure: lifecycleFailure);
        PublishSnapshot(snapshot, queue);
    }

    // A failed consumer closes its queue outside the gate (CloseAdmission). The revision
    // and admission are therefore fixed under the history lock, in publication order, so
    // no snapshot published after that queue closes reports its admission open (#405).
    private void PublishSnapshot(WorkerLifecycleSnapshot snapshot, WorkerExecutionQueue? queue)
    {
        lock (_historyLock)
        {
            snapshot = snapshot with
            {
                StateRevision = Interlocked.Increment(ref _stateRevision),
                AdmissionOpen = snapshot.AdmissionOpen && queue is { IsClosed: false }
            };
            Record(snapshot);
        }
        // Reporting never decides a lifecycle outcome. The snapshot is already published,
        // and a failing logger cannot skip the cleanup or consumer completion after it.
        try
        {
            LogTransition(snapshot);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The transition stands; only its log entry is lost.
        }
    }

    // A snapshot's reporting time only. A failing clock falls back to the previous time
    // rather than stopping admission closure, retirement or cleanup.
    private DateTimeOffset ReportingTime(DateTimeOffset fallback)
    {
        try
        {
            return _timeProvider.GetUtcNow();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return fallback;
        }
    }

    // Called with _historyLock held.
    private void Record(WorkerLifecycleSnapshot snapshot)
    {
        _current = snapshot;
        _history.Add(snapshot);
        var excess = _history.Count - _policy.LifecycleHistoryCapacity;
        if (excess > 0)
        {
            _history.RemoveRange(0, excess);
        }
    }

    private void LogTransition(WorkerLifecycleSnapshot snapshot) =>
        LogWorkerTransition(
            snapshot.State == WorkerLifecycleState.Degraded ? LogLevel.Error :
                snapshot.Connection?.State == WorkerConnectionState.Connected &&
                snapshot.RuntimeIdentity?.AllowsExecution == false ? LogLevel.Warning : LogLevel.Information,
            snapshot.State,
            snapshot.Generation,
            snapshot.RecoveryCount,
            snapshot.LastTermination,
            snapshot.DiagnosticCode,
            snapshot.Connection?.State,
            snapshot.Connection?.ExecutionReadinessState,
            snapshot.Connection?.StatusCode,
            snapshot.RuntimeIdentity?.ActivatedSdk.Source,
            snapshot.RuntimeIdentity?.ActivatedSdk.MatchState,
            snapshot.RuntimeIdentity?.ConnectedSpatialAnalyzer.Source,
            snapshot.RuntimeIdentity?.ConnectedSpatialAnalyzer.MatchState);

    [LoggerMessage(
        EventId = 1201,
        Message = "Worker transitioned to {WorkerState} at generation {Generation} with recovery count {RecoveryCount}, termination {Termination}, diagnostic {DiagnosticCode}, connection state {ConnectionState}, execution readiness {ExecutionReadinessState}, ConnectEx status {StatusCode}, activated SDK identity {ActivatedSdkIdentitySource}/{ActivatedSdkIdentityMatchState}, and connected SA identity {ConnectedSaIdentitySource}/{ConnectedSaIdentityMatchState}.")]
    private partial void LogWorkerTransition(
        LogLevel level,
        WorkerLifecycleState workerState,
        int generation,
        int recoveryCount,
        WorkerTerminationKind termination,
        string diagnosticCode,
        WorkerConnectionState? connectionState,
        WorkerExecutionReadinessState? executionReadinessState,
        int? statusCode,
        RuntimeIdentityEvidenceSource? activatedSdkIdentitySource,
        RuntimeIdentityMatchState? activatedSdkIdentityMatchState,
        RuntimeIdentityEvidenceSource? connectedSaIdentitySource,
        RuntimeIdentityMatchState? connectedSaIdentityMatchState);

    [LoggerMessage(
        EventId = 1202,
        Message = "SA interaction mode {SaInteractionMode} with MP mode {MpInteractionMode} and MP dialog mode {MpDialogInteractionMode} on generation {Generation}: MP result {MpResultCode}, diagnostic {DiagnosticCode}.")]
    private partial void LogInteractionModeApplied(
        LogLevel level,
        SpatialAnalyzerInteractionMode saInteractionMode,
        global::Briosa.MpInteractionMode mpInteractionMode,
        global::Briosa.MpDialogInteractionMode mpDialogInteractionMode,
        int generation,
        int? mpResultCode,
        string diagnosticCode);

    private void LogStartPhase(LogLevel level, string phase, long? startTimestamp)
    {
        var elapsed = BestEffortDiagnostics.ElapsedMilliseconds(_timeProvider, startTimestamp);
        var generation = _generation;
        BestEffortDiagnostics.Record(() => LogWorkerStartPhase(level, generation, phase, elapsed));
    }

    [LoggerMessage(
        EventId = 1203,
        Message = "Worker generation {Generation} start phase {Phase} after {ElapsedMilliseconds} ms.")]
    private partial void LogWorkerStartPhase(
        LogLevel level,
        int generation,
        string phase,
        long elapsedMilliseconds);

    // Value-free: the worker discards the probe's text, and only whether a matching
    // connected-SA attestation was configured is recorded.
    [LoggerMessage(
        EventId = 1204,
        Level = LogLevel.Warning,
        Message = "The readiness probe on generation {Generation} completed but the connected SA version text was not in a recognized format, so the connected SA version is unavailable at runtime; matching connected SA attestation configured: {MatchingAttestationConfigured}.")]
    private partial void LogConnectedVersionUnrecognized(
        int generation,
        bool matchingAttestationConfigured);


    private WorkerExecutionOutcome QueueClosed(int generation, Guid correlationId) =>
        RefusedBeforeDispatch(Current, generation, correlationId, "worker-execution-queue-closed");

    private static WorkerExecutionOutcome ExecutionNotReady(
        WorkerLifecycleSnapshot snapshot, Guid correlationId, bool workerMissing = false) =>
        RefusedBeforeDispatch(snapshot, snapshot.Generation, correlationId,
            snapshot.State == WorkerLifecycleState.Ready && !workerMissing
                ? GetExecutionNotReadyDiagnostic(snapshot)
                : "worker-not-ready");

    private static WorkerExecutionOutcome RefusedBeforeDispatch(
        WorkerLifecycleSnapshot snapshot, int generation, Guid correlationId, string diagnostic)
    {
        // A mapping can outlive its queue. A successor's recovery state says
        // nothing about the generation that accepted the reservation.
        var sameGeneration = snapshot.Generation == generation;
        if (sameGeneration)
        {
            diagnostic = SpatialAnalyzerSdkLifecycleStateProjection.ToRecoveryState(snapshot) switch
            {
                global::Briosa.SpatialAnalyzerSdkRecoveryState.RecoveryAvailable => SdkRecoveryRequiredDiagnosticCode,
                global::Briosa.SpatialAnalyzerSdkRecoveryState.OperatorActionRequired when snapshot.Connection is null =>
                    SdkOperatorActionRequiredDiagnosticCode,
                _ => diagnostic
            };
        }

        return new(WorkerExecutionStatus.Unavailable, WorkerExecutionDisposition.NotStarted,
            null, sameGeneration ? snapshot.Connection : null, diagnostic, generation, correlationId);
    }

    private static string GetExecutionNotReadyDiagnostic(
        WorkerLifecycleSnapshot snapshot)
    {
        if (!snapshot.AdmissionOpen) return "worker-admission-closed";
        if (snapshot.Connection?.State != WorkerConnectionState.Connected)
        {
            return "sdk-connection-not-ready";
        }

        if (snapshot.RuntimeIdentity?.AllowsExecution != true)
        {
            return "runtime-identity-not-ready";
        }

        // A worker's diagnostic cannot establish that its generation has retired.
        return WorkerExecutionOutcome.IsSupervisorRefusal(snapshot.Connection.DiagnosticCode)
            ? "sdk-connection-not-ready"
            : snapshot.Connection.DiagnosticCode;
    }

    private static WorkerIncidentKind ClassifyIncident(
        WorkerTerminationKind termination, WorkerConnectionFailure? failure) => failure switch
    {
        WorkerConnectionFailure.ActivationFailed or WorkerConnectionFailure.NotStarted => WorkerIncidentKind.StartFailed,
        WorkerConnectionFailure.ProcessExited => WorkerIncidentKind.SdkProcessExited,
        WorkerConnectionFailure.ConnectFailed or WorkerConnectionFailure.LivenessUnavailable => WorkerIncidentKind.SdkConnectionLost,
        _ => termination == WorkerTerminationKind.Crash
            ? WorkerIncidentKind.WorkerProcessExited : WorkerIncidentKind.ControlChannelLost
    };

    private static bool RequiresSdkRecovery(WorkerConnectionSnapshot connection) =>
        connection.Failure != WorkerConnectionFailure.None;

    // A typed SDK fault is named by its type, never by the reply's free-form text. Each
    // code is the one the worker's connection manager reports for that failure.
    private static string SdkFailureDiagnostic(WorkerConnectionFailure failure, string fallback) => failure switch
    {
        WorkerConnectionFailure.ActivationFailed => "sdk-client-activation-failed",
        WorkerConnectionFailure.NotStarted => "sdk-not-started",
        WorkerConnectionFailure.ConnectFailed => "connect-ex-failed",
        WorkerConnectionFailure.ProcessExited => "sdk-process-exited",
        WorkerConnectionFailure.LivenessUnavailable => "sdk-process-liveness-unavailable",
        _ => fallback
    };

    // A reply reporting a typed SDK fault retires under that fault, as heartbeat and
    // Connect replies do. Any other loss of readiness is a control failure.
    private static string ReplyRetirementDiagnostic(
        WorkerConnectionSnapshot connection, string controlFailureDiagnostic) =>
        SdkFailureDiagnostic(connection.Failure, controlFailureDiagnostic);

    [LoggerMessage(EventId = 1300, Level = LogLevel.Information,
        Message = "Dispatch {CorrelationId} operation {OperationId} on generation {Generation} with duration class {DurationClass} and execution budget {ExecutionBudgetMilliseconds} ms.")]
    private partial void LogExecutionDispatched(Guid correlationId, string operationId, int generation,
        OperationDurationClass durationClass, double executionBudgetMilliseconds);

    [LoggerMessage(EventId = 1301,
        Message = "Execution resolved {CorrelationId} operation {OperationId} generation {Generation}: disposition {ExecutionDisposition}, MP retrieved {MpResultRetrieved}, code {MpResultCode}, outcome {MpOutcome}, outputs {OutputRetrievalOutcome}, SDK {SdkDurationMilliseconds} ms, admission {AdmissionMilliseconds} ms, queue {QueueMilliseconds} ms, exchange {ExchangeMilliseconds} ms, replay {ReplaySafety}, diagnostic {DiagnosticCode}.")]
    private partial void LogExecutionResolved(LogLevel level, Guid correlationId, string operationId,
        int generation, string executionDisposition, bool? mpResultRetrieved, int? mpResultCode,
        string mpOutcome, string outputRetrievalOutcome, long? sdkDurationMilliseconds,
        double admissionMilliseconds, double queueMilliseconds, double exchangeMilliseconds,
        global::Briosa.ReplaySafety replaySafety, string diagnosticCode);

    private static bool IsRecoverableProcessFailure(Exception exception) =>
        exception is IOException or
            InvalidDataException or
            InvalidOperationException or
            ObjectDisposedException or
            Win32Exception or
            JsonException;

    private static string StopDiagnosticCode(WorkerStopPhase phase, string outcome) =>
        $"worker-stop-{phase switch
        {
            WorkerStopPhase.Send => "send",
            WorkerStopPhase.Acknowledgement => "ack",
            WorkerStopPhase.ProcessExit => "exit",
            _ => throw new ArgumentOutOfRangeException(nameof(phase), phase, null)
        }}-{outcome}";

    private enum WorkerStopPhase
    {
        Send,
        Acknowledgement,
        ProcessExit
    }
}
