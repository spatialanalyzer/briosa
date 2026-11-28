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

/// <summary>What a tool's result says about the session.</summary>
internal sealed record SessionSnapshot(AttachmentState State, string? AttachmentId, string Endpoint, string? ReattachedFrom)
{
    public JsonObject ToJson() => new()
    {
        ["state"] = State switch
        {
            AttachmentState.Unattached => "unattached",
            AttachmentState.Attached => "attached",
            _ => "invalid"
        },
        ["attachment_id"] = AttachmentId,
        ["endpoint"] = Endpoint,
        ["reattached_from"] = ReattachedFrom
    };
}

/// <summary>One tool call's envelope and the session state after it.</summary>
internal sealed record SessionOutcome(BridgeEnvelope Envelope, SessionSnapshot Session);

/// <summary>
/// The MCP server's one attachment to a Briosa server.
/// <list type="bullet">
/// <item><b>Lazy.</b> Nothing is sent until the first tool call. That call opens one
/// connection, and the session is attached when the server verifies on it as the CLI
/// verifies one. A call that cannot verify a server leaves the session unattached and
/// closes the connection, so the next call tries again.</item>
/// <item><b>One connection.</b> Every later call uses the verified connection, which never
/// reconnects. When it ends, the session is invalid: every tool call is refused without
/// sending anything until the caller reattaches explicitly, by naming the invalid
/// attachment's ID to <c>briosa_status</c>. A failed reattachment leaves the session
/// invalid with the same ID.</item>
/// <item><b>One call at a time.</b> Tool calls run one after another, in the order they
/// reach the gate. The connection's single-submission guard counts streams per
/// connection, so two calls in flight at once could let one call's resend use the
/// other's permit; serializing them keeps every request to exactly one stream, and keeps
/// spill writes and state changes single-threaded. The Briosa server runs MP work one
/// call at a time in any case.</item>
/// </list>
/// The session never starts, stops, connects, or recovers anything.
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

    private readonly LoopbackEndpoint _endpoint;
    private readonly BridgeEnvironment _environment;
    private readonly ConnectionOptions _connectionOptions;
    private readonly Func<string> _newAttachmentId;
    private readonly Action<string> _diagnostic;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private BriosaConnection? _connection;
    private string? _attachmentId;
    private AttachmentState _state = AttachmentState.Unattached;
    private bool _disposed;

    public AttachmentSession(LoopbackEndpoint endpoint, BridgeEnvironment environment,
        ConnectionOptions connectionOptions, Action<string> diagnostic, Func<string>? newAttachmentId = null)
    {
        _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _connectionOptions = connectionOptions ?? throw new ArgumentNullException(nameof(connectionOptions));
        _diagnostic = diagnostic ?? throw new ArgumentNullException(nameof(diagnostic));
        _newAttachmentId = newAttachmentId ?? NewAttachmentId;
    }

    /// <summary>A new attachment ID: 16 lowercase hexadecimal characters from a random source.</summary>
    public static string NewAttachmentId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    /// <summary>
    /// Runs one engine command for a tool, after the calls before it. A cancellation
    /// that arrives while the call waits for its turn ends it without sending anything.
    /// </summary>
    public async Task<SessionOutcome> RunAsync(McpTool tool, Func<BridgeEngine, CancellationToken, Task<BridgeEnvelope>> command,
        string? reattachAttachmentId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new SessionOutcome(Refuse(tool, CancelledBeforeSendCode, null), Snapshot(null));
        }

        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (reattachAttachmentId is not null)
            {
                return await ReattachAsync(tool, command, reattachAttachmentId, cancellationToken).ConfigureAwait(false);
            }

            if (_state == AttachmentState.Attached && _connection!.Unusable)
            {
                Invalidate();
            }

            switch (_state)
            {
                case AttachmentState.Invalid:
                    return new SessionOutcome(Refuse(tool, InvalidCode, InvalidGuidance), Snapshot(null));
                case AttachmentState.Unattached:
                    return await AttachAsync(command, reattachedFrom: null, cancellationToken).ConfigureAwait(false);
            }

            _connection!.BeginCommand();
            var envelope = await command(new BridgeEngine(_endpoint, _environment, _connection), cancellationToken)
                .ConfigureAwait(false);
            if (_connection.Unusable)
            {
                Invalidate();
            }

            return new SessionOutcome(envelope, Snapshot(null));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The session state, read between calls.</summary>
    public SessionSnapshot Current => Snapshot(null);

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
        if (_state == AttachmentState.Attached && _connection!.Unusable)
        {
            Invalidate();
        }

        if (_state != AttachmentState.Invalid)
        {
            return new SessionOutcome(Refuse(tool, ReattachNotApplicableCode,
                "reattach_attachment_id is accepted only while the session is invalid. Nothing was sent, and the " +
                "session is unchanged."), Snapshot(null));
        }

        if (!string.Equals(attachmentId, _attachmentId, StringComparison.Ordinal))
        {
            return new SessionOutcome(Refuse(tool, ReattachMismatchCode,
                "reattach_attachment_id does not name this session's invalid attachment (mcp.session.attachment_id). " +
                "Nothing was sent, and the session stays invalid."), Snapshot(null));
        }

        // The lost connection can carry nothing more; it is released before a new one opens.
        _connection?.Dispose();
        _connection = null;
        return await AttachAsync(command, reattachedFrom: _attachmentId, cancellationToken).ConfigureAwait(false);
    }

    // Opens a new connection and runs the command on it. The session is attached when
    // the server verified on that connection; otherwise the connection is closed and the
    // state stays as it was: unattached, or invalid with the same ID for a reattachment.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The connection becomes the session's, or is disposed here.")]
    private async Task<SessionOutcome> AttachAsync(Func<BridgeEngine, CancellationToken, Task<BridgeEnvelope>> command,
        string? reattachedFrom, CancellationToken cancellationToken)
    {
        var connection = new BriosaConnection(_endpoint, _connectionOptions);
        BridgeEnvelope envelope;
        try
        {
            envelope = await command(new BridgeEngine(_endpoint, _environment, connection), cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            connection.Dispose();
            throw;
        }

        if (envelope.Server?["verified"]?.GetValue<bool>() != true)
        {
            connection.Dispose();
            return new SessionOutcome(envelope, Snapshot(null));
        }

        _connection = connection;
        _attachmentId = _newAttachmentId();
        _state = AttachmentState.Attached;
        _diagnostic(reattachedFrom is null ? "attached" : "reattached");
        if (connection.Unusable)
        {
            Invalidate();
        }

        return new SessionOutcome(envelope, Snapshot(reattachedFrom));
    }

    private void Invalidate()
    {
        _state = AttachmentState.Invalid;
        _diagnostic("session invalid: the verified connection ended");
    }

    private SessionSnapshot Snapshot(string? reattachedFrom) =>
        new(_state, _attachmentId, _endpoint.Text, reattachedFrom);

    // A refusal before anything is sent: rejected locally, with nothing sent.
    private BridgeEnvelope Refuse(McpTool tool, string code, string? guidance)
    {
        var command = McpTools.Command(tool);
        var envelope = new BridgeEnvelope(command, BridgeOutcome.RejectedLocally)
        {
            Endpoint = _endpoint.Text,
            Failure = BridgeEngine.Failure("cli", code),
            Execution = tool == McpTool.Query ? MpOutcome.NotSent() : null
        };
        if (guidance is not null)
        {
            envelope.Guidance.Add(guidance);
        }

        return envelope;
    }
}
