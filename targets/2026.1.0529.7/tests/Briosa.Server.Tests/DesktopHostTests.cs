using System.IO.Pipes;
using Briosa.Desktop;
using Briosa.Server.Operations;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Server.Workers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Briosa.Server.Tests;

[Collection("Worker process lifecycle")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Tests retain xUnit synchronization behavior.")]
public sealed class DesktopHostTests
{
    [Theory]
    [InlineData(null, RuntimeIdentityMatchState.Unavailable)]
    [InlineData(DesktopProtocol.Target, RuntimeIdentityMatchState.ExactMatch)]
    [InlineData("2024.1.0508.5", RuntimeIdentityMatchState.Mismatch)]
    public async Task PrivateChannelGuardsOwnershipAndGenerationAndUsesRuntimeIdentity(
        string? fallbackVersion, RuntimeIdentityMatchState preProbeMatch)
    {
        // This test collection runs alone. Clear inherited evidence so only the
        // selected fallback is configured, and give the fake a runtime match.
        using var environment = new RuntimeMatchTestEnvironment();
        var instance = DesktopProtocol.NewInstance();
        var credential = DesktopProtocol.NewCredential();
        var settings = new Dictionary<string, string?> { [OperationPolicy.ProfileKey] = "standard" };
        if (fallbackVersion is not null)
        {
            settings[ExactTargetIdentityPolicy.ConnectedSpatialAnalyzerVersionKey] = fallbackVersion;
            settings[ExactTargetIdentityPolicy.ConnectedSpatialAnalyzerReferenceKey] = "test-verification-record";
        }
        var configuration = new ConfigurationBuilder()
            .AddEnvironmentVariables()
            .AddInMemoryCollection(settings)
            .Build();
        var identity = SpatialAnalyzerIdentityOptions.BindAndValidate(configuration);
        Assert.Null(identity.ActivatedSdk);
        Assert.Equal(fallbackVersion, identity.ConnectedSpatialAnalyzer?.Version);
        var frameworkOutput = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var smokeWorker = Path.Combine(frameworkOutput.Parent!.Parent!.Parent!.Parent!.FullName,
            "Briosa.SmokeWorker", "bin", frameworkOutput.Parent.Name, frameworkOutput.Name, "Briosa.SmokeWorker.exe");
        await using var supervisor = CreateSupervisor(new WorkerProcessLaunch(smokeWorker),
            ExactTargetIdentityPolicy.Create(identity, DesktopProtocol.Target));
        var application = new FakeApplication();
        await using var sdk = new SpatialAnalyzerSdkLifecycleCoordinator(supervisor, new(supervisor), application);
        var discovery = new ServerDiscoveryService(supervisor, new FakeIdentity(), OperationPolicy.Create(configuration, SpatialAnalyzerApi.Operations));
        using var lifetime = new FakeLifetime();
        using var host = new DesktopHost(new(true, false, instance, credential), lifetime, configuration, discovery, sdk,
            application, Array.Empty<ILoggerProvider>(), new() { FileEnabled = false });
        await host.StartAsync(CancellationToken.None);
        await lifetime.Started.CancelAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var monitor = await DesktopProtocol.SendAsync(new(instance), timeout.Token);
        Assert.False(monitor.CanManage);
        Assert.Equal("Running", monitor.HostState);
        Assert.False(DesktopState.FromReply(monitor).Ready);
        var owned = await DesktopProtocol.SendAsync(new(instance, Credential: credential), timeout.Token);
        Assert.True(DesktopState.FromReply(owned).CanStartSdk);
        var rejected = await DesktopProtocol.SendAsync(new(instance, DesktopAction.StartSdk), timeout.Token);
        Assert.False(rejected.Accepted);
        Assert.Equal(SpatialAnalyzerSdkState.Stopped, sdk.Current.SdkState);
        var staleInstance = await host.DispatchAsync(new(DesktopProtocol.NewInstance(), DesktopAction.StartSdk, credential), timeout.Token);
        Assert.False(staleInstance.Accepted);
        var started = await DesktopProtocol.SendAsync(new(instance, DesktopAction.StartSdk, credential), timeout.Token);
        var startedState = DesktopState.FromReply(started);
        Assert.True(started.Accepted);
        Assert.Equal(SpatialAnalyzerSdkState.Running, startedState.Sdk!.SdkState);
        Assert.True(startedState.CanConnect);
        Assert.False(startedState.Ready);
        var beforeProbe = startedState.Info!.ConnectedSpatialAnalyzerIdentity;
        Assert.Equal(fallbackVersion is null ? RuntimeIdentityEvidenceSource.Unavailable : RuntimeIdentityEvidenceSource.OperatorAttestation,
            beforeProbe.Source);
        Assert.Equal(preProbeMatch, beforeProbe.MatchState);
        Assert.Equal(fallbackVersion ?? "", beforeProbe.Version);
        var stale = await DesktopProtocol.SendAsync(new(instance, DesktopAction.Connect, credential, 999), timeout.Token);
        Assert.False(stale.Accepted);
        var connected = await DesktopProtocol.SendAsync(new(instance, DesktopAction.Connect, credential, startedState.Sdk.SdkGeneration), timeout.Token);
        Assert.True(connected.Accepted);
        var ready = DesktopState.FromReply(connected);
        Assert.True(ready.Ready);
        Assert.Equal("Ready for commands", ready.Heading);
        Assert.All(new[] { ready.Info!.ActivatedSdkIdentity, ready.Info.ConnectedSpatialAnalyzerIdentity }, evidence =>
        {
            Assert.Equal(RuntimeIdentityEvidenceSource.RuntimeVerification, evidence.Source);
            Assert.Equal(RuntimeIdentityMatchState.ExactMatch, evidence.MatchState);
            Assert.Equal(DesktopProtocol.Target, evidence.Version);
        });
        Assert.False((await DesktopProtocol.SendAsync(new(instance, DesktopAction.StopServer, DesktopProtocol.NewCredential()), timeout.Token)).Accepted);
        Assert.False(lifetime.Stopped.IsCancellationRequested);
        var stop = await DesktopProtocol.SendAsync(new(instance, DesktopAction.StopServer, credential), timeout.Token);
        Assert.True(stop.Accepted);
        await Task.Delay(50, timeout.Token);
        Assert.True(lifetime.Stopped.IsCancellationRequested);
        await host.StopAsync(timeout.Token);
    }

    [Fact]
    public async Task StartupFailureIsObservableAsRecoveryRequired()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [OperationPolicy.ProfileKey] = "standard" })
            .Build();
        await using var supervisor = CreateSupervisor(FakeWorker("sdk-activation-failed"),
            ExactTargetIdentityPolicy.CreateRuntimeOnly(DesktopProtocol.Target));
        var application = new FakeApplication();
        await using var sdk = new SpatialAnalyzerSdkLifecycleCoordinator(supervisor, new(supervisor), application);
        var credential = DesktopProtocol.NewCredential();
        var instance = DesktopProtocol.NewInstance();
        using var lifetime = new FakeLifetime();
        using var host = new DesktopHost(new(true, false, instance, credential), lifetime, configuration,
            new(supervisor, new FakeIdentity(), OperationPolicy.Create(configuration, SpatialAnalyzerApi.Operations)), sdk,
            application, Array.Empty<ILoggerProvider>(), new() { FileEnabled = false });
        await host.StartAsync(CancellationToken.None);
        await lifetime.Started.CancelAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var failed = await DesktopProtocol.SendAsync(new(instance, DesktopAction.StartSdk, credential), timeout.Token);
        Assert.False(failed.Accepted);
        Assert.False(DesktopState.FromReply(failed).Ready);
        Assert.Equal(SpatialAnalyzerSdkRecoveryState.RecoveryAvailable, sdk.Current.RecoveryState);
        Assert.NotNull(sdk.Current.LastIncident);
        await host.StopAsync(timeout.Token);
    }

    [Fact]
    public async Task RetryableConnectAndAttachedIdentityRejectionOfferDifferentActions()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [OperationPolicy.ProfileKey] = "standard" })
            .Build();
        await using var supervisor = CreateSupervisor(FakeWorker("connect-unavailable-once"),
            ExactTargetIdentityPolicy.CreateForTesting(DesktopProtocol.Target, activatedSdkVersion: DesktopProtocol.Target));
        var application = new FakeApplication();
        await using var sdk = new SpatialAnalyzerSdkLifecycleCoordinator(supervisor, new(supervisor), application);
        var credential = DesktopProtocol.NewCredential();
        var instance = DesktopProtocol.NewInstance();
        using var lifetime = new FakeLifetime();
        using var host = new DesktopHost(new(true, false, instance, credential), lifetime, configuration,
            new(supervisor, new FakeIdentity(), OperationPolicy.Create(configuration, SpatialAnalyzerApi.Operations)), sdk,
            application, Array.Empty<ILoggerProvider>(), new() { FileEnabled = false });
        await host.StartAsync(CancellationToken.None);
        await lifetime.Started.CancelAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var started = DesktopState.FromReply(await DesktopProtocol.SendAsync(new(instance, DesktopAction.StartSdk, credential), timeout.Token));
        var generation = started.Sdk!.SdkGeneration;
        var connect = await DesktopProtocol.SendAsync(new(instance, DesktopAction.Connect, credential, generation), timeout.Token);
        Assert.False(connect.Accepted);
        Assert.Equal("connect-ex-unavailable", connect.Diagnostic);
        var faulted = DesktopState.FromReply(connect);
        Assert.Equal(SpatialAnalyzerConnectionState.Faulted, faulted.Sdk!.ConnectionState);
        Assert.Equal(RuntimeIdentityEvidenceSource.Unavailable, faulted.Info!.ConnectedSpatialAnalyzerIdentity.Source);
        Assert.False(faulted.CanConnect);
        Assert.True(faulted.CanReconnect);

        var attached = await DesktopProtocol.SendAsync(new(instance, DesktopAction.Reconnect, credential, generation), timeout.Token);
        Assert.False(attached.Accepted);
        Assert.Equal("runtime-identity-not-ready", attached.Diagnostic);
        var state = DesktopState.FromReply(attached);
        Assert.False(state.Ready);
        Assert.Equal(SpatialAnalyzerConnectionState.Connected, state.Sdk!.ConnectionState);
        Assert.Equal(RuntimeIdentityEvidenceSource.Unavailable, state.Info!.ConnectedSpatialAnalyzerIdentity.Source);
        Assert.Empty(state.Info.ConnectedSpatialAnalyzerIdentity.Version);
        Assert.False(state.CanConnect);
        Assert.False(state.CanReconnect);
        Assert.True(state.CanStopSdk);
        Assert.False(sdk.Current.ReadyForMp);
        var rejected = await DesktopProtocol.SendAsync(new(instance, DesktopAction.Reconnect, credential, generation), timeout.Token);
        Assert.False(rejected.Accepted);
        Assert.Equal("runtime-identity-not-ready", rejected.Diagnostic);
        var monitor = await DesktopProtocol.SendAsync(new(instance), timeout.Token);
        await host.StopAsync(timeout.Token);

        Assert.True(attached.CanManage);
        Assert.Contains("Connection setup", state.Guidance, StringComparison.Ordinal);
        Assert.False(monitor.CanManage);
        var monitoredState = DesktopState.FromReply(monitor);
        Assert.Equal(state.Heading, monitoredState.Heading);
        Assert.Equal(state.Sdk.ConnectionState, monitoredState.Sdk!.ConnectionState);
        Assert.Equal(state.Info.ConnectedSpatialAnalyzerIdentity, monitoredState.Info!.ConnectedSpatialAnalyzerIdentity);
        Assert.False(monitoredState.CanStopSdk);
        Assert.Contains("server owner", monitoredState.Guidance, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("launch configuration", monitoredState.Guidance, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Connection setup", monitoredState.Guidance, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SdkActionKeepsTheGenerationTheOperatorReviewed()
    {
        using var store = new DesktopTestStore();
        var configuration = StandardConfiguration();
        await using var supervisor = CreateSupervisor(FakeWorker("disconnected"),
            ExactTargetIdentityPolicy.CreateRuntimeOnly(DesktopProtocol.Target));
        var application = new FakeApplication();
        await using var sdk = new SpatialAnalyzerSdkLifecycleCoordinator(supervisor, new(supervisor), application);
        var instance = DesktopProtocol.NewInstance();
        var credential = DesktopProtocol.NewCredential();
        using var lifetime = new FakeLifetime();
        using var host = new DesktopHost(new(true, false, instance, credential) { Announced = true }, lifetime, configuration,
            new(supervisor, new FakeIdentity(), OperationPolicy.Create(configuration, SpatialAnalyzerApi.Operations)), sdk,
            application, Array.Empty<ILoggerProvider>(), new() { FileEnabled = false });
        await host.StartAsync(CancellationToken.None);
        await lifetime.Started.CancelAsync();
        DesktopStore.SaveOwnership(new(instance, credential));
        using var session = new DesktopSession(store.Package, instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await session.RefreshAsync(timeout.Token);
        await session.ActAsync(DesktopAction.StartSdk, session.State.Sdk!.SdkGeneration, timeout.Token);
        var reviewed = session.State.Sdk!.SdkGeneration;
        Assert.True(session.State.CanStopSdk);

        // A second authorized client replaces the displayed generation before the operator's Stop SDK is dispatched.
        await sdk.StopAsync(reviewed, timeout.Token);
        var replacement = await sdk.StartAsync(timeout.Token);
        Assert.NotEqual(reviewed, replacement.SdkGeneration);
        Assert.Equal(reviewed, session.State.Sdk!.SdkGeneration);

        var rejected = await Assert.ThrowsAsync<DesktopActionRejectedException>(
            () => session.ActAsync(DesktopAction.StopSdk, reviewed, timeout.Token));
        Assert.Equal("sdk-generation-stale", rejected.Diagnostic);
        Assert.Equal(SpatialAnalyzerSdkState.Running, sdk.Current.SdkState);
        Assert.Equal(replacement.SdkGeneration, sdk.Current.SdkGeneration);
        await host.StopAsync(timeout.Token);
    }

    [Fact]
    public async Task StopStopsTheSelectedServerWhenASiblingFromThePackageRegisteredLater()
    {
        using var store = new DesktopTestStore();
        using var selected = store.StartServer();
        using var sibling = store.StartServer();
        var selectedInstance = DesktopProtocol.NewInstance();
        var siblingInstance = DesktopProtocol.NewInstance();
        var credential = DesktopProtocol.NewCredential();
        store.Register(selectedInstance, selected, newer: false);
        store.Register(siblingInstance, sibling, newer: true);
        DesktopStore.SaveOwnership(new(selectedInstance, credential));
        await using var selectedHost = await OwnedHost.StartAsync(selectedInstance, credential, () => DesktopTestStore.End(selected));
        await using var siblingHost = await OwnedHost.StartAsync(siblingInstance, DesktopProtocol.NewCredential(), () => { });
        Assert.Equal(siblingInstance, DesktopStore.Find(store.Package)?.Instance);
        using var session = new DesktopSession(store.Package, selectedInstance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await session.StopAsync(timeout.Token);

        Assert.False(session.HasServer);
        Assert.True(selected.HasExited);
        Assert.False(sibling.HasExited);
        Assert.True(DesktopStore.IsAlive(DesktopStore.ReadRegistration(siblingInstance)!));
        Assert.Null(DesktopStore.ReadOwnership(selectedInstance));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestartStartsTheReplacementInsteadOfAttachingToALiveSibling(bool siblingNewer)
    {
        using var store = new DesktopTestStore();
        using var selected = store.StartServer();
        using var sibling = store.StartServer();
        var selectedInstance = DesktopProtocol.NewInstance();
        var siblingInstance = DesktopProtocol.NewInstance();
        var credential = DesktopProtocol.NewCredential();
        store.Register(selectedInstance, selected, newer: !siblingNewer);
        store.Register(siblingInstance, sibling, newer: siblingNewer);
        DesktopStore.SaveOwnership(new(selectedInstance, credential));
        var hosts = new List<OwnedHost>();
        try
        {
            hosts.Add(await OwnedHost.StartAsync(selectedInstance, credential, () => DesktopTestStore.End(selected)));
            hosts.Add(await OwnedHost.StartAsync(siblingInstance, DesktopProtocol.NewCredential(), () => { }));
            using var session = new DesktopSession(store.Package, selectedInstance);
            string? replacement = null;
            session.InstanceSelected += (_, _) =>
            {
                // The replacement's private channel comes up as its process starts; a reselected sibling already has one.
                if (session.Instance is not { } chosen || chosen == siblingInstance) return;
                replacement = chosen;
                hosts.Add(OwnedHost.StartAsync(chosen, DesktopStore.ReadOwnership(chosen)!.Credential,
                    () => store.EndLaunched(sibling.Id)).GetAwaiter().GetResult());
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            await session.RestartAsync(timeout.Token);

            Assert.NotNull(replacement);
            Assert.Equal(replacement, session.Instance);
            Assert.NotEqual(selectedInstance, session.Instance);
            Assert.NotEqual(siblingInstance, session.Instance);
            Assert.True(session.State.Available && session.State.CanManage);
            Assert.True(selected.HasExited);
            Assert.False(sibling.HasExited);
            Assert.True(DesktopStore.IsAlive(DesktopStore.ReadRegistration(siblingInstance)!));

            // The window manages the replacement it launched, so stopping it leaves the sibling running.
            await session.StopAsync(timeout.Token);
            Assert.False(session.HasServer);
            Assert.False(sibling.HasExited);
        }
        finally
        {
            store.EndLaunched();
            foreach (var host in hosts) await host.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AcceptedStopWhoseExitWaitExpiresRetainsTheServerWithoutEnablingActions(bool restart)
    {
        using var store = new DesktopTestStore();
        using var selected = store.StartServer();
        var instance = DesktopProtocol.NewInstance();
        store.Register(instance, selected, newer: false);
        DesktopStore.SaveOwnership(new(instance, DesktopProtocol.NewCredential()));
        using var session = new DesktopSession(store.Package, instance)
        {
            ConfigureServerLaunch = _ => throw new InvalidOperationException("The selected server is still live.")
        };
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var info = new GetServerInfoResponse
        {
            LifecycleBounds = new LifecycleBounds
            {
                HostGracefulShutdown = new GracefulShutdownBound { FiniteMilliseconds = 1 }
            }
        };
        var reply = new DesktopReply
        {
            Instance = instance, Target = DesktopProtocol.Target, Endpoint = "http://127.0.0.1:50051",
            HostState = "Running", CanManage = true, ServerInfoJson = Google.Protobuf.JsonFormatter.Default.Format(info)
        };
        var action = restart ? session.RestartAsync(guard.Token) : session.StopAsync(guard.Token);
        foreach (var expected in new[] { DesktopAction.Status, DesktopAction.StopServer })
        {
            await using var pipe = new NamedPipeServerStream(DesktopProtocol.PipeName(instance), PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.WaitForConnectionAsync(guard.Token);
            var request = await DesktopProtocol.ReadAsync<DesktopRequest>(pipe, guard.Token);
            Assert.Equal(expected, request.Action);
            await DesktopProtocol.WriteAsync(pipe, reply, guard.Token);
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => action);
        Assert.False(guard.IsCancellationRequested);
        Assert.True(session.LastReply?.Accepted);
        Assert.False(selected.HasExited);
        Assert.False(session.ReconcileExit());
        Assert.Equal(instance, session.Instance);
        Assert.False(session.State.Available);
        Assert.False(session.State.CanManage);
        Assert.NotNull(DesktopStore.ReadOwnership(instance));

        DesktopTestStore.End(selected);
        Assert.True(session.ReconcileExit());
        Assert.False(session.HasServer);
    }

    [Fact]
    public void ActionBoundFollowsThePublishedLifecycleBounds()
    {
        var published = new LifecycleBounds
        {
            StartSdkMilliseconds = 310_000, LaunchSpatialAnalyzerMilliseconds = 600_000, ConnectSpatialAnalyzerMilliseconds = 200_000,
            RecoverSdkMilliseconds = 400_000, StopSdkMilliseconds = 15_000, CloseOwnedSpatialAnalyzerMilliseconds = 30_000
        };
        var margin = DesktopHost.ActionReplyMargin;
        Assert.Equal(TimeSpan.FromSeconds(310) + margin, DesktopHost.ActionBound(DesktopAction.StartSdk, published));
        // Connect and Reconnect may first wait behind an application launch or close.
        Assert.Equal(TimeSpan.FromSeconds(800) + margin, DesktopHost.ActionBound(DesktopAction.Connect, published));
        Assert.Equal(TimeSpan.FromSeconds(800) + margin, DesktopHost.ActionBound(DesktopAction.Reconnect, published));
        Assert.Equal(TimeSpan.FromSeconds(400) + margin, DesktopHost.ActionBound(DesktopAction.RecoverSdk, published));
        // A shorter published bound never shortens the earlier fixed wait.
        Assert.Equal(DesktopHost.FallbackActionBound, DesktopHost.ActionBound(DesktopAction.StopSdk, published));
        Assert.All(Enum.GetValues<DesktopAction>(),
            action => Assert.Equal(DesktopHost.FallbackActionBound, DesktopHost.ActionBound(action, null)));
        var largest = new LifecycleBounds { ConnectSpatialAnalyzerMilliseconds = uint.MaxValue, LaunchSpatialAnalyzerMilliseconds = uint.MaxValue };
        Assert.Equal(ServerLifecycleDiscovery.MaximumArmableTimeout, DesktopHost.ActionBound(DesktopAction.Connect, largest));
    }

    [Fact]
    public async Task AcceptedStartReportsItsOwnOutcomeWhenItsPublishedBoundExceedsTwoMinutes()
    {
        var clock = new HeartbeatTestClock();
        var startup = TimeSpan.FromMinutes(5);
        var policy = new WorkerLifecyclePolicy(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), startup, TimeSpan.FromSeconds(2));
        await using var supervisor = CreateSupervisor(FakeWorker("hang-before-ready"),
            ExactTargetIdentityPolicy.CreateRuntimeOnly(DesktopProtocol.Target), policy, clock);
        var application = new FakeApplication();
        await using var sdk = new SpatialAnalyzerSdkLifecycleCoordinator(supervisor, new(supervisor), application);
        var configuration = StandardConfiguration();
        var discovery = PublishedDiscovery(supervisor, policy, configuration);
        var bound = DesktopHost.ActionBound(DesktopAction.StartSdk, discovery.CreateServerInfo().LifecycleBounds);
        Assert.True(bound > DesktopHost.FallbackActionBound);
        var instance = DesktopProtocol.NewInstance();
        var credential = DesktopProtocol.NewCredential();
        using var lifetime = new FakeLifetime();
        using var host = new DesktopHost(new(true, false, instance, credential) { Announced = true }, lifetime, configuration,
            discovery, sdk, application, Array.Empty<ILoggerProvider>(), new() { FileEnabled = false }, timeProvider: clock);
        await host.StartAsync(CancellationToken.None);
        await lifetime.Started.CancelAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var sending = DesktopProtocol.SendAsync(new(instance, DesktopAction.StartSdk, credential), timeout.Token);
        DesktopReply reply;
        try
        {
            // The channel waits for the published Start bound, not a fixed two minutes.
            await clock.WaitForScheduledAsync(bound);
            await clock.WaitForScheduledAsync(startup);
            clock.Advance(DesktopHost.FallbackActionBound);
            Assert.False(sending.IsCompleted);

            await clock.FireNextAsync(startup);
            reply = await sending.WaitAsync(timeout.Token);
        }
        finally
        {
            clock.Advance(TimeSpan.FromHours(9));
        }

        Assert.False(reply.Accepted);
        Assert.Equal("worker-startup-timeout", reply.Diagnostic);
        await host.StopAsync(timeout.Token);
    }

    [Fact]
    public async Task ChannelBoundEndsWithATypedReplyWhileTheAcceptedActionFinishes()
    {
        var workerClock = new HeartbeatTestClock();
        var channelClock = new HeartbeatTestClock();
        var startup = TimeSpan.FromMinutes(5);
        var policy = new WorkerLifecyclePolicy(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), startup, TimeSpan.FromSeconds(2));
        await using var supervisor = CreateSupervisor(FakeWorker("hang-before-ready"),
            ExactTargetIdentityPolicy.CreateRuntimeOnly(DesktopProtocol.Target), policy, workerClock);
        var application = new FakeApplication();
        await using var sdk = new SpatialAnalyzerSdkLifecycleCoordinator(supervisor, new(supervisor), application);
        var configuration = StandardConfiguration();
        var discovery = PublishedDiscovery(supervisor, policy, configuration);
        var bound = DesktopHost.ActionBound(DesktopAction.StartSdk, discovery.CreateServerInfo().LifecycleBounds);
        var instance = DesktopProtocol.NewInstance();
        var credential = DesktopProtocol.NewCredential();
        using var lifetime = new FakeLifetime();
        using var host = new DesktopHost(new(true, false, instance, credential) { Announced = true }, lifetime, configuration,
            discovery, sdk, application, Array.Empty<ILoggerProvider>(), new() { FileEnabled = false }, timeProvider: channelClock);
        await host.StartAsync(CancellationToken.None);
        await lifetime.Started.CancelAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var sending = DesktopProtocol.SendAsync(new(instance, DesktopAction.StartSdk, credential), timeout.Token);
        DesktopReply reply;
        try
        {
            // The worker start is under way when the channel stops waiting for it.
            await workerClock.WaitForScheduledAsync(startup);
            await channelClock.FireNextAsync(bound);
            reply = await sending.WaitAsync(timeout.Token);
            Assert.Equal(SpatialAnalyzerSdkState.Starting, sdk.Current.SdkState);
        }
        finally
        {
            workerClock.Advance(TimeSpan.FromHours(9));
            channelClock.Advance(TimeSpan.FromHours(9));
        }

        // The reply says the accepted action is still finishing under its own bound; nothing was retried.
        Assert.False(reply.Accepted);
        Assert.Equal("sdk-lifecycle-caller-stopped-waiting", reply.Diagnostic);
        Assert.False(string.IsNullOrEmpty(reply.SdkStateJson));
        await host.StopAsync(timeout.Token);
    }

    private static IConfiguration StandardConfiguration() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { [OperationPolicy.ProfileKey] = "standard" })
        .Build();

    private static WorkerProcessLaunch FakeWorker(string scenario) => new(Path.Combine(AppContext.BaseDirectory,
        "worker-test-host", "Briosa.Worker.TestHost.exe"), ["--scenario", scenario]);

    private static WorkerProcessSupervisor CreateSupervisor(WorkerProcessLaunch worker, ExactTargetIdentityPolicy identity,
        WorkerLifecyclePolicy? policy = null, TimeProvider? clock = null) => new(
        new NamedPipeWorkerProcessFactory(_ => worker),
        policy ?? new WorkerLifecyclePolicy(TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(2)),
        new WorkerExecutionPolicy(TimeSpan.FromSeconds(2), 4),
        clock,
        identityPolicy: identity);

    // Discovery that publishes lifecycle bounds as the server does: from the policy the supervisor enforces.
    private static ServerDiscoveryService PublishedDiscovery(WorkerProcessSupervisor supervisor, WorkerLifecyclePolicy policy,
        IConfiguration configuration) => new(supervisor, new FakeIdentity(), OperationPolicy.Create(configuration, SpatialAnalyzerApi.Operations),
        new ServerLifecycleDiscovery(new WorkerLifecycleProjection(policy, SpatialAnalyzerInteractionMode.Unchanged),
            new SpatialAnalyzerApplicationOptions("unused.exe", TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30)), new HostOptions()));

    private sealed class RuntimeMatchTestEnvironment : IDisposable
    {
        private readonly Dictionary<string, string?> _previous = new(StringComparer.OrdinalIgnoreCase);

        public RuntimeMatchTestEnvironment()
        {
            foreach (var key in new[] { ExactTargetIdentityPolicy.ActivatedSdkVersionKey, ExactTargetIdentityPolicy.ActivatedSdkReferenceKey,
                ExactTargetIdentityPolicy.ConnectedSpatialAnalyzerVersionKey, ExactTargetIdentityPolicy.ConnectedSpatialAnalyzerReferenceKey })
            {
                Set(key, null);
                Set(key.Replace(":", "__", StringComparison.Ordinal), null);
            }
            Set("BRIOSA_TEST_WORKER_SCENARIO", "runtime-verified-match");
        }

        private void Set(string key, string? value)
        {
            _previous.Add(key, Environment.GetEnvironmentVariable(key));
            Environment.SetEnvironmentVariable(key, value);
        }

        public void Dispose()
        {
            foreach (var (key, value) in _previous)
                Environment.SetEnvironmentVariable(key, value);
        }
    }

    private sealed class FakeApplication : ISpatialAnalyzerLifecycleStateProvider
    {
        // Like the production provider, which waits for its gate with the caller's token.
        public Task<SpatialAnalyzerLifecycleState> GetCurrentAsync(CancellationToken cancellationToken) =>
            cancellationToken.IsCancellationRequested ? Task.FromCanceled<SpatialAnalyzerLifecycleState>(cancellationToken)
            : Task.FromResult(new SpatialAnalyzerLifecycleState
            { ApplicationState = SpatialAnalyzerApplicationState.Running, Ownership = SpatialAnalyzerOwnership.External });
    }

    private sealed class FakeIdentity : IServerBuildIdentityProvider
    {
        public VersionCoordinates CreateVersionCoordinates() => new() { SpatialAnalyzerTarget = DesktopProtocol.Target, ProtocolPackage = "briosa" };
    }

    private sealed class FakeLifetime : IHostApplicationLifetime, IDisposable
    {
        public CancellationTokenSource Started { get; } = new();
        public CancellationTokenSource Stopped { get; } = new();
        public CancellationToken ApplicationStarted => Started.Token;
        public CancellationToken ApplicationStopping => Stopped.Token;
        public CancellationToken ApplicationStopped => Stopped.Token;
        public void StopApplication() => Stopped.Cancel();
        public void Dispose() { Started.Dispose(); Stopped.Dispose(); }
    }

    // A real private channel for one package server whose process is a disposable fake: an
    // accepted StopServer ends that fake, as the real host's exit would.
    private sealed class OwnedHost : IAsyncDisposable
    {
        private readonly DesktopHost _host;
        private readonly SpatialAnalyzerSdkLifecycleCoordinator _sdk;
        private readonly WorkerProcessSupervisor _supervisor;
        private readonly FakeLifetime _lifetime;

        private OwnedHost(DesktopHost host, SpatialAnalyzerSdkLifecycleCoordinator sdk, WorkerProcessSupervisor supervisor, FakeLifetime lifetime)
        {
            _host = host;
            _sdk = sdk;
            _supervisor = supervisor;
            _lifetime = lifetime;
        }

        public static async Task<OwnedHost> StartAsync(string instance, string credential, Action stopped)
        {
            var configuration = StandardConfiguration();
            var supervisor = CreateSupervisor(FakeWorker("disconnected"), ExactTargetIdentityPolicy.CreateRuntimeOnly(DesktopProtocol.Target));
            var application = new FakeApplication();
            var sdk = new SpatialAnalyzerSdkLifecycleCoordinator(supervisor, new(supervisor), application);
            var lifetime = new FakeLifetime();
            lifetime.Stopped.Token.Register(stopped);
            var host = new DesktopHost(new(true, false, instance, credential) { Announced = true }, lifetime, configuration,
                new(supervisor, new FakeIdentity(), OperationPolicy.Create(configuration, SpatialAnalyzerApi.Operations)), sdk,
                application, Array.Empty<ILoggerProvider>(), new() { FileEnabled = false });
            var owned = new OwnedHost(host, sdk, supervisor, lifetime);
            await host.StartAsync(CancellationToken.None);
            await lifetime.Started.CancelAsync();
            return owned;
        }

        public async ValueTask DisposeAsync()
        {
            await _host.StopAsync(CancellationToken.None);
            _host.Dispose();
            await _sdk.DisposeAsync();
            await _supervisor.DisposeAsync();
            _lifetime.Dispose();
        }
    }
}

// A disposable private store and package whose Briosa.Server.exe is the repository's inert fake.
internal sealed class DesktopTestStore : IDisposable
{
    private readonly IDisposable _root;

    public DesktopTestStore()
    {
        Directory = System.IO.Directory.CreateTempSubdirectory("briosa-desktop-").FullName;
        Package = System.IO.Directory.CreateDirectory(Path.Combine(Directory, "package")).FullName;
        var fake = Path.Combine(AppContext.BaseDirectory, "worker-test-host");
        foreach (var file in System.IO.Directory.EnumerateFiles(fake))
            File.Copy(file, Path.Combine(Package, Path.GetFileName(file)));
        File.Copy(Path.Combine(fake, "Briosa.Worker.TestHost.exe"), Path.Combine(Package, "Briosa.Server.exe"));
        _root = DesktopStore.UseTestRoot(Path.Combine(Directory, "store"));
    }

    public string Directory { get; }
    public string Package { get; }
    private string Executable => Path.Combine(Package, "Briosa.Server.exe");

    public System.Diagnostics.Process StartServer()
    {
        var start = new System.Diagnostics.ProcessStartInfo(Executable) { UseShellExecute = false, CreateNoWindow = true };
        start.Environment[DesktopProtocol.ModeVariable] = "Owned";
        return System.Diagnostics.Process.Start(start) ?? throw new IOException("The fake server did not start.");
    }

    public void Register(string instance, System.Diagnostics.Process process, bool newer)
    {
        DesktopStore.Register(new(instance, Package, process.Id, process.StartTime.ToUniversalTime().Ticks));
        // Find selects the most recently written live registration; order them explicitly.
        File.SetLastWriteTimeUtc(Path.Combine(DesktopStore.Root, instance + ".instance.json"),
            DateTime.UtcNow.AddMinutes(newer ? 1 : -1));
    }

    // Ends only fakes launched from this disposable package, never another process.
    public void EndLaunched(int? keep = null)
    {
        foreach (var process in System.Diagnostics.Process.GetProcessesByName("Briosa.Server"))
        {
            using (process)
            {
                try
                {
                    if (process.Id != keep && string.Equals(process.MainModule?.FileName, Executable, StringComparison.OrdinalIgnoreCase))
                        End(process);
                }
                catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
    }

    public static void End(System.Diagnostics.Process process)
    {
        if (process.HasExited) return;
        process.Kill();
        process.WaitForExit();
    }

    public void Dispose()
    {
        _root.Dispose();
        EndLaunched();
        try { System.IO.Directory.Delete(Directory, recursive: true); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }
}
