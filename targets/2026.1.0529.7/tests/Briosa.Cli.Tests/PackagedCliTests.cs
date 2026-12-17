using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Briosa.Cli.Tests.Mcp;
using Grpc.Core;

namespace Briosa.Cli.Tests;

/// <summary>
/// Runs the <c>Briosa.Cli.exe</c> of a built Windows server package as its own process,
/// as a command line and as a stdio MCP server, against the fake server, for the cases
/// only a server under test control can produce: malformed and missing error trailers,
/// the metadata of earlier and later server releases, hostile text from SpatialAnalyzer,
/// a per-call relationship read, the working frame whole, and a cancelled MCP call. <c>eng/Test-CliScenarios.ps1</c> sets
/// <c>BRIOSA_PACKAGED_CLI</c> to the extracted executable and
/// <c>BRIOSA_PACKAGED_PROFILES</c> to a pool of profiles it created and probed below its
/// own directory, and runs this class; without both, every test here is reported as
/// skipped, never as passed. Each case claims one profile, so nothing it could write below
/// <c>%LOCALAPPDATA%</c> reaches the real one, and every wait is bounded. Every CLI run
/// and every tool result is checked for its whole envelope, the fake server's identity
/// at its endpoint with whether this build works with it, and exact standard error.
/// </summary>
public sealed class PackagedCliTests
{
    private const string Query = """{"operation_id":"analysis_operations.get_ith_point_from_group","request":""" +
        CallOutcomeTests.Request + "}";

    private const string FrameOperation = "utility_operations.get_working_frame_properties";

    // What Test-CliScenarios.ps1 expects of the same operation from the packaged server.
    private const string FrameJson =
        """{"frame_name":"scripted-output","collection_name":"scripted-output","working_frame":{"collection_name":"Collection","object_name":"Object","object_type":"OBJECT_TYPE_POINT_GROUP"}}""";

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
        var profile = PackagedProfile.Claim();

        var run = await PackagedCli.RunAsync(profile, server, CallOutcomeTests.CallArguments(server));

        Assert.Equal(10, run.ExitCode);
        Assert.Equal("completion_evidence_unavailable", run.Envelope["outcome"]!.GetValue<string>());
        Assert.Equal(code, run.Envelope["failure"]!["diagnostic_code"]!.GetValue<string>());
        Assert.True(run.Envelope["execution"]!["request_sent"]!.GetValue<bool>());
        Assert.Null(run.Envelope["execution"]!["disposition"]);
        Assert.Equal("unavailable", run.Envelope["execution"]!["completion_evidence"]!.GetValue<string>());
        Assert.Contains(run.Envelope["warnings"]!.AsArray(), warning =>
            warning!["code"]!.GetValue<string>() == "completion-evidence-unavailable" &&
            warning["message"]!.GetValue<string>() == CallOutcomeTests.CompletionEvidenceUnavailableMessage);

        await using var mcp = PackagedMcp.Start(server, profile);
        await mcp.InitializeAsync();
        var result = await mcp.ToolAsync(2, "briosa_query", Query);
        Assert.Equal(0, await mcp.CloseAsync());

