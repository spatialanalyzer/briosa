using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Briosa.Cli.Engine;
using Briosa.Cli.Mcp;

namespace Briosa.Cli.Tests.Mcp;

/// <summary>
/// Runs the real MCP server in process over a pair of pipes, with the same stream
/// transport and framing as the stdio command, and talks to it with JSON-RPC messages
/// written by hand. Every line the server writes is checked as it arrives: UTF-8
/// without a byte order mark, one JSON object per line, <c>"jsonrpc":"2.0"</c>, and
/// either a response (an <c>id</c> and exactly one of <c>result</c> and <c>error</c>)
/// or a message with a <c>method</c>. A line that fails is recorded, and
/// <see cref="CloseAsync"/> fails the test.
/// </summary>
internal sealed class McpRun : IAsyncDisposable
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly Pipe _input = new();
    private readonly Pipe _output = new();
    private readonly LockedWriter _error = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonObject>> _waiting = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<JsonObject> _messages = new();
    private readonly ConcurrentQueue<string> _violations = new();
    private readonly ConcurrentQueue<byte[]> _lines = new();
    private Task<int> _run = Task.FromResult(0);
    private Task _reader = Task.CompletedTask;
    private bool _closed;

    private McpRun()
    {
    }

    /// <summary>Every message the server wrote, in order.</summary>
    public IReadOnlyList<JsonObject> Messages => _messages.ToArray();

    /// <summary>Every raw line the server wrote, without its newline.</summary>
    public IReadOnlyList<byte[]> Lines => _lines.ToArray();

    public string StandardError => _error.ToString();

    public Task<int> Completion => _run;

    public static McpRun Start(string endpoint, BridgeEnvironment? environment = null, int? maximumInlineBytes = null,
        ConnectionOptions? connection = null, Func<string>? attachmentIds = null, McpTestHooks? hooks = null,
        IReadOnlyList<string>? allowed = null)
    {
        Assert.True(LoopbackEndpoint.TryParse(endpoint, out var parsed));
        var run = new McpRun();
        var settings = new McpServerSettings(parsed!, environment ?? TestEnvironment.Shared.Environment,
            maximumInlineBytes ?? McpWire.DefaultInlineCap, connection ?? ConnectionOptions.Attachment, attachmentIds, hooks)
        {
            Allowed = allowed ?? []
        };
        var input = run._input.Reader.AsStream();
        var output = run._output.Writer.AsStream();
        run._run = Task.Run(async () =>
        {
            try
            {
                return await McpServerHost.RunAsync(input, output, run._error, settings, run._stop.Token).ConfigureAwait(false);
            }
            finally
            {
                await run._output.Writer.CompleteAsync().ConfigureAwait(false);
            }
        });
        run._reader = Task.Run(run.ReadAsync);
        return run;
    }

    /// <summary>
    /// Runs the server through the CLI entry point with a command line, as
    /// <c>Briosa.Cli mcp ...</c> does, so its options and defaults are the command's own.
    /// </summary>
    public static McpRun StartCommand(IReadOnlyList<string> arguments, BridgeEnvironment? environment = null)
    {
        var run = new McpRun();
        var input = run._input.Reader.AsStream();
        var output = run._output.Writer.AsStream();
        run._run = Task.Run(async () =>
        {
            try
            {
                return await CommandLine.CliApplication.RunAsync(arguments,
                    new CommandLine.CliHost(output, run._error, environment ?? TestEnvironment.Shared.Environment)
                    {
                        OpenStandardInput = () => input
                    },
                    run._stop.Token).ConfigureAwait(false);
            }
            finally
            {
                await run._output.Writer.CompleteAsync().ConfigureAwait(false);
            }
        });
        run._reader = Task.Run(run.ReadAsync);
        return run;
    }

    /// <summary>Writes one line, exactly as given, and a newline.</summary>
    public async Task SendAsync(string json)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await _input.Writer.WriteAsync(Encoding.UTF8.GetBytes(json + "\n"), limit.Token).ConfigureAwait(false);
        await _input.Writer.FlushAsync(limit.Token).ConfigureAwait(false);
    }

    /// <summary>Waits, within a limit, until standard error holds <paramref name="text"/>.</summary>
    public async Task UntilStandardErrorContainsAsync(string text, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        while (!StandardError.Contains(text, StringComparison.Ordinal))
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Standard error never held the expected line; it holds: " + StandardError);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20)).ConfigureAwait(false);
        }
    }

    /// <summary>Sends a request and waits for the response with its <c>id</c>.</summary>
    public async Task<JsonObject> RequestAsync(string json, TimeSpan? timeout = null)
    {
        var response = Expect(IdOf(json));
        await SendAsync(json).ConfigureAwait(false);
        try
        {
            return await response.WaitAsync(timeout ?? TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        }
        catch (TimeoutException exception)
        {
            throw new TimeoutException("No response. Server " + _run.Status + "; " + Messages.Count +
                " messages; violations: " + string.Join("; ", _violations) + "; standard error: " + StandardError + "; " +
                _run.Exception, exception);
        }
    }

    /// <summary>A task that completes with the response to the request with this id.</summary>
    public Task<JsonObject> Expect(string id) =>
        _waiting.GetOrAdd(id, _ => new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

    public async Task<JsonObject> InitializeAsync(string protocolVersion = "2025-06-18")
    {
        var response = await RequestAsync("""{"jsonrpc":"2.0","id":"init","method":"initialize","params":{"protocolVersion":""" +
            "\"" + protocolVersion + "\"" +
            ""","capabilities":{},"clientInfo":{"name":"briosa-cli-tests","version":"1.0.0"}}}""").ConfigureAwait(false);
        await SendAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""").ConfigureAwait(false);
        return response;
    }

    /// <summary>Calls a tool and returns the JSON-RPC response.</summary>
    public Task<JsonObject> CallAsync(int id, string tool, string arguments) =>
        RequestAsync("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool +
            "\",\"arguments\":" + arguments + "}}");

    /// <summary>Calls a tool and returns its result, which must not be a JSON-RPC error.</summary>
    public async Task<McpToolResult> ToolAsync(int id, string tool, string arguments)
    {
        var response = await CallAsync(id, tool, arguments).ConfigureAwait(false);
        Assert.Null(response["error"]);
        return new McpToolResult(response["result"]!.AsObject());
    }

    /// <summary>Closes standard input, waits for the server to end, and checks every line it wrote.</summary>
    public async Task<int> CloseAsync(TimeSpan? timeout = null)
    {
        if (!_closed)
        {
            _closed = true;
            await _input.Writer.CompleteAsync().ConfigureAwait(false);
        }

        var exitCode = await _run.WaitAsync(timeout ?? TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        await _reader.WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        Assert.Empty(_violations);
        return exitCode;
    }

    public async ValueTask DisposeAsync()
    {
        if (!_run.IsCompleted)
        {
            await _stop.CancelAsync().ConfigureAwait(false);
            if (!_closed)
            {
                _closed = true;
                await _input.Writer.CompleteAsync().ConfigureAwait(false);
            }

            try
            {
                await _run.WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }
        }

        _stop.Dispose();
        await _error.DisposeAsync().ConfigureAwait(false);
    }

    private static string IdOf(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("id").GetRawText();
    }

    private async Task ReadAsync()
    {
        var reader = _output.Reader;
        var line = new List<byte>();
        while (true)
        {
            var read = await reader.ReadAsync().ConfigureAwait(false);
            foreach (var segment in read.Buffer)
            {
                foreach (var value in segment.Span)
                {
                    if (value == (byte)'\n')
                    {
                        Accept(line.ToArray());
                        line.Clear();
                    }
                    else
                    {
                        line.Add(value);
                    }
                }
            }

            reader.AdvanceTo(read.Buffer.End);
            if (read.IsCompleted)
            {
                if (line.Count > 0)
                {
                    _violations.Enqueue("output ended inside a line");
                }

                await reader.CompleteAsync().ConfigureAwait(false);
                foreach (var waiting in _waiting.Values)
                {
                    waiting.TrySetException(new InvalidOperationException("The server ended without this response."));
                }

                return;
            }
        }
    }

    private void Accept(byte[] line)
    {
        _lines.Enqueue(line);
        if (line.AsSpan().StartsWith(Encoding.UTF8.Preamble) || line.Contains((byte)'\r'))
        {
            _violations.Enqueue("a line starts with a byte order mark or contains a carriage return");
            return;
        }

        JsonObject message;
        try
        {
            _ = StrictUtf8.GetString(line);
            message = JsonNode.Parse(line)!.AsObject();
        }
        catch (Exception exception) when (exception is JsonException or DecoderFallbackException or
            InvalidOperationException or ArgumentException)
        {
            _violations.Enqueue("a line is not one JSON object in UTF-8");
            return;
        }

        if (message["jsonrpc"]?.GetValueKind() != JsonValueKind.String ||
            message["jsonrpc"]!.GetValue<string>() != "2.0")
        {
            _violations.Enqueue("a message is not JSON-RPC 2.0");
        }

        var isResponse = message.ContainsKey("id") && !message.ContainsKey("method");
        if (isResponse && message.ContainsKey("result") == message.ContainsKey("error"))
        {
            _violations.Enqueue("a response has neither or both of result and error");
        }

        if (!isResponse && !message.ContainsKey("method"))
        {
            _violations.Enqueue("a message is neither a response nor a request or notification");
        }

        _messages.Enqueue(message);
        if (isResponse)
        {
            Expect(message["id"]!.ToJsonString());
            _waiting[message["id"]!.ToJsonString()].TrySetResult(message);
        }
    }
}

/// <summary>Standard error as a string that several threads may write while a test reads it.</summary>
internal sealed class LockedWriter : TextWriter
{
    private readonly StringBuilder _text = new();
    private readonly Lock _lock = new();

    public override Encoding Encoding => Encoding.UTF8;

    public override void Write(char value)
    {
        lock (_lock)
        {
            _text.Append(value);
        }
    }

    public override void Write(string? value)
    {
        lock (_lock)
        {
            _text.Append(value);
        }
    }

    public override void WriteLine(string? value)
    {
        lock (_lock)
        {
            _text.Append(value).Append('\n');
        }
    }

    public override string ToString()
    {
        lock (_lock)
        {
            return _text.ToString();
        }
    }
}

/// <summary>One tool result and the members tests read from it.</summary>
internal sealed class McpToolResult(JsonObject result)
{
    public JsonObject Result { get; } = result;

    public bool IsError => Result["isError"]!.GetValue<bool>();

    public JsonObject Structured => Result["structuredContent"]!.AsObject();

    public JsonArray Content => Result["content"]!.AsArray();

    public string Notice => Content[0]!["text"]!.GetValue<string>();

    public string Text => Content[1]!["text"]!.GetValue<string>();

    public string Outcome => Structured["outcome"]!.GetValue<string>();

    public string? DiagnosticCode => Structured["failure"]?["diagnostic_code"]?.GetValue<string>();

    public JsonObject Mcp => Structured["mcp"]!.AsObject();

    public JsonObject Session => Mcp["session"]!.AsObject();

    public string SessionState => Session["state"]!.GetValue<string>();

    public string? AttachmentId => Session["attachment_id"]?.GetValue<string>();

    public bool DoNotRetry => Mcp["do_not_retry"]!.GetValue<bool>();

    public JsonObject Data => Structured["data"]!.AsObject();

    public JsonObject Execution => Structured["execution"]!.AsObject();

    public string[] Warnings => Structured["warnings"]!.AsArray().Select(warning => warning!["code"]!.GetValue<string>()).ToArray();
}
