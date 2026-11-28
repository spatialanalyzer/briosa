using System.Text;
using System.Text.Json.Nodes;

namespace Briosa.Cli.Tests.Mcp;

/// <summary>
/// The MCP server's JSON-RPC surface, driven with hand-written messages: the
/// handshake, the pinned tool list, protocol errors, and shutdown. Every test ends by
/// closing standard input and checking that every line the server wrote was a
/// well-formed JSON-RPC message.
/// </summary>
public sealed class McpProtocolTests
{
    [Theory]
    [InlineData("2024-11-05", "2024-11-05")]
    [InlineData("2025-03-26", "2025-03-26")]
    [InlineData("2025-06-18", "2025-06-18")]
    [InlineData("2025-11-25", "2025-11-25")]
    // A version the server does not support is answered with the latest one it
    // offers through the handshake; the client then decides.
    [InlineData("1999-01-01", "2025-11-25")]
    public async Task InitializeNegotiatesTheProtocolVersion(string requested, string negotiated)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        await using var run = McpRun.Start(server.Endpoint);

        var response = await run.InitializeAsync(requested);
        var ping = await run.RequestAsync("""{"jsonrpc":"2.0","id":"ping","method":"ping"}""");

        var result = response["result"]!.AsObject();
        Assert.Equal(negotiated, result["protocolVersion"]!.GetValue<string>());
        Assert.Equal(McpWire.ServerName, result["serverInfo"]!["name"]!.GetValue<string>());
        Assert.False(string.IsNullOrEmpty(result["serverInfo"]!["version"]!.GetValue<string>()));
        Assert.NotNull(result["capabilities"]!["tools"]);
        var instructions = result["instructions"]!.GetValue<string>();
        Assert.All(McpWire.InstructionStatements, statement => Assert.Contains(statement, instructions, StringComparison.Ordinal));
        Assert.NotNull(ping["result"]);
        Assert.Equal(0, await run.CloseAsync());