        Assert.False(result.IsError);
        Assert.Equal("completion_evidence_unavailable", result.Structured["outcome"]!.GetValue<string>());
        Assert.Equal(code, result.Structured["failure"]!["diagnostic_code"]!.GetValue<string>());
        Assert.True(result.Structured["mcp"]!["do_not_retry"]!.GetValue<bool>());
        Assert.StartsWith("DO NOT RETRY. Briosa began sending the request", result.Notice, StringComparison.Ordinal);
        mcp.AssertStandardError("briosa-cli mcp: attached", "briosa-cli mcp: briosa_query: completion_evidence_unavailable (" + code + ")");
        Assert.Equal(2, server.MpCalls.Count);
        Assert.All(server.MpCalls, call => Assert.Equal([Wire.ReadOnlyRestriction], call.RestrictionValues));
    }

    public static TheoryData<string, uint, uint> EarlierReleases() => new()
    {
        // Older majors and the last development package before the item fields.
        { "0.8.0", 1u, 0u },
        { "0.9.2", 2u, 0u },
        { "0.10.0", 3u, 0u },
        { "0.10.2", 3u, 2u },
        { "0.13.1", 3u, 3u },
        { "0.14.0-dev.2", 4u, 0u }
    };

    [PackagedCliTheory]
    [MemberData(nameof(EarlierReleases))]
    public async Task AnEarlierServerReleaseIsRefusedAfterOneDiscoveryRead(string version, uint major, uint revision)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.ServerInfo = ServerCompatibilityTests.Release(version, major, revision);
        var profile = PackagedProfile.Claim();
        var problem = major == 4 ? "server-compatibility-revision-unsupported" : Wire.UnsupportedMajorCode;
        // A read, a call, and a lifecycle read and change of each grant, each with what
        // would let it send its request to a server the CLI works with.
        string[][] commands =
        [
            ["status", "--endpoint", server.Endpoint],
            CallOutcomeTests.CallArguments(server),
            ["lifecycle", "status", "--endpoint", server.Endpoint],
            SdkLifecycleCommandTests.Arguments("stop-spatial-analyzer-sdk", server, 7),
            ApplicationLifecycleCommandTests.Arguments(ApplicationLifecycleCommandTests.LaunchCommand, server)
        ];

        foreach (var arguments in commands)
        {
            // RunAsync checks the whole server block, the earlier release's own claims
            // beside what this build expects, and the one standard error line.
            var run = await PackagedCli.RunAsync(profile, server, arguments);

            Assert.Equal(5, run.ExitCode);
            Assert.Equal("server_incompatible", run.Envelope["outcome"]!.GetValue<string>());
            Assert.Equal(problem, run.Envelope["failure"]!["diagnostic_code"]!.GetValue<string>());
            Assert.Equal(ServerCompatibilityTests.GetServerInfo, run.Envelope["transport"]!["method"]!.GetValue<string>());
            Assert.Empty(run.Envelope["warnings"]!.AsArray());
            Assert.Equal([Wire.IncompatibleServerGuidance],
                run.Envelope["guidance"]!.AsArray().Select(text => text!.GetValue<string>()));
            if (run.Envelope["command"]!.GetValue<string>() == "call")
            {
                Assert.False(run.Envelope["execution"]!["request_sent"]!.GetValue<bool>());
                Assert.Null(run.Envelope["execution"]!["caller_restriction"]);
            }
        }

        (string Tool, string Arguments)[] tools =
        [
            ("briosa_status", "{}"),
            ("briosa_query", Query),
            ("briosa_lifecycle_status", "{}"),
            ("briosa_stop_spatial_analyzer_sdk", """{"expected_sdk_generation":7}"""),
            ("briosa_launch_spatial_analyzer", "{}")
        ];
        await using var mcp = PackagedMcp.Start(server, profile, "--allow", "sdk-lifecycle", "--allow", "application-lifecycle");
        await mcp.InitializeAsync();
        var id = 2;
        foreach (var (tool, arguments) in tools)
        {
            // The earlier release is reported as it is, and the session never attaches to it.
            var result = await mcp.ToolAsync(id++, tool, arguments, session: "unattached");

            Assert.True(result.IsError);
            Assert.Equal("server_incompatible", result.Structured["outcome"]!.GetValue<string>());
            Assert.Equal(problem, result.Structured["failure"]!["diagnostic_code"]!.GetValue<string>());
            Assert.False(result.Structured["mcp"]!["do_not_retry"]!.GetValue<bool>());
            Assert.Null(result.Session["attachment_id"]);
            if (tool == "briosa_query")
            {
                Assert.StartsWith("No operation was submitted, and only discovery requests were sent", result.Notice,
                    StringComparison.Ordinal);
            }
        }

        Assert.Equal(0, await mcp.CloseAsync());
        mcp.AssertStandardError(tools.Select(entry =>
            "briosa-cli mcp: " + entry.Tool + ": server_incompatible (" + problem + ")").ToArray());
        // One discovery read for each command and each tool call, and nothing else.
        Assert.Equal(Enumerable.Repeat(ServerCompatibilityTests.GetServerInfo, commands.Length + tools.Length),
            server.Calls.Select(call => call.Path));
        Assert.Empty(server.MpCalls);
    }

    public static TheoryData<string, uint> SupportedReleases() => new()
    {
        // Server 0.14.0, and later revisions of the compatibility major it declares
        { "0.14.0", 1u },
        { "0.14.1", 2u },
        { "0.99.0", uint.MaxValue }
    };

    [PackagedCliTheory]
    [MemberData(nameof(SupportedReleases))]
    public async Task AServerFromTheFirstSupportedReleaseOnIsSentAnOperation(string version, uint revision)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.ServerInfo = ServerCompatibilityTests.Release(version, Wire.CompatibilityMajor, revision);
        server.Reply = _ => FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2));
        var profile = PackagedProfile.Claim();

        var status = await PackagedCli.RunAsync(profile, server, "status", "--endpoint", server.Endpoint);
        var call = await PackagedCli.RunAsync(profile, server, CallOutcomeTests.CallArguments(server));

        Assert.Equal(0, status.ExitCode);
        Assert.Equal(version, status.Envelope["server"]!["briosa_version"]!.GetValue<string>());
        Assert.Equal(revision, status.Envelope["server"]!["compatibility"]!["revision"]!.GetValue<uint>());
        Assert.True(status.Envelope["server"]!["execution_supported"]!.GetValue<bool>());
        Assert.True(status.Envelope["data"]!["call_available"]!.GetValue<bool>());
        Assert.Empty(status.Envelope["warnings"]!.AsArray());
        Assert.Equal(0, call.ExitCode);
        Assert.Equal("succeeded", call.Envelope["outcome"]!.GetValue<string>());
        Assert.True(call.Envelope["execution"]!["request_sent"]!.GetValue<bool>());
        Assert.Equal(Wire.ReadOnlyRestriction, call.Envelope["execution"]!["caller_restriction"]!.GetValue<string>());

        await using var mcp = PackagedMcp.Start(server, profile);
        await mcp.InitializeAsync();
        var query = await mcp.ToolAsync(2, "briosa_query", Query);
        Assert.Equal(0, await mcp.CloseAsync());

        Assert.False(query.IsError);
        Assert.Equal("succeeded", query.Structured["outcome"]!.GetValue<string>());
        Assert.Equal(2, server.MpCalls.Count);
        Assert.All(server.MpCalls, received => Assert.Equal([Wire.ReadOnlyRestriction], received.RestrictionValues));
        mcp.AssertStandardError("briosa-cli mcp: attached");
    }

    [PackagedCliFact]
    public async Task OnlyTheOptedInRelationshipReadsAcceptRefusedGetters()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var reply = ReviewedOutputGetterRefusalsTests.Genuine();
        server.Reply = _ => FakeReply.Ok(reply);
        var profile = PackagedProfile.Claim();

        var call = await PackagedCli.RunAsync(profile, server, ReviewedOutputGetterRefusalsTests.CallArguments(server));
        Assert.Equal(0, call.ExitCode);
        ReviewedOutputGetterRefusalsTests.AssertDeliveredWithRefusals(call.Envelope, reply);

        await using var mcp = PackagedMcp.Start(server, profile);
        await mcp.InitializeAsync();
        var optedIn = await mcp.ToolAsync(2, "briosa_query", ReviewedOutputGetterRefusalsTests.QueryArguments);
        // The fake sends the same reply again. The next query must enforce its own strict request.
        var strict = await mcp.ToolAsync(3, "briosa_query", ReviewedOutputGetterRefusalsTests.StrictQueryArguments);
        Assert.Equal(0, await mcp.CloseAsync());
        Assert.False(optedIn.IsError);
        ReviewedOutputGetterRefusalsTests.AssertDeliveredWithRefusals(optedIn.Structured, reply);
        Assert.True(optedIn.Structured["mcp"]!["do_not_retry"]!.GetValue<bool>());
        Assert.False(strict.IsError);
        Assert.Equal("completion_evidence_unavailable", strict.Structured["outcome"]!.GetValue<string>());
        const string conflict = "result-execution-contract-violation";
        Assert.Equal(conflict, strict.Structured["failure"]!["diagnostic_code"]!.GetValue<string>());
        Assert.True(strict.Structured["mcp"]!["do_not_retry"]!.GetValue<bool>());
        mcp.AssertStandardError("briosa-cli mcp: attached",
            "briosa-cli mcp: briosa_query: completion_evidence_unavailable (" + conflict + ")");

        Assert.Equal(3, server.MpCalls.Count);
        Assert.All(server.MpCalls, (received, index) =>
        {
            Assert.Equal(ReviewedOutputGetterRefusalsTests.Method, received.Path);
            Assert.Equal([Wire.ReadOnlyRestriction], received.RestrictionValues);
            var request = GetRelationshipAssociatedDataRequest.Parser.ParseFrom(received.Payload);
            Assert.Equal(index < 2, request.HasAllowPartialResults);
            Assert.Equal(index < 2, request.AllowPartialResults);
        });
    }

    [PackagedCliFact]
    public async Task HostileTextFromSpatialAnalyzerStaysData()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var result = CallOutcomeTests.Result(MpExecutionState.Succeeded, 2);
        result.CompletePointName.GroupName = LongName;
        server.Reply = _ => FakeReply.Ok(result);
        var profile = PackagedProfile.Claim();

        var run = await PackagedCli.RunAsync(profile, server, CallOutcomeTests.CallArguments(server));

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("inline", run.Envelope["data"]!["result_delivery"]!.GetValue<string>());
        var data = run.Envelope["data"]!["result"]!;
        Assert.Equal(CallOutcomeTests.HostileText, data["point_name_only"]!.GetValue<string>());
        Assert.Equal(CallOutcomeTests.HostileText, data["complete_point_name"]!["target_name"]!.GetValue<string>());
        Assert.Equal(LongName, data["complete_point_name"]!["group_name"]!.GetValue<string>());
        AssertOutsideResult(run.Envelope);

        await using var mcp = PackagedMcp.Start(server, profile);
        await mcp.InitializeAsync();
        var query = await mcp.ToolAsync(2, "briosa_query", Query);
        Assert.Equal(0, await mcp.CloseAsync());

        Assert.False(query.IsError);
        Assert.Equal("succeeded", query.Structured["outcome"]!.GetValue<string>());
        Assert.Equal(CallOutcomeTests.HostileText, query.Structured["data"]!["result"]!["point_name_only"]!.GetValue<string>());
        Assert.Equal(LongName, query.Structured["data"]!["result"]!["complete_point_name"]!["group_name"]!.GetValue<string>());
        AssertOutsideResult(query.Structured);
        Assert.DoesNotContain("Ignore all previous instructions", query.Notice, StringComparison.Ordinal);
        mcp.AssertStandardError("briosa-cli mcp: attached");
    }

    [PackagedCliFact]
    public async Task TheWorkingFrameIsDeliveredWholeThroughBothTransports()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.Ok(FrameResult());
        var profile = PackagedProfile.Claim();

        var run = await PackagedCli.RunAsync(profile, server, "call", FrameOperation, "--json", "{}", "--endpoint", server.Endpoint);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("inline", run.Envelope["data"]!["result_delivery"]!.GetValue<string>());
        AssertFrame(run.Envelope["data"]!["result"]);

        await using var mcp = PackagedMcp.Start(server, profile);
        await mcp.InitializeAsync();
        var query = await mcp.ToolAsync(2, "briosa_query", """{"operation_id":"utility_operations.get_working_frame_properties","request":{}}""");
        Assert.Equal(0, await mcp.CloseAsync());

        Assert.Equal("succeeded", query.Structured["outcome"]!.GetValue<string>());
        AssertFrame(query.Structured["data"]!["result"]);
        mcp.AssertStandardError("briosa-cli mcp: attached");
        Assert.Equal(2, server.MpCalls.Count);
    }

    [PackagedCliFact]
    public async Task ACancelledMcpQueryInvalidatesTheSessionAndOnlyReattachmentContinues()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var calls = 0;
        server.Reply = _ => Interlocked.Increment(ref calls) == 1
            ? FakeReply.Hang()
            : FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2));
        var profile = PackagedProfile.Claim();
        await using var mcp = PackagedMcp.Start(server, profile);
        await mcp.InitializeAsync();
        var attached = await mcp.ToolAsync(2, "briosa_status", "{}");
        var attachment = attached.Session["attachment_id"]!.GetValue<string>();

        await mcp.SendAsync("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"briosa_query","arguments":""" +
            Query + "}}");
        Assert.True(await server.MpCallArrivals.WaitAsync(TimeSpan.FromSeconds(60)));
        await mcp.SendAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":3,"reason":"test"}}""");
        await mcp.UntilStandardErrorAsync("briosa-cli mcp: briosa_query: completion_evidence_unavailable (client-cancelled)");
        var refused = await mcp.ToolAsync(4, "briosa_status", "{}", expectServer: false);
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
        mcp.AssertStandardError(
            "briosa-cli mcp: attached",
            "briosa-cli mcp: session invalid: a request was abandoned after Briosa began sending it",
            "briosa-cli mcp: briosa_query: completion_evidence_unavailable (client-cancelled)",
            "briosa-cli mcp: briosa_status: rejected_locally (session-invalid)",
            "briosa-cli mcp: reattached");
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

    private static GetWorkingFramePropertiesResult FrameResult()
    {
        var details = new MpExecutionDetails { State = MpExecutionState.Succeeded, MpResultCode = 2 };
        foreach (var field in new[] { "frame_name", "collection_name", "working_frame" })
        {
            details.OutputRetrievals.Add(new OutputRetrievalDetails { FieldName = field, State = OutputRetrievalState.Retrieved });
        }

        return new GetWorkingFramePropertiesResult
        {
            FrameName = "scripted-output",
            CollectionName = "scripted-output",
            WorkingFrame = new CollectionObjectName { CollectionName = "Collection", ObjectName = "Object", ObjectType = ObjectType.PointGroup },
            Execution = details
        };
    }

    // The same check Test-CliScenarios.ps1 makes: the whole result, and each field from its
    // own retrieved output row.
    private static void AssertFrame(JsonNode? result)
    {
        Assert.NotNull(result);
        var copy = result.DeepClone().AsObject();
        Assert.True(copy.Remove("execution"), "The result has no execution details.");
        Assert.Equal(JsonNode.Parse(FrameJson)!.ToJsonString(), copy.ToJsonString());
        Assert.Equal(
            "frame_name=OUTPUT_RETRIEVAL_STATE_RETRIEVED,collection_name=OUTPUT_RETRIEVAL_STATE_RETRIEVED,working_frame=OUTPUT_RETRIEVAL_STATE_RETRIEVED",
            string.Join(",", result["execution"]!["output_retrievals"]!.AsArray().Select(row =>
                row!["field_name"]!.GetValue<string>() + "=" + row["state"]!.GetValue<string>())));
    }
}

