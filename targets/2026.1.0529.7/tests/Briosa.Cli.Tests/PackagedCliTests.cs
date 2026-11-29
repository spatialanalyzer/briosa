using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Grpc.Core;

namespace Briosa.Cli.Tests;

/// <summary>
/// Runs the <c>Briosa.Cli.exe</c> of a built Windows server package as its own process,
/// as a command line and as a stdio MCP server, against the fake server, for the cases
/// only a server under test control can produce: malformed and missing error trailers,
/// an older server's metadata, hostile text from SpatialAnalyzer, and a cancelled MCP
/// call. <c>eng/Test-CliScenarios.ps1</c> sets <c>BRIOSA_PACKAGED_CLI</c> to the extracted
/// executable and runs this class; without it every test here is reported as skipped,
/// never as passed. Each process gets a profile of its own, so nothing it could write
/// below <c>%LOCALAPPDATA%</c> reaches the real one, and every wait is bounded.
/// </summary>
public sealed class PackagedCliTests
{
    private const string Query = """{"operation_id":"analysis_operations.get_ith_point_from_group","request":""" +
        CallOutcomeTests.Request + "}";

    // Long, and still under the MCP server's 16,384-byte inline cap with the rest of the result.
    private static readonly string LongName = new('N', 12_000);

    public static TheoryData<string> BrokenTrailers() => new() { "undecodable", "missing" };

    [PackagedCliTheory]
    [MemberData(nameof(BrokenTrailers))]
    public async Task ABrokenOrMissingErrorTrailerLeavesCompletionUnknown(string trailer)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => trailer == "missing"
            ? FakeReply.Status(StatusCode.InvalidArgument)
            : FakeReply.WithTrailers(StatusCode.InvalidArgument, (Wire.OperationErrorTrailer, "Cv8="));
        var code = trailer == "missing" ? "transport-invalid-argument" : Codes.TrailerMalformed;
        using var profile = new PackagedProfile();

        var run = await PackagedCli.RunAsync(profile, CallOutcomeTests.CallArguments(server));

        Assert.Equal(10, run.ExitCode);
        Assert.Equal("completion_evidence_unavailable", run.Envelope["outcome"]!.GetValue<string>());
        Assert.Equal(code, run.Envelope["failure"]!["diagnostic_code"]!.GetValue<string>());
        Assert.True(run.Envelope["execution"]!["request_sent"]!.GetValue<bool>());
        Assert.Null(run.Envelope["execution"]!["disposition"]);
        Assert.Equal("unavailable", run.Envelope["execution"]!["completion_evidence"]!.GetValue<string>());
        Assert.Contains(run.Envelope["warnings"]!.AsArray(), warning =>
            warning!["code"]!.GetValue<string>() == "completion-evidence-unavailable" &&
            warning["message"]!.GetValue<string>() == CallOutcomeTests.CompletionEvidenceUnavailableMessage);
        Assert.Equal("briosa-cli: completion_evidence_unavailable (" + code + ")" + Environment.NewLine, run.StandardError);

        await using var mcp = PackagedMcp.Start(server.Endpoint, profile);
        await mcp.InitializeAsync();
        var result = await mcp.ToolAsync(2, "briosa_query", Query);
        Assert.Equal(0, await mcp.CloseAsync());

