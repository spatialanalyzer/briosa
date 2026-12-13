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
        { "Briosa:Telemetry:SampleRatio", "ratio-abc", "observability", false }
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
            var events = InertServerProcess.ReadEvents(logs);
            AssertNeverReady(events);
            if (logged)
                Assert.Contains(events, record => record is ("StartupFailed", "InvalidConfiguration"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task UnreadableConfigurationFileRefusesStartupWithExitCodeTwo()
    {
        var directory = Directory.CreateTempSubdirectory("briosa-564-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "appsettings.json"), "{ \"Briosa\": ").ConfigureAwait(true);
            var run = await InertServerProcess.RunToExitAsync(InertServerProcess.StartInfo(
                $"--contentRoot={directory.FullName}",
                $"--Briosa:Endpoint:Port={InertServerProcess.ReserveLoopbackPort()}",
                "--Briosa:Desktop:Mode=Disabled",
                "--Briosa:Logging:File:Enabled=false")).ConfigureAwait(true);

            Assert.Equal(2, run.ExitCode);
            Assert.Equal("Invalid Briosa server configuration.", AssertOneValueFreeLine(run, directory.FullName));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task OccupiedEndpointRefusesStartupWithExitCodeThreeAndNeverReportsReady()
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
                $"--Briosa:Logging:File:Directory={logs}")).ConfigureAwait(true);

            Assert.Equal(3, run.ExitCode);
            var line = AssertOneValueFreeLine(run, port.ToString(CultureInfo.InvariantCulture));
            Assert.Contains("Briosa:Endpoint:Port", line, StringComparison.Ordinal);
            var events = InertServerProcess.ReadEvents(logs);
            AssertNeverReady(events);
            Assert.Contains(events, record => record is ("StartupFailed", "EndpointBindFailed"));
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
