using System.Text.Json.Nodes;
using Briosa.Cli.Tests.Mcp;

namespace Briosa.Cli.Tests;

public sealed class LifecycleStatusTests
{
    private const string SdkRead = "/briosa.SpatialAnalyzerSdkLifecycle/GetSpatialAnalyzerSdkState";
    private const string ApplicationRead = "/briosa.SpatialAnalyzerLifecycle/GetSpatialAnalyzerState";
    private const string ReadInstruction = "Use briosa_lifecycle_status to read the SDK and SpatialAnalyzer lifecycle states. ";

    [Fact]
    public async Task DefaultSurfaceRetainsTheServer0110Fixture()
    {
        var fixture = JsonNode.Parse(await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "default-surface-0.11.0.json")))!;
        var help = await CliRun.RunAsync(["help"]);
        var existingHelp = help.Data["usage"]!.AsArray().Select(line => line!.GetValue<string>())
            .Where(line => !line.StartsWith("  lifecycle ", StringComparison.Ordinal) &&
                !line.StartsWith("Lifecycle ", StringComparison.Ordinal))
            .Select(line => line.Replace(" [--allow sdk-lifecycle]", "", StringComparison.Ordinal));
        Assert.Equal(fixture["usage"]!.AsArray().Select(line => line!.GetValue<string>()), existingHelp);

        await using var server = await FakeBriosaServer.StartAsync();
        server.ServerInfo.ReadyForMp = false;
        var status = await CliRun.RunAsync(["status", "--endpoint", server.Endpoint]);
        var warning = Assert.Single(status.Envelope["warnings"]!.AsArray(),
            item => item!["code"]!.GetValue<string>() == "not-ready-for-mp");
        Assert.Equal("The server reports that it is not ready for MP requests. Read lifecycle status for the SDK and " +
            "SpatialAnalyzer states.", warning!["message"]!.GetValue<string>());

        await using var mcp = McpRun.Start(server.Endpoint);
        var init = await mcp.InitializeAsync();
        Assert.Equal(fixture["instructions"]!.GetValue<string>(),
            init["result"]!["instructions"]!.GetValue<string>().Replace(ReadInstruction, "", StringComparison.Ordinal));
        var listed = await mcp.RequestAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        var definitions = listed["result"]!["tools"]!.AsArray();
        Assert.Equal(fixture["tools"]!.AsArray().Count + 1, definitions.Count);
        Assert.Equal("briosa_lifecycle_status", definitions[^1]!["name"]!.GetValue<string>());
        for (var i = 0; i < definitions.Count - 1; i++)
        {
            Assert.True(JsonNode.DeepEquals(fixture["tools"]![i], definitions[i]));
        }
    }

    [Fact]
    public async Task LifecycleReadVerifiesThenReturnsBothStatesAndAttachesMcp()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = call => call.Path switch
        {
            SdkRead => FakeReply.Ok(new GetSpatialAnalyzerSdkStateResponse
            {
                State = new SpatialAnalyzerSdkLifecycleState
                {
                    StateRevision = 12,
                    SdkState = SpatialAnalyzerSdkState.Ready,
                    SdkGeneration = 3,
                    ConnectionState = SpatialAnalyzerConnectionState.Connected,
                    ExecutionReadinessState = SpatialAnalyzerExecutionReadinessState.ExecutionReady,
                    RecoveryState = SpatialAnalyzerSdkRecoveryState.NotRequired,
                    ReadyForMp = true
                }
            }),
            ApplicationRead => FakeReply.Ok(new GetSpatialAnalyzerStateResponse
            {
                State = new SpatialAnalyzerLifecycleState
                {
                    StateRevision = 4,
                    ApplicationState = SpatialAnalyzerApplicationState.NotRunning,
                    Ownership = SpatialAnalyzerOwnership.None
                }
            }),
            _ => throw new InvalidOperationException("Unexpected RPC.")
        };

        var cli = await CliRun.RunAsync(["lifecycle", "status", "--endpoint", server.Endpoint]);
        Assert.Equal(0, cli.ExitCode);
        Assert.Null(cli.Envelope["execution"]);
        Assert.Null(cli.Data["request"]);
        Assert.Equal("12", cli.Data["sdk_state"]!["state_revision"]!.GetValue<string>());
        Assert.Equal(3, cli.Data["sdk_state"]!["sdk_generation"]!.GetValue<int>());
        Assert.Equal("4", cli.Data["spatial_analyzer_state"]!["state_revision"]!.GetValue<string>());
        Assert.Equal("read", cli.Data["state_source"]!.GetValue<string>());
        Assert.Contains("sdk-connected-application-not-running", CallOutcomeTests.Warnings(cli));

        await using var mcp = McpRun.Start(server.Endpoint);
        await mcp.InitializeAsync();
        var result = await mcp.ToolAsync(2, "briosa_lifecycle_status", "{}");
        Assert.Equal("succeeded", result.Outcome);
        Assert.False(result.IsError);
        Assert.Equal("attached", result.Mcp["session"]!["state"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(cli.Data, result.Data));
        string[] paths =
        [
            "/briosa.DiscoveryService/GetServerInfo", "/briosa.DiscoveryService/ListCapabilities", SdkRead, ApplicationRead
        ];
        Assert.Equal(paths.Concat(paths), server.Calls.Select(call => call.Path));
    }
}
