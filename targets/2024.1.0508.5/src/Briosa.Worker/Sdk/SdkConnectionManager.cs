using Briosa.Worker.Control;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Briosa.Worker.Sdk;

/// <summary>
/// Owns at most one active SDK adapter and exposes its deterministic connection lifecycle.
/// </summary>
internal sealed class SdkConnectionManager : IAsyncDisposable
{
    internal const string NotReadyDiagnosticCode = "sdk-connection-not-ready";
    internal const string VerificationOperationId =
        "file_operations.get_working_directory";
    internal const string VerificationStepName = "Get Working Directory";
    internal const string VerificationOutputName = "Directory";
    internal const string VerificationOutputBinding = "GetStringArg";

    private static readonly WorkerMpCommand VerificationCommand = new(
        VerificationOperationId,
        VerificationStepName,
        inputArguments: [],
        [new WorkerMpOutputArgument(
            VerificationOutputName,
            WorkerMpValueKind.Text,
            VerificationOutputBinding)]);

    [SuppressMessage(
        "Usage",
        "CA2213:Disposable fields should be disposed",
        Justification = "The gate remains usable so racing callers can observe the stable Stopping outcome.")]
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<SdkConnectionSnapshot> _history = [];
    private readonly Lock _historyLock = new();
    private readonly SdkConnectionPolicy _policy;
    private readonly Func<ISpatialAnalyzerSdk> _sdkFactory;
    private readonly string _targetHost;
    private readonly TimeProvider _timeProvider;
    private SerializedSdkExecutor? _executor;
    private SdkConnectionSnapshot _current;
    private string? _activatedSdkVersion;
    private int _disposeState;

    public SdkConnectionManager(
        string targetHost,
        SdkConnectionPolicy policy,
        Func<ISpatialAnalyzerSdk> sdkFactory,
        TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetHost);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(sdkFactory);

