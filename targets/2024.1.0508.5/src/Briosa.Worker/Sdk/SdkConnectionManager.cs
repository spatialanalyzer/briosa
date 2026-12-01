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

    // The readiness probe is worker-internal. It never passes through the public
    // Make a System String operation, so that operation's policy (including a deny
    // override), auditing and duration classes cannot affect it. The identifier only
    // labels the probe inside the worker.
    internal const string VerificationOperationId = "worker.execution_readiness_probe";
    internal const string VerificationStepName = "Make a System String";
    internal const string VerificationInputName = "String Content";
    internal const string VerificationInputBinding = "SetSystemStringArg";
    internal const string VerificationOutputName = "Resultant String";
    internal const string VerificationOutputBinding = "GetStringArg";

    // A healthy attachment the identity rule holds back reports the same code the
    // host publishes for it, so no new code exists on any path.
    internal const string IdentityNotReadyDiagnosticCode = "runtime-identity-not-ready";

    // Value-free by construction: the probe's text is never written anywhere.
    internal const string UnrecognizedVersionDiagnostic =
        "Briosa.Worker: the readiness probe returned SA version text in an unrecognized format; the connected SA version is unavailable.";

    private static readonly WorkerMpCommand VerificationCommand = new(
        VerificationOperationId,
        VerificationStepName,
        [new WorkerMpInputArgument(
            VerificationInputName,
            WorkerMpValueKind.SystemString,
            new WorkerChoiceValue<WorkerSystemStringValue>(WorkerSystemStringValue.SaVersion),
            VerificationInputBinding)],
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
    private readonly TextWriter _diagnostics;
    private SerializedSdkExecutor? _executor;
    private SdkConnectionSnapshot _current;
    private string? _activatedSdkVersion;

    // Per-attachment evidence, changed only under _gate. The readiness probe runs at
    // most once per attachment, and its version lives only while that attachment is
    // Connected: Transition clears both whenever the state leaves Connected
    // (attachment loss, fault, a new ConnectEx attempt, stop).
    private string? _connectedSpatialAnalyzerVersion;
    private bool _attachmentVerified;
    private int _disposeState;

    public SdkConnectionManager(
        string targetHost,
        SdkConnectionPolicy policy,
        Func<ISpatialAnalyzerSdk> sdkFactory,
        TimeProvider? timeProvider = null,
        TextWriter? diagnostics = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetHost);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(sdkFactory);

        _targetHost = targetHost;
        _policy = policy;
        _sdkFactory = sdkFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _diagnostics = diagnostics ?? TextWriter.Null;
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

    /// <summary>
    /// Runs the readiness probe once for the current attachment and decides, in the
    /// same step under the gate, whether this worker accepts MP work. The probe is
    /// <c>Make a System String</c> with <c>SA Version</c>: it proves the execution
    /// channel and reads the connected SpatialAnalyzer version. A second call on the
    /// same attachment returns the current snapshot without another MP call.
    /// </summary>
    /// <remarks>
    /// A failed probe (SDK fault, ExecuteStep false, MP code other than 2, output
    /// not retrieved or of the wrong shape) is terminal: OperatorRecoveryRequired.
    /// After MP code 2, a recognized version that equals the expected one arms
    /// ExecutionReady and one that differs keeps the attachment Connected and
    /// Unverified. Text that is retrieved but not recognized leaves the version
    /// unavailable; execution is then armed only when the host reports a matching
    /// connected-SA attestation. A recognized version always takes precedence over
    /// the attestation.
    /// </remarks>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "A completed adapter failure is converted into a fail-closed verification outcome; process loss is supervised outside the worker.")]
    public async Task<SdkConnectionSnapshot> VerifyExecutionAsync(
        WorkerExecutionVerificationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!WorkerSpatialAnalyzerVersion.IsCanonical(request.ExpectedSpatialAnalyzerVersion))
        {
            throw new ArgumentException("The expected SpatialAnalyzer version is not canonical.", nameof(request));
        }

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
            if (executor is null || _attachmentVerified || !CanVerifyExecution(observed))
            {
                return observed;
            }

            // One-shot: whatever the probe proves, this attachment is never probed again.
            _attachmentVerified = true;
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

            var probe = ClassifyVerification(execution);
            if (probe.FailureCode is { } failureCode)
            {
                Transition(
                    SdkConnectionState.Connected,
                    observed.StatusCode,
                    observed.Attempt,
                    failureCode,
                    SdkExecutionReadinessState.OperatorRecoveryRequired);
                return Current;
            }

            if (probe.ConnectedVersion is null)
            {
                BestEffortDiagnostic(UnrecognizedVersionDiagnostic);
            }

            _connectedSpatialAnalyzerVersion = probe.ConnectedVersion;
            var armed = probe.ConnectedVersion is { } version
                ? string.Equals(version, request.ExpectedSpatialAnalyzerVersion, StringComparison.Ordinal)
                : request.MatchingConnectedSpatialAnalyzerAttestation;
            Transition(
                SdkConnectionState.Connected,
                observed.StatusCode,
                observed.Attempt,
                armed ? "execution-readiness-verified" : IdentityNotReadyDiagnosticCode,
                armed
                    ? SdkExecutionReadinessState.ExecutionReady
                    : SdkExecutionReadinessState.Unverified);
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
        // Connected-SA evidence belongs to one attachment. Every state but
        // Connected ends it, so the next attachment starts unverified and unprobed.
        if (state != SdkConnectionState.Connected)
        {
            _connectedSpatialAnalyzerVersion = null;
            _attachmentVerified = false;
        }

        var snapshot = new SdkConnectionSnapshot(
            state,
            _targetHost,
            statusCode,
            attempt,
            _policy.MaximumAttempts,
            diagnosticCode,
            _timeProvider.GetUtcNow(),
            executionReadinessState ?? Current.ExecutionReadinessState,
            _activatedSdkVersion, failure, _connectedSpatialAnalyzerVersion);
        lock (_historyLock)
        {
            _current = snapshot;
            _history.Add(snapshot);
        }
    }

    // A diagnostics writer that fails never changes the verification outcome.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Reporting is best effort; the readiness decision must not depend on the diagnostics writer.")]
    private void BestEffortDiagnostic(string line)
    {
        try
        {
            _diagnostics.WriteLine(line);
            _diagnostics.Flush();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
        }
    }

    // FailureCode: null when the probe ran with MP code 2 and returned its one text
    // output, which proves the execution channel; otherwise the terminal code.
    // ConnectedVersion: the canonical version when that text was recognized,
    // otherwise null. The text itself goes no further than this method.
    private static (string? FailureCode, string? ConnectedVersion) ClassifyVerification(
        WorkerMpExecutionResult execution)
    {
        // A per-call SDK fault during the probe keeps the code an escaping
        // adapter exception produces.
        if (execution is WorkerSdkCallFaulted)
        {
            return ("execution-readiness-probe-failed", null);
        }

        // An argument the SDK refused (WorkerArgumentsRejected) also never reached
        // ExecuteStep, so it counts as a rejected probe.
        if (!execution.ExecuteStepReturned)
        {
            return ("execution-readiness-probe-rejected", null);
        }

        // Only full success proves readiness; a partial success (code 4) does not.
        // A release without the SA Version choice fails here, as a probe failure.
        if (!execution.MpResultRetrieved ||
            !execution.MpSucceeded ||
            execution.MpResultCode != WorkerMpResultCodes.Success)
        {
            return ("execution-readiness-probe-mp-failed", null);
        }

        var output = execution.OutputValues.Count == 1
            ? execution.OutputValues[0]
            : null;
        if (output is not WorkerRetrievedOutput
            {
                Name: VerificationOutputName,
                Kind: WorkerMpValueKind.Text,
                Retrieved: true,
                Value: WorkerTextValue { Value: { } text }
            })
        {
            return ("execution-readiness-probe-output-invalid", null);
        }

        return (null, SpatialAnalyzerVersionText.TryParse(text, out var version) ? version : null);
    }
}