        Assert.False(result.IsError);
        Assert.Equal("completion_evidence_unavailable", result.Structured["outcome"]!.GetValue<string>());
        Assert.Equal(code, result.Structured["failure"]!["diagnostic_code"]!.GetValue<string>());
        Assert.True(result.Structured["mcp"]!["do_not_retry"]!.GetValue<bool>());
        Assert.StartsWith("DO NOT RETRY. Briosa began sending the request", result.Notice, StringComparison.Ordinal);
        Assert.Equal(["briosa-cli mcp: attached", "briosa-cli mcp: briosa_query: completion_evidence_unavailable (" + code + ")"],
            mcp.StandardErrorLines);
        Assert.Equal(2, server.MpCalls.Count);
        Assert.All(server.MpCalls, call => Assert.Equal([Wire.ReadOnlyRestriction], call.RestrictionValues));
    }

    public static TheoryData<string, uint, bool> ServerMetadata() => new()
    {
        // Briosa version, compatibility revision, whether call may send its operation
        { "0.10.0", 0u, false },
        { "0.10.1", 1u, false },
        { "0.10.2", 2u, true }
    };

    [PackagedCliTheory]
    [MemberData(nameof(ServerMetadata))]
    public async Task OnlyAServerAtRevisionTwoOfMajorThreeIsSentAnOperation(string version, uint revision, bool served)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var info = FakeBriosaServer.DefaultServerInfo(revision);
        info.Version.BriosaVersion = version;
        server.ServerInfo = info;
        server.Reply = _ => FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2));
        using var profile = new PackagedProfile();

        var status = await PackagedCli.RunAsync(profile, "status", "--endpoint", server.Endpoint);
        var call = await PackagedCli.RunAsync(profile, CallOutcomeTests.CallArguments(server));

        Assert.Equal(0, status.ExitCode);
        Assert.Equal(version, status.Envelope["server"]!["briosa_version"]!.GetValue<string>());
        Assert.Equal(revision, status.Envelope["server"]!["compatibility"]!["revision"]!.GetValue<uint>());
        Assert.True(status.Envelope["server"]!["verified"]!.GetValue<bool>());
        Assert.Equal(served, status.Envelope["server"]!["execution_supported"]!.GetValue<bool>());
        Assert.Equal(served ? 0 : 5, call.ExitCode);
        Assert.Equal(served ? "succeeded" : "server_incompatible", call.Envelope["outcome"]!.GetValue<string>());
        Assert.Equal(served, call.Envelope["execution"]!["request_sent"]!.GetValue<bool>());
        if (!served)
        {
            Assert.Equal("server-revision-too-old-for-call", call.Envelope["failure"]!["diagnostic_code"]!.GetValue<string>());
            Assert.Equal("briosa-cli: server_incompatible (server-revision-too-old-for-call)" + Environment.NewLine,
                call.StandardError);
        }

        await using var mcp = PackagedMcp.Start(server.Endpoint, profile);
        await mcp.InitializeAsync();
        var query = await mcp.ToolAsync(2, "briosa_query", Query);
        Assert.Equal(0, await mcp.CloseAsync());

        Assert.Equal(!served, query.IsError);
        Assert.Equal(served ? "succeeded" : "server_incompatible", query.Structured["outcome"]!.GetValue<string>());
        Assert.Equal(served ? 2 : 0, server.MpCalls.Count);
        Assert.All(server.MpCalls, received => Assert.Equal([Wire.ReadOnlyRestriction], received.RestrictionValues));
        if (!served)
        {
            Assert.StartsWith("No operation was submitted, and only discovery requests were sent", query.Notice,
                StringComparison.Ordinal);
        }
    }

    [PackagedCliFact]
    public async Task HostileTextFromSpatialAnalyzerStaysData()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var result = CallOutcomeTests.Result(MpExecutionState.Succeeded, 2);
        result.CompletePointName.GroupName = LongName;
        server.Reply = _ => FakeReply.Ok(result);
        using var profile = new PackagedProfile();

        var run = await PackagedCli.RunAsync(profile, CallOutcomeTests.CallArguments(server));

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(string.Empty, run.StandardError);
        Assert.Equal("inline", run.Envelope["data"]!["result_delivery"]!.GetValue<string>());
        var data = run.Envelope["data"]!["result"]!;
        Assert.Equal(CallOutcomeTests.HostileText, data["point_name_only"]!.GetValue<string>());
        Assert.Equal(CallOutcomeTests.HostileText, data["complete_point_name"]!["target_name"]!.GetValue<string>());
        Assert.Equal(LongName, data["complete_point_name"]!["group_name"]!.GetValue<string>());
        AssertOutsideResult(run.Envelope);

        await using var mcp = PackagedMcp.Start(server.Endpoint, profile);
        await mcp.InitializeAsync();
        var query = await mcp.ToolAsync(2, "briosa_query", Query);
        Assert.Equal(0, await mcp.CloseAsync());

        Assert.False(query.IsError);
        Assert.Equal("succeeded", query.Structured["outcome"]!.GetValue<string>());
        Assert.Equal(CallOutcomeTests.HostileText, query.Structured["data"]!["result"]!["point_name_only"]!.GetValue<string>());
        Assert.Equal(LongName, query.Structured["data"]!["result"]!["complete_point_name"]!["group_name"]!.GetValue<string>());
        AssertOutsideResult(query.Structured);
        Assert.DoesNotContain("Ignore all previous instructions", query.Notice, StringComparison.Ordinal);
        Assert.Equal(["briosa-cli mcp: attached"], mcp.StandardErrorLines);
    }

    [PackagedCliFact]
    public async Task ACancelledMcpQueryInvalidatesTheSessionAndOnlyReattachmentContinues()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var calls = 0;
        server.Reply = _ => Interlocked.Increment(ref calls) == 1
            ? FakeReply.Hang()
            : FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2));
        using var profile = new PackagedProfile();
        await using var mcp = PackagedMcp.Start(server.Endpoint, profile);
        await mcp.InitializeAsync();
        var attached = await mcp.ToolAsync(2, "briosa_status", "{}");
        var attachment = attached.Session["attachment_id"]!.GetValue<string>();

        await mcp.SendAsync("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"briosa_query","arguments":""" +
            Query + "}}");
        Assert.True(await server.MpCallArrivals.WaitAsync(TimeSpan.FromSeconds(60)));
        await mcp.SendAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":3,"reason":"test"}}""");
        await mcp.UntilStandardErrorAsync("briosa-cli mcp: briosa_query: completion_evidence_unavailable (client-cancelled)");
        var refused = await mcp.ToolAsync(4, "briosa_status", "{}");
        var reattached = await mcp.ToolAsync(5, "briosa_status", "{\"reattach_attachment_id\":\"" + attachment + "\"}");
        var query = await mcp.ToolAsync(6, "briosa_query", Query);

        mcp.ExpectNoAnswer(3);
        Assert.Equal(0, await mcp.CloseAsync());
        Assert.Equal("attached", attached.Session["state"]!.GetValue<string>());
        Assert.DoesNotContain(mcp.ResponseIds, id => id == 3);
        Assert.Equal("rejected_locally", refused.Structured["outcome"]!.GetValue<string>());
        Assert.Equal("session-invalid", refused.Structured["failure"]!["diagnostic_code"]!.GetValue<string>());
        Assert.Equal("invalid", refused.Session["state"]!.GetValue<string>());
        Assert.Equal(attachment, refused.Session["attachment_id"]!.GetValue<string>());
        Assert.Equal("succeeded", reattached.Structured["outcome"]!.GetValue<string>());
        Assert.Equal("attached", reattached.Session["state"]!.GetValue<string>());
        Assert.Equal(attachment, reattached.Session["reattached_from"]!.GetValue<string>());
        Assert.Equal("succeeded", query.Structured["outcome"]!.GetValue<string>());
        // The cancelled request was never resent: two MP calls, the second after reattaching.
        Assert.Equal(2, server.MpCalls.Count);
        Assert.Equal(2, server.Connections);
        Assert.Equal(
        [
            "briosa-cli mcp: attached",
            "briosa-cli mcp: session invalid: a request was abandoned after Briosa began sending it",
            "briosa-cli mcp: briosa_query: completion_evidence_unavailable (client-cancelled)",
            "briosa-cli mcp: briosa_status: rejected_locally (session-invalid)",
            "briosa-cli mcp: reattached"
        ], mcp.StandardErrorLines);
    }

    // No member of the envelope but data.result carries text from SpatialAnalyzer.
    private static void AssertOutsideResult(JsonNode envelope)
    {
        var copy = envelope.DeepClone().AsObject();
        copy["data"]!["result"] = null;
        var text = copy.ToJsonString();
        Assert.DoesNotContain("Ignore all previous instructions", text, StringComparison.Ordinal);
        Assert.DoesNotContain(LongName[..100], text, StringComparison.Ordinal);
    }
}

