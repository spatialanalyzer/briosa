using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Briosa.Desktop;

namespace Briosa.Server.Tests;

/// <summary>
/// Control Center keeps a refused start's reason. The exit records come from their real
/// producers: the current server, started inert with a profile of its own, and the Clean-only
/// record that earlier servers wrote. No test reads or writes the real per-user desktop store.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Tests retain xUnit synchronization behavior.")]
public sealed class DesktopStartupFailureTests
{
    private const string InvalidConfiguration = "Server startup failed · invalid configuration";
    private const string EndpointUnavailable = "Server startup failed · endpoint unavailable";

    [Theory]
    [InlineData(2, InvalidConfiguration)]
    [InlineData(3, EndpointUnavailable)]
    public async Task MonitorKeepsTheReasonARefusedServerRecorded(int exitCode, string heading)
    {
        using var profile = TestProfile.Create();
        using var occupant = new TcpListener(IPAddress.Loopback, 0);
        occupant.Start();
        var instance = DesktopProtocol.NewInstance();
        var start = InertServerProcess.StartInfo(
            $"--Briosa:Endpoint:Port={(exitCode == 3 ? ((IPEndPoint)occupant.LocalEndpoint).Port : InertServerProcess.ReserveLoopbackPort())}",
            $"--Briosa:Logging:File:Directory={profile.Logs}",
            exitCode == 2 ? "--Briosa:Worker:MaxRetainedWorkMiB=notanumber" : "--Briosa:Worker:MaxRetainedWorkMiB=32");
        // An owned launch records its exit; this test holds no ownership receipt, so it only monitors.
        start.Environment[DesktopProtocol.ModeVariable] = "Owned";
        start.Environment[DesktopProtocol.InstanceVariable] = instance;
        start.Environment[DesktopProtocol.CredentialVariable] = DesktopProtocol.NewCredential();
        profile.ApplyTo(start);

        var run = await InertServerProcess.RunToExitAsync(start);
        occupant.Stop();

        Assert.Equal(exitCode, run.ExitCode);
        using (var record = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(profile.Store, instance + ".exit.json"))))
        {
            Assert.False(record.RootElement.GetProperty("Clean").GetBoolean());
            Assert.Equal(exitCode, record.RootElement.GetProperty("ExitCode").GetInt32());
        }
        using var monitor = new DesktopSession(AppContext.BaseDirectory, instance);
        await ObserveLikeTheWindowAsync(monitor);
        Assert.Equal(heading, monitor.State.Heading);
        AssertNoRefreshAdvice(monitor);
    }

    [Theory]
    [InlineData(false, "Server startup or shutdown failed", "Check the server log")]
    [InlineData(true, "Server exited", "Start the API host")]
    public async Task MonitorKeepsAnEarlierServersCleanOnlyRecord(bool clean, string heading, string guidance)
    {
        using var profile = TestProfile.Create();
        var instance = DesktopProtocol.NewInstance();
        Directory.CreateDirectory(profile.Store);
        // Exactly what Server 0.13.0 and earlier wrote: no reason, only Clean.
        await File.WriteAllTextAsync(Path.Combine(profile.Store, instance + ".exit.json"),
            JsonSerializer.Serialize(new { Instance = instance, Clean = clean }));

        using var monitor = new DesktopSession(AppContext.BaseDirectory, instance);
        await ObserveLikeTheWindowAsync(monitor);

        Assert.Equal(heading, monitor.State.Heading);
        Assert.Contains(guidance, monitor.State.Guidance, StringComparison.Ordinal);
        AssertNoRefreshAdvice(monitor);
    }

    [Fact]
    public async Task ReattachedServerExitUsesItsRecordWhenTheProcessHandleWasReleased()
    {
        using var profile = TestProfile.Create();
        var instance = DesktopProtocol.NewInstance();
        var start = InertServerProcess.StartInfo(
            $"--Briosa:Endpoint:Port={InertServerProcess.ReserveLoopbackPort()}",
            "--Briosa:Desktop:Mode=Disabled", "--Briosa:Logging:File:Enabled=false");
        DesktopStore.SaveOwnership(new(instance, DesktopProtocol.NewCredential()));
        using var reattached = new DesktopSession(AppContext.BaseDirectory, instance);
        using (var server = Process.Start(start)!)
        {
            try
            {
                DesktopStore.Register(new(instance, AppContext.BaseDirectory, server.Id,
                    server.StartTime.ToUniversalTime().Ticks));
                // Stop acquires the process by ID before its status request is cancelled.
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    reattached.StopAsync(new CancellationToken(canceled: true)));
            }
            finally
            {
                if (!server.HasExited) server.Kill();
                await server.WaitForExitAsync();
            }
        }
        DesktopStore.MarkExit(instance, clean: false, exitCode: 3);
        Assert.True(reattached.ReconcileExit());
        Assert.Equal(EndpointUnavailable, reattached.State.Heading);
        AssertNoRefreshAdvice(reattached);
    }

    [Theory]
    [InlineData(2, InvalidConfiguration)]
    [InlineData(3, EndpointUnavailable)]
    public async Task OwnedStartReportsTheExitCodeOfTheRefusedServer(int exitCode, string heading)
    {
        using var profile = TestProfile.Create();
        using var occupant = new TcpListener(IPAddress.Loopback, 0);
        occupant.Start();
        var port = ((IPEndPoint)occupant.LocalEndpoint).Port;
        using var session = new DesktopSession(AppContext.BaseDirectory)
        {
            ConfigureServerLaunch = start =>
            {
                InertServerProcess.RemoveInheritedSettings(start, keepDesktopOwnership: true);
                profile.ApplyTo(start);
                start.Environment["Briosa__Logging__File__Directory"] = profile.Logs;
                if (exitCode == 2) start.Environment["Briosa__Security__Operations__Profile"] = "Read-Only";
                else start.Environment["Briosa__Endpoint__Port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        };

        await Assert.ThrowsAsync<IOException>(() => session.StartAsync(CancellationToken.None));
        occupant.Stop();

        Assert.False(session.HasServer);
        // A refused configuration stops the server before its private channel ever answers.
        if (exitCode == 2) Assert.Null(session.State.ObservedAt);
        Assert.Equal(heading, session.State.Heading);
        AssertNoRefreshAdvice(session);
        Assert.Empty(Directory.GetFiles(profile.Store, "*.owner.json"));
    }

    [Fact]
    public async Task PipeTimeoutDuringOwnedStartupStillObservesTheRefusedExit()
    {
        int observations = 0;
        int exitChecks = 0;
        var failure = await Assert.ThrowsAsync<IOException>(() => DesktopSession.WaitForOwnedStartupAsync(
            () => ++exitChecks == 2,
            _ =>
            {
                observations++;
                return Task.FromException<bool>(new TimeoutException());
            }, CancellationToken.None));

        Assert.Equal("Server exited during startup.", failure.Message);
        Assert.Equal(2, exitChecks);
        Assert.Equal(1, observations);
    }

    [Fact]
    public async Task PipeTimeoutDuringOwnedStartupAllowsAReadyObservationWithinTheSameBudget()
    {
        var tokens = new List<CancellationToken>();
        await DesktopSession.WaitForOwnedStartupAsync(
            () => false,
            token =>
            {
                tokens.Add(token);
                return tokens.Count == 1 ? Task.FromException<bool>(new TimeoutException()) : Task.FromResult(true);
            }, CancellationToken.None);

        Assert.Equal(2, tokens.Count);
        Assert.True(tokens[0].CanBeCanceled);
        Assert.Equal(tokens[0], tokens[1]);
    }

    [Fact]
    public async Task CallerCancellationDuringATimedOutObservationEndsTheStartupWait()
    {
        using var cancellation = new CancellationTokenSource();
        int observations = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DesktopSession.WaitForOwnedStartupAsync(
            () => false,
            async token =>
            {
                observations++;
                await cancellation.CancelAsync();
                Assert.True(token.IsCancellationRequested);
                throw new TimeoutException();
            }, cancellation.Token));

        Assert.Equal(1, observations);
    }

    [Fact]
    public async Task CallerCancellationWinsWhenTheReadyObservationArrivesLate()
    {
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DesktopSession.WaitForOwnedStartupAsync(
            () => false,
            async _ =>
            {
                await cancellation.CancelAsync();
                return true;
            }, cancellation.Token));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task FinalObservationCannotHideARefusedExitOrExtendTheStartupBudget(bool exited, bool ready)
    {
        var clock = new HeartbeatTestClock();
        int observations = 0;
        var wait = DesktopSession.WaitForOwnedStartupAsync(
            () => exited && observations == 2,
            token =>
            {
                if (++observations == 1)
                {
                    clock.Advance(TimeSpan.FromSeconds(10));
                    return Task.FromException<bool>(new TimeoutException());
                }

                // The first observation and the polling interval used 10.15 seconds.
                clock.Advance(TimeSpan.FromMilliseconds(9850));
                Assert.True(token.IsCancellationRequested);
                return ready ? Task.FromResult(true) : Task.FromCanceled<bool>(token);
            }, CancellationToken.None, clock);
        clock.Advance(TimeSpan.FromMilliseconds(150));

        if (exited) await Assert.ThrowsAsync<IOException>(() => wait);
        else await Assert.ThrowsAsync<TimeoutException>(() => wait);
        Assert.Equal(2, observations);
        Assert.Equal(TimeSpan.FromSeconds(20), clock.GetElapsedTime(0));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartupDeadlineDuringPollingDelayStillChecksTheProcess(bool exited)
    {
        var clock = new HeartbeatTestClock();
        int observations = 0;
        var wait = DesktopSession.WaitForOwnedStartupAsync(
            () => exited && observations > 0,
            _ =>
            {
                observations++;
                clock.Advance(TimeSpan.FromMilliseconds(19900));
                return Task.FromResult(false);
            }, CancellationToken.None, clock);
        clock.Advance(TimeSpan.FromMilliseconds(100));

        if (exited) await Assert.ThrowsAsync<IOException>(() => wait);
        else await Assert.ThrowsAsync<TimeoutException>(() => wait);
        Assert.Equal(1, observations);
    }

    [Fact]
    public async Task AnOverdueTimerCallbackDoesNotAdmitALateStatus()
    {
        var clock = new DelayedTimerClock();
        int observations = 0;
        await Assert.ThrowsAsync<TimeoutException>(() => DesktopSession.WaitForOwnedStartupAsync(
            () => false,
            token =>
            {
                observations++;
                clock.Elapsed += TimeSpan.FromSeconds(20);
                Assert.False(token.IsCancellationRequested);
                return Task.FromResult(true);
            }, CancellationToken.None, clock));
        Assert.Equal(1, observations);
    }

    // Advance the timestamp without firing timers, as when timer callbacks are queued.
    private sealed class DelayedTimerClock : TimeProvider
    {
        private readonly HeartbeatTestClock _timers = new();
        public TimeSpan Elapsed { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => TimeSpan.TicksPerMinute + Elapsed.Ticks;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            _timers.CreateTimer(callback, state, dueTime, period);
    }

    [Fact]
    public async Task UnexpectedObservationFailureDuringOwnedStartupPropagates()
    {
        var failure = new InvalidOperationException();
        var caught = await Assert.ThrowsAsync<InvalidOperationException>(() => DesktopSession.WaitForOwnedStartupAsync(
            () => false, _ => Task.FromException<bool>(failure), CancellationToken.None));

        Assert.Same(failure, caught);
    }

    [Fact]
    public async Task OwnedStartUsesProcessExitCodeWhenConfigurationCannotProduceAMarker()
    {
        using var profile = TestProfile.Create();
        await File.WriteAllTextAsync(Path.Combine(profile.Root, "appsettings.json"), "{");
        using var session = new DesktopSession(AppContext.BaseDirectory)
        {
            ConfigureServerLaunch = start =>
            {
                InertServerProcess.RemoveInheritedSettings(start, keepDesktopOwnership: true);
                profile.ApplyTo(start);
                start.Environment["DOTNET_CONTENTROOT"] = profile.Root;
            }
        };

        await Assert.ThrowsAsync<IOException>(() => session.StartAsync(CancellationToken.None));

        Assert.False(session.HasServer);
        Assert.Empty(Directory.GetFiles(profile.Store, "*.exit.json"));
        Assert.Equal(InvalidConfiguration, session.State.Heading);
        AssertNoRefreshAdvice(session);
    }

    [Fact]
    public async Task OwnedLaunchFailureNamesTheNextStepInsteadOfRefresh()
    {
        using var profile = TestProfile.Create();
        // A package directory without Briosa.Server.exe.
        using var session = new DesktopSession(profile.Root);

        await Assert.ThrowsAsync<Win32Exception>(() => session.StartAsync(CancellationToken.None));

        Assert.False(session.HasServer);
        Assert.Equal("Server startup failed", session.State.Heading);
        Assert.Contains("could not be launched", session.State.Guidance, StringComparison.Ordinal);
        AssertNoRefreshAdvice(session);
    }

    [Fact]
    public void UnavailableWithoutAnObservationDoesNotPointToOne()
    {
        var never = new DesktopState().Unavailable("Server startup failed");
        var stale = (new DesktopState() with { ObservedAt = DateTimeOffset.Now }).Unavailable();

        Assert.DoesNotContain("last observation", never.Guidance, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("last observation", stale.Guidance, StringComparison.OrdinalIgnoreCase);
    }

    // MainWindow.ObserveAsync: a failed refresh is followed by exit reconciliation.
    private static async Task ObserveLikeTheWindowAsync(DesktopSession session)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAnyAsync<Exception>(() => session.RefreshAsync(timeout.Token));
        var refreshed = session.State.Heading;
        Assert.True(session.ReconcileExit());
        Assert.False(session.HasServer);
        Assert.True(session.State.NeedsAttention);
        if (refreshed != "Status unavailable") Assert.Equal(refreshed, session.State.Heading);
    }

    // With no server selected, Refresh does nothing, so neither the status nor the action text may suggest it.
    private static void AssertNoRefreshAdvice(DesktopSession session)
    {
        Assert.DoesNotContain("Refresh", session.State.Guidance, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("last observation", session.State.Guidance, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Refresh", DesktopActionFeedback.Unconfirmed(session.HasServer), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A temporary user profile. The desktop store of this test flow is redirected into it, and
    /// a server started with <see cref="ApplyTo"/> resolves Local AppData inside it, which is
    /// checked before any server starts.
    /// </summary>
    private sealed class TestProfile : IDisposable
    {
        private readonly IDisposable _storeScope;

        private TestProfile(string root)
        {
            Root = root;
            LocalApplicationData = Path.Combine(root, "AppData", "Local");
            Store = Path.Combine(LocalApplicationData, "Briosa", "ControlCenter", DesktopProtocol.Target);
            Logs = Path.Combine(root, "logs");
            _storeScope = DesktopStore.UseTestRoot(Store);
        }

        public string Root { get; }
        public string LocalApplicationData { get; }
        public string Store { get; }
        public string Logs { get; }

        public static TestProfile Create()
        {
            var profile = new TestProfile(Directory.CreateTempSubdirectory("briosa-564-").FullName);
            Directory.CreateDirectory(profile.LocalApplicationData);
            return profile;
        }

        public void ApplyTo(ProcessStartInfo start)
        {
            AssertRedirected();
            start.Environment["USERPROFILE"] = Root;
            start.Environment["LOCALAPPDATA"] = LocalApplicationData;
        }

        // Windows expands Local AppData from the process's own USERPROFILE. Without that, the
        // server would write the real per-user desktop store, so the test stops first.
        private void AssertRedirected()
        {
            var probe = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command",
                "[Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)" })
                probe.ArgumentList.Add(argument);
            probe.Environment["USERPROFILE"] = Root;
            probe.Environment["LOCALAPPDATA"] = LocalApplicationData;
            using var process = Process.Start(probe)!;
            var resolved = process.StandardOutput.ReadToEnd().Trim();
            process.StandardError.ReadToEnd();
            if (!process.WaitForExit(30_000)) process.Kill(entireProcessTree: true);
            Assert.True(string.Equals(Path.TrimEndingDirectorySeparator(resolved), LocalApplicationData, StringComparison.OrdinalIgnoreCase),
                "A child process would not resolve Local AppData inside the test profile; no server was started.");
        }

        public void Dispose()
        {
            _storeScope.Dispose();
            Directory.Delete(Root, recursive: true);
        }
    }
}