        _targetHost = targetHost;
        _policy = policy;
        _sdkFactory = sdkFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _current = new SdkConnectionSnapshot(
            SdkConnectionState.Disconnected,
            _targetHost,
            StatusCode: null,
            Attempt: 0,
            _policy.MaximumAttempts,
            "connection-not-started",
            _timeProvider.GetUtcNow());
        _history.Add(_current);
    }

    public SdkConnectionSnapshot Current
    {
        get
        {
            lock (_historyLock)
            {
                return _current;
            }
        }
    }

    public IReadOnlyList<SdkConnectionSnapshot> History
    {
        get
        {
            lock (_historyLock)
            {
                return [.. _history];
            }
        }
    }

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Vendor COM activation failures are converted into a safe lifecycle outcome.")]
    public async Task<SdkConnectionSnapshot> StartAsync(
        CancellationToken cancellationToken = default)
    {
        if (Current.State == SdkConnectionState.Stopping)
        {
            return Current;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_executor is not null)
            {
                return Current;
            }

            try
            {
                _executor = new SerializedSdkExecutor(_sdkFactory);
                _activatedSdkVersion = await _executor.GetActivatedSdkVersionAsync(cancellationToken).ConfigureAwait(false);
                Transition(
                    SdkConnectionState.Disconnected,
                    statusCode: null,
                    attempt: 0,
                    "sdk-started");
            }
            catch (Exception)
            {
                await ReleaseExecutor().ConfigureAwait(false);
                Transition(
                    SdkConnectionState.Faulted,
                    statusCode: null,
                    attempt: 0,
                    "sdk-client-activation-failed", failure: WorkerConnectionFailure.ActivationFailed);
            }

            return Current;
        }
        finally
        {
            _gate.Release();
        }
    }

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Vendor activation and ConnectEx failures are converted into safe connection outcomes.")]
    public async Task<SdkConnectionSnapshot> ConnectAsync(
        CancellationToken cancellationToken = default)
    {
        if (Current.State == SdkConnectionState.Stopping)
        {
            return Current;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Current.State is SdkConnectionState.Connected or SdkConnectionState.Stopping)
            {
                return Current;
            }

            for (var attempt = 1; attempt <= _policy.MaximumAttempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Transition(
                    SdkConnectionState.Connecting,
                    statusCode: null,
                    attempt,
                    "connect-ex-started");

                SdkConnectionResult result;
                try
                {
                    var executor = _executor;
                    if (executor is null)
                    {
                        Transition(
                            SdkConnectionState.Faulted,
                            statusCode: null,
                            attempt,
                            "sdk-not-started", failure: WorkerConnectionFailure.NotStarted);
                        return Current;
                    }

                    result = await executor.ConnectAsync(_targetHost, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    var failure = _executor is null ? WorkerConnectionFailure.ActivationFailed : WorkerConnectionFailure.ConnectFailed;
                    var diagnosticCode = _executor is null
                        ? "sdk-client-activation-failed"
                        : "connect-ex-failed";
                    await ReleaseExecutor().ConfigureAwait(false);
                    result = new SdkConnectionResult(
                        SdkConnectionStatus.Unavailable,
                        StatusCode: null,
                        diagnosticCode, failure);
                }

                if (result.Status == SdkConnectionStatus.Connected)
                {
                    Transition(
                        SdkConnectionState.Connected,
                        result.StatusCode,
                        attempt,
                        result.DiagnosticCode ?? "connect-ex-connected",
                        SdkExecutionReadinessState.Unverified);
                    return Current;
                }

                var failureCode = result.DiagnosticCode ?? "connect-ex-unavailable";
                if (attempt == _policy.MaximumAttempts || !_policy.ShouldRetry(result))
                {
                    Transition(
                        SdkConnectionState.Faulted,
                        result.StatusCode,
                        attempt,
                        failureCode,
                        SdkExecutionReadinessState.Unverified, result.Failure);
                    return Current;
                }

                Transition(
                    SdkConnectionState.Connecting,
                    result.StatusCode,
                    attempt,
                    failureCode, failure: result.Failure);
                try
                {
                    await Task.Delay(
                        _policy.RetryDelay,
                        _timeProvider,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    Transition(
                        SdkConnectionState.Faulted,
                        result.StatusCode,
                        attempt,
                        "connection-retry-cancelled");
                    throw;
                }
            }

            throw new UnreachableException();
        }
        finally
        {
            _gate.Release();
        }
    }

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "SDK engine loss must become a stable lifecycle state instead of escaping the worker heartbeat.")]
    public async Task<SdkConnectionSnapshot> ProbeLivenessAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var executor = _executor;
            if (executor is null || Current.State == SdkConnectionState.Stopping)
            {
                return Current;
            }

            SdkLivenessStatus liveness;
            try
            {
                liveness = await executor.GetLivenessAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception)
            {
                liveness = SdkLivenessStatus.Unavailable;
            }

            if (liveness == SdkLivenessStatus.Alive)
            {
                return Current;
            }

            var observed = Current;
            Transition(
                SdkConnectionState.Faulted,
                observed.StatusCode,
                observed.Attempt,
                liveness == SdkLivenessStatus.ProcessExited
                    ? "sdk-process-exited"
                    : "sdk-process-liveness-unavailable",
                SdkExecutionReadinessState.Unverified,
                liveness == SdkLivenessStatus.ProcessExited
                    ? WorkerConnectionFailure.ProcessExited : WorkerConnectionFailure.LivenessUnavailable);
            return Current;
        }
        finally
        {
            _gate.Release();
        }
    }

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "A completed adapter failure is converted into a fail-closed verification outcome; process loss is supervised outside the worker.")]
    public async Task<SdkConnectionSnapshot> VerifyExecutionAsync(
        CancellationToken cancellationToken = default)
    {
        var observed = Current;
        if (!CanVerifyExecution(observed))
        {
            return observed;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            observed = Current;
            var executor = _executor;
            if (executor is null || !CanVerifyExecution(observed))
            {
                return observed;
            }

            Transition(
                SdkConnectionState.Connected,
                observed.StatusCode,
                observed.Attempt,
                "execution-readiness-probe-started",
                SdkExecutionReadinessState.Verifying);

            WorkerMpExecutionResult execution;
            try
            {
                execution = await executor.ExecuteAsync(
                    VerificationCommand,
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                Transition(
                    SdkConnectionState.Connected,
                    observed.StatusCode,
                    observed.Attempt,
                    "execution-readiness-probe-failed",
                    SdkExecutionReadinessState.OperatorRecoveryRequired);
                return Current;
            }

            var verification = ClassifyVerification(execution);
            Transition(
                SdkConnectionState.Connected,
                observed.StatusCode,
                observed.Attempt,
                verification.DiagnosticCode,
                verification.Verified
                    ? SdkExecutionReadinessState.ExecutionReady
                    : SdkExecutionReadinessState.OperatorRecoveryRequired);
            return Current;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SdkRequestResult> ExecuteAsync(
        WorkerMpCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var observed = Current;
        if (!CanExecute(observed))
        {
            return Unavailable(observed);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            observed = Current;
            var executor = _executor;
            if (executor is null || !CanExecute(observed))
            {
                return Unavailable(observed);
            }

            var execution = await executor.ExecuteAsync(command, CancellationToken.None)
                .ConfigureAwait(false);
            return new SdkRequestResult(
                SdkRequestStatus.Completed,
                execution,
                observed,
                DiagnosticCode: null);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeState, 1) != 0)
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            Transition(
                SdkConnectionState.Stopping,
                Current.StatusCode,
                Current.Attempt,
                "connection-stopping");
            await ReleaseExecutor().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static bool CanVerifyExecution(SdkConnectionSnapshot connection) =>
        connection.State == SdkConnectionState.Connected &&
        connection.ExecutionReadinessState is not
            (SdkExecutionReadinessState.ExecutionReady or SdkExecutionReadinessState.OperatorRecoveryRequired);

    private static bool CanExecute(SdkConnectionSnapshot connection) =>
        connection.State == SdkConnectionState.Connected &&
        connection.ExecutionReadinessState == SdkExecutionReadinessState.ExecutionReady;

    private static SdkRequestResult Unavailable(SdkConnectionSnapshot connection) =>
        new(
            SdkRequestStatus.Unavailable,
            Execution: null,
            connection,
            NotReadyDiagnosticCode);

    private async ValueTask ReleaseExecutor()
    {
        var executor = _executor;
        _executor = null;
        if (executor is not null)
        {
            await executor.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void Transition(
        SdkConnectionState state,
        int? statusCode,
        int attempt,
        string diagnosticCode,
        SdkExecutionReadinessState? executionReadinessState = null,
        WorkerConnectionFailure failure = WorkerConnectionFailure.None)
    {
        var snapshot = new SdkConnectionSnapshot(
            state,
            _targetHost,
            statusCode,
            attempt,
            _policy.MaximumAttempts,
            diagnosticCode,
            _timeProvider.GetUtcNow(),
            executionReadinessState ?? Current.ExecutionReadinessState,
            _activatedSdkVersion, failure);
        lock (_historyLock)
        {
            _current = snapshot;
            _history.Add(snapshot);
        }
    }

    private static (bool Verified, string DiagnosticCode) ClassifyVerification(WorkerMpExecutionResult execution)
    {
        // A per-call SDK fault during the probe keeps the code an escaping
        // adapter exception produces.
        if (execution is WorkerSdkCallFaulted)
        {
            return (false, "execution-readiness-probe-failed");
        }

        if (!execution.ExecuteStepReturned)
        {
            return (false, "execution-readiness-probe-rejected");
        }

        // Only full success proves readiness; a partial success (code 4) does not.
        if (!execution.MpResultRetrieved ||
            !execution.MpSucceeded ||
            execution.MpResultCode != WorkerMpResultCodes.Success)
        {
            return (false, "execution-readiness-probe-mp-failed");
        }

        var output = execution.OutputValues.Count == 1
            ? execution.OutputValues[0]
            : null;
        return output is WorkerRetrievedOutput
        {
            Name: VerificationOutputName,
            Kind: WorkerMpValueKind.Text,
            Retrieved: true,
            Value: WorkerTextValue { Value: not null }
        }
                ? (true, "execution-readiness-verified")
                : (false, "execution-readiness-probe-output-invalid");
    }
}
