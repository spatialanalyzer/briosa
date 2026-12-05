using System.Collections.Concurrent;
using System.Threading.Channels;
using Briosa.Server.Workers;
using Briosa.Worker.Control;

namespace Briosa.Server.Tests;

/// <summary>
/// An in-memory worker generation that reports a connected SDK at Ready, answers the
/// readiness probe, and executes each command through a test-supplied script. A
/// script that returns <see langword="null"/> holds the exchange until the
/// supervisor terminates the process, as a blocked STA does. Its readiness probe
/// applies the production worker's rule: with <see cref="ConnectedSpatialAnalyzerVersion"/>
/// set it reports that runtime-verified version and arms only on an exact match;
/// otherwise the version is unavailable (unrecognized text) and it arms only when the
/// host reports a matching connected-SA attestation.
/// </summary>
internal sealed class ScriptedWorkerProcess : IWorkerProcess
{
    private static readonly WorkerRuntimeIdentityEvidence Unavailable =
        new(Version: null, WorkerRuntimeIdentityEvidenceSource.Unavailable);

    private WorkerRuntimeIdentitySnapshot _identity = new(Unavailable, Unavailable);
    private readonly Func<WorkerMpCommand, WorkerMpExecutionResult?> _execute;
    private readonly bool _holdVerification;
    private readonly Channel<WorkerControlMessage> _responses =
        Channel.CreateUnbounded<WorkerControlMessage>(new UnboundedChannelOptions { SingleReader = true });
    private readonly TaskCompletionSource _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _waitingForExit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private WorkerConnectionSnapshot _connection;
    private int _exited;

    public ScriptedWorkerProcess(
        Func<WorkerMpCommand, WorkerMpExecutionResult?>? execute = null,
        bool holdVerification = false,
        bool connectedAtReady = true,
        WorkerRuntimeIdentitySnapshot? readyIdentity = null)
    {
        // readyIdentity lets a test send identity evidence in Ready that no production
        // worker sends.
        _identity = readyIdentity ?? _identity;
        _execute = execute ?? (_ => Completed(2));
        _holdVerification = holdVerification;
        _connection = connectedAtReady
            ? Connection(WorkerExecutionReadinessState.Unverified, "connect-ex-connected")
            : Connection(WorkerExecutionReadinessState.Unverified, "sdk-started") with
            {
                State = WorkerConnectionState.Disconnected,
                StatusCode = null
            };
        Assert.True(_responses.Writer.TryWrite(WorkerControlMessage.Ready(processId: 4321, _connection)));
    }

    public ConcurrentQueue<WorkerControlMessageKind> Received { get; } = new();

    public ConcurrentQueue<WorkerMpCommand> Commands { get; } = new();

    /// <summary>Runs as each Execute arrives, before its response is written.</summary>
    public Action<WorkerMpCommand>? OnExecute { get; set; }

    /// <summary>Runs as each answered readiness probe arrives, before its response is written.</summary>
    public Action? OnVerify { get; set; }

    /// <summary>Each readiness request the host sent, in order.</summary>
    public ConcurrentQueue<WorkerExecutionVerificationRequest> VerificationRequests { get; } = new();

    /// <summary>The canonical version the probe recognizes; null leaves it unavailable.</summary>
    public string? ConnectedSpatialAnalyzerVersion { get; init; }

    public Func<WorkerControlMessage, WorkerControlMessage> TransformReply { get; init; } = reply => reply;

    /// <summary>Fails each termination and keeps running until disposed, as a stuck child does.</summary>
    public bool RefuseTermination { get; init; }

    /// <summary>
    /// When set, Stop is acknowledged at once but the process exits only when this
    /// completes, as a worker does that has disposed its SDK connection and is still
    /// shutting down.
    /// </summary>
    public Task? ExitAfterStop { get; init; }

    /// <summary>Completes when a probe or command is being held.</summary>
    public Task Held => _held.Task;

    public bool HasExited => Volatile.Read(ref _exited) != 0;

    public int? ExitCode => HasExited ? 0 : null;

    public static WorkerMpExecutionResult Completed(int mpResultCode) =>
        new WorkerMpResultAvailable(mpResultCode, durationMilliseconds: 1, outputs: [], diagnosticCode: null);