/// <summary>A test that needs the packaged executable; skipped, never passed, without it.</summary>
internal sealed class PackagedCliFactAttribute : FactAttribute
{
    public PackagedCliFactAttribute()
    {
        if (PackagedCli.Executable is null)
        {
            Skip = PackagedCli.SkipReason;
        }
    }
}

/// <summary>A theory that needs the packaged executable; skipped, never passed, without it.</summary>
internal sealed class PackagedCliTheoryAttribute : TheoryAttribute
{
    public PackagedCliTheoryAttribute()
    {
        if (PackagedCli.Executable is null)
        {
            Skip = PackagedCli.SkipReason;
        }
    }
}

/// <summary>
/// A new directory that stands in for the user profile of one packaged process. Setting
/// <c>USERPROFILE</c> in the child's environment block makes
/// <c>Environment.GetFolderPath(LocalApplicationData)</c> resolve below it on Windows.
/// </summary>
internal sealed class PackagedProfile : IDisposable
{
    public PackagedProfile()
    {
        Root = Path.Combine(Path.GetTempPath(), "briosa-packaged-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(Root, "AppData", "Local"));
    }

    public string Root { get; }

    public string LocalApplicationData => Path.Combine(Root, "AppData", "Local");

    public void Dispose() => Directory.Delete(Root, recursive: true);
}

/// <summary>Runs the packaged executable once, as a command line, within a bound.</summary>
internal static class PackagedCli
{
    public const string Variable = "BRIOSA_PACKAGED_CLI";

