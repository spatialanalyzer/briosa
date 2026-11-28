using System.Diagnostics.CodeAnalysis;
using System.Reflection;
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
    Func<string>? NewAttachmentId = null)
{
    /// <summary>
    /// The default cap on result JSON that <c>briosa_query</c> returns inline: 16 KiB.
    /// A tool result goes into the model's context, and many hosts pass both the text
    /// and the structured copy, so this keeps one result to a few thousand tokens. A
    /// larger result goes to a spill file, and the model gets its summary.
    /// </summary>
    public const int DefaultMaximumInlineBytes = 16 * 1024;
}

/// <summary>
/// The stdio MCP server: one process, one session, one attachment. Standard output
/// carries only JSON-RPC messages; standard error carries only value-free diagnostics.
/// It ends when standard input closes or the process is told to stop; a tool call still
/// running then is cancelled, like a call the host cancels.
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
            diagnostics.Write, settings.NewAttachmentId);
        var dispatcher = new McpToolDispatcher(session, settings, diagnostics, shutdown.Token);
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = ServerName, Version = Version() },
            ServerInstructions = McpTools.Instructions,
            Capabilities = new ServerCapabilities { Tools = new ToolsCapability { ListChanged = false } },
            Handlers = new McpServerHandlers
            {
                ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult { Tools = McpTools.List() }),
                CallToolHandler = dispatcher.CallAsync
            }
        };
        options.Filters.Message.IncomingFilters.Add(RejectMalformedToolCalls);

        // Input ends: stop waiting for any call still in flight, as for a cancellation.
        var stdin = new EndOfInputStream(input, () => _ = shutdown.CancelAsync());
        var stdout = new JsonRpcOutputStream(output, diagnostics.Write);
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
            await stdout.DisposeAsync().ConfigureAwait(false);
        }

        return 0;
    }

    private static string Version() =>
        typeof(McpServerHost).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ??
        "0.0.0";

    // A tools/call whose parameters are not an object with a string name, and an
    // arguments object if any, is a protocol error with a fixed message. Without this,
    // the SDK answers such a call with an internal error.
    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Parameters that cannot even be read are answered as invalid parameters.")]
    private static McpMessageHandler RejectMalformedToolCalls(McpMessageHandler next) => async (context, token) =>
    {
        if (context.JsonRpcMessage is JsonRpcRequest { Method: "tools/call" } request)
        {
            bool wellFormed;
            try
            {
                wellFormed = request.Params is JsonObject parameters &&
                    parameters["name"] is JsonValue name && name.TryGetValue<string>(out _) &&
                    (!parameters.TryGetPropertyValue("arguments", out var arguments) || arguments is JsonObject or null);
            }
            catch (Exception)
            {
                wellFormed = false;
            }

            if (!wellFormed)
            {
                throw new McpProtocolException("Invalid params: tools/call needs an object with a string name and " +
                    "an arguments object.", McpErrorCode.InvalidParams);
            }
        }

        await next(context, token).ConfigureAwait(false);
    };
}

/// <summary>Runs each tool call through the session and the shared engine.</summary>
internal sealed class McpToolDispatcher(AttachmentSession session, McpServerSettings settings, McpDiagnostics diagnostics,
    CancellationToken shutdown)
{
    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "A fault still produces a result that says what is known; protocol errors pass through.")]
    public async ValueTask<CallToolResult> CallAsync(RequestContext<CallToolRequestParams> request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!McpTools.TryFind(request.Params?.Name, out var tool))
        {
            throw new McpProtocolException("Unknown tool.", McpErrorCode.InvalidParams);
        }

        var arguments = ToolArguments.Read(tool, request.JsonRpcRequest.Params, request.Params?.Arguments, out var violation);
        SessionOutcome outcome;
        if (arguments is null)
        {
            // Nothing is sent and the session is not touched: the call never reaches it.
            outcome = new SessionOutcome(McpResults.ArgumentsRefused(tool, settings.Endpoint.Text), session.Current);
        }
        else
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown);
            try
            {
                outcome = await session.RunAsync(tool, Command(tool, arguments), arguments.ReattachAttachmentId, stop.Token)
                    .ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The engine never throws once it has sent a request; it reports every
                // fault after that in the envelope. So nothing was sent.
                outcome = new SessionOutcome(new BridgeEnvelope(McpTools.Command(tool), BridgeOutcome.InternalError)
                {
                    Failure = BridgeEngine.Failure("cli", "client-internal-error"),
                    Execution = tool == McpTool.Query ? MpOutcome.NotSent() : null
                }, session.Current);
            }
        }

        if (outcome.Envelope.Outcome != BridgeOutcome.Succeeded)
        {
            diagnostics.Write(McpTools.Name(tool) + ": " + BridgeOutcomes.Name(outcome.Envelope.Outcome) +
                (DiagnosticVocabulary.Printable(outcome.Envelope.Failure?["source"]?.GetValue<string>(),
                    outcome.Envelope.Failure?["diagnostic_code"]?.GetValue<string>()) is { } code
                    ? " (" + code + ")"
                    : string.Empty));
        }

        try
        {
            return McpResults.Build(tool, outcome, violation);
        }
        catch (Exception)
        {
            diagnostics.Write(McpTools.Name(tool) + ": result-report-failed");
            return McpResults.Unreportable(tool);
        }
    }

    private Func<BridgeEngine, CancellationToken, Task<BridgeEnvelope>> Command(McpTool tool, ToolArguments arguments) =>
        tool switch
        {
            McpTool.Status => (engine, token) => engine.StatusAsync(token),
            McpTool.ListCategories => (engine, token) => engine.CategoriesAsync(token),
            McpTool.SearchOperations => (engine, token) => engine.SearchAsync(arguments.Query!, token),
            McpTool.DescribeOperation => (engine, token) => engine.DescribeAsync(arguments.OperationId!, token),
            McpTool.Query => (engine, token) => engine.CallAsync(new CallRequest(arguments.OperationId!,
                arguments.RequestJson, InputFile: null, OutputPath: null,
                arguments.KeepResultLocal ? 0 : settings.MaximumInlineBytes, Deadline: null), token),
            _ => throw new ArgumentOutOfRangeException(nameof(tool))
        };
}

/// <summary>
/// Value-free lines on standard error, one per event: a session change, a tool call
/// that did not succeed, or a dropped outgoing message. A diagnostic code appears only
/// when <see cref="DiagnosticVocabulary"/> allows it. Nothing from a request, a result,
/// or SpatialAnalyzer is ever written here.
/// </summary>
internal sealed class McpDiagnostics(TextWriter error)
{
    private readonly Lock _lock = new();

    public void Write(string message)
    {
        lock (_lock)
        {
            try
            {
                error.WriteLine("briosa-cli mcp: " + message);
                error.Flush();
            }
            catch (IOException)
            {
                // Standard error is gone; there is nowhere else to report.
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}