    public ValueTask SendAsync(WorkerControlMessage message, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(HasExited, this);
        Received.Enqueue(message.Kind);
        switch (message.Kind)
        {
            case WorkerControlMessageKind.VerifyExecution when _holdVerification:
                VerificationRequests.Enqueue(message.Verification!);
                _held.TrySetResult();
                break;
            case WorkerControlMessageKind.VerifyExecution:
                VerificationRequests.Enqueue(message.Verification!);
                OnVerify?.Invoke();
                var request = message.Verification!;
                var armed = ConnectedSpatialAnalyzerVersion is { } version
                    ? version == request.ExpectedSpatialAnalyzerVersion
                    : request.MatchingConnectedSpatialAnalyzerAttestation;
                _identity = _identity with
                {
                    ConnectedSpatialAnalyzer = ConnectedSpatialAnalyzerVersion is { } recognized
                        ? new WorkerRuntimeIdentityEvidence(recognized, WorkerRuntimeIdentityEvidenceSource.RuntimeVerified)
                        : Unavailable
                };
                _connection = armed
                    ? Connection(WorkerExecutionReadinessState.ExecutionReady, "execution-readiness-verified")
                    : Connection(WorkerExecutionReadinessState.Unverified, "runtime-identity-not-ready");
                Write(WorkerControlMessage.ExecutionVerificationResult(message.CorrelationId, _connection));
                break;
            case WorkerControlMessageKind.Execute:
                Commands.Enqueue(message.Command!);
                OnExecute?.Invoke(message.Command!);
                if (_execute(message.Command!) is { } execution)
                {
                    Write(WorkerControlMessage.ExecutionResult(message.CorrelationId, new WorkerExecutionResponse(
                        WorkerExecutionResponseStatus.Completed, execution, _connection,
                        DiagnosticCode: null)));
                }
                else
                {
                    _held.TrySetResult();
                }

                break;
            case WorkerControlMessageKind.Connect:
                // A new attachment starts without connected-SA evidence.
                _identity = _identity with { ConnectedSpatialAnalyzer = Unavailable };
                _connection = Connection(WorkerExecutionReadinessState.Unverified, "connect-ex-connected");
                Write(WorkerControlMessage.ConnectionResult(message.CorrelationId, _connection));
                break;
            case WorkerControlMessageKind.Ping:
                Write(WorkerControlMessage.Pong(message.CorrelationId, _connection));
                break;
            case WorkerControlMessageKind.Stop:
                Write(WorkerControlMessage.Stopped(message.CorrelationId));
                if (ExitAfterStop is { } exit)
                {
                    _ = exit.ContinueWith(_ => MarkExited(), TaskScheduler.Default);
                }
                else
                {
                    MarkExited();
                }

                break;
            default:
                throw new InvalidDataException($"Unexpected message kind {message.Kind}.");
        }

        return ValueTask.CompletedTask;
    }

    public async ValueTask<WorkerControlMessage> ReceiveAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await _responses.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelClosedException)
        {
            throw new IOException("The scripted worker exited.");
        }
    }

    public Task WaitingForExit => _waitingForExit.Task;

    public Task WaitForExitAsync(CancellationToken cancellationToken = default)
    {
        _waitingForExit.TrySetResult();
        return _exit.Task.WaitAsync(cancellationToken);
    }

    public ValueTask TerminateAsync(CancellationToken cancellationToken = default)
    {
        if (RefuseTermination) throw new InvalidOperationException("The scripted worker refused termination.");
        MarkExited();
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        MarkExited();
        return ValueTask.CompletedTask;
    }

    private WorkerConnectionSnapshot Connection(
        WorkerExecutionReadinessState readiness, string diagnosticCode) =>
        new(WorkerConnectionState.Connected, readiness, StatusCode: 0, Attempt: 1, MaximumAttempts: 1,
            diagnosticCode, DateTimeOffset.UnixEpoch, _identity);

    private void Write(WorkerControlMessage message) => Assert.True(_responses.Writer.TryWrite(TransformReply(message)));

    private void MarkExited()
    {
        if (Interlocked.Exchange(ref _exited, 1) != 0) return;
        _responses.Writer.TryComplete();
        _exit.TrySetResult();
    }
}

/// <summary>Starts one scripted generation per call and keeps every generation.</summary>
internal sealed class ScriptedWorkerProcessFactory(Func<int, ScriptedWorkerProcess> create) : IWorkerProcessFactory
{
    public ConcurrentDictionary<int, ScriptedWorkerProcess> Generations { get; } = new();

    public ValueTask<IWorkerProcess> StartAsync(int generation, CancellationToken cancellationToken = default)
    {
        var process = create(generation);
        Assert.True(Generations.TryAdd(generation, process));
        return ValueTask.FromResult<IWorkerProcess>(process);
    }
}