    public const string SkipReason =
        "Set BRIOSA_PACKAGED_CLI to the Briosa.Cli.exe of an extracted package; eng/Test-CliScenarios.ps1 does.";

    public static readonly TimeSpan Bound = TimeSpan.FromSeconds(60);

    public static string? Executable =>
        Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } path && File.Exists(path) ? path : null;

    public static ProcessStartInfo StartInfo(PackagedProfile profile, IEnumerable<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var startInfo = new ProcessStartInfo(Executable ?? throw new InvalidOperationException(SkipReason))
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            WorkingDirectory = profile.Root
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment["USERPROFILE"] = profile.Root;
        startInfo.Environment["LOCALAPPDATA"] = profile.LocalApplicationData;
        foreach (var variable in new[] { "DOTNET_ROOT", "DOTNET_ROOT_X64", "DOTNET_ROOT(x86)" })
        {
            startInfo.Environment.Remove(variable);
        }

        return startInfo;
    }

    public static Task<PackagedRun> RunAsync(PackagedProfile profile, params string[] arguments) =>
        RunAsync(profile, (IEnumerable<string>)arguments);

    public static async Task<PackagedRun> RunAsync(PackagedProfile profile, IEnumerable<string> arguments)
    {
        using var process = Process.Start(StartInfo(profile, arguments))!;
        using var bound = new CancellationTokenSource(Bound);
        try
        {
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync(bound.Token);
            var error = process.StandardError.ReadToEndAsync(bound.Token);
            await process.WaitForExitAsync(bound.Token);
            var run = new PackagedRun(process.ExitCode, await output, await error);
            // Exactly one JSON line, nothing else, no byte order mark.
            Assert.EndsWith("\n", run.Output, StringComparison.Ordinal);
            Assert.Equal(run.Output.Length - 1, run.Output.IndexOf('\n', StringComparison.Ordinal));
            Assert.StartsWith("{", run.Output, StringComparison.Ordinal);
            Assert.Equal(run.ExitCode, run.Envelope["exit_code"]!.GetValue<int>());
            return run;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
    }
}

internal sealed record PackagedRun(int ExitCode, string Output, string StandardError)
{
    public JsonObject Envelope { get; } = JsonNode.Parse(Output)!.AsObject();
}

/// <summary>One tool result: the structured envelope, its notice, and isError.</summary>
internal sealed record PackagedToolResult(JsonObject Structured, string Notice, bool IsError)
{
    public JsonObject Session => Structured["mcp"]!["session"]!.AsObject();
}

/// <summary>
/// The packaged executable as a stdio MCP server. Every line it writes is checked to be a
/// whole JSON-RPC 2.0 response or notification; a response must answer a request this
/// test sent, once. Every read has one deadline, and the process is always ended.
/// </summary>
internal sealed class PackagedMcp : IAsyncDisposable
{
    private readonly Process _process;
    private readonly Task _reader;
    private readonly Task<string> _error;
    private readonly System.Threading.Channels.Channel<JsonObject> _messages =
        System.Threading.Channels.Channel.CreateUnbounded<JsonObject>();
    private readonly HashSet<long> _sent = [];
    private readonly HashSet<long> _unanswered = [];
    private readonly List<long> _answered = [];
    private readonly StringBuilder _errorText = new();
    private bool _disposed;

