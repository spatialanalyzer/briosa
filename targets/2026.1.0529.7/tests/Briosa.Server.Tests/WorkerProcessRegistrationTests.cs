using Briosa.Server.Workers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Briosa.Worker.Control;
using ServerIdentitySource = Briosa.Server.Workers.RuntimeIdentityEvidenceSource;

namespace Briosa.Server.Tests;

public sealed class WorkerProcessRegistrationTests
{
    [Theory]
    [InlineData("")]
    [InlineData("not-a-duration")]
    [InlineData("00:00:00")]
    [InlineData("-00:00:01")]
    [InlineData("00:11:00")]
    public void InvalidExecutionWatchdogConfigurationFailsStartup(string value)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Briosa:Worker:ExecutionWatchdogTimeout"] = value
            })
            .Build();
        var services = new ServiceCollection();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            services.AddWorkerProcessLifecycle(configuration));

        Assert.Contains(
            "Briosa:Worker:ExecutionWatchdogTimeout",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1025")]
    [InlineData("notanumber")]
    [InlineData("2.5")]
    [InlineData("0x20")]
    public void InvalidRetainedWorkBudgetFailsStartup(string value)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [WorkerProcessOptions.MaxRetainedWorkMiBKey] = value
            })
            .Build();
        var services = new ServiceCollection();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            services.AddWorkerProcessLifecycle(configuration));

        Assert.Contains(WorkerProcessOptions.MaxRetainedWorkMiBKey,
            exception.Message, StringComparison.Ordinal);
        // The key and range, never the configured value.
        Assert.Contains("from 1 through 1024", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("'" + value + "'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidExecutionWatchdogConfigurationRegistersSupervisor()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Briosa:Worker:ExecutionWatchdogTimeout"] = "00:00:00.250"
            })
            .Build();
        var services = new ServiceCollection();

        services.AddWorkerProcessLifecycle(configuration);

        Assert.Contains(
            services,
            descriptor => descriptor.ServiceType == typeof(WorkerProcessSupervisor));
    }

    [Fact]
    public async Task RegisteredTimeProviderOwnsSupervisorTime()
    {
        var clock = new HeartbeatTestClock();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);
        services.AddLogging();

        services.AddWorkerProcessLifecycle(new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();
        var supervisor = provider.GetRequiredService<WorkerProcessSupervisor>();

        Assert.Equal(clock.GetUtcNow(), supervisor.Current.TransitionedAt);
    }

    [Fact]
    public void OmittedConfigurationBindsExistingDefaultsOnce()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();

        services.AddWorkerProcessLifecycle(configuration);
        using var provider = services.BuildServiceProvider();
        var worker = provider.GetRequiredService<WorkerProcessOptions>();
        var spatialAnalyzer =
            provider.GetRequiredService<SpatialAnalyzerConnectionOptions>();

        Assert.Equal(
            Path.Combine(AppContext.BaseDirectory, "Briosa.Worker.exe"),
            worker.ExecutablePath);
        Assert.Equal(TimeSpan.FromSeconds(30), worker.ExecutionWatchdogTimeout);
        Assert.Equal(32, worker.MaxRetainedWorkMiB);
        Assert.Equal("localhost", spatialAnalyzer.Host);
        Assert.Null(spatialAnalyzer.Identity.ActivatedSdk);
        Assert.Null(spatialAnalyzer.Identity.ConnectedSpatialAnalyzer);
        Assert.Equal(SpatialAnalyzerInteractionMode.Unchanged, spatialAnalyzer.InteractionMode);
    }

    [Theory]
    [InlineData("Unchanged")]
    [InlineData("Silent")]
    [InlineData("Automatic")]
    [InlineData("Manual")]
    public async Task ConfiguredInteractionModeReachesTheSupervisor(string value)
    {
        var expected = Enum.Parse<SpatialAnalyzerInteractionMode>(value);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [SpatialAnalyzerConnectionOptions.InteractionModeKey] = value
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();

        services.AddWorkerProcessLifecycle(configuration);
        await using var provider = services.BuildServiceProvider();

        Assert.Equal(
            expected,
            provider.GetRequiredService<SpatialAnalyzerConnectionOptions>().InteractionMode);
        Assert.Equal(
            expected,
            provider.GetRequiredService<WorkerProcessSupervisor>().InteractionMode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("silent")]
    [InlineData("SILENT")]
    [InlineData(" Silent")]
    [InlineData("Silent ")]
    [InlineData("Quiet")]
    [InlineData("3")]
    [InlineData("Silent\rforged")]
    public void UnknownInteractionModeFailsStartupWithoutEchoingIt(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [SpatialAnalyzerConnectionOptions.InteractionModeKey] = value
            })
            .Build();
        var services = new ServiceCollection();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            services.AddWorkerProcessLifecycle(configuration));

        Assert.Contains(
            SpatialAnalyzerConnectionOptions.InteractionModeKey,
            exception.Message,
            StringComparison.Ordinal);
        const string allowed = "Unchanged, Silent, Automatic, or Manual";
        Assert.Contains(allowed, exception.Message, StringComparison.Ordinal);
        if (value.Trim().Length > 0 && !allowed.Contains(value, StringComparison.Ordinal))
        {
            Assert.DoesNotContain(value, exception.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" localhost")]
    [InlineData("localhost\rforged")]
    [InlineData("192.0.2.10")]
    [InlineData("sa-lab")]
    public void InvalidSpatialAnalyzerHostFailsStartup(string value)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [SpatialAnalyzerConnectionOptions.HostKey] = value
            })
            .Build();
        var services = new ServiceCollection();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            services.AddWorkerProcessLifecycle(configuration));

        Assert.Contains(
            SpatialAnalyzerConnectionOptions.HostKey,
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ExplicitMissingWorkerExecutableFailsStartupWithoutEchoingPath()
    {
        var configuredPath = $"missing-worker-{Guid.NewGuid():N}.exe";
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [WorkerProcessOptions.ExecutablePathKey] = configuredPath
            })
            .Build();
        var services = new ServiceCollection();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            services.AddWorkerProcessLifecycle(configuration));

        Assert.Contains(
            WorkerProcessOptions.ExecutablePathKey,
            exception.Message,
            StringComparison.Ordinal);
        Assert.DoesNotContain(configuredPath, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExplicitExistingWorkerExecutableIsResolvedAtStartup()
    {
        var configuredPath = Environment.ProcessPath!;
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [WorkerProcessOptions.ExecutablePathKey] = configuredPath
            })
            .Build();
        var services = new ServiceCollection();

        services.AddWorkerProcessLifecycle(configuration);
        using var provider = services.BuildServiceProvider();

        Assert.Equal(
            Path.GetFullPath(configuredPath),
            provider.GetRequiredService<WorkerProcessOptions>().ExecutablePath);
    }

    [Fact]
    public void PartialRuntimeIdentityAttestationFailsStartupRegistration()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ExactTargetIdentityPolicy.ActivatedSdkVersionKey] = "2026.1.0529.7"
            })
            .Build();
        var services = new ServiceCollection();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            services.AddWorkerProcessLifecycle(configuration));

        Assert.Contains(
            ExactTargetIdentityPolicy.ActivatedSdkReferenceKey,
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidAttestationDiagnosticDoesNotEchoConfiguredValues()
    {
        const string version = "2026.1.0529.7\rforged";
        const string reference = "sensitive-evidence-reference";
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ExactTargetIdentityPolicy.ActivatedSdkVersionKey] = version,
                [ExactTargetIdentityPolicy.ActivatedSdkReferenceKey] = reference
            })
            .Build();
        var services = new ServiceCollection();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            services.AddWorkerProcessLifecycle(configuration));

        Assert.Contains(
            ExactTargetIdentityPolicy.ActivatedSdkVersionKey,
            exception.Message,
            StringComparison.Ordinal);
        Assert.DoesNotContain(version, exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(reference, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IndependentAttestationConfigurationPreservesMissingClaim()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ExactTargetIdentityPolicy.ActivatedSdkVersionKey] = "2026.1.0529.7",
                [ExactTargetIdentityPolicy.ActivatedSdkReferenceKey] =
                    "deployment-record:sdk"
            })
            .Build();
        var services = new ServiceCollection();

        services.AddWorkerProcessLifecycle(configuration);
        using var provider = services.BuildServiceProvider();
        var policy = provider.GetRequiredService<ExactTargetIdentityPolicy>();
        var identity = policy.Evaluate(new WorkerRuntimeIdentitySnapshot(
            new WorkerRuntimeIdentityEvidence(
                Version: null,
                WorkerRuntimeIdentityEvidenceSource.Unavailable),
            new WorkerRuntimeIdentityEvidence(
                Version: null,
                WorkerRuntimeIdentityEvidenceSource.Unavailable)));

        Assert.Equal(
            ServerIdentitySource.OperatorAttestation,
            identity.ActivatedSdk.Source);
        Assert.Equal(
            ServerIdentitySource.Unavailable,
            identity.ConnectedSpatialAnalyzer.Source);
        Assert.False(identity.AllowsExecution);
    }
}
