using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Briosa.Cli.Engine;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Briosa.Cli.Mcp;

/// <summary>What one MCP server process runs with.</summary>
internal sealed record McpServerSettings(
    LoopbackEndpoint Endpoint,
    BridgeEnvironment Environment,
    int MaximumInlineBytes,
    ConnectionOptions Connection,
    Func<string>? NewAttachmentId = null,
    McpTestHooks? Hooks = null)
{
    /// <summary>
    /// The default cap on the formatted result JSON that <c>briosa_query</c> returns
    /// inline: 16 KiB. It bounds the result itself, not the whole tool result: the
    /// envelope, the notice, the second copy of the JSON as text, and the transport's
    /// escaping come on top. A larger result goes to a spill file, and the model gets its
    /// summary.
    /// </summary>
    public const int DefaultMaximumInlineBytes = 16 * 1024;

    public IReadOnlyList<string> Allowed { get; init; } = [];

    /// <summary>
    /// How long a write to standard output may still take once input has ended or the
    /// process was told to stop. A host that closed standard input and no longer reads
    /// standard output cannot keep the server alive past it.
    /// </summary>
    public static readonly TimeSpan OutputGrace = TimeSpan.FromSeconds(1);
}

/// <summary>
/// The fixed messages of the protocol errors this server sends. Standard output passes
/// an error message on only if it is one of these; the SDK's own messages, which can
/// repeat what the client sent, are replaced by a fixed text for their code.
/// </summary>
internal static class McpProtocolMessages
{
    public const string UnknownTool = "Unknown tool.";
    public const string MalformedToolCall =
        "Invalid params: tools/call needs an object with a string name and an arguments object.";
    public const string ArgumentsNotAnObject = "Invalid params: tools/call needs an arguments object.";
    public const string ArgumentsUnreadable = "Invalid params: the arguments could not be read.";
    public const string NotInitialized = "Invalid request: initialize the session first.";

    public static IReadOnlySet<string> Ours { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        UnknownTool, MalformedToolCall, ArgumentsNotAnObject, ArgumentsUnreadable, NotInitialized
    };

    /// <summary>The JSON-RPC code of an unsupported protocol version.</summary>
    public const int UnsupportedProtocolVersionCode = -32022;

    /// <summary>
    /// The protocol revisions this server supports: the four with a handshake, and the
    /// first one without. Only these may appear in an unsupported-version error's data.
    /// </summary>
    public static IReadOnlySet<string> SupportedRevisions { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "2024-11-05", "2025-03-26", "2025-06-18", "2025-11-25", "2026-07-28"
    };

    /// <summary>The fixed message for an error code whose message is not one of ours.</summary>
    public static string ForCode(int code) => code switch
    {
        -32700 => "Parse error.",
        -32600 => "Invalid request.",
        -32601 => "Method not found.",
        -32602 => "Invalid params.",
        -32603 => "Internal error.",
        -32022 => "Unsupported protocol version.",
        _ => "Error."
    };
}

/// <summary>
/// The stdio MCP server: one process, one session, one attachment. Standard output
/// carries only JSON-RPC messages; standard error carries only value-free diagnostics.
/// It ends when standard input closes or the process is told to stop; a tool call still
/// running then is cancelled, like a call the host cancels, and a write to standard
/// output that nobody reads is abandoned after <see cref="McpServerSettings.OutputGrace"/>.
/// </summary>
internal static class McpServerHost
{
    public const string ServerName = "Briosa.Cli";

