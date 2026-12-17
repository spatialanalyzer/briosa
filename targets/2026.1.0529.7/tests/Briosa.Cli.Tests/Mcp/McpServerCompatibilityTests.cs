using static Briosa.Cli.Tests.SdkLifecycleCommandTests;

namespace Briosa.Cli.Tests.Mcp;

/// <summary>
/// The MCP server works with the same servers as the CLI. A session never attaches to an
/// earlier release: every tool, the granted lifecycle changes included, ends after the
/// first discovery read. A server from the first supported release on is attached and
/// served in full.
/// </summary>
public sealed class McpServerCompatibilityTests
{
    private const string LifecycleReadRefused =
        "Briosa could not read lifecycle state. See failure.diagnostic_code and mcp.session.";

    private const string LifecycleChangeRefused =
        "No lifecycle change was sent. See failure.diagnostic_code and mcp.session.";

    private static readonly string[] BothGrants = ["sdk-lifecycle", "application-lifecycle"];

    // Every tool of a session with both grants, with arguments that fit its schema.
    private static readonly (string Tool, string Arguments)[] EveryTool =
    [
        ("briosa_status", "{}"),
        ("briosa_list_categories", "{}"),
        ("briosa_search_operations", """{"query":"working","include_denied":true}"""),
        ("briosa_describe_operation", """{"operation_id":"file_operations.get_working_directory"}"""),
        ("briosa_query", McpQueryOutcomeTests.Arguments),
        ("briosa_lifecycle_status", "{}"),
        ("briosa_start_spatial_analyzer_sdk", "{}"),
        ("briosa_connect_to_spatial_analyzer", """{"expected_sdk_generation":7}"""),
        ("briosa_reconnect_to_spatial_analyzer", """{"expected_sdk_generation":7}"""),
        ("briosa_recover_spatial_analyzer_sdk", """{"expected_sdk_generation":7}"""),
        ("briosa_stop_spatial_analyzer_sdk", """{"expected_sdk_generation":7}"""),
        ("briosa_launch_spatial_analyzer", "{}"),
        ("briosa_close_owned_spatial_analyzer", """{"expected_application_generation":1}""")
    ];

    [Theory]
    [MemberData(nameof(ServerCompatibilityTests.EarlierReleases), MemberType = typeof(ServerCompatibilityTests))]
    public async Task EveryToolEndsAfterOneDiscoveryReadOnAnEarlierReleaseAndNothingAttaches(string version, uint major,
        uint revision)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.ServerInfo = ServerCompatibilityTests.Release(version, major, revision);
        var expectedProblem = major == 4 ? "server-compatibility-revision-unsupported" : Wire.UnsupportedMajorCode;
        await using var run = McpRun.Start(server.Endpoint, allowed: BothGrants);
        await run.InitializeAsync();
        var listed = await run.RequestAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        Assert.Equal(EveryTool.Select(entry => entry.Tool),
            listed["result"]!["tools"]!.AsArray().Select(tool => tool!["name"]!.GetValue<string>()));

        var id = 10;
        foreach (var (tool, arguments) in EveryTool)
        {
            var result = await run.ToolAsync(id++, tool, arguments);

            Assert.Equal("server_incompatible", result.Outcome);
            Assert.True(result.IsError);
            Assert.False(result.DoNotRetry);
            Assert.Equal(expectedProblem, result.DiagnosticCode);
            Assert.Equal("unattached", result.SessionState);
            Assert.Null(result.AttachmentId);
            var reported = result.Structured["server"]!;
            Assert.Equal(version, reported["briosa_version"]!.GetValue<string>());
            Assert.Equal(major, reported["compatibility"]!["major"]!.GetValue<uint>());
            Assert.Equal(revision, reported["compatibility"]!["revision"]!.GetValue<uint>());
            Assert.Equal(Wire.CompatibilityMajor, reported["expected_compatibility_major"]!.GetValue<uint>());
            Assert.False(reported["verified"]!.GetValue<bool>());
            Assert.False(reported["execution_supported"]!.GetValue<bool>());
            Assert.Equal([expectedProblem],
                reported["verification_problems"]!.AsArray().Select(problem => problem!.GetValue<string>()));
            Assert.Empty(result.Warnings);
            Assert.Equal([Wire.IncompatibleServerGuidance],
                result.Structured["guidance"]!.AsArray().Select(text => text!.GetValue<string>()));
            var first = tool switch
            {
                "briosa_lifecycle_status" => LifecycleReadRefused,
                _ when result.Structured["command"]!.GetValue<string>().StartsWith("lifecycle ", StringComparison.Ordinal) =>
                    LifecycleChangeRefused,
                _ => McpQueryOutcomeTests.QueryNotices["server_incompatible"]
            };
            Assert.Equal(first + " " + McpWire.DataStatement, result.Notice);
            if (tool == "briosa_query")
            {
                Assert.False(result.Execution["request_sent"]!.GetValue<bool>());
            }
            else if (first == LifecycleChangeRefused)
            {
                Assert.False(result.Data["request"]!["request_sent"]!.GetValue<bool>());
            }
        }

