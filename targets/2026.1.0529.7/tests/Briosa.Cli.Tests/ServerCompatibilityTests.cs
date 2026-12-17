using System.Text.Json.Nodes;
using static Briosa.Cli.Tests.SdkLifecycleCommandTests;

namespace Briosa.Cli.Tests;

/// <summary>
/// The CLI works with servers for its exact SpatialAnalyzer target and protocol package,
/// from Server 0.14.0 on. Every earlier release is refused after the first discovery
/// read, whatever the command and whatever was granted, and a server the CLI works with
/// gets every command and full detail from its first supported revision.
/// </summary>
public sealed class ServerCompatibilityTests
{
    internal const string GetServerInfo = "/briosa.DiscoveryService/GetServerInfo";
    internal const string ListCapabilities = "/briosa.DiscoveryService/ListCapabilities";

    // What an earlier CLI said about a server it only partly worked with.
    internal static readonly string[] EarlierServerWarnings =
    [
        "server-predates-caller-restriction", "server-predates-request-options", "mp-step-not-reported",
        "request-options-not-described"
    ];

    /// <summary>
    /// Earlier releases that declare compatibility, starting at Server 0.7.0.
    /// The missing-field case covers releases that predate that declaration.
    /// </summary>
    public static TheoryData<string, uint, uint> EarlierReleases() => new()
    {
        { "0.7.0", 1u, 0u },
        { "0.8.0", 1u, 0u },
        { "0.9.0", 2u, 0u },
        { "0.9.1", 2u, 0u },
        { "0.9.2", 2u, 0u },
        { "0.10.0", 3u, 0u },
        { "0.10.1", 3u, 1u },
        { "0.10.2", 3u, 2u },
        { "0.11.0", 3u, 2u },
        { "0.12.0", 3u, 3u },
        { "0.13.0", 3u, 3u },
        { "0.13.1", 3u, 3u },
        { "0.14.0-dev.2", 4u, 0u }
    };

    /// <summary>
    /// Server 0.14.0, the first release the CLI works with, and later revisions of the
    /// same compatibility major. Later rows stand for releases to come.
    /// </summary>
    public static TheoryData<string, uint> SupportedRevisions() => new()
    {
        { "0.14.0", 1u },
        { "0.14.1", 2u },
        { "0.15.0", 7u },
        { "0.99.0", uint.MaxValue }
    };

    [Theory]
    [MemberData(nameof(EarlierReleases))]
    public async Task AnEarlierReleaseIsRefusedByEveryCommandAfterOneDiscoveryRead(string version, uint major, uint revision)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.ServerInfo = Release(version, major, revision);

