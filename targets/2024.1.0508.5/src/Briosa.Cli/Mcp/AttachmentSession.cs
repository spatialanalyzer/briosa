using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Briosa.Cli.Engine;

namespace Briosa.Cli.Mcp;

/// <summary>Where the session stands with the server it attaches to.</summary>
internal enum AttachmentState
{
    /// <summary>No server has been verified yet. The next tool call attaches.</summary>
    Unattached,

    /// <summary>A server was verified on the session's one connection, which is still open.</summary>
    Attached,

    /// <summary>
    /// The verified connection ended. Nothing more is sent until the caller reattaches
    /// explicitly, because whatever answers on the endpoint now may be another server.
    /// </summary>
    Invalid
}

/// <summary>Why an invalid session is invalid. Not written; it chooses fixed texts.</summary>
internal enum InvalidReason
{
    /// <summary>The verified connection ended, or the HTTP client gave it up.</summary>
    ConnectionEnded,

    /// <summary>A call on the verified connection was abandoned after it was sent.</summary>
    CallAbandoned,

    /// <summary>A command failed inside Briosa: it threw instead of returning its envelope.</summary>
    CommandFailed,

    /// <summary>The session could not be updated after a command returned its envelope, which stands.</summary>
    BookkeepingFailed
}

/// <summary>What a tool's result says about the session.</summary>
internal sealed record SessionSnapshot(AttachmentState State, string? AttachmentId, string Endpoint, string? ReattachedFrom)
{
    /// <summary>Not written: why the session is invalid, when it is.</summary>
    public InvalidReason Reason { get; init; }

    public JsonObject ToJson() => new()
    {
        ["state"] = StateName(State),
        ["attachment_id"] = AttachmentId,
        ["endpoint"] = Endpoint,
        ["reattached_from"] = ReattachedFrom
    };

    public static string StateName(AttachmentState state) => state switch
    {
        AttachmentState.Unattached => "unattached",
        AttachmentState.Attached => "attached",
        _ => "invalid"
    };
}

/// <summary>
/// One tool call's envelope and the session state after it. <see cref="AbandonedNow"/>
/// says that this call itself made the session invalid, because it was abandoned after
/// it was sent. The other two members are evidence of what the call sent, from the
/// connection it used, for the texts that report it; nothing is decided by them.
/// </summary>
internal sealed record SessionOutcome(BridgeEnvelope Envelope, SessionSnapshot Session)
{
    public bool AbandonedNow { get; init; }

    /// <summary>
    /// How many requests this call wrote to a connection, each on its own stream: zero when
    /// it was refused before using one, null when it is not known.
    /// </summary>
    public int? RequestsWritten { get; init; }

    /// <summary>The full method name of the request this call abandoned, when a failed call found it so.</summary>
    public string? AbandonedRequest { get; init; }
}

/// <summary>
/// Points where tests make the MCP server fail or report its progress. Production code
/// runs with none of them set.
/// </summary>
internal sealed record McpTestHooks(Action<string>? Fault = null, Action? WaitingForTurn = null)
{
    public static McpTestHooks None { get; } = new();
}