    public static async Task<int> RunAsync(Stream input, Stream output, TextWriter error, McpServerSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(settings);
        var diagnostics = new McpDiagnostics(error);
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var session = new AttachmentSession(settings.Endpoint, settings.Environment, settings.Connection,
            diagnostics.Write, settings.NewAttachmentId, settings.Hooks) { Allowed = settings.Allowed };
        var dispatcher = new McpToolDispatcher(session, settings, diagnostics, shutdown.Token);
        var incoming = new IncomingChecks(settings.Allowed);
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = ServerName, Version = Version() },
            ServerInstructions = McpTools.InstructionsFor(settings.Allowed),
            Capabilities = new ServerCapabilities { Tools = new ToolsCapability { ListChanged = false } },
            Handlers = new McpServerHandlers
            {
                ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult { Tools = McpTools.List(settings.Allowed) }),
                CallToolHandler = dispatcher.CallAsync
            }
        };
        options.Filters.Message.IncomingFilters.Add(incoming.Filter);

        var stdout = new JsonRpcOutputStream(output, diagnostics.Write, session.BeginGenerationPublication);
        // Input ends: stop waiting for any call still in flight, as for a cancellation, and
        // stop waiting for a host that no longer reads.
        var stdin = new EndOfInputStream(input, () =>
        {
            _ = shutdown.CancelAsync();
            stdout.AbandonAfter(McpServerSettings.OutputGrace);
        });
        using var stopping = cancellationToken.Register(() => stdout.AbandonAfter(McpServerSettings.OutputGrace));
        try
        {
            var transport = new StreamServerTransport(stdin, stdout, ServerName);
            await using (transport.ConfigureAwait(false))
            {
                var server = McpServer.Create(transport, options);
                await using (server.ConfigureAwait(false))
                {
                    try
                    {
                        await server.RunAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        // Told to stop.
                    }
                }
            }
        }
        finally
        {
            stdout.AbandonAfter(McpServerSettings.OutputGrace);
            await stdout.FinishAsync().ConfigureAwait(false);
            await stdout.DisposeAsync().ConfigureAwait(false);
        }

        return 0;
    }

    private static string Version() =>
        typeof(McpServerHost).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ??
        "0.0.0";

    /// <summary>
    /// Checks on every incoming request before the SDK handles it.
    /// <list type="bullet">
    /// <item>On the protocol versions with a handshake, a request other than
    /// <c>initialize</c> or <c>ping</c> that arrives before an <c>initialize</c> request
    /// is refused with JSON-RPC <c>-32600</c>. Only a request whose per-request protocol
    /// version is a revision without a handshake, 2026-07-28 or later, is left to the
    /// SDK, which also answers a later revision it does not support; any other value,
    /// including <c>null</c>, a number, or an older revision, is refused.</item>
    /// <item>A <c>tools/call</c> whose parameters are not an object with a string name and
    /// an arguments object, or contain a string that is not valid Unicode, is refused with
    /// JSON-RPC <c>-32602</c>. Without this, the SDK answers some of them with an internal
    /// error.</item>
    /// </list>
    /// </summary>
    private sealed class IncomingChecks(IReadOnlyList<string> allowed)
    {
        private int _initializeSeen;

        public McpMessageHandler Filter(McpMessageHandler next) => async (context, token) =>
        {
            if (context.JsonRpcMessage is JsonRpcRequest request)
            {
                if (string.Equals(request.Method, "initialize", StringComparison.Ordinal))
                {
                    Volatile.Write(ref _initializeSeen, 1);
                }
                else if (!string.Equals(request.Method, "ping", StringComparison.Ordinal) &&
                    Volatile.Read(ref _initializeSeen) == 0 && !HasHandshakeFreeVersion(request.Params))
                {
                    throw new McpProtocolException(McpProtocolMessages.NotInitialized, McpErrorCode.InvalidRequest);
                }

                if (string.Equals(request.Method, "tools/call", StringComparison.Ordinal) && !IsReadableToolCall(request.Params))
                {
                    throw new McpProtocolException(McpProtocolMessages.MalformedToolCall, McpErrorCode.InvalidParams);
                }
            }

            await next(context, token).ConfigureAwait(false);
        };

        // The first revision whose requests carry their protocol version and need no handshake.
        private const string FirstHandshakeFreeRevision = "2026-07-28";

        [SuppressMessage("Design", "CA1031:Do not catch general exception types",
            Justification = "Parameters that cannot be read carry no per-request metadata.")]
        private static bool HasHandshakeFreeVersion(JsonNode? parameters)
        {
            try
            {
                return parameters is JsonObject members && members["_meta"] is JsonObject meta &&
                    meta["io.modelcontextprotocol/protocolVersion"] is JsonValue value &&
                    value.GetValueKind() == JsonValueKind.String &&
                    value.GetValue<string>() is var version && IsRevision(version) &&
                    string.CompareOrdinal(version, FirstHandshakeFreeRevision) >= 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // A protocol revision is a date, such as 2026-07-28.
        private static bool IsRevision(string text) =>
            text.Length == 10 && text[4] == '-' && text[7] == '-' &&
            text.Where((character, index) => index is not (4 or 7)).All(char.IsAsciiDigit);

        // An object with a string name and, if present, an arguments object, every string
        // of which, names included, is valid Unicode.
        [SuppressMessage("Design", "CA1031:Do not catch general exception types",
            Justification = "Parameters that cannot be read are answered as invalid parameters.")]
        private bool IsReadableToolCall(JsonNode? parameters)
        {
            try
            {
                if (parameters is not JsonObject members || members["name"] is not JsonValue name ||
                    !name.TryGetValue<string>(out var toolName))
                {
                    return false;
                }

                if (McpLifecycleTools.IsHiddenChange(toolName, allowed))
                {
                    throw new McpProtocolException(McpProtocolMessages.UnknownTool, McpErrorCode.InvalidParams);
                }

                if (members.TryGetPropertyValue("arguments", out var arguments) && arguments is not JsonObject)
                {
                    return false;
                }

                var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(parameters.ToJsonString()));
                while (reader.Read())
                {
                    if (reader.TokenType is JsonTokenType.String or JsonTokenType.PropertyName)
                    {
                        _ = reader.GetString();
                    }
                }

                return true;
            }
            catch (McpProtocolException)
            {
                throw;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}

/// <summary>Whether a tool handed its changing request or MP request to the transport.</summary>
internal sealed class SendSignal
{
    private int _sent;

    public bool Sent => Volatile.Read(ref _sent) != 0;

    public void Mark() => Interlocked.Exchange(ref _sent, 1);
}

/// <summary>
/// Runs each tool call through the session and the shared engine. Once a call may have
/// sent its MP or lifecycle request, nothing here reports it as unsent: a failure after that point
/// can at most make its outcome unknown.
/// </summary>
internal sealed class McpToolDispatcher(AttachmentSession session, McpServerSettings settings, McpDiagnostics diagnostics,
    CancellationToken shutdown)
{
    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "A fault still produces a result that says what is known; protocol errors pass through.")]
    public async ValueTask<CallToolResult> CallAsync(RequestContext<CallToolRequestParams> request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!McpTools.TryFind(request.Params?.Name, out var tool, settings.Allowed))
        {
            throw new McpProtocolException(McpProtocolMessages.UnknownTool, McpErrorCode.InvalidParams);
        }

        ToolArguments? arguments;
        ArgumentViolation? violation;
        try
        {
            arguments = ToolArguments.Read(tool, request.JsonRpcRequest.Params, request.Params?.Arguments, out violation);
        }
        catch (McpProtocolException)
        {
            throw;
        }
        catch (Exception)
        {
            throw new McpProtocolException(McpProtocolMessages.ArgumentsUnreadable, McpErrorCode.InvalidParams);
        }

        using var timings = McpLifecycleTools.IsLifecycle(tool) ? new LifecycleRequestTimings(settings.Environment.Time) : null;
        var sent = new SendSignal();
        var outcome = arguments is null
            // Nothing is sent and the session is not touched: the call never reaches it.
            ? new SessionOutcome(McpResults.ArgumentsRefused(tool, settings.Endpoint.Text, settings.Allowed), session.Current)
            {
                RequestsWritten = 0
            }
            : await RunAsync(tool, arguments, sent, cancellationToken).ConfigureAwait(false);
        timings?.WriteTo(outcome.Envelope);
        Report(tool, outcome);
        try
        {
            settings.Hooks?.Fault?.Invoke("build-result");
            return McpResults.Build(tool, outcome, violation);
        }
        catch (Exception)
        {
            diagnostics.Write(McpTools.Name(tool) + ": result-report-failed");
            return McpResults.Unreportable(tool, outcome, sent.Sent, settings.Allowed);
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "A fault still produces a result that says what is known about the call.")]
    private async Task<SessionOutcome> RunAsync(McpTool tool, ToolArguments arguments, SendSignal sent,
        CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown);
        try
        {
            return await session.RunAsync(tool, Command(tool, arguments, sent), arguments.ReattachAttachmentId, stop.Token)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The session throws only before its command returned, and the engine never
            // throws once it has handed a request to the transport. The send signal says
            // whether the call got that far all the same. What else it wrote is not known.
            var envelope = sent.Sent
                ? McpResults.FaultAfterSend(tool, settings.Endpoint.Text, settings.Allowed)
                : McpResults.InternalError(tool, settings.Endpoint.Text, settings.Allowed);
            return new SessionOutcome(envelope, session.Current) { RequestsWritten = null };
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "A diagnostic line that cannot be built must not change the result.")]
    private void Report(McpTool tool, SessionOutcome outcome)
    {
        try
        {
            if (outcome.Envelope.Outcome != BridgeOutcome.Succeeded)
            {
                diagnostics.Write(McpTools.Name(tool) + ": " + BridgeOutcomes.Name(outcome.Envelope.Outcome) +
                    (DiagnosticVocabulary.Printable(outcome.Envelope.Failure?["source"]?.GetValue<string>(),
                        outcome.Envelope.Failure?["diagnostic_code"]?.GetValue<string>(),
                        lifecycle: McpLifecycleTools.IsLifecycle(tool)) is { } code
                        ? " (" + code + ")"
                        : string.Empty));
            }
        }
        catch (Exception)
        {
        }
    }

    private Func<BridgeEngine, CancellationToken, Task<BridgeEnvelope>> Command(McpTool tool, ToolArguments arguments,
        SendSignal sent) =>
        tool switch
        {
            McpTool.Status => (engine, token) => engine.StatusAsync(token),
            McpTool.LifecycleStatus => (engine, token) => engine.LifecycleStatusAsync(settings.Allowed, token),
            McpTool.ListCategories => (engine, token) => engine.CategoriesAsync(token),
            McpTool.SearchOperations => (engine, token) => engine.SearchAsync(arguments.Query!, token),
            McpTool.DescribeOperation => (engine, token) => engine.DescribeAsync(arguments.OperationId!, token),
            McpTool.Query => (engine, token) => engine.CallAsync(new CallRequest(arguments.OperationId!,
                arguments.RequestJson, InputFile: null, OutputPath: null,
                arguments.KeepResultLocal ? 0 : settings.MaximumInlineBytes, Deadline: null, Sending: sent.Mark,
                KeepServerTextLocal: arguments.KeepResultLocal), token),
            _ when McpLifecycleTools.ApplicationAction(tool) is { } action => (engine, token) =>
                engine.ChangeApplicationLifecycleAsync(new ApplicationLifecycleRequest(action, arguments.ExpectedGeneration,
                    settings.Allowed, arguments.StartMinimized,
                    GenerationShown: action == ApplicationLifecycleAction.Close ? session.ApplicationGenerationShownAsync : null,
                    Sending: sent.Mark), token),
            _ when McpLifecycleTools.Action(tool) is { } action => (engine, token) =>
                engine.ChangeLifecycleAsync(new LifecycleRequest(action, arguments.ExpectedGeneration, settings.Allowed,
                    GenerationShown: action == SdkLifecycleAction.Start ? null : session.SdkGenerationShownAsync,
                    Sending: sent.Mark), token),
            _ => throw new ArgumentOutOfRangeException(nameof(tool))
        };
}

/// <summary>
/// Value-free lines on standard error, one per event: a session change, a tool call
/// that did not succeed, or a dropped outgoing message. A diagnostic code appears only
/// when <see cref="DiagnosticVocabulary"/> allows it. Nothing from a request, a result,
/// or SpatialAnalyzer is ever written here. Writing a line never fails the caller.
/// </summary>
internal sealed class McpDiagnostics(TextWriter error)
{
    private readonly Lock _lock = new();

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Standard error that cannot be written to must not change any outcome.")]
    public void Write(string message)
    {
        lock (_lock)
        {
            try
            {
                error.WriteLine("briosa-cli mcp: " + message);
                error.Flush();
            }
            catch (Exception)
            {
                // Standard error is gone; there is nowhere else to report.
            }
        }
    }
}