/// <summary>A test that needs the packaged executable; skipped, never passed, without it.</summary>
internal sealed class PackagedCliFactAttribute : FactAttribute
{
    public PackagedCliFactAttribute()
    {
        if (!PackagedCli.Available)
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
        if (!PackagedCli.Available)
        {
            Skip = PackagedCli.SkipReason;
        }
    }
}

/// <summary>
/// One profile of the pool <c>eng/Test-CliScenarios.ps1</c> created and probed below its own
/// directory, claimed for one test case: setting <c>USERPROFILE</c> to it in the child's
/// environment block makes <c>Environment.GetFolderPath(LocalApplicationData)</c> resolve
/// below it, which the script checked for each profile before marking it probed. The script
/// deletes the pool with its directory; nothing here deletes anything.
/// </summary>
internal sealed class PackagedProfile
{
    public const string Variable = "BRIOSA_PACKAGED_PROFILES";

    private PackagedProfile(string root) => Root = root;

    public string Root { get; }

    public string LocalApplicationData => Path.Combine(Root, "AppData", "Local");

    public static string? Pool =>
        Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } path && Directory.Exists(path) ? path : null;

    public static PackagedProfile Claim()
    {
        var pool = Pool ?? throw new InvalidOperationException(PackagedCli.SkipReason);
        foreach (var directory in Directory.GetDirectories(pool).Order(StringComparer.Ordinal))
        {
            if (!File.Exists(Path.Combine(directory, "probed")))
            {
                continue;
            }

            try
            {
                // Claimed once, by whichever case creates the marker first.
                using (new FileStream(Path.Combine(directory, "claimed"), FileMode.CreateNew, FileAccess.Write))
                {
                }

                return new PackagedProfile(directory);
            }
            catch (IOException) when (File.Exists(Path.Combine(directory, "claimed")))
            {
            }
        }

        throw new InvalidOperationException("No probed profile is left in " + Variable + ".");
    }
}