/// <summary>
/// The MCP server's one attachment to a Briosa server.
/// <list type="bullet">
/// <item><b>Lazy.</b> Nothing is sent until the first tool call. That call opens one
/// connection, and the session is attached when the command verified the server on it in
/// full, its identity, target, compatibility, and listing, and the connection is still
/// open. Anything less leaves the session as it was, unattached or invalid with the same
/// ID, and closes the new connection; an unattached session tries again on the next call.</item>
/// <item><b>One connection.</b> Every later call uses the verified connection, which never
/// reconnects. When it ends, the session is invalid: every tool call is refused without
/// sending anything until the caller reattaches explicitly, by naming the invalid
/// attachment's ID to <c>briosa_status</c>.</item>
/// <item><b>No connection after an abandoned call.</b> A call that was sent and then
/// abandoned before its response was read to the end (cancelled, timed out, too large, or
/// unreadable) makes the session invalid in the same way, because the server's runtime
/// can then fail to answer the next call on that connection. The connection decides it
/// (<see cref="BriosaConnection.CallAbandoned"/>), so no call site can forget it. A first
/// attachment whose server was verified in full before such a call is made, and invalid at
/// once, so that it too continues only through the explicit reattachment.</item>
/// <item><b>One call at a time.</b> Tool calls run one after another; which waiting call
/// goes next is not promised. The connection's single-submission guard counts streams
/// per connection, so two calls in flight at once could let one call's resend use the
/// other's permit; serializing them keeps every request to exactly one stream, and keeps
/// spill writes and state changes single-threaded. The Briosa server runs MP work one
/// call at a time in any case.</item>
/// <item><b>Nothing fallible after a send.</b> Everything that can fail and does not depend
/// on the outcome, such as a new attachment ID, is prepared before the command runs. Once
/// the command has returned its envelope, that envelope is what the call reports: a
/// failure in the bookkeeping that follows cannot replace it.</item>
/// </list>
/// Each tool invokes the shared engine on this session's verified connection.
/// </summary>
internal sealed class AttachmentSession : IDisposable
{
    public const string InvalidCode = "session-invalid";
    public const string ReattachNotApplicableCode = "reattach-not-applicable";
    public const string ReattachMismatchCode = "reattach-attachment-id-mismatch";
    public const string CancelledBeforeSendCode = "client-cancelled-before-send";

    private const string InvalidGuidance =
        "This session's verified connection to the Briosa server ended, for example because the server stopped or " +
        "restarted, and nothing was sent. Whatever answers on the endpoint now may be another server, so the " +
        "session sends nothing more until it is reattached: call briosa_status with reattach_attachment_id set to " +
        "mcp.session.attachment_id. Reattaching verifies the server again. Then inspect SpatialAnalyzer's working " +
        "frame, active collection, and units again, because they may have changed.";

    private const string AbandonedGuidance =
        "A request that Briosa began sending on this session's verified connection was abandoned before a complete " +
        "response was read: it was cancelled, it timed out, or what came back could not be read. The Briosa server's runtime can fail " +
        "to answer the next call on such a connection, so the session sends nothing more until it is reattached, and " +
        "nothing was sent now: call briosa_status with reattach_attachment_id set to mcp.session.attachment_id. " +
        "Reattaching opens a new connection and verifies the server again. Then inspect SpatialAnalyzer's working " +
        "frame, active collection, and units again, because they may have changed.";

    private const string CommandFailedGuidance =
        "An earlier call on this session failed inside Briosa, so the session sends nothing more until it is " +
        "reattached, and nothing was sent now: call briosa_status with reattach_attachment_id set to " +
        "mcp.session.attachment_id. Reattaching opens a new connection and verifies the server again.";

    private const string BookkeepingFailedGuidance =
        "Briosa could not update this session after an earlier call returned its result, so the session sends " +
        "nothing more until it is reattached, and nothing was sent now: call briosa_status with " +
        "reattach_attachment_id set to mcp.session.attachment_id. Reattaching opens a new connection and verifies " +
        "the server again.";

    /// <summary>The warning on the result of a call that made the session invalid by being abandoned.</summary>
    public const string SessionInvalidatedCode = "session-invalidated";

    public const string SessionInvalidatedMessage =
        "A request this call began sending was abandoned before a complete response was read, so this session is now " +
        "invalid; see mcp.session. The Briosa server's runtime can fail to answer the next call on a connection after " +
        "an aborted response. Reattach with briosa_status and reattach_attachment_id before the next call.";

    private readonly LoopbackEndpoint _endpoint;
    private readonly BridgeEnvironment _environment;
    private readonly ConnectionOptions _connectionOptions;
    private readonly Func<string> _newAttachmentId;
    private readonly Action<string> _diagnostic;
    private readonly McpTestHooks _hooks;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _stateLock = new();
    private readonly HashSet<int> _sdkGenerations = [];
    private readonly HashSet<int> _applicationGenerations = [];
    private GenerationPublication? _publishing;

