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
    [InlineData("2026.1.0529.7", RuntimeIdentityMatchState.Mismatch)]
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

    private static WorkerProcessLaunch FakeWorker(string scenario) => new(Path.Combine(AppContext.BaseDirectory,
        "worker-test-host", "Briosa.Worker.TestHost.exe"), ["--scenario", scenario]);

    private static WorkerProcessSupervisor CreateSupervisor(WorkerProcessLaunch worker, ExactTargetIdentityPolicy identity) => new(
        new NamedPipeWorkerProcessFactory(_ => worker),
        new WorkerLifecyclePolicy(TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(2)),
        new WorkerExecutionPolicy(TimeSpan.FromSeconds(2), 4),
        identityPolicy: identity);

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
        public Task<SpatialAnalyzerLifecycleState> GetCurrentAsync(CancellationToken cancellationToken) => Task.FromResult(new SpatialAnalyzerLifecycleState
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
}