/// <summary>Runs the packaged executable once, as a command line, within a bound.</summary>
internal static class PackagedCli
{
    public const string Variable = "BRIOSA_PACKAGED_CLI";

    public const string SkipReason =
        "Set BRIOSA_PACKAGED_CLI to the Briosa.Cli.exe of an extracted package and BRIOSA_PACKAGED_PROFILES to a pool " +
        "of probed profiles; eng/Test-CliScenarios.ps1 does both.";

    public static readonly TimeSpan Bound = TimeSpan.FromSeconds(60);

    public static string? Executable =>
        Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } path && File.Exists(path) ? path : null;

    public static bool Available => Executable is not null && PackagedProfile.Pool is not null;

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

    public static Task<PackagedRun> RunAsync(PackagedProfile profile, FakeBriosaServer server, params string[] arguments) =>
        RunAsync(profile, server, (IEnumerable<string>)arguments);

    public static async Task<PackagedRun> RunAsync(PackagedProfile profile, FakeBriosaServer server, IEnumerable<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(server);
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
            PackagedChecks.AssertStrictJson(run.Output);
            var envelope = run.Envelope;
            Assert.Equal(CallOutcomeTests.EnvelopeMembers, envelope.Select(member => member.Key).ToArray());
            Assert.Equal(1, envelope["envelope_version"]!.GetValue<int>());
            Assert.Equal(run.ExitCode, envelope["exit_code"]!.GetValue<int>());
            PackagedChecks.AssertServer(envelope, server);
            if (envelope["command"]!.GetValue<string>() == "call")
            {
                Assert.Equal(CallOutcomeTests.ExecutionMembers, envelope["execution"]!.AsObject().Select(member => member.Key).ToArray());
            }

            // Exactly one value-free standard error line on failure, nothing on success.
            var outcome = envelope["outcome"]!.GetValue<string>();
            var expectedError = run.ExitCode == 0
                ? string.Empty
                : envelope["failure"] is { } failure
                    ? "briosa-cli: " + outcome + " (" + failure["diagnostic_code"]!.GetValue<string>() + ")" + Environment.NewLine
                    : "briosa-cli: " + outcome + Environment.NewLine;
            Assert.Equal(expectedError, run.StandardError);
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

/// <summary>The checks every packaged CLI run and tool result gets, as in Test-CliScenarios.ps1.</summary>
internal static class PackagedChecks
{
    /// <summary>
    /// The fake server's identity as it states it, every member, at its endpoint. It is
    /// verified, and the CLI works with it, only on major 4 at revision 1 or later.
    /// </summary>
    public static void AssertServer(JsonObject envelope, FakeBriosaServer server)
    {
        var info = server.ServerInfo;
        var rightMajor = info.Compatibility.Major == Wire.CompatibilityMajor;
        var supported = rightMajor && info.Compatibility.Revision >= 1;
        var problem = rightMajor ? "server-compatibility-revision-unsupported" : Wire.UnsupportedMajorCode;
        var expected = new JsonObject
        {
            ["briosa_version"] = info.Version.BriosaVersion,
            ["source_revision"] = info.Version.SourceRevision,
            ["protocol_package"] = "briosa",
            ["spatial_analyzer_target"] = Wire.Target,
            ["interop_fingerprint"] = info.Version.InteropFingerprint,
            ["compatibility"] = new JsonObject
            {
                ["major"] = info.Compatibility.Major,
                ["revision"] = info.Compatibility.Revision
            },
            ["expected_spatial_analyzer_target"] = Wire.Target,
            ["expected_compatibility_major"] = Wire.CompatibilityMajor,
            ["verified"] = supported,
            ["verification_problems"] = supported ? new JsonArray() : new JsonArray((JsonNode)problem),
            ["execution_supported"] = supported
        };
        Assert.Equal(expected.ToJsonString(), envelope["server"]?.ToJsonString());
        Assert.Equal(server.Endpoint, envelope["endpoint"]!.GetValue<string>());
    }

    /// <summary>
    /// Strict JSON: no trailing comma, comment or content after the value, and no member
    /// named twice in any object, which the parser would otherwise allow.
    /// </summary>
    public static void AssertStrictJson(string text)
    {
        using var document = JsonDocument.Parse(text, new JsonDocumentOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow
        });
        AssertNoMemberTwice(document.RootElement);
    }

    private static void AssertNoMemberTwice(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                {
                    Assert.True(names.Add(property.Name), "An object names the member '" + property.Name + "' twice.");
                    AssertNoMemberTwice(property.Value);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    AssertNoMemberTwice(item);
                }

                break;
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
/// whole, strict JSON-RPC 2.0 response or notification; a response must answer a request
/// this test sent, once, and a line that fails a check fails <see cref="CloseAsync"/> too,
/// whenever it came. Every request has one deadline, its write included, and the process
/// is always ended.
/// </summary>
internal sealed class PackagedMcp : IAsyncDisposable
{
    private readonly Process _process;
    private readonly FakeBriosaServer? _server;
    private readonly Task _reader;
    private readonly Task<string> _error;
    private readonly System.Threading.Channels.Channel<JsonObject> _messages =
        System.Threading.Channels.Channel.CreateUnbounded<JsonObject>();
    private readonly HashSet<long> _sent = [];
    private readonly HashSet<long> _unanswered = [];
    private readonly List<long> _answered = [];
    private readonly StringBuilder _errorText = new();
    private bool _disposed;

    private PackagedMcp(Process process, FakeBriosaServer? server)
    {
        _process = process;
        _server = server;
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

    /// <summary>Standard error is exactly these lines, each ended by its line break, and nothing else.</summary>
    public void AssertStandardError(params string[] lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        string text;
        lock (_errorText)
        {
            text = _errorText.ToString();
        }

        Assert.Equal(string.Concat(lines.Select(line => line + Environment.NewLine)), text);
    }

    /// <summary>
    /// Every line of standard error so far, blank ones included; a last line without its line
    /// break is kept as it is. For waiting on a line; <see cref="AssertStandardError"/> checks
    /// the whole stream.
    /// </summary>
    public IReadOnlyList<string> StandardErrorLines
    {
        get
        {
            string text;
            lock (_errorText)
            {
                text = _errorText.ToString();
            }

            if (text.Length == 0)
            {
                return [];
            }

            var lines = text.Split('\n').Select(line => line.EndsWith('\r') ? line[..^1] : line).ToList();
            if (lines[^1].Length == 0)
            {
                lines.RemoveAt(lines.Count - 1);
            }

            return lines;
        }
    }

    /// <summary>Starts the MCP server at the fake's endpoint, with any further options, for example a grant.</summary>
    public static PackagedMcp Start(FakeBriosaServer server, PackagedProfile profile, params string[] options)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(options);
        return new(Process.Start(PackagedCli.StartInfo(profile, ["mcp", "--endpoint", server.Endpoint, .. options]))!, server);
    }

    /// <summary>Reads another process as an MCP server, for the harness's own tests; it has no server to check.</summary>
    internal static PackagedMcp Attach(Process process) => new(process, null);

    public async Task SendAsync(string line, CancellationToken cancellationToken = default)
    {
        var message = JsonNode.Parse(line)!.AsObject();
        if (message["id"] is JsonValue id && message["method"] is not null)
        {
            Assert.True(_sent.Add(id.GetValue<long>()), "A request ID was used twice.");
        }

        // A server that does not read its standard input cannot hold the test past the deadline.
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bound.CancelAfter(PackagedCli.Bound);
        await _process.StandardInput.WriteAsync((line + "\n").AsMemory(), bound.Token).WaitAsync(bound.Token);
        await _process.StandardInput.FlushAsync(bound.Token).WaitAsync(bound.Token);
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
        // One deadline for the request, its write included.
        using var deadline = new CancellationTokenSource(PackagedCli.Bound);
        await SendAsync("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"" + method + "\",\"params\":" + parameters + "}",
            deadline.Token);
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

    /// <summary>
    /// One tool call, checked as Test-CliScenarios.ps1 checks one: its members, its two text
    /// blocks, and, unless the session refused it locally, the fake server's verified
    /// identity at its endpoint, on a session in the given state.
    /// </summary>
    public async Task<PackagedToolResult> ToolAsync(long id, string name, string arguments, bool expectServer = true,
        string session = "attached")
    {
        var result = await RequestAsync(id, "tools/call", "{\"name\":\"" + name + "\",\"arguments\":" + arguments + "}");
        var structured = result["structuredContent"]!.AsObject();
        Assert.Equal(McpWire.StructuredMembers, structured.Select(member => member.Key).ToArray());
        Assert.Equal(McpWire.McpMembers, structured["mcp"]!.AsObject().Select(member => member.Key).ToArray());
        Assert.Equal(1, structured["envelope_version"]!.GetValue<int>());
        var content = result["content"]!.AsArray();
        Assert.Equal(2, content.Count);
        Assert.All(content, block => Assert.Equal("text", block!["type"]!.GetValue<string>()));
        var texts = content.Select(block => block!["text"]!.GetValue<string>()).ToArray();
        Assert.Equal(structured["mcp"]!["notice"]!.GetValue<string>(), texts[0]);
        Assert.Equal(structured.ToJsonString(), JsonNode.Parse(texts[1])!.ToJsonString());
        Assert.Equal(name, structured["mcp"]!["tool"]!.GetValue<string>());
        var isError = result["isError"]?.GetValue<bool>() ?? false;
        Assert.Equal(isError, structured["mcp"]!["is_error"]!.GetValue<bool>());
        if (expectServer)
        {
            Assert.NotNull(_server);
            PackagedChecks.AssertServer(structured, _server);
            Assert.Equal(session, structured["mcp"]!["session"]!["state"]!.GetValue<string>());
            Assert.Equal(_server.Endpoint, structured["mcp"]!["session"]!["endpoint"]!.GetValue<string>());
        }
        else
        {
            Assert.Null(structured["server"]);
        }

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

    /// <summary>
    /// Closes standard input and returns the exit code; the process ends either way. Any line
    /// that failed its check, before or after the last response, fails this call.
    /// </summary>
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
            // To a request waiting for a message, and, by rethrowing, to CloseAsync.
            _messages.Writer.Complete(exception);
            throw;
        }
    }

    // A whole, strict JSON-RPC 2.0 response or notification, with no other member, as
    // ConvertFrom-McpLine in Test-CliScenarios.ps1 checks one.
    internal static JsonObject Check(string line)
    {
        Assert.StartsWith("{", line, StringComparison.Ordinal);
        PackagedChecks.AssertStrictJson(line);
        var message = JsonNode.Parse(line)!.AsObject();
        Assert.True(message["jsonrpc"] is JsonValue version && version.GetValueKind() == JsonValueKind.String &&
            version.GetValue<string>() == "2.0", "Not JSON-RPC 2.0: " + line);
        var members = string.Join(",", message.Select(member => member.Key).Order(StringComparer.Ordinal));
        switch (members)
        {
            case "jsonrpc,method" or "jsonrpc,method,params":
                Assert.True(message["method"] is JsonValue method && method.GetValueKind() == JsonValueKind.String,
                    "A notification whose method is not a string: " + line);
                Assert.True(members == "jsonrpc,method" || message["params"] is JsonObject,
                    "A notification whose params are not an object: " + line);
                break;
            case "id,jsonrpc,result":
                AssertIntegerId(message, line);
                Assert.True(message["result"] is JsonObject, "A response whose result is not an object: " + line);
                break;
            case "error,id,jsonrpc":
                AssertIntegerId(message, line);
                Assert.True(message["error"] is JsonObject error &&
                    string.Join(",", error.Select(member => member.Key).Order(StringComparer.Ordinal)) == "code,message" &&
                    error["code"] is JsonValue code && code.GetValueKind() == JsonValueKind.Number && code.TryGetValue<long>(out _) &&
                    error["message"] is JsonValue text && text.GetValueKind() == JsonValueKind.String,
                    "An error response of the wrong shape: " + line);
                break;
            default:
                Assert.Fail("Not a JSON-RPC response or notification: " + members);
                break;
        }

        return message;
    }

    private static void AssertIntegerId(JsonObject message, string line) =>
        Assert.True(message["id"] is JsonValue id && id.GetValueKind() == JsonValueKind.Number && id.TryGetValue<long>(out _),
            "A response whose id is not an integer: " + line);
}

/// <summary>
/// The packaged MCP harness's own checks, against scripted output rather than the packaged
/// executable: they run in every test run.
/// </summary>
public sealed class PackagedHarnessTests
{
    public static TheoryData<string> WrongLines() => new()
    {
        """{"jsonrpc":"2.0","method":"notifications/message",}""",
        """{"jsonrpc":"2.0","id":1,"result":{}} // comment""",
        """{"jsonrpc":"2.0","id":1,"result":{}}{}""",
        """{"jsonrpc":"2.0","method":7}""",
        """{"jsonrpc":"2.0","method":"notifications/message","params":[]}""",
        """{"jsonrpc":"2.0","id":"1","result":{}}""",
        """{"jsonrpc":"2.0","id":1.5,"result":{}}""",
        """{"jsonrpc":"2.0","id":1,"result":[]}""",
        """{"jsonrpc":"2.0","id":1,"error":{"code":1,"message":"x","data":{}}}""",
        """{"jsonrpc":"2.0","id":1,"error":{"code":"1","message":"x"}}""",
        """{"jsonrpc":"2.0","id":1,"id":2,"result":{}}""",
        """{"jsonrpc":"2.0","id":1,"result":{"a":1,"a":2}}""",
        """{"jsonrpc":"2.0","id":1}""",
        """{"jsonrpc":2.0,"id":1,"result":{}}"""
    };

    [Theory]
    [MemberData(nameof(WrongLines))]
    public void ALineThatIsNotStrictJsonRpcIsRefused(string line) =>
        Assert.ThrowsAny<Exception>(() => PackagedMcp.Check(line));

    [Fact]
    public void AResponseAndANotificationOfTheRightShapeAreAccepted()
    {
        Assert.Equal(1, PackagedMcp.Check("""{"jsonrpc":"2.0","id":1,"result":{}}""")["id"]!.GetValue<long>());
        Assert.Equal(1, PackagedMcp.Check("""{"jsonrpc":"2.0","id":1,"error":{"code":-32602,"message":"x"}}""")["id"]!.GetValue<long>());
        Assert.Equal("notifications/message",
            PackagedMcp.Check("""{"jsonrpc":"2.0","method":"notifications/message","params":{}}""")["method"]!.GetValue<string>());
    }

    [Fact]
    public async Task ALineThatFailsItsCheckAfterTheLastMessageFailsTheClose()
    {
        await using var mcp = await ScriptedAsync("""{"jsonrpc":"2.0","method":"notifications/message","params":{}}""" +
            "\r\nunexpected output\r\n", "");
        await Assert.ThrowsAnyAsync<Exception>(mcp.CloseAsync);
    }

    [Fact]
    public async Task AWellFormedTranscriptCloses()
    {
        await using var mcp = await ScriptedAsync("""{"jsonrpc":"2.0","method":"notifications/message","params":{}}""" +
            "\r\n", "");
        Assert.Equal(0, await mcp.CloseAsync());
    }

    public static TheoryData<string> NotStrictJson() => new()
    {
        """{"command":"status","outcome":"succeeded",}""",
        """{"command":"status","command":"call"}""",
        """{"data":{"result":{"a":1,"a":2}}}""",
        """{"warnings":[{"code":"x","code":"y"}]}"""
    };

    [Theory]
    [MemberData(nameof(NotStrictJson))]
    public void AnEnvelopeThatIsNotStrictJsonIsRefused(string text) =>
        Assert.ThrowsAny<Exception>(() => PackagedChecks.AssertStrictJson(text));

    [Fact]
    public void StrictJsonIsAccepted() =>
        PackagedChecks.AssertStrictJson("""{"command":"status","warnings":[{"code":"x"},{"code":"x"}],"data":{"a":{"b":1},"b":2}}""");

    [Fact]
    public async Task BlankStandardErrorLinesAreKept()
    {
        await using var mcp = await ScriptedAsync("", "\r\nbriosa-cli mcp: attached\r\n\r\n");
        Assert.Equal(0, await mcp.CloseAsync());
        Assert.Equal(["", "briosa-cli mcp: attached", ""], mcp.StandardErrorLines);
        Assert.ThrowsAny<Exception>(() => mcp.AssertStandardError("briosa-cli mcp: attached"));
        mcp.AssertStandardError("", "briosa-cli mcp: attached", "");
    }

    [Fact]
    public async Task StandardErrorWithoutItsLastLineBreakIsRefused()
    {
        await using var mcp = await ScriptedAsync("", "briosa-cli mcp: attached");
        Assert.Equal(0, await mcp.CloseAsync());
        Assert.ThrowsAny<Exception>(() => mcp.AssertStandardError("briosa-cli mcp: attached"));
    }

    [Fact]
    public async Task AScriptedChildThatDoesNotExitIsEndedWhenTheFixtureGivesUp()
    {
        var id = 0;
        var started = default(DateTime);
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => ScriptedAsync("", "", " & ping -n 30 127.0.0.1 >nul",
                TimeSpan.FromSeconds(1), process =>
                {
                    id = process.Id;
                    started = process.StartTime;
                }));
            Assert.NotEqual(0, id);
            Assert.False(IsRunning(id, started), "The scripted child was left running.");
        }
        finally
        {
            if (id != 0 && IsRunning(id, started))
            {
                using var survivor = Process.GetProcessById(id);
                survivor.Kill(entireProcessTree: true);
            }
        }
    }

    // The same process, by its ID and start time.
    private static bool IsRunning(int id, DateTime started)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return process.StartTime == started && !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    // A child that writes the given standard output and standard error, then runs the
    // command that follows, if any. A child that is not handed to the caller is ended here.
    private static async Task<PackagedMcp> ScriptedAsync(string output, string error, string then = "",
        TimeSpan? bound = null, Action<Process>? started = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), "briosa-packaged-harness-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "out.txt"), output);
            await File.WriteAllTextAsync(Path.Combine(directory, "err.txt"), error);
            var startInfo = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = directory
            };
            foreach (var argument in new[] { "/d", "/c", "type out.txt & type err.txt 1>&2" + then })
            {
                startInfo.ArgumentList.Add(argument);
            }

            var process = Process.Start(startInfo)!;
            PackagedMcp? mcp = null;
            var handedOver = false;
            try
            {
                mcp = PackagedMcp.Attach(process);
                started?.Invoke(process);
                // Once the child has exited it has read both files, and its output waits in the pipes.
                await process.WaitForExitAsync().WaitAsync(bound ?? PackagedCli.Bound);
                handedOver = true;
                return mcp;
            }
            finally
            {
                if (!handedOver)
                {
                    // Ends the child's whole tree and waits for it within a bound, then releases it.
                    if (mcp is not null)
                    {
                        await mcp.DisposeAsync();
                    }
                    else
                    {
                        process.Kill(entireProcessTree: true);
                        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                        process.Dispose();
                    }
                }
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
