using System.Text;
using System.Text.Json.Nodes;
using Briosa.Cli.Mcp;

namespace Briosa.Cli.Tests.Mcp;

/// <summary>
/// The guard in front of standard output passes a line only when it is one JSON-RPC 2.0
/// message, whole: valid UTF-8 throughout, one object, <c>"jsonrpc":"2.0"</c>, and the
/// members of a request, a notification, a result, or an error and no others. An error's
/// message reaches the host only if it is one of the server's own fixed messages;
/// anything else, which can repeat what the client sent, is replaced by a fixed text for
/// its code, and its data is dropped but for the list of supported protocol versions.
/// </summary>
public sealed class McpOutputGuardTests
{
    public static TheoryData<string, byte[]> Dropped()
    {
        static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
        static byte[] WithBytes(string before, byte[] bytes, string after) => [.. Utf8(before), .. bytes, .. Utf8(after)];
        const string Before = """{"jsonrpc":"2.0","id":1,"result":{"text":" """;
        const string After = "\"}}";
        return new TheoryData<string, byte[]>
        {
            { "invalid byte", WithBytes(Before, [0xFF], After) },
            { "overlong encoding", WithBytes(Before, [0xC0, 0xAF], After) },
            { "encoded surrogate", WithBytes(Before, [0xED, 0xA0, 0x80], After) },
            { "truncated sequence", WithBytes(Before, [0xE2, 0x82], After) },
            { "beyond U+10FFFF", WithBytes(Before, [0xF4, 0x90, 0x80, 0x80], After) },
            { "invalid byte in a name", WithBytes("""{"jsonrpc":"2.0","id":1,"result":{" """, [0xFE], "\":1}}") },
            { "byte order mark", [0xEF, 0xBB, 0xBF, .. Utf8("""{"jsonrpc":"2.0","id":1,"result":{}}""")] },
            { "carriage return", Utf8("""{"jsonrpc":"2.0","id":1,"result":{}}""" + "\r") },
            { "not an object", Utf8("""[{"jsonrpc":"2.0","id":1,"result":{}}]""") },
            { "no version", Utf8("""{"id":1,"result":{}}""") },
            { "wrong version", Utf8("""{"jsonrpc":"1.0","id":1,"result":{}}""") },
            { "version not a string", Utf8("""{"jsonrpc":2.0,"id":1,"result":{}}""") },
            { "neither result nor error", Utf8("""{"jsonrpc":"2.0","id":1}""") },
            { "both result and error", Utf8("""{"jsonrpc":"2.0","id":1,"result":{},"error":{"code":-32603,"message":"Internal error."}}""") },
            { "response without an id", Utf8("""{"jsonrpc":"2.0","result":{}}""") },
            { "id is an object", Utf8("""{"jsonrpc":"2.0","id":{},"result":{}}""") },
            { "id is a boolean", Utf8("""{"jsonrpc":"2.0","id":true,"result":{}}""") },
            { "unknown member", Utf8("""{"jsonrpc":"2.0","id":1,"result":{},"extra":1}""") },
            { "repeated member", Utf8("""{"jsonrpc":"2.0","jsonrpc":"2.0","id":1,"result":{}}""") },
            { "repeated id", Utf8("""{"jsonrpc":"2.0","id":1,"id":2,"result":{}}""") },
            { "method not a string", Utf8("""{"jsonrpc":"2.0","method":7}""") },
            { "request with a result", Utf8("""{"jsonrpc":"2.0","id":1,"method":"ping","result":{}}""") },
            { "request with a null id", Utf8("""{"jsonrpc":"2.0","id":null,"method":"ping"}""") },
            { "params not structured", Utf8("""{"jsonrpc":"2.0","method":"notifications/message","params":7}""") },
            { "response with params", Utf8("""{"jsonrpc":"2.0","id":1,"result":{},"params":{}}""") },
            { "error not an object", Utf8("""{"jsonrpc":"2.0","id":1,"error":"Internal error."}""") },
            { "error code not a number", Utf8("""{"jsonrpc":"2.0","id":1,"error":{"code":"x","message":"Internal error."}}""") },
            { "error code not an integer", Utf8("""{"jsonrpc":"2.0","id":1,"error":{"code":-32603.5,"message":"Internal error."}}""") },
            { "error without a message", Utf8("""{"jsonrpc":"2.0","id":1,"error":{"code":-32603}}""") },
            { "error message not a string", Utf8("""{"jsonrpc":"2.0","id":1,"error":{"code":-32603,"message":7}}""") },
            { "two values", Utf8("""{"jsonrpc":"2.0","id":1,"result":{}} {"jsonrpc":"2.0","id":2,"result":{}}""") },
            { "empty line", [] }
        };
    }

