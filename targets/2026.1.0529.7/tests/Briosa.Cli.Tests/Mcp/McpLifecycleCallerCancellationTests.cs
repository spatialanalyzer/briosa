using Briosa.Cli.Engine;
using Grpc.Core;
using static Briosa.Cli.Tests.SdkLifecycleCommandTests;
using Application = Briosa.Cli.Tests.ApplicationLifecycleCommandTests;

namespace Briosa.Cli.Tests.Mcp;

/// <summary>
/// A host's <c>notifications/cancelled</c> for a lifecycle tool is reported from the
/// call's cancellation token, not from whichever status the gRPC client reported. A
/// cancelled tool call gets no response, so its outcome and diagnostic code are read from
/// the value-free line on standard error. Every cancellation happens at a fixed point:
/// after the changing request returned and before its outcome is read, or while the
/// server holds a state read, which it never answers.
/// </summary>
public sealed class McpLifecycleCallerCancellationTests
{
    private const string StatusTool = "briosa_lifecycle_status";
    private const string StartTool = "briosa_start_spatial_analyzer_sdk";
    private const string SdkGeneration = """{"expected_sdk_generation":7}""";

    // Each changing tool, its method, and arguments that reach it after a lifecycle status
    // read in the same attachment showed SDK generation 7 and application generation 1.
    private static readonly Dictionary<string, (string Method, string Arguments)> Changes = new()
    {
        [StartTool] = (Start, "{}"),
        ["briosa_connect_to_spatial_analyzer"] = (Connect, SdkGeneration),
        ["briosa_reconnect_to_spatial_analyzer"] = (Reconnect, SdkGeneration),
        ["briosa_recover_spatial_analyzer_sdk"] = (Sdk + "RecoverSpatialAnalyzerSdk", SdkGeneration),
        ["briosa_stop_spatial_analyzer_sdk"] = (Stop, SdkGeneration),
        ["briosa_launch_spatial_analyzer"] = (Application.Launch, "{}"),
        ["briosa_close_owned_spatial_analyzer"] = (Application.Close, """{"expected_application_generation":1}""")
    };

    public static TheoryData<string, StatusCode, bool> BareStatuses()
    {
        var data = new TheoryData<string, StatusCode, bool>();
        foreach (var tool in Changes.Keys)
        {
            foreach (var status in new[] { StatusCode.Cancelled, StatusCode.Internal, StatusCode.Unavailable })
            {
                data.Add(tool, status, true);
                data.Add(tool, status, false);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(BareStatuses))]
    public async Task ABareStatusAfterHandOffIsReportedAsTheHostsCancellation(string tool, StatusCode status, bool cancelled)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var (method, arguments) = Changes[tool];
        server.Reply = call => call.Path == method ? FakeReply.Status(status)
            : call.Path == App ? ApplicationRead() : SdkRead(State());
        McpRun? host = null;
        var environment = TestEnvironment.Shared.Environment with
        {
            AfterSend = token =>
            {
                if (cancelled)
                {
                    // The host cancels the call once its response has been read in full, and the
                    // engine waits until that cancellation reaches the call's token.
                    host!.SendAsync(Cancel(3)).GetAwaiter().GetResult();
                    if (!token.WaitHandle.WaitOne(TimeSpan.FromSeconds(30)))
                    {
                        throw new TimeoutException("The host's cancellation never reached the call.");
                    }
                }
            }
        };
        await using var run = McpRun.Start(server.Endpoint, environment, allowed: ["sdk-lifecycle", Application.Grant]);
        host = run;
        await run.InitializeAsync();
        Assert.Equal("succeeded", (await run.ToolAsync(2, StatusTool, "{}")).Outcome);

        var code = cancelled ? "transport-cancelled" : ProtocolJson.TransportCode(status);
        var line = "briosa-cli mcp: " + tool + ": lifecycle_outcome_unknown (" + code + ")";
        if (cancelled)
        {
            await run.SendAsync(ToolCall(3, tool, arguments));
            await run.UntilStandardErrorContainsAsync(line);
            // The changing response was read in full before the cancellation, so nothing
            // was abandoned and the session stays attached.
            Assert.Equal("attached", (await run.ToolAsync(4, StatusTool, "{}")).SessionState);
            // Standard input is closed and standard output read to its end before looking for a
            // response to the cancelled call, so a late one could not be missed.
            Assert.Equal(0, await run.CloseAsync());
            Assert.DoesNotContain(run.Messages, message => message["id"]?.ToJsonString() == "3");
            Assert.DoesNotContain("session invalid", run.StandardError, StringComparison.Ordinal);
        }
        else
        {
            var result = await run.ToolAsync(3, tool, arguments);
            var observed = ProtocolJson.StatusName(status);
            Assert.Equal("lifecycle_outcome_unknown", result.Outcome);
            Assert.Equal("transport", result.Structured["failure"]!["source"]!.GetValue<string>());
            Assert.Equal(code, result.DiagnosticCode);
            Assert.Equal(method, result.Structured["transport"]!["method"]!.GetValue<string>());
            Assert.Equal(observed, result.Structured["transport"]!["status"]!.GetValue<string>());
            var change = Assert.Single(result.Data["grpc_requests"]!.AsArray(),
                request => request!["method"]!.GetValue<string>() == method)!;
            Assert.Equal(observed, change["status"]!.GetValue<string>());
            Assert.True(result.Data["request"]!["request_sent"]!.GetValue<bool>());
            Assert.True(result.DoNotRetry);
            Assert.Contains(line, run.StandardError, StringComparison.Ordinal);
        }

        Assert.Single(server.Calls, call => call.Path == method);
    }

