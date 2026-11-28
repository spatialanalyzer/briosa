using Briosa.Cli.Engine;

namespace Briosa.Cli.Tests.Mcp;

/// <summary>
/// One attachment per session: lazy attachment, invalidation when the verified
/// connection ends, refusal of every call until an explicit reattachment, and
/// reattachment that verifies whatever server now answers.
/// </summary>
public sealed class McpSessionTests
{
    // The first call after the loss sees it before, or while, it uses the connection.
    private static readonly string[] LossCodes = ["session-invalid", "server-connection-replaced"];

    private const string InvalidNoticeStart =
        "Nothing was sent: this session is invalid because its verified connection to the Briosa server ended. " +
        "Briosa sends nothing more until you reattach: call briosa_status with reattach_attachment_id \"";

    [Fact]
    public async Task NothingIsSentUntilTheFirstToolCallAttaches()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();
        await run.RequestAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        Assert.Empty(server.Calls);

        var status = await run.ToolAsync(3, "briosa_status", "{}");

        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal("attached", status.SessionState);
        Assert.Matches(McpWire.AttachmentIdPattern, status.AttachmentId!);
        Assert.Equal(server.Endpoint, status.Session["endpoint"]!.GetValue<string>());
        Assert.Null(status.Session["reattached_from"]);
        Assert.Contains("briosa-cli mcp: attached", run.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailedFirstAttachmentLeavesTheSessionUnattachedAndTheNextCallTriesAgain()
    {
        int port;
        await using (var gone = await FakeBriosaServer.StartAsync())
        {
            port = new Uri(gone.Endpoint).Port;
        }

        await using var run = McpRun.Start("http://127.0.0.1:" + port);
        await run.InitializeAsync();
        var unreachable = await run.ToolAsync(4, "briosa_status", "{}");
        await using var server = await FakeBriosaServer.StartAsync(port);

        var status = await run.ToolAsync(5, "briosa_status", "{}");

        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal("server_unreachable", unreachable.Outcome);
        Assert.True(unreachable.IsError);
        Assert.Equal("unattached", unreachable.SessionState);
        Assert.Null(unreachable.AttachmentId);
        Assert.Equal("succeeded", status.Outcome);
        Assert.Equal("attached", status.SessionState);
    }

    [Fact]
    public async Task AServerThatReplacesTheVerifiedOneReceivesNothingUntilAnExplicitReattachment()
    {
        var first = await FakeBriosaServer.StartAsync();
        var port = new Uri(first.Endpoint).Port;
        first.Reply = _ => FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2));
        await using var run = McpRun.Start(first.Endpoint);
        await run.InitializeAsync();
        var attached = await run.ToolAsync(6, "briosa_query", McpQueryOutcomeTests.Arguments);
        var attachment = attached.AttachmentId!;
        Assert.Equal("succeeded", attached.Outcome);
        await first.DisposeAsync();