    public IReadOnlyList<string> Allowed { get; init; } = [];
    private BriosaConnection? _connection;
    private string? _attachmentId;
    private AttachmentState _state = AttachmentState.Unattached;
    private InvalidReason _reason;
    private bool _disposed;

    public AttachmentSession(LoopbackEndpoint endpoint, BridgeEnvironment environment,
        ConnectionOptions connectionOptions, Action<string> diagnostic, Func<string>? newAttachmentId = null,
        McpTestHooks? hooks = null)
    {
        _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _connectionOptions = connectionOptions ?? throw new ArgumentNullException(nameof(connectionOptions));
        _diagnostic = diagnostic ?? throw new ArgumentNullException(nameof(diagnostic));
        _newAttachmentId = newAttachmentId ?? NewAttachmentId;
        _hooks = hooks ?? McpTestHooks.None;
    }

    /// <summary>A new attachment ID: 16 lowercase hexadecimal characters from a random source.</summary>
    public static string NewAttachmentId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    /// <summary>
    /// The session as one consistent state and attachment ID, read without waiting for
    /// the call in progress. An attached session whose connection has already ended reads
    /// as invalid, although the change is recorded only by the next call that runs.
    /// </summary>
    public SessionSnapshot Current
    {
        get
        {
            lock (_stateLock)
            {
                if (_state == AttachmentState.Attached && _connection is { Unusable: true } connection)
                {
                    return new SessionSnapshot(AttachmentState.Invalid, _attachmentId, _endpoint.Text, null)
                    {
                        Reason = ReasonOf(connection)
                    };
                }

                return new SessionSnapshot(_state, _attachmentId, _endpoint.Text, null) { Reason = _reason };
            }
        }
    }

    private sealed record GenerationPublication(IReadOnlyList<ShownLifecycleGenerations> Generations)
    {
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // Stdout serializes flushes. A request that immediately follows an emitted line
    // can wait for that flush to commit, but never uses a result that failed to write.
    public Action<bool> BeginGenerationPublication(IReadOnlyList<ShownLifecycleGenerations> generations)
    {
        var publication = new GenerationPublication(generations);
        lock (_stateLock)
        {
            _publishing = publication;
        }

        return written =>
        {
            lock (_stateLock)
            {
                _publishing = null;
                if (written && _state == AttachmentState.Attached)
                {
                    foreach (var shown in generations.Where(shown => shown.AttachmentId == _attachmentId))
                    {
                        if (shown.Sdk is { } sdk)
                        {
                            _sdkGenerations.Add(sdk);
                        }

                        if (shown.Application is { } application)
                        {
                            _applicationGenerations.Add(application);
                        }

                        if (shown.SdkApplication is { } associated)
                        {
                            _applicationGenerations.Add(associated);
                        }
                    }
                }

                publication.Finished.TrySetResult();
            }
        };
    }

    public ValueTask<bool> SdkGenerationShownAsync(int generation, CancellationToken cancellationToken) =>
        GenerationShownAsync(generation, application: false, cancellationToken);

    public ValueTask<bool> ApplicationGenerationShownAsync(int generation, CancellationToken cancellationToken) =>
        GenerationShownAsync(generation, application: true, cancellationToken);