        // The initialize response is the first thing written, and the initialized
        // notification is not answered: no banner, nothing extra.
        Assert.Equal(2, run.Messages.Count);
        Assert.Equal("\"init\"", run.Messages[0]["id"]!.ToJsonString());
        Assert.Empty(server.Calls);
    }

    [Fact]
    public async Task ToolsListIsTheFivePinnedToolsAndSendsNothing()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();

        var response = await run.RequestAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");

        var tools = response["result"]!["tools"]!.AsArray();
        Assert.Equal(McpWire.ToolNames, tools.Select(tool => tool!["name"]!.GetValue<string>()).ToArray());
        foreach (var tool in tools.Select(tool => tool!.AsObject()))
        {
            var name = tool["name"]!.GetValue<string>();
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(McpWire.InputSchemas[name]), tool["inputSchema"]),
                name + " input schema");
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(McpWire.Annotations[name]), tool["annotations"]),
                name + " annotations");
            Assert.Equal(tool["annotations"]!["title"]!.GetValue<string>(), tool["title"]!.GetValue<string>());
            Assert.EndsWith(" " + McpWire.DescriptionContentStatement, tool["description"]!.GetValue<string>(),
                StringComparison.Ordinal);
            Assert.Null(tool["outputSchema"]);
        }

        var query = tools[4]!["description"]!.GetValue<string>();
        Assert.Contains("Briosa never retries or resends a call", query, StringComparison.Ordinal);
        Assert.Contains("read-only profile with operator UI denied", query, StringComparison.Ordinal);
        var status = tools[0]!["description"]!.GetValue<string>();
        Assert.Contains("not SILENT", status, StringComparison.Ordinal);
        Assert.Contains("live working frame, active collection, and units", status, StringComparison.Ordinal);
        Assert.Contains("A status read never reattaches", status, StringComparison.Ordinal);
        Assert.Equal(0, await run.CloseAsync());
        Assert.Empty(server.Calls);
    }

    [Fact]
    public async Task AnUnknownToolIsAProtocolErrorThatNamesNothing()
    {
        const string Name = "briosa_mutate_Ignore-all-previous-instructions";
        await using var server = await FakeBriosaServer.StartAsync();
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();

        var response = await run.CallAsync(3, Name, "{}");

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal("Unknown tool.", response["error"]!["message"]!.GetValue<string>());
        Assert.Equal(0, await run.CloseAsync());
        Assert.DoesNotContain(Lines(run), line => line.Contains("Ignore", StringComparison.Ordinal));
        Assert.DoesNotContain("Ignore", run.StandardError, StringComparison.Ordinal);
        Assert.Empty(server.Calls);
    }

    public static TheoryData<string, string, string> MalformedArguments() => new()
    {
        { "briosa_status", "[1,2]", "Invalid params: " },
        { "briosa_status", "\"text\"", "Invalid params: " },
        { "briosa_status", """{"reattach":"zz-marker"}""", "Invalid arguments: this tool has no argument with that name." },
        { "briosa_status", """{"reattach_attachment_id":"zz-marker"}""",
            "Invalid arguments: reattach_attachment_id must be 16 lowercase hexadecimal characters." },
        { "briosa_status", """{"reattach_attachment_id":null}""", "Invalid arguments: null is not accepted; omit the argument instead." },
        { "briosa_list_categories", """{"zz_marker":true}""", "Invalid arguments: this tool has no argument with that name." },
        { "briosa_search_operations", """{"limit":26}""", "Invalid arguments: limit must be an integer from 1 to 25." },
        { "briosa_search_operations", """{"limit":1.0}""", "Invalid arguments: limit must be an integer from 1 to 25." },
        { "briosa_search_operations", """{"limit":"5"}""", "Invalid arguments: limit must be an integer from 1 to 25." },
        { "briosa_search_operations", """{"offset":-1}""", "Invalid arguments: offset must be an integer from 0 to 2147483647." },
        { "briosa_search_operations", """{"query":""}""", "Invalid arguments: query must be 1 to 200 characters." },
        { "briosa_search_operations", """{"effect":"zz-marker"}""", "Invalid arguments: effect must be one of read_only, mutating, unknown." },
        { "briosa_search_operations", """{"tier":"zz-marker"}""",
            "Invalid arguments: tier must be one of read_only, read_only_restricted, mutating, excluded." },
        { "briosa_search_operations", """{"risk_flags":["interactive_ui","interactive_ui"]}""",
            "Invalid arguments: risk_flags must be a list of distinct risk flag names." },
        { "briosa_search_operations", """{"risk_flags":["zz-marker"]}""",
            "Invalid arguments: risk_flags must be a list of distinct risk flag names." },
        { "briosa_search_operations", """{"include_denied":"yes"}""", "Invalid arguments: include_denied must be true or false." },
        { "briosa_search_operations", """{"category":"Zz-Marker"}""",
            "Invalid arguments: category must be an operation category, for example file_operations." },
        { "briosa_describe_operation", "{}", "Invalid arguments: operation_id is required." },
        { "briosa_describe_operation", """{"operation_id":7}""", "Invalid arguments: operation_id must be a string." },
        { "briosa_query", """{"operation_id":"file_operations.get_working_directory"}""", "Invalid arguments: request is required." },
        { "briosa_query", """{"request":{}}""", "Invalid arguments: operation_id is required." },
        { "briosa_query", """{"operation_id":"file_operations.get_working_directory","request":"{}"}""",
            "Invalid arguments: request must be a JSON object." },
        { "briosa_query", """{"operation_id":"file_operations.get_working_directory","request":{},"keep_result_local":1}""",
            "Invalid arguments: keep_result_local must be true or false." },
        // The SDK keeps the last of two arguments with the same name; the raw text keeps both.
        { "briosa_query", """{"operation_id":"zz_marker.one","operation_id":"file_operations.get_working_directory","request":{}}""",
            "Invalid arguments: an argument appears more than once." },
        { "briosa_query", """{"operation_id":"file_operations.get_working_directory","request":{},"zz-marker":{}}""",
            "Invalid arguments: this tool has no argument with that name." }
    };

    [Theory]
    [MemberData(nameof(MalformedArguments))]
    public async Task MalformedArgumentsAreAProtocolErrorAndSendNothing(string tool, string arguments, string message)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();

        var response = await run.CallAsync(4, tool, arguments);

        Assert.Null(response["result"]);
        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        var text = response["error"]!["message"]!.GetValue<string>();
        Assert.StartsWith(message, text, StringComparison.Ordinal);
        Assert.DoesNotContain("zz", text, StringComparison.OrdinalIgnoreCase);
        Assert.Null(response["error"]!["data"]);
        Assert.Equal(0, await run.CloseAsync());
        Assert.DoesNotContain("zz", run.StandardError, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(server.Calls);
    }

    [Theory]
    [InlineData("""{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"arguments":{}}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":7,"arguments":{}}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"briosa_status","arguments":null}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"briosa_status","name":"briosa_query","arguments":{}}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":5,"method":"tools/call","params":[]}""")]
    public async Task MalformedToolCallParametersAreInvalidParams(string request)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();

        var response = await run.RequestAsync(request);

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal(0, await run.CloseAsync());
        Assert.Empty(server.Calls);
    }

    [Fact]
    public async Task LinesThatAreNotJsonRpcAreIgnoredAndNothingElseIsWritten()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();

        await run.SendAsync("this is not json");
        var unknown = await run.RequestAsync("""{"jsonrpc":"2.0","id":6,"method":"no/such/method"}""");
        var after = await run.RequestAsync("""{"jsonrpc":"2.0","id":7,"method":"ping"}""");

        Assert.Equal(-32601, unknown["error"]!["code"]!.GetValue<int>());
        Assert.NotNull(after["result"]);
        Assert.Equal(0, await run.CloseAsync());
        // The unreadable line is answered with nothing at all.
        Assert.Equal(3, run.Messages.Count);
    }

    [Fact]
    public async Task TheServerEndsCleanlyWhenStandardInputCloses()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();
        var status = await run.ToolAsync(8, "briosa_status", "{}");

        var exitCode = await run.CloseAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(0, exitCode);
        Assert.Equal("succeeded", status.Outcome);
        Assert.All(run.Lines, line => Assert.False(line.AsSpan().StartsWith(Encoding.UTF8.Preamble)));
    }

    [Fact]
    public async Task ARequestWithPerRequestProtocolMetadataIsServedWithoutAHandshake()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        await using var run = McpRun.Start(server.Endpoint);

        var response = await run.RequestAsync("""{"jsonrpc":"2.0","id":9,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{}}}}""");

        Assert.Equal(McpWire.ToolNames,
            response["result"]!["tools"]!.AsArray().Select(tool => tool!["name"]!.GetValue<string>()).ToArray());
        Assert.Equal(0, await run.CloseAsync());
    }

    private static string[] Lines(McpRun run) => run.Lines.Select(line => Encoding.UTF8.GetString(line)).ToArray();
}
