using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Grpc.Core;
using Grpc.Net.Client;
using Api = global::Briosa;

return await LifecycleClientProgram.RunAsync(args).ConfigureAwait(false);

internal static class LifecycleClientProgram
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "The external probe emits only a stable, value-free failure code.")]
    public static async Task<int> RunAsync(string[] arguments)
    {
        LifecycleOptions? options = null;
        try
        {
            options = LifecycleOptions.Parse(arguments);
            using var timeout = new CancellationTokenSource(options.Timeout);
            using var channel = GrpcChannel.ForAddress(options.Address);
            var sdk = new global::Briosa.SpatialAnalyzerSdkLifecycle
                .SpatialAnalyzerSdkLifecycleClient(channel);
            var application = new global::Briosa.SpatialAnalyzerLifecycle
                .SpatialAnalyzerLifecycleClient(channel);
            var discovery = new global::Briosa.DiscoveryService.DiscoveryServiceClient(channel);
            if (options.CleanupFailedHandoff ||
                (options.Scenario == LifecycleScenario.StopSdk && options.ExpectedSdkGeneration.HasValue) ||
                options.Scenario is LifecycleScenario.CleanupOwned or LifecycleScenario.Owned or LifecycleScenario.External or
                LifecycleScenario.SdkLossPrepare or LifecycleScenario.SdkLossRecover)
            {
                options = options with
                {
                    CleanupBounds = await ReadCleanupBounds(discovery, options, timeout.Token).ConfigureAwait(false)
                };
            }
            var outcome = options.Scenario switch
            {
                LifecycleScenario.Inert => await Inert(
                    sdk,
                    application,
                    options,
                    timeout.Token).ConfigureAwait(false),
                LifecycleScenario.Owned => await Owned(
                    sdk,
                    application,
                    discovery,
                    options,
                    timeout.Token).ConfigureAwait(false),
                LifecycleScenario.External => await External(
                    sdk,
                    application,
                    discovery,
                    options,
                    stopSdk: true,
                    timeout.Token).ConfigureAwait(false),
                LifecycleScenario.ExternalConnect or LifecycleScenario.ExternalIdentityMismatch => await External(
                    sdk,
                    application,
                    discovery,
                    options,
                    stopSdk: false,
                    timeout.Token).ConfigureAwait(false),
                LifecycleScenario.StopSdk => await StopCurrentSdk(
                    sdk,
                    application,
                    options,
                    timeout.Token).ConfigureAwait(false),
                LifecycleScenario.CleanupOwned => await CleanupOwned(sdk, application, options).ConfigureAwait(false),
                LifecycleScenario.StartSdk => await StartOnly(
                    sdk,
                    application,
                    options,
                    timeout.Token).ConfigureAwait(false),
                LifecycleScenario.SdkLossPrepare => await SdkLossPrepare(
                    sdk,
                    application,
                    discovery,
                    options,
                    timeout.Token).ConfigureAwait(false),
                LifecycleScenario.SdkLossRecover => await SdkLossRecover(
                    sdk,
                    application,
                    discovery,
                    options,
                    timeout.Token).ConfigureAwait(false),
                _ => throw new LifecycleFailureException(
                    "unsupported-lifecycle-scenario")
            };
            if (outcome is not null)
            {
                WriteReport(outcome);
            }
            return 0;
        }
        catch (LifecycleFailureException exception)
        {
            WriteFailure(options, exception.DiagnosticCode);
            return 1;
        }
        catch (RpcException exception)
        {
            WriteFailure(options, RpcDiagnosticCode(exception));
            return 1;
        }
        catch (Exception)
        {
            WriteFailure(options, "lifecycle-client-unexpected-failure");
            return 1;
        }
    }

    private static async Task<object> Inert(
        global::Briosa.SpatialAnalyzerSdkLifecycle
            .SpatialAnalyzerSdkLifecycleClient sdk,
        global::Briosa.SpatialAnalyzerLifecycle
            .SpatialAnalyzerLifecycleClient application,
        LifecycleOptions options,
        CancellationToken cancellationToken)
    {
        var sdkState = await GetSdk(sdk, options, cancellationToken)
            .ConfigureAwait(false);
        var applicationState = await GetApplication(
            application,
            options,
            cancellationToken).ConfigureAwait(false);
        Require(
            sdkState.SdkState == global::Briosa.SpatialAnalyzerSdkState.Stopped &&
            !sdkState.HasSdkGeneration &&
            !sdkState.ReadyForMp,
            "manual-server-startup-not-inert");
        return Report(options, sdkState, applicationState, "inert");
    }

    private static async Task<object> Owned(
        global::Briosa.SpatialAnalyzerSdkLifecycle
            .SpatialAnalyzerSdkLifecycleClient sdk,
        global::Briosa.SpatialAnalyzerLifecycle
            .SpatialAnalyzerLifecycleClient application,
        global::Briosa.DiscoveryService.DiscoveryServiceClient discovery,
        LifecycleOptions options,
        CancellationToken cancellationToken)
    {
        var initialApplication = await GetApplication(
            application,
            options,
            cancellationToken).ConfigureAwait(false);
        Require(
            initialApplication.ApplicationState ==
                global::Briosa.SpatialAnalyzerApplicationState.NotRunning,
            "owned-scenario-requires-no-spatial-analyzer");
        var started = await StartSdk(sdk, options, cancellationToken)
            .ConfigureAwait(false);
        int? sdkGeneration = started.SdkGeneration;
        int? applicationGeneration = null;
        var sdkStopFailed = false;
        var observed = false;
        Api.SpatialAnalyzerSdkLifecycleState reconnected;
        Api.RuntimeIdentityEvidence? identity;
        Api.SpatialAnalyzerLifecycleState? closed;
        try
        {
            var launched = await Launch(application, options, cancellationToken).ConfigureAwait(false);
            applicationGeneration = launched.ApplicationGeneration;
            var connected = await Connect(sdk, discovery, started.SdkGeneration, options, cancellationToken).ConfigureAwait(false);
            RequireReady(connected, started.SdkGeneration, launched.ApplicationGeneration);
            try
            {
                _ = await StopSdk(sdk, started.SdkGeneration, Deadline(options), cancellationToken).ConfigureAwait(false);
            }
            catch (RpcException)
            {
                sdkStopFailed = true;
                throw;
            }
            sdkGeneration = null;

            var restarted = await StartSdk(sdk, options, cancellationToken).ConfigureAwait(false);
            Require(restarted.SdkGeneration > started.SdkGeneration, "sdk-generation-did-not-advance");
            sdkGeneration = restarted.SdkGeneration;
            reconnected = await Connect(sdk, discovery, restarted.SdkGeneration, options, cancellationToken).ConfigureAwait(false);
            RequireReady(reconnected, restarted.SdkGeneration, launched.ApplicationGeneration);
            identity = await GetReadyIdentity(discovery, options, cancellationToken).ConfigureAwait(false);
            observed = true;
        }
        finally
        {
            (_, closed) = await TearDown(sdk, application, sdkGeneration, applicationGeneration, options,
                preservePrimaryFailure: !observed, cancellationToken, sdkStopFailed).ConfigureAwait(false);
        }

        Require(
            closed is
            {
                ApplicationState: Api.SpatialAnalyzerApplicationState.NotRunning,
                Ownership: Api.SpatialAnalyzerOwnership.None
            },
            "owned-spatial-analyzer-did-not-close");
        return Report(options, reconnected, closed!, "owned-complete", identity);
    }

    private static async Task<object?> External(
        global::Briosa.SpatialAnalyzerSdkLifecycle
            .SpatialAnalyzerSdkLifecycleClient sdk,
        global::Briosa.SpatialAnalyzerLifecycle
            .SpatialAnalyzerLifecycleClient application,
        global::Briosa.DiscoveryService.DiscoveryServiceClient discovery,
        LifecycleOptions options,
        bool stopSdk,
        CancellationToken cancellationToken)
    {
        var applicationState = await GetApplication(
            application,
            options,
            cancellationToken).ConfigureAwait(false);
        Require(
            applicationState.ApplicationState ==
                global::Briosa.SpatialAnalyzerApplicationState.Running &&
            applicationState.Ownership ==
                global::Briosa.SpatialAnalyzerOwnership.External &&
            applicationState.HasApplicationGeneration,
            "external-scenario-requires-one-external-spatial-analyzer");
        var started = await StartSdk(sdk, options, cancellationToken)
            .ConfigureAwait(false);
        if (options.Scenario == LifecycleScenario.ExternalIdentityMismatch)
        {
            var blocked = await RequireIdentityMismatch(sdk, discovery, started.SdkGeneration, options, cancellationToken)
                .ConfigureAwait(false);
            return Report(options, blocked, applicationState, "external-identity-mismatch");
        }

        var observed = false;
        Api.SpatialAnalyzerSdkLifecycleState connected;
        Api.SpatialAnalyzerSdkLifecycleState? stopped = null;
        Api.RuntimeIdentityEvidence? identity;
        try
        {
            connected = await Connect(sdk, discovery, started.SdkGeneration, options, cancellationToken).ConfigureAwait(false);
            RequireReady(connected, started.SdkGeneration, applicationState.ApplicationGeneration);
            identity = await GetReadyIdentity(discovery, options, cancellationToken).ConfigureAwait(false);
            if (!stopSdk)
            {
                WriteReport(Report(options, connected, applicationState, "external-connected", identity));
            }
            observed = true;
        }
        finally
        {
            if (stopSdk || (options.CleanupFailedHandoff && !observed))
            {
                (stopped, _) = await TearDown(sdk, application, started.SdkGeneration, null, options,
                    preservePrimaryFailure: !observed, cancellationToken).ConfigureAwait(false);
            }
        }

        if (!stopSdk)
        {
            return null;
        }

        var stillExternal = await GetApplication(
            application,
            options,
            cancellationToken).ConfigureAwait(false);
        Require(
            stillExternal.ApplicationState ==
                global::Briosa.SpatialAnalyzerApplicationState.Running &&
            stillExternal.Ownership ==
                global::Briosa.SpatialAnalyzerOwnership.External,
            "external-spatial-analyzer-was-not-preserved");
        return Report(options, stopped!, stillExternal, "external-preserved", identity);
    }

    private static async Task<object> StopCurrentSdk(
        global::Briosa.SpatialAnalyzerSdkLifecycle
            .SpatialAnalyzerSdkLifecycleClient sdk,
        global::Briosa.SpatialAnalyzerLifecycle
            .SpatialAnalyzerLifecycleClient application,
        LifecycleOptions options,
        CancellationToken cancellationToken)
    {
        options.SdkStopConfirmedAfterFailure = false;
        var current = await GetSdk(sdk, options, cancellationToken)
            .ConfigureAwait(false);
        options.SdkStopConfirmedAfterFailure = IsSdkStopped(current);
        Require(current.HasSdkGeneration && current.SdkGeneration > 0 &&
            (options.ExpectedSdkGeneration is null || current.SdkGeneration == options.ExpectedSdkGeneration),
            "sdk-generation-not-active");
        Api.SpatialAnalyzerSdkLifecycleState stopped;
        try
        {
            stopped = await StopSdk(sdk, current.SdkGeneration, Deadline(options), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (RpcException) when (options.ExpectedSdkGeneration.HasValue)
        {
            _ = await RecoverFailedStop(sdk, current.SdkGeneration, options).ConfigureAwait(false);
            throw;
        }
        options.SdkStopConfirmedAfterFailure = IsSdkStopped(stopped);
        var applicationState = await GetApplication(
            application,
            options,
            cancellationToken).ConfigureAwait(false);
        return Report(options, stopped, applicationState, "sdk-stopped");
    }

    private static async Task<object> StartOnly(
        global::Briosa.SpatialAnalyzerSdkLifecycle
            .SpatialAnalyzerSdkLifecycleClient sdk,
        global::Briosa.SpatialAnalyzerLifecycle
            .SpatialAnalyzerLifecycleClient application,
        LifecycleOptions options,
        CancellationToken cancellationToken)
    {
        var started = await StartSdk(sdk, options, cancellationToken)
            .ConfigureAwait(false);
        var applicationState = await GetApplication(
            application,
            options,
            cancellationToken).ConfigureAwait(false);
        return Report(options, started, applicationState, "sdk-started");
    }

    private static async Task<object> CleanupOwned(
        Api.SpatialAnalyzerSdkLifecycle.SpatialAnalyzerSdkLifecycleClient sdk,
        Api.SpatialAnalyzerLifecycle.SpatialAnalyzerLifecycleClient application,
        LifecycleOptions options)
    {
        var confirmation = await ConfirmSdkStopped(sdk, options.ExpectedSdkGeneration, options.CleanupBounds)
            .ConfigureAwait(false);
        var stopped = confirmation.State;
        var stopFailure = confirmation.StopError ?? confirmation.ReadError;
        options.SdkStopConfirmedAfterFailure = stopped is not null;
        if (confirmation.StopError is not null)
        {
            AddSecondaryCleanupError(options, confirmation.ReadError);
        }
        if (stopped is null)
        {
            if (stopFailure is not null) ExceptionDispatchInfo.Throw(stopFailure);
            throw new LifecycleFailureException("owned-cleanup-sdk-stop-unconfirmed");
        }

        var deadline = CleanupDeadline(options.CleanupBounds?.CloseOwnedSpatialAnalyzerMilliseconds, fallbackSeconds: 45);
        Api.SpatialAnalyzerLifecycleState? current = null;
        try
        {
            current = (await application.GetSpatialAnalyzerStateAsync(new Api.GetSpatialAnalyzerStateRequest(),
                deadline: deadline).ResponseAsync.ConfigureAwait(false)).State;
            if (current is not { ApplicationState: Api.SpatialAnalyzerApplicationState.NotRunning,
                Ownership: Api.SpatialAnalyzerOwnership.None, HasApplicationGeneration: false })
            {
                current = await CloseOwnedApplication(application, options.ExpectedApplicationGeneration!.Value,
                    deadline, CancellationToken.None).ConfigureAwait(false);
            }
            Require(current is { ApplicationState: Api.SpatialAnalyzerApplicationState.NotRunning,
                Ownership: Api.SpatialAnalyzerOwnership.None }, "owned-spatial-analyzer-did-not-close");
        }
        catch (Exception exception) when (stopFailure is not null && exception is RpcException or LifecycleFailureException)
        {
            AddSecondaryCleanupError(options, exception);
        }
        if (stopFailure is not null) ExceptionDispatchInfo.Throw(stopFailure);
        return Report(options, stopped, current!, "owned-cleanup-complete");
    }

    private static async Task<object?> SdkLossPrepare(
        global::Briosa.SpatialAnalyzerSdkLifecycle
            .SpatialAnalyzerSdkLifecycleClient sdk,
        global::Briosa.SpatialAnalyzerLifecycle
            .SpatialAnalyzerLifecycleClient application,
        global::Briosa.DiscoveryService.DiscoveryServiceClient discovery,
        LifecycleOptions options,
        CancellationToken cancellationToken)
    {
        var initialApplication = await GetApplication(application, options, cancellationToken).ConfigureAwait(false);
        Require(initialApplication.ApplicationState == Api.SpatialAnalyzerApplicationState.NotRunning,
            "sdk-loss-scenario-requires-no-spatial-analyzer");
        var started = await StartSdk(sdk, options, cancellationToken)
            .ConfigureAwait(false);
        int? applicationGeneration = null;
        var handedOff = false;
        try
        {
            var launched = await Launch(application, options, cancellationToken).ConfigureAwait(false);
            applicationGeneration = launched.ApplicationGeneration;
            var connected = await Connect(sdk, discovery, started.SdkGeneration, options, cancellationToken).ConfigureAwait(false);
            RequireReady(connected, started.SdkGeneration, launched.ApplicationGeneration);
            var identity = await GetReadyIdentity(discovery, options, cancellationToken).ConfigureAwait(false);
            WriteReport(Report(options, connected, launched, "awaiting-sdk-loss", identity));
            handedOff = true;
            return null;
        }
        finally
        {
            if (!handedOff)
            {
                _ = await TearDown(sdk, application, started.SdkGeneration, applicationGeneration, options,
                    preservePrimaryFailure: true, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async Task<object> SdkLossRecover(
        global::Briosa.SpatialAnalyzerSdkLifecycle
            .SpatialAnalyzerSdkLifecycleClient sdk,
        global::Briosa.SpatialAnalyzerLifecycle
            .SpatialAnalyzerLifecycleClient application,
        global::Briosa.DiscoveryService.DiscoveryServiceClient discovery,
        LifecycleOptions options,
        CancellationToken cancellationToken)
    {
        var preparedSdkGeneration = options.ExpectedSdkGeneration!.Value;
        var preparedApplicationGeneration = options.ExpectedApplicationGeneration!.Value;
        var faulted = await WaitForSdk(
            sdk,
            state => state.SdkState == Api.SpatialAnalyzerSdkState.Faulted ||
                !state.HasSdkGeneration || state.SdkGeneration != preparedSdkGeneration,
            options,
            cancellationToken).ConfigureAwait(false);
        Require(
            faulted.SdkState == Api.SpatialAnalyzerSdkState.Faulted &&
            faulted.HasSdkGeneration && faulted.SdkGeneration == preparedSdkGeneration &&
            faulted.LastIncident is { TerminationKind: Api.SpatialAnalyzerSdkTerminationKind.SdkProcessExited } incident &&
            incident.SdkGeneration == preparedSdkGeneration &&
            !faulted.ReadyForMp,
            "sdk-loss-incident-not-observed");
        var applicationState = await GetApplication(application, options, cancellationToken).ConfigureAwait(false);
        Require(applicationState.ApplicationState == Api.SpatialAnalyzerApplicationState.Running &&
            applicationState.Ownership == Api.SpatialAnalyzerOwnership.ServerLaunched &&
            applicationState.HasApplicationGeneration &&
            applicationState.ApplicationGeneration == preparedApplicationGeneration,
            "sdk-loss-application-not-owned");
        var recovered = await sdk.RecoverSpatialAnalyzerSdkAsync(
            new global::Briosa.RecoverSpatialAnalyzerSdkRequest
            {
                ExpectedSdkGeneration = preparedSdkGeneration,
                Mode = global::Briosa.SpatialAnalyzerSdkRecoveryMode.ReplaceWithoutReplay
            },
            deadline: Deadline(options),
            cancellationToken: cancellationToken).ResponseAsync.ConfigureAwait(false);
        int? sdkGeneration = recovered.State.HasSdkGeneration && recovered.State.SdkGeneration > preparedSdkGeneration
            ? recovered.State.SdkGeneration : null;
        var observed = false;
        Api.RuntimeIdentityEvidence? identity;
        Api.SpatialAnalyzerLifecycleState? closed;
        try
        {
            Require(
                recovered.State.SdkState == Api.SpatialAnalyzerSdkState.Running &&
                recovered.State.ConnectionState == Api.SpatialAnalyzerConnectionState.Disconnected &&
                sdkGeneration.HasValue &&
                recovered.State.LastIncident is not null &&
                !recovered.State.ReadyForMp,
                "sdk-recovery-did-not-create-disconnected-generation");
            var connected = await Connect(sdk, discovery, recovered.State.SdkGeneration, options, cancellationToken).ConfigureAwait(false);
            RequireReady(connected, recovered.State.SdkGeneration, preparedApplicationGeneration);
            identity = await GetReadyIdentity(discovery, options, cancellationToken).ConfigureAwait(false);
            observed = true;
        }
        finally
        {
            (_, closed) = await TearDown(sdk, application, sdkGeneration, preparedApplicationGeneration, options,
                preservePrimaryFailure: !observed, cancellationToken).ConfigureAwait(false);
        }

        return Report(options, recovered.State, closed!, "sdk-loss-recovered", identity);
    }

    private static async Task<global::Briosa.SpatialAnalyzerSdkLifecycleState> StartSdk(
        global::Briosa.SpatialAnalyzerSdkLifecycle
            .SpatialAnalyzerSdkLifecycleClient client,
        LifecycleOptions options,
        CancellationToken cancellationToken)
    {
        var response = await client.StartSpatialAnalyzerSdkAsync(
            new global::Briosa.StartSpatialAnalyzerSdkRequest(),
            deadline: Deadline(options),
            cancellationToken: cancellationToken).ResponseAsync.ConfigureAwait(false);
        Require(
            response.State.SdkState == global::Briosa.SpatialAnalyzerSdkState.Running &&
            response.State.ConnectionState ==
                global::Briosa.SpatialAnalyzerConnectionState.Disconnected &&
            response.State.HasSdkGeneration &&
            response.State.SdkGeneration > 0 &&
            !response.State.ReadyForMp,
            "sdk-did-not-start-disconnected");
        return response.State;
    }

    private static async Task<global::Briosa.SpatialAnalyzerLifecycleState> Launch(
        global::Briosa.SpatialAnalyzerLifecycle
            .SpatialAnalyzerLifecycleClient client,
        LifecycleOptions options,
        CancellationToken cancellationToken)
    {
        var response = await client.LaunchSpatialAnalyzerAsync(
            new global::Briosa.LaunchSpatialAnalyzerRequest
            {
                StartMinimized = options.StartMinimized
            },
            deadline: Deadline(options),
            cancellationToken: cancellationToken).ResponseAsync.ConfigureAwait(false);
        Require(
            response.State.ApplicationState ==
                global::Briosa.SpatialAnalyzerApplicationState.Running &&
            response.State.Ownership ==
                global::Briosa.SpatialAnalyzerOwnership.ServerLaunched &&
            response.State.HasApplicationGeneration &&
            response.State.ApplicationGeneration > 0,
            "spatial-analyzer-was-not-launched-owned");
        return response.State;
    }

    private static async Task<global::Briosa.SpatialAnalyzerSdkLifecycleState> Connect(
        global::Briosa.SpatialAnalyzerSdkLifecycle
            .SpatialAnalyzerSdkLifecycleClient client,
        global::Briosa.DiscoveryService.DiscoveryServiceClient discovery,
        int generation,
        LifecycleOptions options,
        CancellationToken cancellationToken)
    {
        if (options.RequireNoConnectedSaAttestation)
        {
            // The inert snapshot has no identity. Starting the disconnected
            // SDK publishes the effective attestation before Connect can probe.
            var info = await GetServerInfo(discovery, options, cancellationToken).ConfigureAwait(false);
            Require(info.SpatialAnalyzerConnectionState == global::Briosa.SpatialAnalyzerConnectionState.Disconnected &&
                !info.ReadyForMp &&
                info.ConnectedSpatialAnalyzerIdentity is
                { Source: global::Briosa.RuntimeIdentityEvidenceSource.Unavailable, HasVersion: false },
                "connected-spatial-analyzer-attestation-not-absent");
        }

        return (await client.ConnectToSpatialAnalyzerAsync(
            new global::Briosa.ConnectToSpatialAnalyzerRequest
            {
                ExpectedSdkGeneration = generation
            },
            deadline: Deadline(options),
            cancellationToken: cancellationToken).ResponseAsync.ConfigureAwait(false)).State;
    }

    private static async Task<global::Briosa.SpatialAnalyzerSdkLifecycleState> RequireIdentityMismatch(
        global::Briosa.SpatialAnalyzerSdkLifecycle.SpatialAnalyzerSdkLifecycleClient sdk,
        global::Briosa.DiscoveryService.DiscoveryServiceClient discovery,
        int generation,
        LifecycleOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            _ = await Connect(sdk, discovery, generation, options, cancellationToken).ConfigureAwait(false);
        }
        catch (RpcException exception) when (exception.StatusCode == StatusCode.FailedPrecondition)
        {
            var detail = exception.Trailers.GetValueBytes("briosa-spatial-analyzer-sdk-lifecycle-error-bin");
            if (detail is not null)
            {
                var failure = global::Briosa.SpatialAnalyzerSdkLifecycleError.Parser.ParseFrom(detail);
                if (failure.Kind == global::Briosa.SpatialAnalyzerSdkLifecycleFailureKind.IdentityMismatch &&
                    failure.DiagnosticCode == "runtime-identity-not-ready" &&
                    failure.State is { ReadyForMp: false })
                {
                    return failure.State;
                }
            }
        }

        throw new LifecycleFailureException("expected-runtime-identity-mismatch");
    }

    private static async Task<global::Briosa.SpatialAnalyzerSdkLifecycleState> StopSdk(
        global::Briosa.SpatialAnalyzerSdkLifecycle
            .SpatialAnalyzerSdkLifecycleClient client,
        int generation,
        DateTime deadline,
        CancellationToken cancellationToken) =>
        (await client.StopSpatialAnalyzerSdkAsync(
            new global::Briosa.StopSpatialAnalyzerSdkRequest
            {
                ExpectedSdkGeneration = generation
            },
            deadline: deadline,
            cancellationToken: cancellationToken).ResponseAsync.ConfigureAwait(false)).State;

    private static async Task<Api.SpatialAnalyzerLifecycleState> CloseOwnedApplication(
        Api.SpatialAnalyzerLifecycle.SpatialAnalyzerLifecycleClient application,
        int generation,
        DateTime deadline,
        CancellationToken cancellationToken) =>
        (await application.CloseOwnedSpatialAnalyzerAsync(
            new Api.CloseOwnedSpatialAnalyzerRequest { ExpectedApplicationGeneration = generation },
            deadline: deadline,
            cancellationToken: cancellationToken).ResponseAsync.ConfigureAwait(false)).State;

    private static async Task<(Api.SpatialAnalyzerSdkLifecycleState? Sdk, Api.SpatialAnalyzerLifecycleState? Application)> TearDown(
        Api.SpatialAnalyzerSdkLifecycle.SpatialAnalyzerSdkLifecycleClient sdk,
        Api.SpatialAnalyzerLifecycle.SpatialAnalyzerLifecycleClient application,
        int? sdkGeneration,
        int? applicationGeneration,
        LifecycleOptions options,
        bool preservePrimaryFailure,
        CancellationToken cancellationToken,
        bool sdkStopFailed = false)
    {
        // Only failure cleanup needs fresh deadlines and an independent token.
        var cleanupToken = preservePrimaryFailure ? CancellationToken.None : cancellationToken;
        Api.SpatialAnalyzerSdkLifecycleState? stopped = null;
        Api.SpatialAnalyzerLifecycleState? closed = null;
        RpcException? cleanupError = null;
        var canClose = true;
        void RecordCleanupError(RpcException? exception)
        {
            if (preservePrimaryFailure || cleanupError is not null)
            {
                AddSecondaryCleanupError(options, exception);
            }
            else
            {
                cleanupError = exception;
            }
        }

        if (sdkGeneration is { } sdkId)
        {
            if (!sdkStopFailed)
            {
                try
                {
                    var deadline = preservePrimaryFailure
                        ? CleanupDeadline(options.CleanupBounds?.StopSdkMilliseconds, fallbackSeconds: 30)
                        : options.Deadline;
                    stopped = await StopSdk(sdk, sdkId, deadline, cleanupToken).ConfigureAwait(false);
                    canClose = IsSdkStopped(stopped);
                    options.SdkStopConfirmedAfterFailure = canClose;
                }
                catch (RpcException exception)
                {
                    RecordCleanupError(exception);
                    sdkStopFailed = true;
                }
            }
            if (sdkStopFailed)
            {
                canClose = await RecoverFailedStop(sdk, sdkId, options).ConfigureAwait(false);
            }
        }
        else if (applicationGeneration.HasValue)
        {
            // A failed restart or recovery may have created a generation whose
            // ID the caller never received. Close only if none is active.
            var current = await ConfirmSdkStopped(sdk, null, options.CleanupBounds).ConfigureAwait(false);
            canClose = current.State is not null;
            options.SdkStopConfirmedAfterFailure = canClose;
            RecordCleanupError(current.ReadError);
        }
        if (canClose && applicationGeneration is { } applicationId)
        {
            var freshDeadline = preservePrimaryFailure || cleanupError is not null;
            try
            {
                closed = await CloseOwnedApplication(application, applicationId,
                    freshDeadline
                        ? CleanupDeadline(options.CleanupBounds?.CloseOwnedSpatialAnalyzerMilliseconds, fallbackSeconds: 45)
                        : options.Deadline,
                    freshDeadline ? CancellationToken.None : cleanupToken).ConfigureAwait(false);
            }
            catch (RpcException exception)
            {
                RecordCleanupError(exception);
            }
        }

        if (!preservePrimaryFailure && cleanupError is not null)
        {
            ExceptionDispatchInfo.Throw(cleanupError);
        }
        return (stopped, closed);
    }

    private static async Task<bool> RecoverFailedStop(
        Api.SpatialAnalyzerSdkLifecycle.SpatialAnalyzerSdkLifecycleClient sdk,
        int expectedGeneration,
        LifecycleOptions options)
    {
        var confirmation = await ConfirmSdkStopped(sdk, expectedGeneration, options.CleanupBounds).ConfigureAwait(false);
        options.SdkStopConfirmedAfterFailure = confirmation.State is not null;
        AddSecondaryCleanupError(options, confirmation.StopError);
        AddSecondaryCleanupError(options, confirmation.ReadError);
        return confirmation.State is not null;
    }

    private static async Task<SdkStopConfirmation> ConfirmSdkStopped(
        Api.SpatialAnalyzerSdkLifecycle.SpatialAnalyzerSdkLifecycleClient sdk,
        int? expectedGeneration,
        Api.LifecycleBounds? bounds)
    {
        // Stopped without a generation confirms teardown. A different or missing
        // generation in any other state prevents a Stop or Close.
        // Starting, Connecting, Verifying, Recovering, Stopping: wait for the gate
        // to settle. Running, Ready, Faulted: one pinned Stop. Faulted permits Stop
        // whether recovery is available or operator action is required. After a
        // Stop error, one read can confirm that forced shutdown still completed.
        // Unspecified, unknown, or Stopped with a generation: leave a residual.
        // Connection (unspecified/disconnected/connecting/connected/faulted/stopping)
        // and readiness (unspecified/unverified/verifying/ready/competing client/
        // operator recovery required) are observational. Stop admission uses SDK state.
        var deadline = CleanupDeadline(bounds?.StopSdkMilliseconds, fallbackSeconds: 30);
        using var timeout = new CancellationTokenSource(deadline - DateTime.UtcNow);
        RpcException? stopError = null;
        try
        {
            while (true)
            {
                var state = await GetSdk(sdk, deadline, timeout.Token).ConfigureAwait(false);
                if (IsSdkStopped(state))
                {
                    return new(state);
                }
                if (!state.HasSdkGeneration || state.SdkGeneration != expectedGeneration)
                {
                    return default;
                }
                switch (state.SdkState)
                {
                    case Api.SpatialAnalyzerSdkState.Starting:
                    case Api.SpatialAnalyzerSdkState.Connecting:
                    case Api.SpatialAnalyzerSdkState.Verifying:
                    case Api.SpatialAnalyzerSdkState.Recovering:
                    case Api.SpatialAnalyzerSdkState.Stopping:
                        await Task.Delay(TimeSpan.FromMilliseconds(200), timeout.Token).ConfigureAwait(false);
                        break;
                    case Api.SpatialAnalyzerSdkState.Ready:
                    case Api.SpatialAnalyzerSdkState.Running:
                    case Api.SpatialAnalyzerSdkState.Faulted:
                        var retryDeadline = CleanupDeadline(bounds?.StopSdkMilliseconds, fallbackSeconds: 30);
                        Api.SpatialAnalyzerSdkLifecycleState stopped;
                        try
                        {
                            stopped = await StopSdk(sdk, state.SdkGeneration, retryDeadline, CancellationToken.None)
                                .ConfigureAwait(false);
                        }
                        catch (RpcException exception)
                        {
                            stopError = exception;
                            var confirmationDeadline = CleanupDeadline(bounds?.StopSdkMilliseconds, fallbackSeconds: 30);
                            stopped = await GetSdk(sdk, confirmationDeadline, CancellationToken.None).ConfigureAwait(false);
                        }
                        return new(IsSdkStopped(stopped) ? stopped : null, stopError);
                    default:
                        return default;
                }
            }
        }
        catch (RpcException exception)
        {
            return new(null, stopError, exception);
        }
        catch (OperationCanceledException)
        {
            return new(null, stopError);
        }
    }

    private static bool IsSdkStopped(Api.SpatialAnalyzerSdkLifecycleState? state) =>
        state is { SdkState: Api.SpatialAnalyzerSdkState.Stopped, HasSdkGeneration: false };

    private readonly record struct SdkStopConfirmation(
        Api.SpatialAnalyzerSdkLifecycleState? State,
        RpcException? StopError = null,
        RpcException? ReadError = null);

    private static async Task<Api.LifecycleBounds?> ReadCleanupBounds(
        Api.DiscoveryService.DiscoveryServiceClient discovery,
        LifecycleOptions options,
        CancellationToken cancellationToken)
    {
        // Snapshot discovery before any state changes, with a short independent wait.
        var deadline = DateTime.UtcNow.AddSeconds(2);
        try
        {
            var info = await discovery.GetServerInfoAsync(new Api.GetServerInfoRequest(),
                deadline: deadline < options.Deadline ? deadline : options.Deadline,
                cancellationToken: cancellationToken).ResponseAsync.ConfigureAwait(false);
            return info.LifecycleBounds;
        }
        catch (RpcException)
        {
            return null;
        }
    }

    private static DateTime CleanupDeadline(uint? publishedMilliseconds, int fallbackSeconds) =>
        DateTime.UtcNow + (publishedMilliseconds is > 0
            // Give the server up to its ten-minute application bound, plus RPC overhead.
            ? TimeSpan.FromMilliseconds(Math.Min(publishedMilliseconds.Value, 600_000U)) + TimeSpan.FromSeconds(5)
            : TimeSpan.FromSeconds(fallbackSeconds));

    private static Task<Api.SpatialAnalyzerSdkLifecycleState> GetSdk(
        Api.SpatialAnalyzerSdkLifecycle.SpatialAnalyzerSdkLifecycleClient client,
        LifecycleOptions options,
        CancellationToken cancellationToken) =>
        GetSdk(client, Deadline(options), cancellationToken);

    private static async Task<global::Briosa.SpatialAnalyzerSdkLifecycleState> GetSdk(
        global::Briosa.SpatialAnalyzerSdkLifecycle
            .SpatialAnalyzerSdkLifecycleClient client,
        DateTime deadline,
        CancellationToken cancellationToken) =>
        (await client.GetSpatialAnalyzerSdkStateAsync(
            new global::Briosa.GetSpatialAnalyzerSdkStateRequest(),
            deadline: deadline,
            cancellationToken: cancellationToken).ResponseAsync.ConfigureAwait(false)).State;

    private static async Task<global::Briosa.SpatialAnalyzerLifecycleState> GetApplication(
        global::Briosa.SpatialAnalyzerLifecycle
            .SpatialAnalyzerLifecycleClient client,
        LifecycleOptions options,
        CancellationToken cancellationToken) =>
        (await client.GetSpatialAnalyzerStateAsync(
            new global::Briosa.GetSpatialAnalyzerStateRequest(),
            deadline: Deadline(options),
            cancellationToken: cancellationToken).ResponseAsync.ConfigureAwait(false)).State;

    private static async Task<global::Briosa.SpatialAnalyzerSdkLifecycleState> WaitForSdk(
        global::Briosa.SpatialAnalyzerSdkLifecycle
            .SpatialAnalyzerSdkLifecycleClient client,
        Func<global::Briosa.SpatialAnalyzerSdkLifecycleState, bool> predicate,
        LifecycleOptions options,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            var state = await GetSdk(client, options, cancellationToken)
                .ConfigureAwait(false);
            if (predicate(state))
            {
                return state;
            }

            await Task.Delay(
                TimeSpan.FromMilliseconds(200),
                cancellationToken).ConfigureAwait(false);
        }
    }

    private static void RequireReady(
        global::Briosa.SpatialAnalyzerSdkLifecycleState state,
        int sdkGeneration,
        int applicationGeneration) =>
        Require(
            state.SdkState == global::Briosa.SpatialAnalyzerSdkState.Ready &&
            state.ConnectionState ==
                global::Briosa.SpatialAnalyzerConnectionState.Connected &&
            state.ExecutionReadinessState ==
                global::Briosa.SpatialAnalyzerExecutionReadinessState.ExecutionReady &&
            state.ReadyForMp &&
            state.HasSdkGeneration &&
            state.SdkGeneration == sdkGeneration &&
            state.HasApplicationGeneration &&
            state.ApplicationGeneration == applicationGeneration,
            "sdk-did-not-become-execution-ready");

    private static async Task<global::Briosa.RuntimeIdentityEvidence?> GetReadyIdentity(
        global::Briosa.DiscoveryService.DiscoveryServiceClient discovery,
        LifecycleOptions options,
        CancellationToken cancellationToken)
    {
        var info = await GetServerInfo(discovery, options, cancellationToken).ConfigureAwait(false);
        Require(info.ReadyForMp, "discovery-did-not-report-ready");
        return info.ConnectedSpatialAnalyzerIdentity;
    }

    private static Task<global::Briosa.GetServerInfoResponse> GetServerInfo(
        global::Briosa.DiscoveryService.DiscoveryServiceClient discovery,
        LifecycleOptions options,
        CancellationToken cancellationToken) =>
        discovery.GetServerInfoAsync(
            new global::Briosa.GetServerInfoRequest(),
            deadline: Deadline(options),
            cancellationToken: cancellationToken).ResponseAsync;

    private static object Report(
        LifecycleOptions options,
        global::Briosa.SpatialAnalyzerSdkLifecycleState sdk,
        global::Briosa.SpatialAnalyzerLifecycleState application,
        string outcome,
        global::Briosa.RuntimeIdentityEvidence? identity = null) => new
        {
            schema_version = 1,
            success = true,
            scenario = options.ScenarioName,
            outcome,
            sdk_state = Canonical(sdk.SdkState.ToString()),
            sdk_generation = sdk.HasSdkGeneration ? sdk.SdkGeneration : (int?)null,
            application_state = Canonical(application.ApplicationState.ToString()),
            application_ownership = Canonical(application.Ownership.ToString()),
            application_generation = application.HasApplicationGeneration
                ? application.ApplicationGeneration
                : (int?)null,
            ready_for_mp = sdk.ReadyForMp,
            connected_spatial_analyzer_identity =
                identity is null ? null : new { source = Canonical(identity.Source.ToString()) },
            incident_kind = sdk.LastIncident is null
                ? null
                : Canonical(sdk.LastIncident.TerminationKind.ToString())
        };

    private static void Require(bool condition, string diagnosticCode)
    {
        if (!condition)
        {
            throw new LifecycleFailureException(diagnosticCode);
        }
    }

    private static DateTime Deadline(LifecycleOptions options) =>
        options.Deadline;

    private static string Canonical(string value) =>
        string.Concat(value.Select((character, index) =>
            index > 0 && char.IsUpper(character)
                ? $"_{char.ToUpperInvariant(character)}"
                : char.ToUpperInvariant(character).ToString()));

    private static void WriteReport(object report) =>
        Console.WriteLine(JsonSerializer.Serialize(report, JsonOptions));

    private static string RpcDiagnosticCode(RpcException exception) =>
        $"unexpected-rpc-{Canonical(exception.StatusCode.ToString())}";

    private static void AddSecondaryCleanupError(LifecycleOptions options, Exception? exception)
    {
        if (exception is RpcException rpc)
        {
            options.SecondaryCleanupDiagnosticCodes.Add(RpcDiagnosticCode(rpc));
        }
        else if (exception is LifecycleFailureException lifecycle)
        {
            options.SecondaryCleanupDiagnosticCodes.Add(lifecycle.DiagnosticCode);
        }
    }

    private static void WriteFailure(
        LifecycleOptions? options,
        string diagnosticCode)
    {
        var report = new Dictionary<string, object?>
        {
            ["schema_version"] = 1,
            ["success"] = false,
            ["scenario"] = options?.ScenarioName,
            ["diagnostic_code"] = diagnosticCode
        };
        if (options?.SdkStopConfirmedAfterFailure is { } confirmed)
        {
            report["sdk_stop_confirmed_after_failure"] = confirmed;
        }
        if (options is { SecondaryCleanupDiagnosticCodes.Count: > 0 })
        {
            report["secondary_cleanup_diagnostic_codes"] = options.SecondaryCleanupDiagnosticCodes;
        }
        Console.Error.WriteLine(JsonSerializer.Serialize(report, JsonOptions));
    }

    private enum LifecycleScenario
    {
        Inert,
        Owned,
        External,
        ExternalConnect,
        ExternalIdentityMismatch,
        StopSdk,
        CleanupOwned,
        StartSdk,
        SdkLossPrepare,
        SdkLossRecover
    }

    private sealed record LifecycleOptions(
        Uri Address,
        LifecycleScenario Scenario,
        string ScenarioName,
        TimeSpan Timeout,
        bool StartMinimized,
        bool RequireNoConnectedSaAttestation,
        bool CleanupFailedHandoff,
        int? ExpectedSdkGeneration,
        int? ExpectedApplicationGeneration)
    {
        public DateTime Deadline { get; } = DateTime.UtcNow + Timeout;
        public Api.LifecycleBounds? CleanupBounds { get; init; }
        public bool? SdkStopConfirmedAfterFailure { get; set; }
        public List<string> SecondaryCleanupDiagnosticCodes { get; } = [];

        public static LifecycleOptions Parse(string[] arguments)
        {
            var address = new Uri(
                GetArgument(arguments, "--address") ?? "http://127.0.0.1:50051",
                UriKind.Absolute);
            if (!address.IsLoopback || address.Scheme != Uri.UriSchemeHttp)
            {
                throw new LifecycleFailureException(
                    "lifecycle-address-must-be-loopback-http");
            }

            var scenarioName = GetArgument(arguments, "--scenario") ?? "inert";
            var scenario = scenarioName switch
            {
                "inert" => LifecycleScenario.Inert,
                "owned" => LifecycleScenario.Owned,
                "external" => LifecycleScenario.External,
                "external-connect" => LifecycleScenario.ExternalConnect,
                "external-identity-mismatch" => LifecycleScenario.ExternalIdentityMismatch,
                "stop-sdk" => LifecycleScenario.StopSdk,
                "cleanup-owned" => LifecycleScenario.CleanupOwned,
                "start-sdk" => LifecycleScenario.StartSdk,
                "sdk-loss-prepare" => LifecycleScenario.SdkLossPrepare,
                "sdk-loss-recover" => LifecycleScenario.SdkLossRecover,
                _ => throw new LifecycleFailureException(
                    "unsupported-lifecycle-scenario")
            };
            var timeoutSeconds = int.Parse(
                GetArgument(arguments, "--timeout-seconds") ?? "90",
                System.Globalization.CultureInfo.InvariantCulture);
            if (timeoutSeconds is < 1 or > 600)
            {
                throw new LifecycleFailureException(
                    "lifecycle-timeout-out-of-range");
            }

            var expectedSdk = ReadGeneration(arguments, "--expected-sdk-generation");
            var expectedApplication = ReadGeneration(arguments, "--expected-application-generation");
            var cleanupFailedHandoff = arguments.Contains("--cleanup-failed-handoff", StringComparer.Ordinal);
            Require(!cleanupFailedHandoff || scenario == LifecycleScenario.ExternalConnect, "unexpected-cleanup-option");
            if (scenario == LifecycleScenario.SdkLossRecover)
            {
                Require(expectedSdk.HasValue && expectedApplication.HasValue, "sdk-loss-prepared-generations-required");
            }
            else if (scenario == LifecycleScenario.CleanupOwned)
            {
                Require(expectedApplication.HasValue, "owned-cleanup-application-generation-required");
            }
            else
            {
                Require(expectedApplication is null && (expectedSdk is null || scenario == LifecycleScenario.StopSdk),
                    "unexpected-generation-options");
            }

            return new LifecycleOptions(
                address,
                scenario,
                scenarioName,
                TimeSpan.FromSeconds(timeoutSeconds),
                arguments.Contains("--start-minimized", StringComparer.Ordinal),
                arguments.Contains("--require-no-connected-sa-attestation", StringComparer.Ordinal),
                cleanupFailedHandoff,
                expectedSdk,
                expectedApplication);
        }

        private static int? ReadGeneration(string[] arguments, string name)
        {
            if (!arguments.Contains(name, StringComparer.Ordinal))
            {
                return null;
            }
            var value = GetArgument(arguments, name);
            Require(int.TryParse(value, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var generation) && generation > 0,
                "invalid-expected-generation");
            return generation;
        }

        private static string? GetArgument(string[] arguments, string name)
        {
            var index = Array.IndexOf(arguments, name);
            return index >= 0 && index + 1 < arguments.Length
                ? arguments[index + 1]
                : null;
        }
    }

    [SuppressMessage(
        "Design",
        "CA1032:Implement standard exception constructors",
        Justification = "The private exception carries one stable diagnostic code.")]
    private sealed class LifecycleFailureException(string diagnosticCode) : Exception
    {
        public string DiagnosticCode { get; } = diagnosticCode;
    }
}