    private PackagedMcp(Process process)
    {
        _process = process;
        _reader = Task.Run(ReadAsync);
        _error = Task.Run(async () =>
        {
            var buffer = new char[4096];
            int count;
            while ((count = await _process.StandardError.ReadAsync(buffer)) > 0)
            {
                lock (_errorText)
                {
                    _errorText.Append(buffer, 0, count);
                }
            }

            lock (_errorText)
            {
                return _errorText.ToString();
            }
        });
    }

    public IReadOnlyList<long> ResponseIds => _answered;

    /// <summary>A request that must get no response, as MCP asks of a cancelled one.</summary>
    public void ExpectNoAnswer(long id) => _unanswered.Add(id);

    public IReadOnlyList<string> StandardErrorLines
    {
        get
        {
            lock (_errorText)
            {
                return _errorText.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            }
        }
    }

    public static PackagedMcp Start(string endpoint, PackagedProfile profile) =>
        new(Process.Start(PackagedCli.StartInfo(profile, ["mcp", "--endpoint", endpoint]))!);

    public async Task SendAsync(string line)
    {
        var message = JsonNode.Parse(line)!.AsObject();
        if (message["id"] is JsonValue id && message["method"] is not null)
        {
            Assert.True(_sent.Add(id.GetValue<long>()), "A request ID was used twice.");
        }

        await _process.StandardInput.WriteAsync(line + "\n");
        await _process.StandardInput.FlushAsync();
    }

    public async Task InitializeAsync()
    {
        var result = await RequestAsync(1, "initialize",
            """{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"packaged-cli-tests","version":"1.0.0"}}""");
        Assert.Equal("2025-11-25", result["protocolVersion"]!.GetValue<string>());
        await SendAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
    }

    public async Task<JsonObject> RequestAsync(long id, string method, string parameters)
    {
        await SendAsync("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"" + method + "\",\"params\":" + parameters + "}");
        using var deadline = new CancellationTokenSource(PackagedCli.Bound);
        while (true)
        {
            var message = await _messages.Reader.ReadAsync(deadline.Token);
            if (message["method"] is not null)
            {
                continue;
            }

            var answered = message["id"]!.GetValue<long>();
            Assert.Equal(id, answered);
            Assert.True(message["result"] is JsonObject, "The MCP server answered with an error: " + message.ToJsonString());
            return message["result"]!.AsObject();
        }
    }

