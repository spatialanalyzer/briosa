using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Briosa.Worker.Control;
using Microsoft.Win32.SafeHandles;
using Api = global::Briosa;

namespace Briosa.LicensedProbes;

/// <summary>
/// Worker path for probes the public API intentionally cannot express. The
/// harness acts as a minimal host for one unchanged Briosa.Worker process over
/// the existing private control protocol, exactly as the server supervisor does:
/// the worker owns the only SDK client on its single STA, reports runtime SDK
/// identity, attaches with one ConnectEx attempt, and proves execution readiness
/// before any probe. Its readiness probe also reads the connected SpatialAnalyzer
/// version, and the harness, like the server, accepts the worker's armed reply
/// only when that evidence satisfies the exact-target rule. The harness sends
/// each command once and never retries. After an unknown outcome it normally
/// terminates the worker. Probe 61 leaves it alone for operator review.
/// Like the server supervisor, it checks for a SpatialAnalyzer modal dialog when a step's
/// deadline elapses (#313), with the server's own detector. Once it sees either stop
/// signal it launches, sends and terminates nothing more. Disposal then only releases
/// the harness's own handles, without even a graceful stop.
/// </summary>
internal sealed class WorkerTransport : IProbeTransport
{
    public const string TimeoutTransport = "worker:timeout";
    public const string TimeoutDiagnosticCode = "worker-step-timeout";

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan AttachTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(15);

    private readonly string _workerPath;
    private readonly TimeSpan _stepTimeout;
    private readonly IProcessCensus _census;
    private readonly Func<bool>? _modalDialogOpen;
    private readonly bool _matchingConnectedSaAttestation;
    private ProbeStopSignals _signals = ProbeStopSignals.Never;
    private NamedPipeServerStream? _pipe;
    private CountingStream? _counter;
    private WorkerControlChannel? _channel;
    private Process? _process;
    private Func<Task> _terminateWorker;
    private bool _faulted;
    private bool _abandoned;

