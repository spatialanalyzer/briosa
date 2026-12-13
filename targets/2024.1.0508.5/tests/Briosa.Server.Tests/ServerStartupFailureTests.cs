using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Briosa.Server.Tests;

/// <summary>
/// A refused start of the real server exits 2 for invalid configuration and 3 for an
/// endpoint it cannot bind, writes one value-free line to standard error, logs a value-free
/// StartupFailed record whenever its logging settings are usable, and never reports ready.
/// </summary>
public sealed class ServerStartupFailureTests
{
    // Setting, configured value (which must not be echoed), text the line must name, and
    // whether the logging settings are usable when the value is refused.
    public static TheoryData<string, string, string, bool> MalformedSettings => new()
    {
        { "Briosa:Worker:MaxRetainedWorkMiB", "notanumber", "Briosa:Worker:MaxRetainedWorkMiB", true },
        { "Briosa:Worker:MaxRetainedWorkMiB", "4096", "Briosa:Worker:MaxRetainedWorkMiB", true },
        { "Briosa:Worker:ExecutionWatchdogTimeout", "thirtyseconds", "Briosa:Worker:ExecutionWatchdogTimeout", true },
        { "Briosa:Endpoint:Port", "70000", "Briosa:Endpoint:Port", true },
        { "Briosa:Endpoint:Address", "192.0.2.10", "Briosa:Endpoint:Address", true },
        { "Briosa:Security:Operations:Profile", "Read-Only", "Briosa:Security:Operations:Profile", true },
        { "Briosa:SpatialAnalyzer:InteractionMode", "silent", "Briosa:SpatialAnalyzer:InteractionMode", true },
        { "Briosa:Worker:ExecutablePath", @"C:\briosa-missing-worker-564\Briosa.Worker.exe", "Briosa:Worker:ExecutablePath", true },
        { "Briosa:Desktop:Mode", "Sometimes", "desktop mode", false },
        { "Briosa:Telemetry:SampleRatio", "ratio-abc", "observability", false },
        { "Logging:CaptureScopes", "not-a-boolean", "observability", false },
        { "Logging:Console:LogLevel:Default", "not-a-level", "observability", false },
        { "Logging:LogLevel:Briosa.Server.*.*", "Warning", "observability", false }
    };