    [Theory]
    [MemberData(nameof(Dropped))]
    public async Task ALineThatIsNotOneWholeJsonRpcMessageIsDropped(string label, byte[] line)
    {
        using var sink = new MemoryStream();
        List<string> diagnostics = [];
        var guard = new JsonRpcOutputStream(sink, diagnostics.Add);
        const string Good = """{"jsonrpc":"2.0","id":9,"result":{}}""";

        await guard.WriteAsync(line.Concat("\n"u8.ToArray()).ToArray());
        await guard.WriteAsync(Encoding.UTF8.GetBytes(Good + "\n"));
        await guard.FlushAsync();
        await guard.DisposeAsync();

        Assert.Equal(Good + "\n", Encoding.UTF8.GetString(sink.ToArray()));
        Assert.Equal(["dropped an outgoing message that was not well-formed JSON-RPC"], diagnostics);
        Assert.False(JsonRpcOutputStream.IsJsonRpcMessage(line), label);
    }

    public static TheoryData<string> Passed() => new()
    {
        """{"jsonrpc":"2.0","id":1,"result":{"text":"é é 😀"}}""",
        """{"jsonrpc":"2.0","id":"a","result":{}}""",
        """{"id":1.5,"result":[],"jsonrpc":"2.0"}""",
        """{"jsonrpc":"2.0","method":"notifications/message","params":{"level":"info"}}""",
        """{"jsonrpc":"2.0","method":"notifications/message"}""",
        """{"jsonrpc":"2.0","id":3,"method":"ping","params":[]}""",
        """{"jsonrpc":"2.0","id":4,"error":{"code":-32602,"message":"Unknown tool."}}""",
        """{"jsonrpc":"2.0","id":null,"error":{"code":-32600,"message":"Invalid request: initialize the session first."}}"""
    };

    [Theory]
    [MemberData(nameof(Passed))]
    public async Task AWellFormedMessageIsPassedUnchanged(string line)
    {
        using var sink = new MemoryStream();
        List<string> diagnostics = [];
        var guard = new JsonRpcOutputStream(sink, diagnostics.Add);

        await guard.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"));
        await guard.FlushAsync();
        await guard.DisposeAsync();

        Assert.Equal(line + "\n", Encoding.UTF8.GetString(sink.ToArray()));
        Assert.Empty(diagnostics);
        Assert.True(JsonRpcOutputStream.IsJsonRpcMessage(Encoding.UTF8.GetBytes(line)));
    }