        await using var replacement = await FakeBriosaServer.StartAsync(port);
        replacement.Reply = _ => FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2));

        // The first call after the loss either finds the connection already gone or
        // finds it gone when it tries to use it. Either way nothing reaches the
        // replacement, and the session is invalid from then on.
        var lost = await run.ToolAsync(7, "briosa_query", McpQueryOutcomeTests.Arguments);
        Assert.True(lost.IsError);
        Assert.False(lost.Execution["request_sent"]!.GetValue<bool>());
        Assert.Contains(lost.DiagnosticCode, LossCodes);
        Assert.Equal("invalid", lost.SessionState);
        Assert.Equal(attachment, lost.AttachmentId);

        var refused = await run.ToolAsync(8, "briosa_query", McpQueryOutcomeTests.Arguments);
        var status = await run.ToolAsync(9, "briosa_status", "{}");
        var search = await run.ToolAsync(10, "briosa_search_operations", "{}");
        var mismatch = await run.ToolAsync(11, "briosa_status", """{"reattach_attachment_id":"0000000000000000"}""");
        Assert.Empty(replacement.Calls);
        foreach (var result in new[] { refused, status, search })
        {
            Assert.Equal("rejected_locally", result.Outcome);
            Assert.Equal("session-invalid", result.DiagnosticCode);
            Assert.True(result.IsError);
            Assert.False(result.DoNotRetry);
            Assert.Equal(InvalidNoticeStart + attachment + "\". " + McpWire.DataStatement, result.Notice);
            Assert.Equal("invalid", result.SessionState);
            Assert.Equal(attachment, result.AttachmentId);
            McpQueryOutcomeTests.AssertShape(result);
        }

        Assert.Equal("EXECUTION_DISPOSITION_NOT_STARTED", refused.Execution["disposition"]!.GetValue<string>());
        Assert.Equal("reattach-attachment-id-mismatch", mismatch.DiagnosticCode);
        Assert.Equal("invalid", mismatch.SessionState);

        var reattached = await run.ToolAsync(12, "briosa_status", """{"reattach_attachment_id":""" + "\"" + attachment + "\"}");
        Assert.Equal("succeeded", reattached.Outcome);
        Assert.Equal("attached", reattached.SessionState);
        Assert.Equal(attachment, reattached.Session["reattached_from"]!.GetValue<string>());
        Assert.NotEqual(attachment, reattached.AttachmentId);
        Assert.Equal(["/briosa.DiscoveryService/GetServerInfo", "/briosa.DiscoveryService/ListCapabilities"],
            replacement.Calls.Select(call => call.Path).ToArray());

        var query = await run.ToolAsync(13, "briosa_query", McpQueryOutcomeTests.Arguments);
        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal("succeeded", query.Outcome);
        Assert.Null(query.Session["reattached_from"]);
        CallOutcomeTests.AssertOneRestrictedMpCall(replacement);
        Assert.Equal(1, replacement.Connections);
        Assert.Contains("briosa-cli mcp: session invalid: the verified connection ended", run.StandardError,
            StringComparison.Ordinal);
        Assert.Contains("briosa-cli mcp: reattached", run.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReattachingAnAttachedSessionIsRefusedAndChangesNothing()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();
        var status = await run.ToolAsync(14, "briosa_status", "{}");
        var calls = server.Calls.Count;

        var reattach = await run.ToolAsync(15, "briosa_status",
            """{"reattach_attachment_id":""" + "\"" + status.AttachmentId + "\"}");

        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal("rejected_locally", reattach.Outcome);
        Assert.Equal("reattach-not-applicable", reattach.DiagnosticCode);
        Assert.Equal("attached", reattach.SessionState);
        Assert.Equal(status.AttachmentId, reattach.AttachmentId);
        Assert.Equal(calls, server.Calls.Count);
    }

    [Fact]
    public async Task AFailedReattachmentKeepsTheSessionInvalidAndNoOrdinaryCallAttaches()
    {
        var first = await FakeBriosaServer.StartAsync();
        var port = new Uri(first.Endpoint).Port;
        await using var run = McpRun.Start(first.Endpoint);
        await run.InitializeAsync();
        var attachment = (await run.ToolAsync(16, "briosa_status", "{}")).AttachmentId!;
        await first.DisposeAsync();
        _ = await run.ToolAsync(17, "briosa_status", "{}");
        var reattach = """{"reattach_attachment_id":""" + "\"" + attachment + "\"}";

        var failed = await run.ToolAsync(18, "briosa_status", reattach);
        await using var replacement = await FakeBriosaServer.StartAsync(port);
        var ordinary = await run.ToolAsync(19, "briosa_query", McpQueryOutcomeTests.Arguments);
        Assert.Empty(replacement.Calls);
        var succeeded = await run.ToolAsync(20, "briosa_status", reattach);

        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal("server_unreachable", failed.Outcome);
        Assert.Equal("invalid", failed.SessionState);
        Assert.Equal(attachment, failed.AttachmentId);
        Assert.Equal("session-invalid", ordinary.DiagnosticCode);
        Assert.Equal("attached", succeeded.SessionState);
        Assert.Equal(attachment, succeeded.Session["reattached_from"]!.GetValue<string>());
        Assert.Empty(replacement.MpCalls);
    }

    [Fact]
    public async Task KeepAlivePingsHoldTheAttachmentOpenAcrossAnIdlePause()
    {
        // The fake closes an HTTP/2 connection that carried no frame for three seconds, as
        // the real server does after 130 seconds.
        await using var server = await FakeBriosaServer.StartAsync(keepAliveTimeout: TimeSpan.FromSeconds(3));
        await using var run = McpRun.Start(server.Endpoint,
            connection: new ConnectionOptions(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)));
        await run.InitializeAsync();
        var before = await run.ToolAsync(21, "briosa_status", "{}");

        await Task.Delay(TimeSpan.FromSeconds(7));
        var after = await run.ToolAsync(22, "briosa_status", "{}");

        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal("succeeded", after.Outcome);
        Assert.Equal("attached", after.SessionState);
        Assert.Equal(before.AttachmentId, after.AttachmentId);
        Assert.Equal(1, server.Connections);
    }

    [Fact]
    public async Task WithoutKeepAlivePingsAnIdleCloseInvalidatesTheSession()
    {
        // Shows why the pings are there: the same pause without them loses the
        // attachment, and the session then refuses to reconnect on its own.
        await using var server = await FakeBriosaServer.StartAsync(keepAliveTimeout: TimeSpan.FromSeconds(3));
        await using var run = McpRun.Start(server.Endpoint, connection: ConnectionOptions.Command);
        await run.InitializeAsync();
        _ = await run.ToolAsync(23, "briosa_status", "{}");

        await Task.Delay(TimeSpan.FromSeconds(7));
        var after = await run.ToolAsync(24, "briosa_status", "{}");

        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal("session-invalid", after.DiagnosticCode);
        Assert.Equal(1, server.Connections);
    }
}