    [Theory]
    [MemberData(nameof(MalformedSettings))]
    public async Task MalformedSettingRefusesStartupWithExitCodeTwo(string key, string value, string named, bool logged)
    {
        var directory = Directory.CreateTempSubdirectory("briosa-564-");
        try
        {
            var logs = Path.Combine(directory.FullName, "logs");
            // The setting under test comes last, so it replaces the harness's own value.
            var run = await InertServerProcess.RunToExitAsync(InertServerProcess.StartInfo(
                $"--Briosa:Endpoint:Port={InertServerProcess.ReserveLoopbackPort()}",
                "--Briosa:Desktop:Mode=Disabled",
                $"--Briosa:Logging:File:Directory={logs}",
                $"--{key}={value}")).ConfigureAwait(true);

            Assert.Equal(2, run.ExitCode);
            var line = AssertOneValueFreeLine(run, value);
            Assert.Contains(named, line, StringComparison.Ordinal);
            var events = InertServerProcess.ReadEvents(logs, rejectedValue: value);
            AssertNeverReady(events);
            if (logged)
                Assert.Contains(events, record => record is ("StartupFailed", "InvalidConfiguration"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("malformed")]
    [InlineData("locked")]
    [InlineData("missing")]
    [InlineData("DOTNET_CONTENTROOT")]
    [InlineData("ASPNETCORE_CONTENTROOT")]
    public async Task UnreadableConfigurationRefusesStartupWithExitCodeTwo(string reason)
    {
        var directory = Directory.CreateTempSubdirectory("briosa-564-");
        try
        {
            var config = Path.Combine(directory.FullName, "appsettings.json");
            if (reason == "malformed")
                await File.WriteAllTextAsync(config, "{ \"Briosa\": ").ConfigureAwait(true);
            using var held = reason == "locked" ? File.Open(config, FileMode.Create, FileAccess.Write, FileShare.None) : null;
            var root = reason is "malformed" or "locked" ? directory.FullName : Path.Combine(directory.FullName, "missing");
            var start = InertServerProcess.StartInfo(
                $"--Briosa:Endpoint:Port={InertServerProcess.ReserveLoopbackPort()}",
                "--Briosa:Desktop:Mode=Disabled",
                "--Briosa:Logging:File:Enabled=false");
            if (reason is "DOTNET_CONTENTROOT" or "ASPNETCORE_CONTENTROOT") start.Environment[reason] = root;
            else start.ArgumentList.Add($"--contentRoot={root}");
            var run = await InertServerProcess.RunToExitAsync(start).ConfigureAwait(true);

            Assert.Equal(2, run.ExitCode);
            Assert.Equal("Invalid Briosa server configuration.", AssertOneValueFreeLine(run, directory.FullName));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("--hostBuilder:reloadConfigOnChange=bad-host-flag", "bad-host-flag")]
    [InlineData("-unknown-host-flag=bad-switch", "bad-switch")]
    [InlineData("--Logging:LogLevel:Briosa.Server.Test=Debug,Information", "Debug,Information")]
    [InlineData("--Logging:Console:LogLevel:Default=Information,Warning", "Information,Warning")]
    [InlineData("--Logging:Console:LogLevel:Default=123456789", "123456789")]
    [InlineData("--Logging:LogLevel:Default=", "Default=")]
    [InlineData("--Logging:LogLevel:Microsoft:AspNetCore=invalid-nested-level", "invalid-nested-level")]
    [InlineData("--Logging:Console:LogLevel:Microsoft:AspNetCore=Information,Warning", "Information,Warning")]
    [InlineData("--Logging:LogLevel:Briosa*:Server*=Warning", "Briosa*:Server*")]
    public async Task InvalidHostSettingIsRefusedBeforeBinding(string argument, string rejectedValue)
    {
        using var occupant = new TcpListener(IPAddress.Loopback, 0);
        occupant.Start();
        var port = ((IPEndPoint)occupant.LocalEndpoint).Port;
        var run = await InertServerProcess.RunToExitAsync(InertServerProcess.StartInfo(
            $"--Briosa:Endpoint:Port={port}",
            "--Briosa:Desktop:Mode=Disabled",
            "--Briosa:Logging:File:Enabled=false",
            argument)).ConfigureAwait(true);

        Assert.Equal(2, run.ExitCode);
        AssertOneValueFreeLine(run, rejectedValue);
    }

    [Theory]
    [InlineData("Information")]
    [InlineData("Critical")]
    [InlineData("None")]
    public async Task OccupiedEndpointRefusesStartupWithExitCodeThreeAndNeverReportsReady(string minimumLevel)
    {
        var directory = Directory.CreateTempSubdirectory("briosa-564-");
        using var occupant = new TcpListener(IPAddress.Loopback, 0);
        occupant.Start();
        try
        {
            var port = ((IPEndPoint)occupant.LocalEndpoint).Port;
            var logs = Path.Combine(directory.FullName, "logs");
            var run = await InertServerProcess.RunToExitAsync(InertServerProcess.StartInfo(
                $"--Briosa:Endpoint:Port={port}",
                "--Briosa:Desktop:Mode=Disabled",
                $"--Logging:LogLevel:Default={minimumLevel}",
                $"--Briosa:Logging:File:Directory={logs}")).ConfigureAwait(true);

            Assert.Equal(3, run.ExitCode);
            var line = AssertOneValueFreeLine(run, port.ToString(CultureInfo.InvariantCulture));
            Assert.Contains("Briosa:Endpoint:Port", line, StringComparison.Ordinal);
            var events = InertServerProcess.ReadEvents(logs);
            AssertNeverReady(events);
            var refusal = Assert.Single(events, record => record.Name == "StartupFailed");
            Assert.Equal("EndpointBindFailed", refusal.StartupFailure);
        }
        finally
        {
            occupant.Stop();
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ControlPlaneReadyIsLoggedOnlyWithTheListeningEndpoint()
    {
        var directory = Directory.CreateTempSubdirectory("briosa-564-");
        try
        {
            var logs = Path.Combine(directory.FullName, "logs");
            var port = InertServerProcess.ReserveLoopbackPort();
            using var server = System.Diagnostics.Process.Start(InertServerProcess.StartInfo(
                $"--Briosa:Endpoint:Port={port}",
                "--Briosa:Desktop:Mode=Disabled",
                "--Briosa:Logging:ConsoleEnabled=false",
                "--Logging:LogLevel:Briosa.*.Unused=Warning",
                "--Logging:Console:LogLevel:Default=",
                "--Logging:Console:LogLevel:Microsoft:Unused=",
                "--Logging:LogLevel:Microsoft:AspNetCore=Warning",
                "--Logging:Console:LogLevel:Microsoft:AspNetCore=Information",
                $"--Briosa:Logging:File:Directory={logs}"))!;
            var output = server.StandardOutput.ReadToEndAsync();
            var error = server.StandardError.ReadToEndAsync();
            try
            {
                using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                IReadOnlyList<(string Name, string? StartupFailure)> events = [];
                while (!events.Any(record => record.Name == "EndpointListening"))
                {
                    Assert.False(server.HasExited, "The server exited during startup.");
                    await Task.Delay(100, bound.Token).ConfigureAwait(true);
                    events = InertServerProcess.ReadEvents(logs);
                }

                var names = events.Select(record => record.Name).ToList();
                Assert.Single(names, name => name == "ControlPlaneReady");
                Assert.True(names.IndexOf("ControlPlaneReady") < names.IndexOf("EndpointListening"));
                Assert.DoesNotContain("StartupFailed", names);
            }
            finally
            {
                // Only the process this test started.
                if (!server.HasExited) server.Kill(entireProcessTree: true);
                await server.WaitForExitAsync().ConfigureAwait(true);
                await Task.WhenAll(output, error).ConfigureAwait(true);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string AssertOneValueFreeLine(InertServerRun run, string value)
    {
        var lines = run.StandardError.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var line = Assert.Single(lines);
        Assert.DoesNotContain(value, line, StringComparison.Ordinal);
        Assert.DoesNotContain(System.Text.Json.JsonSerializer.Serialize(value), run.StandardOutput, StringComparison.Ordinal);
        if (!int.TryParse(value, CultureInfo.InvariantCulture, out _))
            Assert.DoesNotContain(value, run.StandardOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("Exception", run.StandardError, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", run.StandardError, StringComparison.Ordinal);
        Assert.DoesNotContain("Unhandled", run.StandardOutput, StringComparison.Ordinal);
        return line;
    }

    private static void AssertNeverReady(IReadOnlyList<(string Name, string? StartupFailure)> events)
    {
        Assert.DoesNotContain(events, record => record.Name is "ControlPlaneReady" or "EndpointListening");
    }
}