    [Theory]
    [InlineData(StatusTool, Read, true)]
    [InlineData(StatusTool, Read, false)]
    [InlineData(StatusTool, App, true)]
    [InlineData(StatusTool, App, false)]
    [InlineData(StartTool, Read, true)]
    [InlineData(StartTool, Read, false)]
    public async Task AStateReadTheHostCancelsIsACancellationBeforeSend(string tool, string read, bool cancelled)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Reply = call =>
        {
            if (call.Path == read)
            {
                if (!cancelled)
                {
                    return FakeReply.Status(StatusCode.Unavailable);
                }

                held.TrySetResult();
                return FakeReply.Hang();
            }

            return call.Path == App ? ApplicationRead() : SdkRead(State(SpatialAnalyzerSdkState.Stopped));
        };
        await using var run = McpRun.Start(server.Endpoint, allowed: ["sdk-lifecycle"]);
        await run.InitializeAsync();
        // Attach with discovery alone, so the held read is the call's first lifecycle request.
        Assert.Equal("succeeded", (await run.ToolAsync(2, "briosa_status", "{}")).Outcome);

        if (cancelled)
        {
            await run.SendAsync(ToolCall(3, tool, "{}"));
            await held.Task.WaitAsync(TimeSpan.FromSeconds(30));
            await run.SendAsync(Cancel(3));
            await run.UntilStandardErrorContainsAsync(
                "briosa-cli mcp: " + tool + ": rejected_locally (client-cancelled-before-send)");
        }
        else
        {
            var result = await run.ToolAsync(3, tool, "{}");
            Assert.Equal("server_unreachable", result.Outcome);
            Assert.Equal("transport", result.Structured["failure"]!["source"]!.GetValue<string>());
            Assert.Equal("lifecycle-read-failed", result.DiagnosticCode);
            Assert.Equal(read, result.Structured["transport"]!["method"]!.GetValue<string>());
            Assert.Equal("UNAVAILABLE", result.Structured["transport"]!["status"]!.GetValue<string>());
            Assert.Contains("briosa-cli mcp: " + tool + ": server_unreachable (lifecycle-read-failed)", run.StandardError,
                StringComparison.Ordinal);
        }

        Assert.DoesNotContain(server.Calls, call => call.Path == Start);
    }

    private static string ToolCall(int id, string tool, string arguments) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool +
        "\",\"arguments\":" + arguments + "}}";

    private static string Cancel(int id) =>
        "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":{\"requestId\":" + id + "}}";
}
