using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Briosa.Cli.CommandLine;
using Briosa.Cli.Mcp;

namespace Briosa.Cli.Tests.Mcp;

/// <summary>
/// Standard output carries JSON-RPC and nothing else: the guard in front of it, the
/// <c>mcp</c> command line, which reports its own problems on standard error only, and
/// the built executable driven over real pipes.
/// </summary>
public sealed class McpStdioTests
{
    [Fact]
    public async Task TheOutputGuardPassesCompleteMessagesAndDropsEverythingElse()
    {
        using var sink = new MemoryStream();
        List<string> diagnostics = [];
        var guard = new JsonRpcOutputStream(sink, diagnostics.Add);

        await guard.WriteAsync(Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":1,"result":{}}"""));
        await guard.WriteAsync("\n"u8.ToArray());
        await guard.FlushAsync();
        // Part of a message that was never finished.
        await guard.WriteAsync(Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":2,"res"""));
        await guard.FlushAsync();
        await guard.WriteAsync(Encoding.UTF8.GetBytes("banner text\n"));
        await guard.WriteAsync(Encoding.UTF8.GetBytes("""{"id":3,"result":{}}""" + "\n"));
        byte[] marked = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":4,"result":{}}""" + "\n")];
        await guard.WriteAsync(marked);
        await guard.WriteAsync(Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":5,"result":{}}""" + "\r\n"));
        await guard.WriteAsync(Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","method":"notifications/message"}""" + "\n"));
        await guard.FlushAsync();
        await guard.DisposeAsync();

        Assert.Equal("""{"jsonrpc":"2.0","id":1,"result":{}}""" + "\n" + """{"jsonrpc":"2.0","method":"notifications/message"}""" + "\n",
            Encoding.UTF8.GetString(sink.ToArray()));
        Assert.Equal(
        [
            "dropped an incomplete outgoing message",
            "dropped an outgoing message that was not well-formed JSON-RPC",
            "dropped an outgoing message that was not well-formed JSON-RPC",
            "dropped an outgoing message that was not well-formed JSON-RPC",
            "dropped an outgoing message that was not well-formed JSON-RPC"
        ], diagnostics);
    }

    public static TheoryData<string[], int, string> RefusedCommandLines() => new()
    {
        { ["mcp", "--bogus", "1"], 2, "briosa-cli mcp: usage_error (usage-unknown-option)" },
        { ["mcp", "extra"], 2, "briosa-cli mcp: usage_error (usage-unexpected-argument)" },
        { ["mcp", "--max-inline-bytes", "4194305"], 2, "briosa-cli mcp: usage_error (usage-invalid-value)" },
        { ["mcp", "--max-inline-bytes", "-1"], 2, "briosa-cli mcp: usage_error (usage-invalid-value)" },
        { ["mcp", "--endpoint", "http://localhost:50051"], 3, "briosa-cli mcp: rejected_locally (endpoint-not-loopback)" }
    };

    [Theory]
    [MemberData(nameof(RefusedCommandLines))]
    public async Task ARefusedCommandLineWritesNothingToStandardOutput(string[] arguments, int exitCode, string line)
    {
        using var output = new MemoryStream();
        using var error = new StringWriter();
        var input = 0;

        var code = await CliApplication.RunAsync(arguments,
            new CliHost(output, error, TestEnvironment.Shared.Environment)
            {
                OpenStandardInput = () =>
                {
                    input++;
                    return Stream.Null;
                }
            },
            CancellationToken.None);

        Assert.Equal(exitCode, code);
        Assert.Equal(0, output.Length);
        Assert.Equal(line + Environment.NewLine, error.ToString());
        Assert.Equal(0, input);
    }

    [Theory]
    [InlineData(null, 16_384)]
    [InlineData("1000", 1000)]
    [InlineData("4194304", 4_194_304)]
    public async Task TheCommandLineSetsTheModelCapAndDefaultsTo16KiB(string? option, int cap)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.Error(Grpc.Core.StatusCode.PermissionDenied, PolicyDenial());
        string[] arguments = option is null
            ? ["mcp", "--endpoint", server.Endpoint]
            : ["mcp", "--max-inline-bytes", option, "--endpoint", server.Endpoint];
        await using var run = McpRun.StartCommand(arguments);
        await run.InitializeAsync();

        var denied = await run.ToolAsync(80, "briosa_query", McpQueryOutcomeTests.Arguments);

        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal("not_started", denied.Outcome);
        Assert.Equal(cap, denied.Data["inline_cap_bytes"]!.GetValue<int>());
    }

    [Fact]
    public async Task McpEndsWithExitCodeZeroWhenInputIsEmptyAndWritesNothing()
    {
        using var output = new MemoryStream();
        using var error = new StringWriter();

        var code = await CliApplication.RunAsync(["mcp", "--max-inline-bytes", "0", "--endpoint", "http://127.0.0.1:1"],
            new CliHost(output, error, TestEnvironment.Shared.Environment) { OpenStandardInput = () => new MemoryStream() },
            CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(0, code);
        Assert.Equal(0, output.Length);
        Assert.Empty(error.ToString());
    }

    [Fact]
    public async Task TheBuiltExecutableSpeaksOnlyJsonRpcOnStandardOutput()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.Error(Grpc.Core.StatusCode.PermissionDenied, PolicyDenial());
        var executable = Path.Combine(AppContext.BaseDirectory, "Briosa.Cli.exe");
        Assert.True(File.Exists(executable));
        var start = new ProcessStartInfo(executable)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };
        foreach (var argument in new[] { "mcp", "--max-inline-bytes", "0", "--endpoint", server.Endpoint })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        // A failed assertion never leaves the server running.
        using var stop = new ProcessStop(process);
        var error = process.StandardError.ReadToEndAsync();
        var lines = new List<string>();
        var responses = new Dictionary<string, TaskCompletionSource<JsonObject>>
        {
            ["1"] = new(TaskCreationOptions.RunContinuationsAsynchronously),
            ["2"] = new(TaskCreationOptions.RunContinuationsAsynchronously),
            ["3"] = new(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var reader = Task.Run(async () =>
        {
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                lines.Add(line);
                var message = JsonNode.Parse(line)!.AsObject();
                if (message["id"] is { } id && responses.TryGetValue(id.ToJsonString(), out var waiting))
                {
                    waiting.TrySetResult(message);
                }
            }
        });

        async Task<JsonObject> Request(string id, string json)
        {
            await process.StandardInput.WriteAsync(json + "\n");
            await process.StandardInput.FlushAsync();
            return await responses[id].Task.WaitAsync(TimeSpan.FromSeconds(30));
        }

        var initialize = await Request("1", """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"briosa-cli-tests","version":"1.0.0"}}}""");
        await process.StandardInput.WriteAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""" + "\n");
        var tools = await Request("2", """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        var query = await Request("3", """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"briosa_query","arguments":""" +
            McpQueryOutcomeTests.Arguments + "}}");
        process.StandardInput.Close();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        await reader.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(0, process.ExitCode);
        Assert.Equal("2025-11-25", initialize["result"]!["protocolVersion"]!.GetValue<string>());
        Assert.Equal(McpWire.ToolNames.Length, tools["result"]!["tools"]!.AsArray().Count);
        var result = new McpToolResult(query["result"]!.AsObject());
        Assert.Equal("not_started", result.Outcome);
        Assert.True(result.IsError);
        // The command line's cap reached the call.
        Assert.Equal(0, result.Data["inline_cap_bytes"]!.GetValue<int>());
        Assert.Equal(3, lines.Count);
        Assert.All(lines, line => Assert.Equal("2.0", JsonNode.Parse(line)!["jsonrpc"]!.GetValue<string>()));
        Assert.Equal("briosa-cli mcp: attached\nbriosa-cli mcp: briosa_query: not_started (operation-policy-denied)\n",
            (await error.WaitAsync(TimeSpan.FromSeconds(30))).Replace("\r\n", "\n", StringComparison.Ordinal));
        CallOutcomeTests.AssertOneRestrictedMpCall(server);
    }

    private sealed class ProcessStop(Process process) : IDisposable
    {
        public void Dispose()
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
                // It has already exited.
            }
        }
    }

    private static OperationError PolicyDenial()
    {
        var error = CallOutcomeTests.Error(OperationFailureKind.PolicyDenied, "operation-policy-denied",
            ExecutionDisposition.NotStarted, ReplayGuidance.DoNotReplay);
        error.PolicyDenial = new PolicyDenialDetails { Rule = PolicyDenialRule.Override };
        return error;
    }
}
