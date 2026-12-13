using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipes;
using System.Text.Json;
using Briosa.Desktop;
using Briosa.Server.Operations;
using Briosa.Server.Security;
using Google.Protobuf;

namespace Briosa.Server.Services;

/// <summary>Private per-instance controller channel. Public clients retain their existing lifecycle API.</summary>
internal sealed class DesktopHost(
    DesktopHostOptions options, IHostApplicationLifetime lifetime, IConfiguration configuration,
    ServerDiscoveryService discovery, SpatialAnalyzerSdkLifecycleCoordinator sdk,
    ISpatialAnalyzerLifecycleStateProvider application, IEnumerable<ILoggerProvider> providers,
    BriosaLoggingOptions logging, LifecycleAuditLogger? auditLogger = null,
    TimeProvider? timeProvider = null) : BackgroundService
{
    /// <summary>The fixed wait used before lifecycle bounds were published; an action never waits less.</summary>
    internal static readonly TimeSpan FallbackActionBound = TimeSpan.FromMinutes(2);

    /// <summary>Room for the typed outcome to arrive after the server's own lifecycle bound expires.</summary>
    internal static readonly TimeSpan ActionReplyMargin = TimeSpan.FromSeconds(10);

    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim _clients = new(4, 4);
    private readonly HashSet<Task> _requests = [];
    private string _state = "Starting";

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Connected pipe ownership transfers to HandleAsync; failed acceptance disposes it locally.")]
    [SuppressMessage("Reliability", "CA2025:Do not pass disposable objects into unawaited tasks", Justification = "All request tasks complete in finally before the lifetime registrations and service are disposed.")]
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) return;
        using var started = lifetime.ApplicationStarted.Register(() => Volatile.Write(ref _state, "Running"));
        using var stopping = lifetime.ApplicationStopping.Register(() => Volatile.Write(ref _state, "Stopping"));
        try
        {
            if (!options.Announced)
            {
                using var process = Process.GetCurrentProcess();
                DesktopStore.Register(new(options.Instance, AppContext.BaseDirectory, process.Id, process.StartTime.ToUniversalTime().Ticks));
            }
            while (!stoppingToken.IsCancellationRequested)
            {
                await _clients.WaitAsync(stoppingToken).ConfigureAwait(false);
                var pipe = new NamedPipeServerStream(DesktopProtocol.PipeName(options.Instance), PipeDirection.InOut,
                    4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try
                {
                    await pipe.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);
                }
                catch
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    _clients.Release();
                    throw;
                }
                var request = HandleAsync(pipe, stoppingToken);
                _requests.RemoveWhere(task => task.IsCompleted);
                _requests.Add(request);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            // Optional desktop integration must not take down the API host.
        }
        finally
        {
            await Task.WhenAll(_requests).ConfigureAwait(false);
            try { DesktopStore.RemoveRegistration(options.Instance); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }

    private async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken stoppingToken)
    {
        await using (pipe.ConfigureAwait(false))
        {
            using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            readTimeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                var request = await DesktopProtocol.ReadAsync<DesktopRequest>(pipe, readTimeout.Token).ConfigureAwait(false);
                var reply = await DispatchAsync(request, stoppingToken).ConfigureAwait(false);
                using var writeTimeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                writeTimeout.CancelAfter(TimeSpan.FromSeconds(5));
                await DesktopProtocol.WriteAsync(pipe, reply, writeTimeout.Token).ConfigureAwait(false);
                // Stop only after acknowledgement has been flushed. Losing it does not authorize a replay.
                if (request.Action == DesktopAction.StopServer && reply.Accepted) lifetime.StopApplication();
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or JsonException or InvalidOperationException) { }
            finally { _clients.Release(); }
        }
    }

    internal async Task<DesktopReply> DispatchAsync(DesktopRequest request, CancellationToken cancellationToken)
    {
        bool owns = request.Instance == options.Instance && DesktopProtocol.CredentialMatches(options.Credential, request.Credential);
        bool accepted = request.Instance == options.Instance && Enum.IsDefined(request.Action) &&
            (request.Action == DesktopAction.Status || owns);
        var diagnostic = accepted ? "" : "desktop-ownership-required";
        if (accepted && request.Action != DesktopAction.Status && Volatile.Read(ref _state) != "Running")
        {
            accepted = false;
            diagnostic = "desktop-host-not-running";
        }
        if (accepted && request.Action is not (DesktopAction.Status or DesktopAction.StopServer))
        {
            var started = BestEffortDiagnostics.Timestamp(_clock);
            // The wait follows the server's own published bound for the action. When it ends, the
            // coordinator reports whether the action was withdrawn or is still finishing, and that
            // typed outcome is written as the reply. Nothing is retried.
            using var bound = new CancellationTokenSource(
                ActionBound(request.Action, discovery.CreateServerInfo().LifecycleBounds), _clock);
            using var action = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, bound.Token);
            try
            {
                switch (request.Action)
                {
                    case DesktopAction.StartSdk:
                        await sdk.StartAsync(action.Token).ConfigureAwait(false);
                        break;
                    case DesktopAction.Connect:
                        await sdk.ConnectAsync(request.ExpectedSdkGeneration, false, action.Token).ConfigureAwait(false);
                        break;
                    case DesktopAction.Reconnect:
                        await sdk.ConnectAsync(request.ExpectedSdkGeneration, true, action.Token).ConfigureAwait(false);
                        break;
                    case DesktopAction.StopSdk:
                        await sdk.StopAsync(request.ExpectedSdkGeneration, action.Token).ConfigureAwait(false);
                        break;
                    case DesktopAction.RecoverSdk:
                        await sdk.RecoverAsync(request.ExpectedSdkGeneration,
                            SpatialAnalyzerSdkRecoveryMode.ReplaceWithoutReplay, action.Token).ConfigureAwait(false);
                        break;
                }
            }
            catch (SdkLifecycleException exception)
            {
                accepted = false;
                diagnostic = exception.Detail.DiagnosticCode;
                auditLogger?.Rejected("Desktop" + request.Action, exception.StatusCode, diagnostic,
                    _clock, started);
            }
        }
        var endpoint = PublicEndpointConfiguration.Resolve(configuration);
        var address = new UriBuilder("http", endpoint.Address.ToString(), endpoint.Port).Uri;
        var log = providers.OfType<BriosaLogProvider>().SingleOrDefault();
        // The reply uses the caller's token, never the action bound that may already have expired.
        var applicationState = await application.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
        return new DesktopReply
        {
            Instance = options.Instance, Target = SpatialAnalyzerApi.TargetVersion, Endpoint = address.GetLeftPart(UriPartial.Authority),
            HostState = Volatile.Read(ref _state), CanManage = owns, Accepted = accepted, Diagnostic = diagnostic,
            LogInstance = log?.InstanceId ?? "", LogDirectory = logging.FileEnabled ? logging.Directory : null,
            ServerInfoJson = JsonFormatter.Default.Format(discovery.CreateServerInfo()),
            SdkStateJson = JsonFormatter.Default.Format(sdk.Current), ApplicationStateJson = JsonFormatter.Default.Format(applicationState)
        };
    }

    /// <summary>
    /// How long the private channel waits for an accepted lifecycle action: the server's published
    /// bound for it (Connect and Reconnect may first wait behind an application launch or close) plus
    /// a reply margin, never less than the earlier fixed wait, and never beyond what a timer can arm.
    /// </summary>
    internal static TimeSpan ActionBound(DesktopAction action, LifecycleBounds? bounds)
    {
        var milliseconds = action switch
        {
            DesktopAction.StartSdk => bounds?.StartSdkMilliseconds ?? 0,
            DesktopAction.Connect or DesktopAction.Reconnect => (ulong)(bounds?.ConnectSpatialAnalyzerMilliseconds ?? 0) +
                Math.Max(bounds?.LaunchSpatialAnalyzerMilliseconds ?? 0, bounds?.CloseOwnedSpatialAnalyzerMilliseconds ?? 0),
            DesktopAction.RecoverSdk => bounds?.RecoverSdkMilliseconds ?? 0,
            DesktopAction.StopSdk => bounds?.StopSdkMilliseconds ?? 0,
            _ => 0UL
        };
        var published = TimeSpan.FromMilliseconds(checked((long)milliseconds)) + ActionReplyMargin;
        var bound = published > FallbackActionBound ? published : FallbackActionBound;
        return bound < ServerLifecycleDiscovery.MaximumArmableTimeout ? bound : ServerLifecycleDiscovery.MaximumArmableTimeout;
    }

    public override void Dispose()
    {
        base.Dispose();
        _clients.Dispose();
    }
}