        Assert.Equal(0, await run.CloseAsync());
        // Each call opened its own connection, read the server's identity, and stopped.
        Assert.Equal(Enumerable.Repeat(ServerCompatibilityTests.GetServerInfo, EveryTool.Length),
            server.Calls.Select(call => call.Path));
        Assert.Equal(EveryTool.Select(entry => entry.Tool + ": server_incompatible (" + expectedProblem + ")"),
            McpWire.ErrorLines(run.StandardError));
    }

    [Theory]
    [MemberData(nameof(ServerCompatibilityTests.SupportedRevisions), MemberType = typeof(ServerCompatibilityTests))]
    public async Task AServerFromTheFirstSupportedReleaseOnIsAttachedAndServedInFull(string version, uint revision)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.ServerInfo = ServerCompatibilityTests.Release(version, Wire.CompatibilityMajor, revision);
        var sdk = State();
        server.Reply = call => call.Path switch
        {
            CallOutcomeTests.Method => FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2)),
            Read => SdkRead(sdk),
            App => ApplicationRead(),
            Stop => FakeReply.Ok(new StopSpatialAnalyzerSdkResponse { State = sdk = State(SpatialAnalyzerSdkState.Stopped) }),
            _ => throw new InvalidOperationException("Unexpected method.")
        };
        await using var run = McpRun.Start(server.Endpoint, allowed: BothGrants);
        await run.InitializeAsync();

        var status = await run.ToolAsync(10, "briosa_status", "{}");
        var search = await run.ToolAsync(11, "briosa_search_operations", """{"query":"get working directory"}""");
        var describe = await run.ToolAsync(12, "briosa_describe_operation",
            """{"operation_id":"file_operations.get_working_directory"}""");
        var query = await run.ToolAsync(13, "briosa_query", McpQueryOutcomeTests.Arguments);
        var lifecycle = await run.ToolAsync(14, "briosa_lifecycle_status", "{}");
        var stop = await run.ToolAsync(15, "briosa_stop_spatial_analyzer_sdk", """{"expected_sdk_generation":7}""");

        Assert.Equal(0, await run.CloseAsync());
        foreach (var result in new[] { status, search, describe, query, lifecycle, stop })
        {
            Assert.Equal("succeeded", result.Outcome);
            Assert.False(result.IsError);
            Assert.False(result.DoNotRetry);
            Assert.Equal("attached", result.SessionState);
            Assert.Equal(status.AttachmentId, result.AttachmentId);
            var reported = result.Structured["server"]!;
            Assert.True(reported["verified"]!.GetValue<bool>());
            Assert.True(reported["execution_supported"]!.GetValue<bool>());
            Assert.Equal(Wire.CompatibilityMajor, reported["expected_compatibility_major"]!.GetValue<uint>());
            Assert.Equal(revision, reported["compatibility"]!["revision"]!.GetValue<uint>());
            Assert.DoesNotContain(result.Warnings, warning => ServerCompatibilityTests.EarlierServerWarnings.Contains(warning));
            Assert.DoesNotContain("Server 0.1", result.Text, StringComparison.Ordinal);
        }

        Assert.True(status.Data["call_available"]!.GetValue<bool>());
        Assert.Equal("Get Working Directory",
            Assert.Single(search.Data["operations"]!.AsArray())!["mp_step"]!.GetValue<string>());
        Assert.True(describe.Data["operation"]!["served_by_call"]!.GetValue<bool>());
        Assert.True(describe.Data["request_options"]!["described"]!.GetValue<bool>());
        Assert.True(query.Execution["request_sent"]!.GetValue<bool>());
        var operation = Assert.Single(server.Calls, received => received.Path == CallOutcomeTests.Method);
        Assert.Equal([Wire.ReadOnlyRestriction], operation.RestrictionValues);
        Assert.True(stop.Data["request"]!["request_sent"]!.GetValue<bool>());
        Assert.Single(server.Calls, received => received.Path == Stop);
        Assert.Equal(1, server.Connections);
        Assert.Equal([McpWire.AttachedLine], McpWire.ErrorLines(run.StandardError));
    }

    [Fact]
    public async Task TheGrantedSurfaceNamesTheServersItWorksWithAndNoEarlierRelease()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        await using var run = McpRun.Start(server.Endpoint, allowed: BothGrants);
        var initialized = await run.InitializeAsync();
        var listed = await run.RequestAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        Assert.Equal(0, await run.CloseAsync());

        var instructions = initialized["result"]!["instructions"]!.GetValue<string>();
        Assert.Contains("enables launch and close on " + Wire.ServerVersions + ".", instructions, StringComparison.Ordinal);
        var tools = listed["result"]!["tools"]!.AsArray();
        foreach (var tool in tools.Skip(5))
        {
            // The lifecycle read and each lifecycle change say which servers they work with.
            Assert.Contains(" Works with " + Wire.ServerVersions + ". ", tool!["description"]!.GetValue<string>(),
                StringComparison.Ordinal);
        }

        Assert.Equal(1, Occurrences(instructions, "Server 0."));
        Assert.Equal(EveryTool.Length - 5, Occurrences(tools.ToJsonString(), "Server 0."));
        // Nothing was sent to list the tools or to read the instructions.
        Assert.Empty(server.Calls);
    }

    [Fact]
    public async Task TheSdkGrantAloneNamesTheServersItWorksWith()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        await using var run = McpRun.Start(server.Endpoint, allowed: ["sdk-lifecycle"]);
        var initialized = await run.InitializeAsync();
        Assert.Equal(0, await run.CloseAsync());

        var instructions = initialized["result"]!["instructions"]!.GetValue<string>();
        Assert.Contains("The sdk-lifecycle grant enables SDK lifecycle changes on " + Wire.ServerVersions + ".",
            instructions, StringComparison.Ordinal);
        Assert.Equal(1, Occurrences(instructions, "Server 0."));
    }

    private static int Occurrences(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal); index >= 0;
             index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