    private async ValueTask<bool> GenerationShownAsync(int generation, bool application, CancellationToken cancellationToken)
    {
        var shownGenerations = application ? _applicationGenerations : _sdkGenerations;
        Task pending;
        string? attachmentId;
        lock (_stateLock)
        {
            if (_state != AttachmentState.Attached || shownGenerations.Contains(generation))
            {
                return _state == AttachmentState.Attached;
            }

            attachmentId = _attachmentId;
            if (_publishing is not { } publication ||
                !publication.Generations.Any(shown => shown.AttachmentId == attachmentId &&
                    (application ? shown.ShowsApplication(generation) : shown.Sdk == generation)))
            {
                return false;
            }

            pending = publication.Finished.Task;
        }

        try
        {
            await pending.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        lock (_stateLock)
        {
            return _state == AttachmentState.Attached && _attachmentId == attachmentId &&
                shownGenerations.Contains(generation);
        }
    }

    /// <summary>
    /// Runs one engine command for a tool, after the calls before it. A cancellation
    /// that arrives while the call waits for its turn ends it without sending anything.
    /// It throws only before the command has returned; once the command returned its
    /// envelope, that envelope is the outcome.
    /// </summary>
    public async Task<SessionOutcome> RunAsync(McpTool tool, Func<BridgeEngine, CancellationToken, Task<BridgeEnvelope>> command,
        string? reattachAttachmentId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        try
        {
            if (!_gate.Wait(0, cancellationToken))
            {
                _hooks.WaitingForTurn?.Invoke();
                await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return Refused(Refuse(tool, CancelledBeforeSendCode, null));
        }

        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (reattachAttachmentId is not null)
            {
                return await ReattachAsync(tool, command, reattachAttachmentId, cancellationToken).ConfigureAwait(false);
            }

            InvalidateIfLost();
            switch (_state)
            {
                case AttachmentState.Invalid:
                    return Refused(Refuse(tool, InvalidCode, Guidance(_reason)));
                case AttachmentState.Unattached:
                    return await AttachAsync(command, reattachedFrom: null, cancellationToken).ConfigureAwait(false);
            }

            var connection = _connection!;
            connection.BeginCommand();
            // An attached connection carries no abandoned request (it would be invalid), so
            // what it records from here on is this call's.
            var writtenBefore = connection.RequestsWritten;
            BridgeEnvelope envelope;
            try
            {
                envelope = await command(new BridgeEngine(_endpoint, _environment, connection), cancellationToken)
                    .ConfigureAwait(false);
                // A test fault point: a command that fails after it returned, for the dispatcher's guard.
                _hooks.Fault?.Invoke("session-returning");
            }
            catch
            {
                // A command that throws may have sent something; the connection is not used again.
                MarkInvalid(InvalidReason.CommandFailed);
                throw;
            }

            var abandonedNow = false;
            var settled = Settle(envelope,
                () => abandonedNow = InvalidateIfLost() && _reason == InvalidReason.CallAbandoned, null) with
            {
                RequestsWritten = connection.RequestsWritten - writtenBefore,
                AbandonedRequest = connection.AbandonedMethod
            };
            return abandonedNow ? Invalidated(settled) : settled;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _connection?.Dispose();
        _connection = null;
        _gate.Dispose();
    }

    private async Task<SessionOutcome> ReattachAsync(McpTool tool,
        Func<BridgeEngine, CancellationToken, Task<BridgeEnvelope>> command, string attachmentId,
        CancellationToken cancellationToken)
    {
        InvalidateIfLost();
        if (_state != AttachmentState.Invalid)
        {
            return Refused(Refuse(tool, ReattachNotApplicableCode,
                "reattach_attachment_id is accepted only while the session is invalid. Nothing was sent, and the " +
                "session is unchanged."));
        }

        if (!string.Equals(attachmentId, _attachmentId, StringComparison.Ordinal))
        {
            return Refused(Refuse(tool, ReattachMismatchCode,
                "reattach_attachment_id does not name this session's invalid attachment (mcp.session.attachment_id). " +
                "Nothing was sent, and the session stays invalid."));
        }

        return await AttachAsync(command, reattachedFrom: _attachmentId, cancellationToken).ConfigureAwait(false);
    }

    // Opens a new connection and runs the command on it. The session commits to that
    // connection, with the new ID prepared before anything was sent, only when the command
    // verified the server in full and the connection is still open. Otherwise the new
    // connection is closed and the session stays as it was: unattached, or invalid with
    // the same ID and the lost connection, which carries nothing more.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The connection becomes the session's, or is disposed here.")]
    private async Task<SessionOutcome> AttachAsync(Func<BridgeEngine, CancellationToken, Task<BridgeEnvelope>> command,
        string? reattachedFrom, CancellationToken cancellationToken)
    {
        var candidateId = _newAttachmentId();
        var connection = new BriosaConnection(_endpoint, _connectionOptions);
        var first = reattachedFrom is null;
        BridgeEnvelope envelope;
        try
        {
            envelope = await command(new BridgeEngine(_endpoint, _environment, connection), cancellationToken)
                .ConfigureAwait(false);
            // A test fault point: a command that fails after its server was verified.
            _hooks.Fault?.Invoke("attach-returning");
        }
        catch
        {
            // A first attachment whose server was verified before the command failed stays
            // bound to that server, invalid; any other connection is closed.
            if (first && connection.Verified)
            {
                Install(connection, candidateId,
                    connection.CallAbandoned ? InvalidReason.CallAbandoned : InvalidReason.CommandFailed);
            }
            else
            {
                connection.Dispose();
            }

            throw;
        }

        var committed = false;
        var abandoned = false;
        var outcome = Settle(envelope, () =>
        {
            // A usable, verified connection is committed. A first attachment whose server
            // was verified is committed even when its connection is not usable, as invalid,
            // so that only the explicit reattachment continues; a reattachment that is not
            // usable is not committed.
            abandoned = envelope.ServerVerifiedInFull && connection.CallAbandoned;
            if (!envelope.ServerVerifiedInFull || (connection.Unusable && !first))
            {
                return;
            }

            if (connection.Unusable)
            {
                Install(connection, candidateId, abandoned ? InvalidReason.CallAbandoned : ReasonOf(connection));
            }
            else
            {
                Install(connection, candidateId, null);
            }

            committed = true;
        }, reattachedFrom);
        // The bookkeeping can fail before it commits. A verified first attachment is
        // committed all the same, as invalid under its prepared ID, so that no failure after
        // a verified server was used leaves the session unattached.
        if (!committed && first && envelope.ServerVerifiedInFull)
        {
            abandoned = connection.CallAbandoned;
            Install(connection, candidateId, abandoned ? InvalidReason.CallAbandoned : InvalidReason.BookkeepingFailed);
            committed = true;
        }

        // The connection is new, so everything it recorded is this call's.
        outcome = outcome with
        {
            RequestsWritten = connection.RequestsWritten,
            AbandonedRequest = connection.AbandonedMethod
        };
        if (!committed)
        {
            connection.Dispose();
            return outcome with { Session = Snapshot(null) };
        }

        var attachedNow = Snapshot(null).State == AttachmentState.Attached;
        var settled = outcome with { Session = Snapshot(attachedNow ? reattachedFrom : null) };
        return abandoned ? Invalidated(settled) : settled;
    }

    // The command's envelope stands whatever the bookkeeping after it does. A failure there
    // leaves the session as conservative as it can be: invalid, if it was attached.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "The envelope of a command that has run must survive any failure in the bookkeeping after it.")]
    private SessionOutcome Settle(BridgeEnvelope envelope, Action bookkeeping, string? reattachedFrom)
    {
        try
        {
            _hooks.Fault?.Invoke("after-command");
            bookkeeping();
        }
        catch (Exception)
        {
            MarkInvalid(InvalidReason.BookkeepingFailed);
            reattachedFrom = null;
        }

        return new SessionOutcome(envelope, Snapshot(reattachedFrom));
    }

    // A call refused before it used any connection.
    private SessionOutcome Refused(BridgeEnvelope envelope) =>
        new(envelope, Snapshot(null)) { RequestsWritten = 0 };

    // Binds the session to a verified connection under its prepared ID: attached when no
    // reason is given, otherwise invalid for that reason. Only assignments under the lock
    // and fault-proof calls, so it cannot fail; the connection it replaces is closed.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Closing the replaced connection must not undo the commit.")]
    private void Install(BriosaConnection connection, string attachmentId, InvalidReason? invalid)
    {
        BriosaConnection? lost;
        var reattached = false;
        lock (_stateLock)
        {
            reattached = _attachmentId is not null;
            lost = _connection;
            _connection = connection;
            _attachmentId = attachmentId;
            _sdkGenerations.Clear();
            _applicationGenerations.Clear();
            _state = invalid is null ? AttachmentState.Attached : AttachmentState.Invalid;
            if (invalid is { } reason)
            {
                _reason = reason;
            }
        }

        try
        {
            lost?.Dispose();
        }
        catch (Exception)
        {
        }

        // A connection committed as invalid was never attached, so only its reason is reported.
        Report(invalid is { } why ? Line(why) : reattached ? "reattached" : "attached");
    }

    // Makes an attached session invalid; an unattached or invalid one is left as it is.
    private void MarkInvalid(InvalidReason reason)
    {
        bool changed;
        lock (_stateLock)
        {
            changed = _state == AttachmentState.Attached;
            if (changed)
            {
                _state = AttachmentState.Invalid;
                _reason = reason;
            }
        }

        if (changed)
        {
            Report(Line(reason));
        }
    }

    /// <summary>The standard error line of a session that became invalid for this reason.</summary>
    public static string Line(InvalidReason reason) => reason switch
    {
        InvalidReason.CallAbandoned => "session invalid: a request was abandoned after Briosa began sending it",
        InvalidReason.CommandFailed => "session invalid: a call failed inside Briosa",
        InvalidReason.BookkeepingFailed => "session invalid: the session could not be updated after a call returned its result",
        _ => "session invalid: the verified connection ended"
    };

    // The result of the call that made the session invalid by being abandoned: its own
    // outcome stands, and a fixed warning says why the session is now invalid.
    private static SessionOutcome Invalidated(SessionOutcome outcome)
    {
        outcome.Envelope.Warn(SessionInvalidatedCode, SessionInvalidatedMessage);
        return outcome with { AbandonedNow = true };
    }

    // Returns whether this check made the session invalid.
    private bool InvalidateIfLost()
    {
        bool changed;
        InvalidReason reason = default;
        lock (_stateLock)
        {
            changed = _state == AttachmentState.Attached && _connection!.Unusable;
            if (changed)
            {
                reason = ReasonOf(_connection!);
                _state = AttachmentState.Invalid;
                _reason = reason;
            }
        }

        if (changed)
        {
            Report(Line(reason));
        }

        return changed;
    }

    // A connection that ended is reported as ended, even when the call it carried was cut off with it.
    private static InvalidReason ReasonOf(BriosaConnection connection) =>
        connection.ConnectionLost || connection.ReconnectRefused || connection.ResendBlocked
            ? InvalidReason.ConnectionEnded
            : InvalidReason.CallAbandoned;

    private static string Guidance(InvalidReason reason) => reason switch
    {
        InvalidReason.CallAbandoned => AbandonedGuidance,
        InvalidReason.CommandFailed => CommandFailedGuidance,
        InvalidReason.BookkeepingFailed => BookkeepingFailedGuidance,
        _ => InvalidGuidance
    };

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "A diagnostic line that cannot be written must not change the outcome.")]
    private void Report(string message)
    {
        try
        {
            _diagnostic(message);
        }
        catch (Exception)
        {
        }
    }

    private SessionSnapshot Snapshot(string? reattachedFrom)
    {
        lock (_stateLock)
        {
            return new SessionSnapshot(_state, _attachmentId, _endpoint.Text, reattachedFrom) { Reason = _reason };
        }
    }

    // A refusal before anything is sent: rejected locally, with nothing sent.
    private BridgeEnvelope Refuse(McpTool tool, string code, string? guidance)
    {
        var command = McpTools.Command(tool);
        var envelope = new BridgeEnvelope(command, BridgeOutcome.RejectedLocally)
        {
            Endpoint = _endpoint.Text,
            Failure = BridgeEngine.Failure("cli", code),
            Execution = tool == McpTool.Query ? MpOutcome.NotSent() : null,
            Data = McpLifecycleTools.IsLifecycle(tool)
                ? BridgeEngine.CreateLifecycleData(Allowed, McpLifecycleTools.Rpc(tool))
                : null
        };
        if (guidance is not null)
        {
            envelope.Guidance.Add(guidance);
        }

        return envelope;
    }
}