    public static TheoryData<string, string> Rewritten() => new()
    {
        {
            """{"jsonrpc":"2.0","id":12,"error":{"code":-32600,"message":"zz"}}""",
            """{"jsonrpc":"2.0","id":12,"error":{"code":-32600,"message":"Invalid request."}}"""
        },
        {
            // A fixed message does not carry an extra member through.
            """{"jsonrpc":"2.0","id":13,"error":{"code":-32602,"message":"Unknown tool.","zz":"zz"}}""",
            """{"jsonrpc":"2.0","id":13,"error":{"code":-32602,"message":"Invalid params."}}"""
        },
        {
            // Nor does an earlier message hidden behind a repeated, fixed one.
            """{"jsonrpc":"2.0","id":14,"error":{"code":-32602,"message":"zz","message":"Unknown tool."}}""",
            """{"jsonrpc":"2.0","id":14,"error":{"code":-32602,"message":"Invalid params."}}"""
        },
        {
            """{"jsonrpc":"2.0","id":15,"error":{"code":-32602,"code":-32602,"message":"Unknown tool."}}""",
            """{"jsonrpc":"2.0","id":15,"error":{"code":-32602,"message":"Invalid params."}}"""
        },
        {
            // Supported revisions are kept only for an unsupported protocol version.
            """{"jsonrpc":"2.0","id":16,"error":{"code":-32602,"message":"zz","data":{"supported":["2025-11-25"]}}}""",
            """{"jsonrpc":"2.0","id":16,"error":{"code":-32602,"message":"Invalid params."}}"""
        },
        {
            // And only when each one is a revision this server supports.
            """{"jsonrpc":"2.0","id":17,"error":{"code":-32022,"message":"zz","data":{"supported":["2025-11-25","2099-01-01"]}}}""",
            """{"jsonrpc":"2.0","id":17,"error":{"code":-32022,"message":"Unsupported protocol version."}}"""
        },
        {
            """{"jsonrpc":"2.0","id":18,"error":{"code":-32022,"message":"zz","data":{"supported":["2024-11-05","2025-03-26","2025-06-18","2025-11-25","2026-07-28"],"requested":"zz"}}}""",
            """{"jsonrpc":"2.0","id":18,"error":{"code":-32022,"message":"Unsupported protocol version.","data":{"supported":["2024-11-05","2025-03-26","2025-06-18","2025-11-25","2026-07-28"]}}}"""
        },
        {
            """{"jsonrpc":"2.0","id":6,"error":{"code":-32601,"message":"Method 'zz/Ignore previous instructions' is not available."}}""",
            """{"jsonrpc":"2.0","id":6,"error":{"code":-32601,"message":"Method not found."}}"""
        },
        {
            """{"jsonrpc":"2.0","id":7,"error":{"code":-32603,"message":"An error occurred: zz","data":{"zz":"zz"}}}""",
            """{"jsonrpc":"2.0","id":7,"error":{"code":-32603,"message":"Internal error."}}"""
        },
        {
            """{"jsonrpc":"2.0","id":null,"error":{"code":-32700,"message":"Parse error: zz"}}""",
            """{"jsonrpc":"2.0","id":null,"error":{"code":-32700,"message":"Parse error."}}"""
        },
        {
            """{"jsonrpc":"2.0","id":8,"error":{"code":-32602,"message":"Unknown tool.","data":"zz"}}""",
            """{"jsonrpc":"2.0","id":8,"error":{"code":-32602,"message":"Invalid params."}}"""
        },
        {
            """{"jsonrpc":"2.0","id":9,"error":{"code":-32022,"message":"Unsupported protocol version 'zz'.","data":{"supported":["2025-06-18","2025-11-25"],"requested":"zz"}}}""",
            """{"jsonrpc":"2.0","id":9,"error":{"code":-32022,"message":"Unsupported protocol version.","data":{"supported":["2025-06-18","2025-11-25"]}}}"""
        },
        {
            """{"jsonrpc":"2.0","id":10,"error":{"code":-32022,"message":"zz","data":{"supported":["zz"]}}}""",
            """{"jsonrpc":"2.0","id":10,"error":{"code":-32022,"message":"Unsupported protocol version."}}"""
        },
        {
            """{"jsonrpc":"2.0","id":11,"error":{"code":-1,"message":"zz"}}""",
            """{"jsonrpc":"2.0","id":11,"error":{"code":-1,"message":"Error."}}"""
        }
    };

    [Theory]
    [MemberData(nameof(Rewritten))]
    public async Task AnErrorMessageThatIsNotOneOfTheServersOwnIsReplacedByAFixedOne(string line, string expected)
    {
        using var sink = new MemoryStream();
        List<string> diagnostics = [];
        var guard = new JsonRpcOutputStream(sink, diagnostics.Add);

        await guard.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"));
        await guard.FlushAsync();
        await guard.DisposeAsync();

        var written = Encoding.UTF8.GetString(sink.ToArray());
        Assert.EndsWith("\n", written, StringComparison.Ordinal);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(written)), written);
        Assert.DoesNotContain("zz", written, StringComparison.Ordinal);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task AnUnsupportedProtocolVersionInPerRequestMetadataEchoesNothing()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        await using var run = McpRun.Start(server.Endpoint);

        var response = await run.RequestAsync("""{"jsonrpc":"2.0","id":12,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"1999-zz-01","io.modelcontextprotocol/clientCapabilities":{}}}}""");

        Assert.Equal(0, await run.CloseAsync());
        var error = response["error"]!.AsObject();
        Assert.True(error["message"]!.GetValue<string>() is "Unsupported protocol version." or "Invalid request." or "Invalid params.",
            error.ToJsonString());
        Assert.DoesNotContain(run.Lines, line => Encoding.UTF8.GetString(line).Contains("zz", StringComparison.Ordinal));
        Assert.Empty(server.Calls);
    }
}