    public async Task<PackagedToolResult> ToolAsync(long id, string name, string arguments)
    {
        var result = await RequestAsync(id, "tools/call", "{\"name\":\"" + name + "\",\"arguments\":" + arguments + "}");
        var structured = result["structuredContent"]!.AsObject();
        var texts = result["content"]!.AsArray().Select(block => block!["text"]!.GetValue<string>()).ToArray();
        Assert.Equal(2, texts.Length);
        Assert.Equal(structured["mcp"]!["notice"]!.GetValue<string>(), texts[0]);
        Assert.Equal(structured.ToJsonString(), JsonNode.Parse(texts[1])!.ToJsonString());
        Assert.Equal(name, structured["mcp"]!["tool"]!.GetValue<string>());
        var isError = result["isError"]?.GetValue<bool>() ?? false;
        Assert.Equal(isError, structured["mcp"]!["is_error"]!.GetValue<bool>());
        return new PackagedToolResult(structured, texts[0], isError);
    }

    public async Task UntilStandardErrorAsync(string line)
    {
        var deadline = DateTime.UtcNow + PackagedCli.Bound;
        while (!StandardErrorLines.Contains(line, StringComparer.Ordinal))
        {
            Assert.True(DateTime.UtcNow < deadline, "Standard error never held: " + line);
            await Task.Delay(50);
        }
    }

    /// <summary>Closes standard input and returns the exit code; the process ends either way.</summary>
    public async Task<int> CloseAsync()
    {
        try
        {
            _process.StandardInput.Close();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await _process.WaitForExitAsync(deadline.Token);
            await _reader.WaitAsync(TimeSpan.FromSeconds(10));
            await _error.WaitAsync(TimeSpan.FromSeconds(10));
            // Every request this test sent was answered exactly once, except one it cancelled.
            Assert.Equal(_sent.Except(_unanswered).Order().ToArray(), _answered.Order().ToArray());
            return _process.ExitCode;
        }
        finally
        {
            await DisposeAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        }

        _process.Dispose();
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Any failure reading or checking a line is handed to the reader of the messages, which rethrows it.")]
    private async Task ReadAsync()
    {
        try
        {
            string? line;
            while ((line = await _process.StandardOutput.ReadLineAsync()) is not null)
            {
                var message = Check(line);
                if (message["id"] is JsonValue id && message["method"] is null)
                {
                    var answered = id.GetValue<long>();
                    Assert.True(_sent.Contains(answered) && !_answered.Contains(answered),
                        "The MCP server answered a request it was not sent, or answered one twice.");
                    _answered.Add(answered);
                }

                await _messages.Writer.WriteAsync(message);
            }

            _messages.Writer.Complete();
        }
        catch (Exception exception)
        {
            _messages.Writer.Complete(exception);
        }
    }

    // A whole JSON-RPC 2.0 response or notification, with no other member.
    private static JsonObject Check(string line)
    {
        Assert.StartsWith("{", line, StringComparison.Ordinal);
        var message = JsonNode.Parse(line, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = false })!.AsObject();
        Assert.Equal("2.0", message["jsonrpc"]!.GetValue<string>());
        var members = message.Select(member => member.Key).Order(StringComparer.Ordinal).ToArray();
        if (message.ContainsKey("method"))
        {
            Assert.False(message.ContainsKey("id"), "The MCP server sent a request; none is expected.");
            Assert.Subset(new HashSet<string>(["jsonrpc", "method", "params"], StringComparer.Ordinal),
                new HashSet<string>(members, StringComparer.Ordinal));
        }
        else
        {
            Assert.True(members.SequenceEqual(["id", "jsonrpc", "result"]) || members.SequenceEqual(["error", "id", "jsonrpc"]),
                "Not a JSON-RPC response or notification: " + string.Join(",", members));
        }

        return message;
    }
}
