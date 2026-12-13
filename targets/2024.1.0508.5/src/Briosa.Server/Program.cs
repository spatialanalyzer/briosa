using Briosa.Server.Operations;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Server.Workers;
using Microsoft.AspNetCore.Server.Kestrel.Core;

if (args is ["diagnostics"] or ["--diagnostics"])
{
    Environment.ExitCode = ServerDiagnosticsCommand.Run(Console.Out, AppContext.BaseDirectory);
    return;
}
// Every protocol descriptor is built here, on this thread, before anything can serve a
// request; built on demand, two first requests could break one (#537).
_ = ProtocolDescriptors.BuildAll();
// A refused start exits with a documented code and one value-free line.
// 2 for invalid configuration, 3 for an endpoint that cannot be bound.
WebApplicationBuilder builder;
try
{
    // Package configuration, including the operation allowlist, belongs to the
    // installation rather than the caller's working directory. An explicit
    // --contentRoot, ASPNETCORE_CONTENTROOT, or DOTNET_CONTENTROOT still wins.
    builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = args,
        ContentRootPath = HasExplicitContentRoot(args) ? null : AppContext.BaseDirectory
    });
}
catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException
    or InvalidOperationException or FormatException)
{
    // Host binding and command-line errors can include paths, switches, or rejected values.
    Environment.ExitCode = ServerStartupFailure.Refuse(ServerStartupFailureKind.InvalidConfiguration,
        ServerStartupFailure.InvalidConfigurationLine, announcement: null, logging: null);
    return;
}
DesktopHostOptions desktopOptions;
try
{
    desktopOptions = DesktopHostOptions.Create(builder.Configuration);
}
catch (InvalidOperationException exception)
{
    Environment.ExitCode = ServerStartupFailure.Refuse(ServerStartupFailureKind.InvalidConfiguration,
        ServerStartupFailure.ConfigurationLine(exception), announcement: null, logging: null);
    return;
}
using var desktopAnnouncement = new DesktopAnnouncement(desktopOptions);
try
{
    builder.Logging.AddBriosaLogging(builder.Configuration);
    builder.Services.AddSingleton(BriosaTelemetryOptions.Bind(builder.Configuration));
}
catch (InvalidOperationException)
{
    Environment.ExitCode = ServerStartupFailure.Refuse(ServerStartupFailureKind.InvalidConfiguration,
        ServerStartupFailure.ObservabilityConfigurationLine, desktopAnnouncement, logging: null);
    return;
}
// From here on the logging settings are valid, so every refusal is also logged.
try
{
    builder.Services.AddSingleton<BriosaTelemetry>();
    builder.Services.AddSingleton<LifecycleAuditLogger>();
    builder.Services.AddHostedService<BriosaTelemetryExport>();
    var publicEndpoint = PublicEndpointConfiguration.Resolve(builder.Configuration);
    builder.WebHost.ConfigureKestrel(options =>
        options.Listen(
            publicEndpoint.Address,
            publicEndpoint.Port,
            listenOptions => listenOptions.Protocols = HttpProtocols.Http2));
    builder.Services.AddBriosaGrpc();
    builder.Services.AddBriosaDevelopmentGrpcReflection(builder.Environment);
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddWorkerProcessLifecycle(builder.Configuration);
    builder.Services.AddBriosaHealthAndDiscovery();
    builder.Services.AddSingleton<SpatialAnalyzerSdkLifecycleStateProjection>();
    builder.Services.AddSingleton<ISpatialAnalyzerSdkLifecycleStateProvider>(provider =>
        provider.GetRequiredService<SpatialAnalyzerSdkLifecycleStateProjection>());
    builder.Services.AddSpatialAnalyzerLifecycle(builder.Configuration);
    builder.Services.AddSingleton<SpatialAnalyzerSdkLifecycleCoordinator>();
    builder.Services.AddSingleton<OperationExecutor>();
    builder.Services.AddSingleton(desktopOptions with { Announced = true });
    builder.Services.AddSingleton<ServerDiscoveryService>();
    builder.Services.AddHostedService<DesktopHost>();
}
catch (InvalidOperationException exception)
{
    Environment.ExitCode = ServerStartupFailure.Refuse(ServerStartupFailureKind.InvalidConfiguration,
        ServerStartupFailure.ConfigurationLine(exception), desktopAnnouncement, builder.Configuration);
    return;
}

var app = builder.Build();
try
{
    var startupLogging = app.Services.GetRequiredService<ILoggerProvider>();
    try
    {
        // The admission policy is the one setting otherwise bound lazily, during host start.
        _ = app.Services.GetRequiredService<OperationPolicy>();
    }
    catch (InvalidOperationException exception)
    {
        Environment.ExitCode = ServerStartupFailure.Refuse(ServerStartupFailureKind.InvalidConfiguration,
            ServerStartupFailure.ConfigurationLine(exception), desktopAnnouncement, startupLogging);
        return;
    }

    // After every hosted service has started, including the listening public endpoint.
    app.Lifetime.ApplicationStarted.Register(
        app.Services.GetRequiredService<LifecycleAuditLogger>().EndpointListening);

    app.MapGet("/", () => Results.Text(
        $"Briosa server {ServerBuildIdentity.Version}"));

    app.MapGrpcHealthChecksService();
    app.MapGrpcService<ServerDiscoveryService>();
    app.MapGrpcService<SpatialAnalyzerSdkLifecycleService>();
    app.MapGrpcService<SpatialAnalyzerLifecycleService>();
    app.MapSpatialAnalyzerServices();
    app.MapBriosaDevelopmentGrpcReflection();

    try
    {
        await app.StartAsync().ConfigureAwait(false);
    }
    catch (Exception exception) when (ServerStartupFailure.IsEndpointBindFailure(exception))
    {
        Environment.ExitCode = ServerStartupFailure.Refuse(ServerStartupFailureKind.EndpointBindFailed,
            ServerStartupFailure.EndpointBindFailedLine, desktopAnnouncement, startupLogging);
        return;
    }
    await app.WaitForShutdownAsync().ConfigureAwait(false);
}
finally
{
    // As app.Run() did: disposal also drains the log sinks.
    await app.DisposeAsync().ConfigureAwait(false);
}
desktopAnnouncement.Complete();

// Mirrors the host's content-root sources and their precedence.
static bool HasExplicitContentRoot(string[] arguments)
{
    var configuration = new ConfigurationBuilder()
        .AddEnvironmentVariables("ASPNETCORE_")
        .AddEnvironmentVariables("DOTNET_")
        .AddCommandLine(arguments)
        .Build();
    try
    {
        return !string.IsNullOrEmpty(configuration[HostDefaults.ContentRootKey]);
    }
    finally
    {
        (configuration as IDisposable)?.Dispose();
    }
}

internal partial class Program;
