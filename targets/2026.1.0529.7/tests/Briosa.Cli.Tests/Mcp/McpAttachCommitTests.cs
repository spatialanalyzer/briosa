using Briosa.Cli.Mcp;
using Grpc.Core;

namespace Briosa.Cli.Tests.Mcp;

/// <summary>
/// The session commits to a connection, and takes a new attachment ID, only when the
/// server on it was verified in full: identity, target, compatibility, and capability
/// listing. A first attachment that fails verification leaves the session unattached; a
/// reattachment that fails leaves it invalid, with the same ID, so the same explicit
/// reattachment can be tried again.
/// </summary>
public sealed class McpAttachCommitTests
{
    public static TheoryData<string> Failures() => new() { "capabilities-target-mismatch", "capabilities-unavailable", "server-target-mismatch" };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task AReattachmentThatFailsVerificationKeepsTheSessionInvalidWithTheSameId(string failure)
    {
        var ids = new Queue<string>(Enumerable.Range(1, 8).Select(number => number.ToString("x16", System.Globalization.CultureInfo.InvariantCulture)));
        var first = await FakeBriosaServer.StartAsync();
        var port = new Uri(first.Endpoint).Port;
        await using var run = McpRun.Start(first.Endpoint, attachmentIds: ids.Dequeue);
        await run.InitializeAsync();
        var attachment = (await run.ToolAsync(120, "briosa_status", "{}")).AttachmentId!;
        Assert.Equal("0000000000000001", attachment);
        await first.DisposeAsync();

        await using var replacement = await FakeBriosaServer.StartAsync(port);
        replacement.Reply = _ => FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2));
        Break(replacement, failure);
        Assert.Equal("invalid", (await run.ToolAsync(121, "briosa_status", "{}")).SessionState);
        var reattach = """{"reattach_attachment_id":"0000000000000001"}""";

        var failed = await run.ToolAsync(122, "briosa_status", reattach);
        var again = await run.ToolAsync(123, "briosa_status", reattach);
        var query = await run.ToolAsync(124, "briosa_query", McpQueryOutcomeTests.Arguments);

        foreach (var result in new[] { failed, again })
        {
            Assert.True(result.IsError);
            Assert.NotEqual(AttachmentSession.ReattachMismatchCode, result.DiagnosticCode);
            if (failure != "capabilities-unavailable")
            {
                Assert.Equal("server_incompatible", result.Outcome);
                Assert.Equal(failure, result.DiagnosticCode);
            }

            Assert.Equal("invalid", result.SessionState);
            Assert.Equal(attachment, result.AttachmentId);
            Assert.Null(result.Session["reattached_from"]);
            McpQueryOutcomeTests.AssertShape(result);
        }

        // Nothing is sent on a connection that failed verification.
        Assert.Equal("rejected_locally", query.Outcome);
        Assert.Equal(AttachmentSession.InvalidCode, query.DiagnosticCode);
        Assert.Empty(replacement.MpCalls);

        Repair(replacement, failure);
        var reattached = await run.ToolAsync(125, "briosa_status", reattach);
        var after = await run.ToolAsync(126, "briosa_query", McpQueryOutcomeTests.Arguments);

        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal("attached", reattached.SessionState);
        Assert.Equal(attachment, reattached.Session["reattached_from"]!.GetValue<string>());
        // The failed attempts' IDs were prepared and never used.
        Assert.Equal("0000000000000004", reattached.AttachmentId);
        Assert.Equal("succeeded", after.Outcome);
        Assert.Equal("0000000000000004", after.AttachmentId);
        CallOutcomeTests.AssertOneRestrictedMpCall(replacement);
        // One connection for each attempt; only the last one was kept.
        Assert.Equal(3, replacement.Connections);
        Assert.Equal(1, run.StandardError.Split('\n').Count(line => line == "briosa-cli mcp: reattached"));
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task AFirstAttachmentThatFailsVerificationLeavesTheSessionUnattached(string failure)
    {
        var ids = new Queue<string>(Enumerable.Range(1, 8).Select(number => number.ToString("x16", System.Globalization.CultureInfo.InvariantCulture)));
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2));
        Break(server, failure);
        await using var run = McpRun.Start(server.Endpoint, attachmentIds: ids.Dequeue);
        await run.InitializeAsync();

        var failed = await run.ToolAsync(127, "briosa_query", McpQueryOutcomeTests.Arguments);
        Repair(server, failure);
        var attached = await run.ToolAsync(128, "briosa_query", McpQueryOutcomeTests.Arguments);

        Assert.Equal(0, await run.CloseAsync());
        Assert.True(failed.IsError);
        Assert.False(failed.Execution["request_sent"]!.GetValue<bool>());
        Assert.Equal("unattached", failed.SessionState);
        Assert.Null(failed.AttachmentId);
        Assert.Equal("succeeded", attached.Outcome);
        Assert.Equal("attached", attached.SessionState);
        Assert.Equal("0000000000000002", attached.AttachmentId);
        CallOutcomeTests.AssertOneRestrictedMpCall(server);
        Assert.Equal(2, server.Connections);
        Assert.DoesNotContain("briosa-cli mcp: reattached", run.StandardError, StringComparison.Ordinal);
    }

    private static void Break(FakeBriosaServer server, string failure)
    {
        switch (failure)
        {
            case "capabilities-target-mismatch":
                var capabilities = ServerProjection.AllCapabilities.Clone();
                capabilities.SpatialAnalyzerTarget = "2024.1.0508.5";
                server.AllCapabilities = capabilities;
                break;
            case "capabilities-unavailable":
                // The second discovery RPC fails after the server's identity was verified.
                server.CapabilitiesReply = () => FakeReply.Status(StatusCode.Unavailable);
                break;
            default:
                var info = FakeBriosaServer.DefaultServerInfo();
                info.Version.SpatialAnalyzerTarget = "2024.1.0508.5";
                server.ServerInfo = info;
                break;
        }
    }

    private static void Repair(FakeBriosaServer server, string failure)
    {
        server.AllCapabilities = ServerProjection.AllCapabilities;
        server.CapabilitiesReply = null;
        server.ServerInfo = FakeBriosaServer.DefaultServerInfo();
        _ = failure;
    }
}
