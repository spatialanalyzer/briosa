using System.Net;
using Briosa.Server.Services;
using Briosa.Server.Workers;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Briosa.Server.Tests;

internal sealed class GrpcTestHost : IAsyncDisposable
{
    private readonly WebApplication app;

    private GrpcTestHost(WebApplication app)
    {
        this.app = app;
        Endpoint = Assert.Single(app.Urls);
        Channel = GrpcChannel.ForAddress(Endpoint);
    }

    public GrpcChannel Channel { get; }
    public string Endpoint { get; }

    public static async Task<GrpcTestHost> StartAsync<TService>(IWorkerCommandExecutor worker)
        where TService : class
        => await StartAsync(worker, app => app.MapGrpcService<TService>()).ConfigureAwait(true);

    public static async Task<GrpcTestHost> StartAsync<TFirstService, TSecondService>(IWorkerCommandExecutor worker)
        where TFirstService : class
        where TSecondService : class
        => await StartAsync(worker, app =>
        {
            app.MapGrpcService<TFirstService>();
            app.MapGrpcService<TSecondService>();
        }).ConfigureAwait(true);

    public static async Task<GrpcTestHost> StartAsync(IWorkerCommandExecutor worker, Action<WebApplication> mapServices)
        => await StartAsync(services => services.AddSingleton(new OperationExecutor(worker,
            new OperationAuditLogger(NullLogger<OperationAuditLogger>.Instance), TimeProvider.System)),
            mapServices).ConfigureAwait(true);

    /// <summary>Hosts the public SDK lifecycle service over the supplied coordinator.</summary>
    public static async Task<GrpcTestHost> StartSdkLifecycleAsync(SpatialAnalyzerSdkLifecycleCoordinator coordinator)
        => await StartAsync(services => services.AddSingleton(coordinator),
            app => app.MapGrpcService<SpatialAnalyzerSdkLifecycleService>()).ConfigureAwait(true);

    public static async Task<GrpcTestHost> StartApplicationLifecycleAsync(SpatialAnalyzerLifecycleCoordinator coordinator,
        Action<WebApplication>? configure = null)
        => await StartAsync(services => services.AddSingleton(coordinator), app =>
        {
            configure?.Invoke(app);
            app.MapGrpcService<SpatialAnalyzerLifecycleService>();
        }).ConfigureAwait(true);

    /// <summary>Hosts the public discovery service exactly as it projects the supplied state.</summary>
    public static async Task<GrpcTestHost> StartDiscoveryAsync(ServerDiscoveryService discovery)
        => await StartAsync(services => services.AddSingleton(discovery),
            app => app.MapGrpcService<ServerDiscoveryService>()).ConfigureAwait(true);

    internal static async Task<GrpcTestHost> StartAsync(
        Action<IServiceCollection> configureServices,
        Action<WebApplication> mapServices)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(WithoutMinimumDataRates);
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0,
            listener => listener.Protocols = HttpProtocols.Http2));
        // The production gRPC options, including the public inbound limit.
        builder.Services.AddBriosaGrpc();
        configureServices(builder.Services);
        var app = builder.Build();
        mapServices(app);
        try
        {
            await app.StartAsync().ConfigureAwait(true);
            return new GrpcTestHost(app);
        }
        catch
        {
            await app.DisposeAsync().ConfigureAwait(true);
            throw;
        }
    }

    /// <summary>
    /// Turns off Kestrel's minimum request-body and response data rates for an
    /// in-process test host. The host's client runs in the same test process, so the
    /// rate measures that process's own scheduling, not a slow peer. In a local
    /// experiment, a request body sent more than Kestrel's 5-second grace period after
    /// its headers made Kestrel abort the whole connection, and the call failed with a
    /// reset. On a loaded runner that can cause a reset consistent with the one in
    /// #467, whose cause the hosted run did not record. Production hosting keeps
    /// Kestrel's defaults.
    /// </summary>
    internal static void WithoutMinimumDataRates(KestrelServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Limits.MinRequestBodyDataRate = null;
        options.Limits.MinResponseDataRate = null;
    }

    public async ValueTask DisposeAsync()
    {
        Channel.Dispose();
        await app.DisposeAsync().ConfigureAwait(true);
    }
}