    /// <param name="matchingConnectedSaAttestation">
    /// Whether the operator attested the connected SpatialAnalyzer as exactly the
    /// probe target. It is sent to the worker as a flag only, never the reference, and
    /// lets an armed reply stand on that attestation when the readiness probe could not
    /// recognize the version text. It defaults to <see langword="false"/>, which fails
    /// closed: the harness then admits only a runtime-verified exact match.
    /// </param>
    public WorkerTransport(string workerPath, TimeSpan stepTimeout, IProcessCensus census,
        Func<bool>? modalDialogOpen = null, bool matchingConnectedSaAttestation = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerPath);
        ArgumentNullException.ThrowIfNull(census);
        _workerPath = workerPath;
        _stepTimeout = stepTimeout;
        _census = census;
        _terminateWorker = TerminateAsync;
        _modalDialogOpen = modalDialogOpen;
        _matchingConnectedSaAttestation = matchingConnectedSaAttestation;
    }

    /// <summary>The request the harness sends with its one VerifyExecution.</summary>
    internal WorkerExecutionVerificationRequest VerificationRequest =>
        new(ProbeTarget.SpatialAnalyzerTarget, _matchingConnectedSaAttestation);

    /// <summary>
    /// Whether a ConnectionResult is a fresh attachment of the same worker generation:
    /// connected, not yet verified, with the activated SDK observed at Ready and no
    /// connected SA version, which only the readiness probe can supply.
    /// </summary>
    internal static bool AcceptsAttachment(WorkerConnectionSnapshot? connection, WorkerRuntimeIdentityEvidence activatedSdk) =>
        connection is { State: WorkerConnectionState.Connected, ExecutionReadinessState: WorkerExecutionReadinessState.Unverified } &&
        connection.RuntimeIdentity is { } identity &&
        identity.ActivatedSdk == activatedSdk &&
        identity.ConnectedSpatialAnalyzer.Source == WorkerRuntimeIdentityEvidenceSource.Unavailable;

    /// <summary>
    /// Whether an armed verification reply carries evidence the exact-target rule
    /// accepts: the activated SDK observed at Ready, unchanged, and either a
    /// runtime-verified connected SA version equal to the target or an unavailable one
    /// together with a matching attestation. A recognized version always takes
    /// precedence over the attestation.
    /// </summary>
    internal static bool AcceptsArmedReply(WorkerConnectionSnapshot? connection,
        WorkerRuntimeIdentityEvidence activatedSdk, bool matchingConnectedSaAttestation) =>
        connection is { State: WorkerConnectionState.Connected, ExecutionReadinessState: WorkerExecutionReadinessState.ExecutionReady } &&
        connection.RuntimeIdentity is { } identity &&
        identity.ActivatedSdk == activatedSdk &&
        (identity.ConnectedSpatialAnalyzer.Source == WorkerRuntimeIdentityEvidenceSource.RuntimeVerified
            ? string.Equals(identity.ConnectedSpatialAnalyzer.Version, ProbeTarget.SpatialAnalyzerTarget, StringComparison.Ordinal)
            : identity.ConnectedSpatialAnalyzer.Source == WorkerRuntimeIdentityEvidenceSource.Unavailable &&
                matchingConnectedSaAttestation);

    /// <summary>A step timeout checks for an open SpatialAnalyzer dialog.</summary>
    internal bool DetectsModalDialogs => _modalDialogOpen is not null;

    public ProbePhase Phase => ProbePhase.Worker;

    public async Task<SessionIdentity> StartAsync(ProbePlan plan, ProbeStopSignals signals, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(signals);
        _signals = signals;

        // One clean SA and no other Briosa or SDK client: this worker becomes the only one.
        if (_census.Count(ProcessCensus.SpatialAnalyzer) != 1)
            throw new ProbeRefusedException("exactly-one-spatial-analyzer-required");
        if (_census.Count(ProcessCensus.BriosaServer) != 0 || _census.Count(ProcessCensus.BriosaWorker) != 0 ||
            _census.Count(ProcessCensus.SpatialAnalyzerSdk) != 0)
            throw new ProbeRefusedException("residual-briosa-or-sdk-process");
        if (!File.Exists(_workerPath) ||
            !string.Equals(Path.GetFileName(_workerPath), "Briosa.Worker.exe", StringComparison.OrdinalIgnoreCase))
            throw new ProbeRefusedException("worker-executable-invalid");

        var pipeName = $"briosa-probe-{Environment.ProcessId}-{Guid.NewGuid():N}";
        _pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.WriteThrough | PipeOptions.CurrentUserOnly);
        var startInfo = new ProcessStartInfo
        {
            FileName = _workerPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(_workerPath))!
        };
        startInfo.ArgumentList.Add("--control-pipe");
        startInfo.ArgumentList.Add(pipeName);
        startInfo.ArgumentList.Add("--parent-process-id");
        startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));

        // The last check, immediately before the worker is launched. A launch error (for
        // example a file that is not a program) is a fixed refusal; its message, which can
        // hold the path, is never passed on.
        if (Abandoning())
            throw new ProbeRefusedException(_signals.Reason);
        try
        {
            _process = Process.Start(startInfo) ?? throw new ProbeRefusedException("worker-start-failed");
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            throw new ProbeRefusedException("worker-start-failed");
        }

        try
        {
            using (var connect = Linked(ConnectTimeout, cancellationToken))
            {
                await _pipe.WaitForConnectionAsync(connect.Token).ConfigureAwait(false);
            }

            // The pipe ACL admits any current-user process; only the launched child may own it.
            if (!NativeMethods.GetNamedPipeClientProcessId(_pipe.SafePipeHandle, out var clientProcessId) ||
                clientProcessId != (uint)_process.Id)
                throw new ProbeRefusedException("worker-pipe-client-mismatch");

            // The channel reads through a byte counter, so each frame's size is known (#402),
            // and writes through it, so both stop signals are checked once more after a frame is
            // serialized and immediately before its first byte reaches the pipe.
            OpenChannel(_pipe, TerminateAsync);
            var ready = await ReceiveAsync(StartupTimeout, cancellationToken).ConfigureAwait(false);
            if (ready.Kind != WorkerControlMessageKind.Ready || ready.ProcessId != _process.Id)
                throw new ProbeRefusedException("worker-ready-invalid");

            // Runtime-verified activated SDK identity must equal this exact target.
            var activated = ready.Connection?.RuntimeIdentity?.ActivatedSdk;
            if (activated is not { Source: WorkerRuntimeIdentityEvidenceSource.RuntimeVerified } ||
                !string.Equals(activated.Version, ProbeTarget.SpatialAnalyzerTarget, StringComparison.Ordinal))
                throw new ProbeRefusedException("activated-sdk-identity-mismatch");

            var attached = await RequestAsync(WorkerControlMessage.Connect(Guid.NewGuid()),
                WorkerControlMessageKind.ConnectionResult, AttachTimeout, cancellationToken).ConfigureAwait(false);
            if (attached.Connection?.State != WorkerConnectionState.Connected)
                throw new ProbeRefusedException("connect-ex-unavailable");
            // Like the supervisor: the generation's SDK observation is unchanged, and the
            // fresh attachment carries no connected SA version before the probe.
            if (attached.Connection.RuntimeIdentity?.ActivatedSdk != activated)
                throw new ProbeRefusedException("activated-sdk-identity-mismatch");
            if (!AcceptsAttachment(attached.Connection, activated))
                throw new InvalidDataException("The worker returned an invalid attachment.");

            // A different or unrecognized connected SA version can leave a healthy
            // worker unverified. Disposal requests a graceful stop only if the
            // session has not abandoned the transport and neither signal is raised.
            var verified = await RequestAsync(WorkerControlMessage.VerifyExecution(Guid.NewGuid(), VerificationRequest),
                WorkerControlMessageKind.ExecutionVerificationResult, AttachTimeout, cancellationToken).ConfigureAwait(false);
            if (verified.Connection?.RuntimeIdentity?.ActivatedSdk is { } reported && reported != activated)
                throw new ProbeRefusedException("activated-sdk-identity-mismatch");
            var armed = AcceptsArmedReply(verified.Connection, activated, _matchingConnectedSaAttestation);
            var connectedSa = verified.Connection?.RuntimeIdentity?.ConnectedSpatialAnalyzer;
            var identity = new SessionIdentity
            {
                ActivatedSdkVersion = activated.Version,
                ActivatedSdkEvidence = "runtime-verified",
                ConnectedSpatialAnalyzerEvidence = connectedSa?.Source switch
                {
                    WorkerRuntimeIdentityEvidenceSource.RuntimeVerified => Api.RuntimeIdentityEvidenceSource.RuntimeVerification,
                    WorkerRuntimeIdentityEvidenceSource.Unavailable when armed => Api.RuntimeIdentityEvidenceSource.OperatorAttestation,
                    WorkerRuntimeIdentityEvidenceSource.Unavailable => Api.RuntimeIdentityEvidenceSource.Unavailable,
                    _ => null
                },
                ConnectedSpatialAnalyzerRuntimeVersion = connectedSa is { Source: WorkerRuntimeIdentityEvidenceSource.RuntimeVerified }
                    ? connectedSa.Version
                    : null
            };
            if (!armed)
                throw new ProbeRefusedException("execution-readiness-not-verified", identity);
            return identity;
        }
        catch (TransportStoppedException)
        {
            // Raised during startup: Connect or VerifyExecution was never sent, and the launched
            // worker is left as it is.
            throw new ProbeRefusedException(_signals.Reason);
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or InvalidDataException or TimeoutException)
        {
            _faulted = true;
            throw new ProbeRefusedException("worker-startup-failed");
        }
    }

    // The transport owns the channel. Portable tests provide an in-memory peer and
    // a termination recorder in place of the launched worker.
    internal void OpenChannel(Stream stream, Func<Task> terminateWorker)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(terminateWorker);
        _counter = new CountingStream(stream, ThrowIfAbandoning);
        _channel = new WorkerControlChannel(_counter, leaveOpen: true);
        _terminateWorker = terminateWorker;
    }

    public async Task<ProbeOutcome> ExecuteAsync(ProbeStep step, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (Abandoning())
        {
            return ProbeOutcome.Refused(_faulted && !_signals.Raised ? "worker-transport-faulted" : _signals.Reason);
        }

        if (_faulted || _channel is null)
        {
            return ProbeOutcome.Unknown("worker:faulted", "worker-transport-faulted");
        }

        try
        {
            var before = _counter!.BytesRead;
            var response = await RequestAsync(WorkerControlMessage.Execute(Guid.NewGuid(), step.Command),
                WorkerControlMessageKind.ExecutionResult, step.ClientTimeout ?? _stepTimeout, cancellationToken).ConfigureAwait(false);
            var frameBytes = FrameBytes(before, _counter.BytesRead);
            var outcome = response.ExecutionResponse is { } execution
                ? WorkerOutcomes.FromStep(execution, step) with
                {
                    Size = ResponseSize.FromWorkerResponse(frameBytes, execution)
                }
                : ProbeOutcome.Unknown("worker:invalid-response", "worker-response-invalid");

            // ExecuteStep false or a missing MP result leaves completion unknown even
            // though the worker answered. Never reuse it after an unknown outcome.
            if (outcome.CompletionUnknown)
            {
                await FaultAsync(step).ConfigureAwait(false);
            }

            return outcome;
        }
        catch (TransportStoppedException)
        {
            // Raised just before the send: the step was never sent.
            return ProbeOutcome.Refused(_signals.Reason);
        }
        catch (WorkerMessageRejectedException)
        {
            // Encoding failed before any frame byte was written: definitely not started.
            return new ProbeOutcome(ProbeOutcomeKind.NotStarted, "worker:not-sent", null, null, null, [],
                "worker-message-rejected", null, "NotStarted", ProbeOutcome.EmptyObservations);
        }
        catch (Exception exception) when (exception is OperationCanceledException or TimeoutException)
        {
            // The dialog is observed while the stalled worker still runs, as the server does.
            var diagnosticCode = StalledStepDiagnostic(_modalDialogOpen);
            await FaultAsync(step).ConfigureAwait(false);
            return ProbeOutcome.Unknown(TimeoutTransport, diagnosticCode);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            await FaultAsync(step).ConfigureAwait(false);
            return ProbeOutcome.Unknown("worker:channel-lost", "worker-channel-lost");
        }
    }

    public void Abandon() => _abandoned = true;

    // Whether disposal would send the worker a graceful stop: never after a stop signal.
    internal bool WouldSendStopOnDispose => !Abandoning() && _process is not null && !_process.HasExited && !_faulted && _channel is not null;

    private void ThrowIfAbandoning()
    {
        if (Abandoning())
            throw new TransportStoppedException();
    }

    // Both signals stay latched. Once true, nothing more
    // is launched, sent or terminated.
    private bool Abandoning() => _abandoned || _signals.Raised;

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Best-effort graceful stop; termination below is the bounded fallback.")]
    public async ValueTask DisposeAsync()
    {
        if (Abandoning())
        {
            // After a stop signal nothing is sent and nothing is terminated: the harness only
            // releases its own handles. The worker's own parent monitor ends it once the harness
            // has exited, so postflight observes what is actually left.
            await ReleaseAsync().ConfigureAwait(false);
            return;
        }

        if (WouldSendStopOnDispose && _process is not null)
        {
            try
            {
                await RequestAsync(WorkerControlMessage.Stop(Guid.NewGuid()), WorkerControlMessageKind.Stopped,
                    StopTimeout, CancellationToken.None).ConfigureAwait(false);
                using var exit = new CancellationTokenSource(StopTimeout);
                await _process.WaitForExitAsync(exit.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
            }
        }

        await _terminateWorker().ConfigureAwait(false);
        await ReleaseAsync().ConfigureAwait(false);
    }

    private async Task ReleaseAsync()
    {
        _channel?.Dispose();
        if (_counter is not null)
        {
            await _counter.DisposeAsync().ConfigureAwait(false);
        }

        if (_pipe is not null)
        {
            await _pipe.DisposeAsync().ConfigureAwait(false);
        }

        _process?.Dispose();
    }

    private async Task<WorkerControlMessage> RequestAsync(
        WorkerControlMessage request,
        WorkerControlMessageKind expected,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        // The last check before every frame the harness sends.
        if (Abandoning())
            throw new TransportStoppedException();
        using var bounded = Linked(timeout, cancellationToken);
        await _channel!.SendAsync(request, bounded.Token).ConfigureAwait(false);
        var response = await _channel.ReceiveAsync(bounded.Token).ConfigureAwait(false);
        if (response.Kind != expected || response.CorrelationId != request.CorrelationId)
            throw new InvalidDataException("The worker response does not answer the request.");
        return response;
    }

    // The payload bytes of the one frame read between the two counts: everything read minus
    // its 4-byte length header. The channel reads exactly one frame per receive.
    internal static int FrameBytes(long before, long after) =>
        checked((int)(after - before)) - ResponseSize.FrameHeaderBytes;

    private async Task<WorkerControlMessage> ReceiveAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var bounded = Linked(timeout, cancellationToken);
        return await _channel!.ReceiveAsync(bounded.Token).ConfigureAwait(false);
    }

    private async Task FaultAsync(ProbeStep step)
    {
        _faulted = true;
        if (step.Probe == ProbeCatalog.UnsignedRadialProbe)
        {
            // A prompt can still be open. The session cannot abandon this transport
            // until we return, so latch the stop before any fallback termination.
            Abandon();
            return;
        }

        await _terminateWorker().ConfigureAwait(false);
    }

    // Like the server watchdog, a worker with an unknown in-flight call is
    // terminated rather than reused. SDK and SA state then need operator review.
    private async Task TerminateAsync()
    {
        if (_process is null)
        {
            return;
        }

        try
        {
            if (!_process.HasExited)
            {
                // The last check, immediately before the fallback termination: after either
                // signal the worker is left as it is.
                if (Abandoning())
                {
                    return;
                }

                // The worker only, never its process tree: the harness ends nothing it did not start.
                _process.Kill(entireProcessTree: false);
            }
        }
        catch (InvalidOperationException) when (_process.HasExited)
        {
        }
        catch (Win32Exception) when (_process.HasExited)
        {
        }

        using var exit = new CancellationTokenSource(StopTimeout);
        try
        {
            await _process.WaitForExitAsync(exit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    // Mirrors WorkerProcessSupervisor.StalledExchangeDiagnostic: an open SpatialAnalyzer
    // dialog is reported as such, and the check is advisory, so its failure keeps the
    // timeout code. The detector only reads window state; the dialog is left for the operator.
    internal static string StalledStepDiagnostic(Func<bool>? modalDialogOpen)
    {
        try
        {
            return modalDialogOpen?.Invoke() == true ? StallExpectation.ModalDialogDiagnosticCode : TimeoutDiagnosticCode;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return TimeoutDiagnosticCode;
        }
    }

    private static CancellationTokenSource Linked(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        source.CancelAfter(timeout);
        return source;
    }

    [SuppressMessage("Design", "CA1032:Implement standard exception constructors",
        Justification = "Unwinds a send that a stop signal refused; never leaves the transport.")]
    private sealed class TransportStoppedException() : Exception("A stop was signalled.");

    private static class NativeMethods
    {
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);
    }
}
