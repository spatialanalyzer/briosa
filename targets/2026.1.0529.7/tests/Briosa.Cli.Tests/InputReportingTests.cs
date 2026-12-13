using System.Text;
using Briosa.Cli.Tests.Mcp;

namespace Briosa.Cli.Tests;

public sealed class InputReportingTests
{
    private const string Operation = "construction_operations.get_working_transform_of_object_fixed_xyz";

    [Theory]
    [InlineData("""{ "object_name" : { "collection_name" : "é<>", "object_name" : 5 } }""",
        "input-type-mismatch", "object_name.object_name", 64)]
    [InlineData(""" { "object_name" : { "collection_name" : "é<>&'+😀", "unknown_member" : true } }""",
        "input-unknown-field", "object_name", 56)]
    public async Task InputRejectionsLocateFileTokensAndUseSchemaPathsInMcp(string request, string code,
        string fieldPath, int byteOffset)
    {
        using var environment = TestEnvironment.Create();
        await using var server = await FakeBriosaServer.StartAsync();
        await using var mcp = McpRun.StartCommand(["mcp", "--endpoint", server.Endpoint], environment.Environment);
        await mcp.InitializeAsync();
        var file = Path.Combine(environment.Root, "request.json");
        await File.WriteAllBytesAsync(file, Encoding.UTF8.GetBytes(request));

        var cli = await CliRun.RunAsync(["call", Operation, "--input", file, "--endpoint", server.Endpoint],
            environment.Environment);
        // Embed the same object text directly in the UTF-8 JSON-RPC line.
        var tool = await mcp.ToolAsync(1, "briosa_query", $$"""{"operation_id":"{{Operation}}","request":{{request}}}""");

        Assert.Equal(0, await mcp.CloseAsync());
        Assert.Equal(3, cli.ExitCode);
        Assert.Equal("rejected_locally", cli.Outcome);
        Assert.Equal(code, cli.DiagnosticCode);
        Assert.False(cli.Execution["request_sent"]!.GetValue<bool>());
        var fileInput = cli.Envelope["failure"]!["input"]!.AsObject();
        Assert.Equal(fieldPath, fileInput["field_path"]!.GetValue<string>());
        Assert.Equal(byteOffset, fileInput["byte_offset"]!.GetValue<int>());
        Assert.Equal(1, fileInput["line"]!.GetValue<int>());
        Assert.Equal(byteOffset + 1, fileInput["column"]!.GetValue<int>());

        Assert.True(tool.IsError);
        Assert.Equal("rejected_locally", tool.Outcome);
        Assert.Equal(code, tool.DiagnosticCode);
        Assert.False(tool.Execution["request_sent"]!.GetValue<bool>());
        Assert.Empty(server.MpCalls);
        var mcpInput = tool.Structured["failure"]!["input"]!.AsObject();
        Assert.Equal(fieldPath, mcpInput["field_path"]!.GetValue<string>());
        Assert.False(mcpInput.ContainsKey("byte_offset"), mcpInput.ToJsonString());
        Assert.False(mcpInput.ContainsKey("line"), mcpInput.ToJsonString());
        Assert.False(mcpInput.ContainsKey("column"), mcpInput.ToJsonString());
    }

    [Theory]
    [InlineData("😀", 100, true)]
    [InlineData("😀", 101, true)]
    [InlineData("😀", 200, true)]
    [InlineData("😀", 201, false)]
    [InlineData("a", 200, true)]
    [InlineData("a", 201, false)]
    public async Task SearchLengthCountsUnicodeCodePointsInBothInterfaces(string character, int length, bool accepted)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        await using var mcp = McpRun.StartCommand(["mcp", "--endpoint", server.Endpoint]);
        await mcp.InitializeAsync();
        var query = string.Concat(Enumerable.Repeat(character, length));

        var cli = await CliRun.RunAsync(["ops", "search", "--query", query, "--endpoint", server.Endpoint]);
        var tool = await mcp.ToolAsync(1, "briosa_search_operations", $$"""{"query":"{{query}}"}""");

        Assert.Equal(0, await mcp.CloseAsync());
        Assert.Equal(!accepted, tool.IsError);
        if (accepted)
        {
            Assert.Equal("succeeded", tool.Outcome);
            Assert.Equal(0, tool.Data["total_matches"]!.GetValue<int>());
            Assert.Equal(0, cli.ExitCode);
            Assert.Equal("succeeded", cli.Outcome);
            Assert.Equal(0, cli.Data["total_matches"]!.GetValue<int>());
        }
        else
        {
            Assert.Equal("usage_error", tool.Outcome);
            Assert.Equal("tool-arguments-invalid", tool.DiagnosticCode);
            Assert.Equal("query", tool.Mcp["argument_error"]!["argument"]!.GetValue<string>());
            Assert.Equal("length", tool.Mcp["argument_error"]!["rule"]!.GetValue<string>());
            Assert.Equal(2, cli.ExitCode);
            Assert.Equal("usage_error", cli.Outcome);
            Assert.Equal("usage-invalid-value", cli.DiagnosticCode);
            Assert.Empty(server.Calls);
        }
    }
}