        await AssertEveryCommandRefusedAsync(server,
            major == 4 ? "server-compatibility-revision-unsupported" : Wire.UnsupportedMajorCode);
    }

    // A major this build does not know is refused whichever way it differs. Nothing
    // about a later major is assumed.
    [Theory]
    [InlineData(0u)]
    [InlineData(5u)]
    [InlineData(uint.MaxValue)]
    public async Task AnyOtherCompatibilityMajorIsRefusedTheSameWay(uint major)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.ServerInfo = Release("0.99.0", major, 0);

        await AssertEveryCommandRefusedAsync(server, Wire.UnsupportedMajorCode);
    }

    public static TheoryData<string, string> OtherServers() => new()
    {
        { "target", "server-target-mismatch" },
        { "package", "server-protocol-package-mismatch" },
        { "missing", "server-compatibility-missing" }
    };

    [Theory]
    [MemberData(nameof(OtherServers))]
    public async Task ACurrentServerForAnotherTargetOrPackageIsRefusedByEveryCommand(string change, string code)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var info = Release("0.14.0", Wire.CompatibilityMajor, 1);
        switch (change)
        {
            case "target":
                info.Version.SpatialAnalyzerTarget = Wire.OtherTarget;
                break;
            case "package":
                info.Version.ProtocolPackage = "other";
                break;
            default:
                info.Compatibility = null;
                break;
        }

        server.ServerInfo = info;

        await AssertEveryCommandRefusedAsync(server, code);
    }

    [Theory]
    [MemberData(nameof(SupportedRevisions))]
    public async Task AServerFromTheFirstSupportedReleaseOnGetsEveryCommandAndFullDetail(string version, uint revision)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.ServerInfo = Release(version, Wire.CompatibilityMajor, revision);
        var sdk = State();
        server.Reply = call => call.Path switch
        {
            CallOutcomeTests.Method => FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2)),
            Read => SdkRead(sdk),
            App => ApplicationRead(),
            Stop => FakeReply.Ok(new StopSpatialAnalyzerSdkResponse { State = sdk = State(SpatialAnalyzerSdkState.Stopped) }),
            _ => throw new InvalidOperationException("Unexpected method.")
        };
        string[] endpoint = ["--endpoint", server.Endpoint];

        var status = await CliRun.RunAsync(["status", .. endpoint]);
        var categories = await CliRun.RunAsync(["ops", "categories", .. endpoint]);
        var search = await CliRun.RunAsync(["ops", "search", "--query", "get working directory", .. endpoint]);
        var describe = await CliRun.RunAsync(["ops", "describe", "file_operations.get_working_directory", .. endpoint]);
        var call = await CliRun.RunAsync(CallOutcomeTests.CallArguments(server));
        var lifecycle = await CliRun.RunAsync(["lifecycle", "status", .. endpoint]);
        var stop = await CliRun.RunAsync(Arguments("stop-spatial-analyzer-sdk", server, 7));

        foreach (var run in new[] { status, categories, search, describe, call, lifecycle, stop })
        {
            Assert.Equal(0, run.ExitCode);
            Assert.Equal("succeeded", run.Outcome);
            var reported = run.Envelope["server"]!;
            Assert.True(reported["verified"]!.GetValue<bool>());
            Assert.True(reported["execution_supported"]!.GetValue<bool>());
            Assert.Empty(reported["verification_problems"]!.AsArray());
            Assert.Equal(Wire.CompatibilityMajor, reported["expected_compatibility_major"]!.GetValue<uint>());
            Assert.Equal(Wire.CompatibilityMajor, reported["compatibility"]!["major"]!.GetValue<uint>());
            Assert.Equal(revision, reported["compatibility"]!["revision"]!.GetValue<uint>());
            Assert.Equal(version, reported["briosa_version"]!.GetValue<string>());
            Assert.DoesNotContain(CallOutcomeTests.Warnings(run), warning => EarlierServerWarnings.Contains(warning));
            Assert.DoesNotContain(CallOutcomeTests.Guidance(run), text => text == Wire.IncompatibleServerGuidance);
            // Nothing the CLI says to a server it works with is about an earlier one.
            Assert.DoesNotContain("Server 0.1", run.StandardOutput, StringComparison.Ordinal);
        }

        Assert.Empty(CallOutcomeTests.Warnings(status));
        Assert.True(status.Data["call_available"]!.GetValue<bool>());
        var found = Assert.Single(search.Data["operations"]!.AsArray());
        Assert.Equal("file_operations.get_working_directory", found!["operation_id"]!.GetValue<string>());
        Assert.Equal("Get Working Directory", found["mp_step"]!.GetValue<string>());
        Assert.Empty(CallOutcomeTests.Warnings(search));
        Assert.True(describe.Data["operation"]!["served_by_call"]!.GetValue<bool>());
        Assert.Equal("Get Working Directory", describe.Data["operation"]!["mp_step"]!.GetValue<string>());
        Assert.True(describe.Data["request_options"]!["described"]!.GetValue<bool>());
        Assert.NotNull(describe.Data["request_options"]!["options"]);
        Assert.True(call.Execution["request_sent"]!.GetValue<bool>());
        Assert.Equal(Wire.ReadOnlyRestriction, call.Execution["caller_restriction"]!.GetValue<string>());
        var operation = Assert.Single(server.Calls, received => received.Path == CallOutcomeTests.Method);
        Assert.Equal([Wire.ReadOnlyRestriction], operation.RestrictionValues);
        Assert.False(operation.BinaryRestrictionPresent);
        Assert.NotNull(lifecycle.Data["sdk_state"]);
        Assert.NotNull(lifecycle.Data["spatial_analyzer_state"]);
        Assert.True(RequestSent(stop));
        Assert.Single(server.Calls, received => received.Path == Stop);
    }

    [Fact]
    public async Task VersionAndHelpNameTheServersThisCliWorksWith()
    {
        var version = await CliRun.RunAsync(["version"]);
        var help = await CliRun.RunAsync(["help"]);

        Assert.Equal(0, version.ExitCode);
        Assert.Equal(Wire.CompatibilityMajor, version.Data["compatibility_major"]!.GetValue<uint>());
        // The first revision with TCP item fields is 4.1.
        Assert.Equal(1u, version.Data["minimum_revision_for_call"]!.GetValue<uint>());
        var usage = help.Data["usage"]!.AsArray().Select(line => line!.GetValue<string>()).ToArray();
        Assert.Contains("Commands that contact a Briosa server work with " + Wire.ServerVersions + ".", usage);
        // That line alone names a server release.
        Assert.Single(usage, line => line.Contains("Server 0.", StringComparison.Ordinal));
    }

    /// <summary>The fake's server info as a given release states it.</summary>
    internal static GetServerInfoResponse Release(string version, uint major, uint revision)
    {
        var info = FakeBriosaServer.DefaultServerInfo();
        info.Version.BriosaVersion = version;
        info.Compatibility = new CompatibilityContract { Major = major, Revision = revision };
        return info;
    }

    /// <summary>
    /// Every command that contacts a server, each with the grant and the arguments that
    /// would let it send its request to a server the CLI works with.
    /// </summary>
    internal static IReadOnlyList<string[]> EveryServerCommand(FakeBriosaServer server)
    {
        string[] endpoint = ["--endpoint", server.Endpoint];
        return
        [
            ["status", .. endpoint],
            ["ops", "categories", .. endpoint],
            ["ops", "search", "--query", "working", "--include-denied", .. endpoint],
            ["ops", "describe", "file_operations.get_working_directory", .. endpoint],
            CallOutcomeTests.CallArguments(server),
            ["lifecycle", "status", .. endpoint],
            Arguments("start-spatial-analyzer-sdk", server),
            Arguments("connect-to-spatial-analyzer", server, 7),
            Arguments("reconnect-to-spatial-analyzer", server, 7),
            Arguments("recover-spatial-analyzer-sdk", server, 7),
            Arguments("stop-spatial-analyzer-sdk", server, 7),
            ApplicationLifecycleCommandTests.Arguments(ApplicationLifecycleCommandTests.LaunchCommand, server),
            ApplicationLifecycleCommandTests.Arguments(ApplicationLifecycleCommandTests.CloseCommand, server,
                "--expected-application-generation", "1")
        ];
    }

    private static async Task AssertEveryCommandRefusedAsync(FakeBriosaServer server, string code)
    {
        var commands = EveryServerCommand(server);
        foreach (var arguments in commands)
        {
            AssertRefused(await CliRun.RunAsync(arguments), server, code);
        }

        // One discovery read for each command and nothing else. No listing, operation,
        // lifecycle read or lifecycle change follows it, with or without its grant.
        Assert.Equal(Enumerable.Repeat(GetServerInfo, commands.Count), server.Calls.Select(call => call.Path));
        Assert.All(server.Calls, call => Assert.Empty(call.RestrictionValues));
    }

    private static void AssertRefused(CliRun run, FakeBriosaServer server, string code)
    {
        var command = run.Envelope["command"]!.GetValue<string>();
        Assert.Equal(5, run.ExitCode);
        Assert.Equal("server_incompatible", run.Outcome);
        Assert.Equal(code, run.DiagnosticCode);
        Assert.Equal("cli", run.Envelope["failure"]!["source"]!.GetValue<string>());
        Assert.Equal("briosa-cli: server_incompatible (" + code + ")" + Environment.NewLine, run.StandardError);
        Assert.Equal(GetServerInfo, run.Envelope["transport"]!["method"]!.GetValue<string>());
        Assert.Equal("OK", run.Envelope["transport"]!["status"]!.GetValue<string>());

        // The server's own claims as it made them, beside what this build expects.
        var info = server.ServerInfo;
        var reported = run.Envelope["server"]!;
        Assert.Equal(info.Version.BriosaVersion, reported["briosa_version"]!.GetValue<string>());
        Assert.Equal(info.Version.SpatialAnalyzerTarget, reported["spatial_analyzer_target"]!.GetValue<string>());
        Assert.Equal(info.Version.ProtocolPackage, reported["protocol_package"]!.GetValue<string>());
        if (info.Compatibility is null)
        {
            Assert.Null(reported["compatibility"]);
        }
        else
        {
            Assert.Equal(info.Compatibility.Major, reported["compatibility"]!["major"]!.GetValue<uint>());
            Assert.Equal(info.Compatibility.Revision, reported["compatibility"]!["revision"]!.GetValue<uint>());
        }

        Assert.Equal(Wire.Target, reported["expected_spatial_analyzer_target"]!.GetValue<string>());
        Assert.Equal(Wire.CompatibilityMajor, reported["expected_compatibility_major"]!.GetValue<uint>());
        Assert.False(reported["verified"]!.GetValue<bool>());
        Assert.False(reported["execution_supported"]!.GetValue<bool>());
        Assert.Equal([code], reported["verification_problems"]!.AsArray().Select(problem => problem!.GetValue<string>()));
        Assert.Empty(CallOutcomeTests.Warnings(run));
        Assert.Equal([Wire.IncompatibleServerGuidance], CallOutcomeTests.Guidance(run));

        if (command == "call")
        {
            Assert.False(run.Execution["request_sent"]!.GetValue<bool>());
            Assert.Null(run.Execution["caller_restriction"]);
        }
        else
        {
            Assert.Null(run.Envelope["execution"]);
        }

        if (command.StartsWith("lifecycle ", StringComparison.Ordinal))
        {
            Assert.Equal([GetServerInfo], run.Data["grpc_requests"]!.AsArray()
                .Select(request => request!["method"]!.GetValue<string>()));
            Assert.Null(run.Data["sdk_state"]);
            Assert.Null(run.Data["spatial_analyzer_state"]);
            if (command != "lifecycle status")
            {
                Assert.False(RequestSent(run));
                Assert.NotEmpty(run.Data["allowed"]!.AsArray());
            }
        }
    }
}
