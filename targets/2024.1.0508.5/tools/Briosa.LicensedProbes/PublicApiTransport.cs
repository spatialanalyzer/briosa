using Grpc.Core;
using Grpc.Net.Client;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.LicensedProbes;

/// <summary>
/// Public-API path. It follows the SmokeClient licensed-scenario pattern:
/// loopback-only address, exact target identity, MP readiness required, typed
/// errors parsed from the trailer, and no retry. It never connects or stops the
/// SDK; the operator owns server lifecycle with the maintained lifecycle client.
/// </summary>
internal sealed class PublicApiTransport : IProbeTransport
{
    // Above the published clients' 4 MiB limit, so that probe 34 can measure and record a
    // response the published clients could not receive instead of losing it as an untyped
    // transport failure (#402). Every response the server sends today is far smaller.
    public const int MeasurementReceiveLimitBytes = 64 * 1024 * 1024;

    private readonly GrpcChannel _channel;
    private readonly TimeSpan _stepTimeout;
    private readonly TimeSpan _operatorTimeout;
    private readonly IProcessCensus _census;
    private ProbeStopSignals _signals = ProbeStopSignals.Never;
    private bool _abandoned;

    public PublicApiTransport(Uri address, TimeSpan stepTimeout, TimeSpan operatorTimeout, IProcessCensus census,
        HttpMessageHandler? httpHandler = null)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(census);
        if (!address.IsLoopback || address.Scheme != Uri.UriSchemeHttp)
        {
            throw new ArgumentException("The probe address must be loopback HTTP.", nameof(address));
        }

        _channel = GrpcChannel.ForAddress(address, new GrpcChannelOptions
        {
            MaxReceiveMessageSize = MeasurementReceiveLimitBytes,
            HttpHandler = httpHandler
        });
        _stepTimeout = stepTimeout;
        _operatorTimeout = operatorTimeout;
        _census = census;
    }

    public ProbePhase Phase => ProbePhase.PublicApi;

    public async Task<SessionIdentity> StartAsync(ProbePlan plan, ProbeStopSignals signals, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(signals);
        _signals = signals;

        // Exactly one SA and one Briosa worker: the server's worker is the only SDK client.
        if (_census.Count(ProcessCensus.SpatialAnalyzer) != 1)
            throw new ProbeRefusedException("exactly-one-spatial-analyzer-required");
        if (_census.Count(ProcessCensus.BriosaWorker) != 1 || _census.Count(ProcessCensus.SpatialAnalyzerSdk) > 1)
            throw new ProbeRefusedException("exactly-one-sdk-client-required");

        var deadline = DateTime.UtcNow.Add(_stepTimeout);
        var discovery = new Api.DiscoveryService.DiscoveryServiceClient(_channel);
        Api.GetServerInfoResponse info;
        Api.ListCapabilitiesResponse capabilities;
        SessionIdentity? identity = null;
        try
        {
            // Each read-only discovery call is sent only while neither stop signal is raised.
            RefuseIfAbandoning();
            info = await discovery.GetServerInfoAsync(new Api.GetServerInfoRequest(), deadline: deadline,
                cancellationToken: cancellationToken).ResponseAsync.ConfigureAwait(false);
            identity = ReadIdentity(info);
            RefuseIfAbandoning(identity);
            capabilities = await discovery.ListCapabilitiesAsync(new Api.ListCapabilitiesRequest(), deadline: deadline,
                cancellationToken: cancellationToken).ResponseAsync.ConfigureAwait(false);
        }
        catch (RpcException)
        {
            throw new ProbeRefusedException("server-discovery-unavailable", identity);
        }

        if (info.Version?.SpatialAnalyzerTarget != ProbeTarget.SpatialAnalyzerTarget ||
            capabilities.SpatialAnalyzerTarget != ProbeTarget.SpatialAnalyzerTarget)
            throw new ProbeRefusedException("server-target-identity-mismatch", identity);
        if (!info.ReadyForMp || info.WorkerState != Api.WorkerRuntimeState.Ready ||
            info.SpatialAnalyzerConnectionState != Api.SpatialAnalyzerConnectionState.Connected)
            throw new ProbeRefusedException("server-not-ready-for-mp", identity);

        if (plan.SelectedProbes is [60])
        {
            // Probe 60 checks a contract introduced with Server 0.14.0. An older
            // server can ignore the opt-in and execute a strict read instead.
            if (info.Compatibility?.Major != 4 || info.Version.ProtocolPackage != "briosa" ||
                capabilities.ProtocolPackage != "briosa" || capabilities.AdmissionProfile != "standard" ||
                info.ConfiguredSpatialAnalyzerInteractionMode != Api.ConfiguredSpatialAnalyzerInteractionMode.Unchanged)
                throw new ProbeRefusedException("partial-read-server-settings-mismatch", identity);
            if (!MatchesTarget(info.ActivatedSdkIdentity) || !MatchesTarget(info.ConnectedSpatialAnalyzerIdentity) ||
                info.ConnectedSpatialAnalyzerVersion != ProbeTarget.SpatialAnalyzerTarget ||
                info.ConnectedSpatialAnalyzerVersionState != (info.ConnectedSpatialAnalyzerIdentity.Source ==
                    Api.RuntimeIdentityEvidenceSource.RuntimeVerification
                    ? Api.ConnectedSpatialAnalyzerVersionState.VerifiedMatch
                    : Api.ConnectedSpatialAnalyzerVersionState.OperatorAttestedMatch) ||
                info.SpatialAnalyzerExecutionReadinessState != Api.SpatialAnalyzerExecutionReadinessState.ExecutionReady)
                throw new ProbeRefusedException("server-target-identity-mismatch", identity);
            if (capabilities.Operations.Any(static operation => operation.Admission != Api.OperationAdmission.Admitted))
                throw new ProbeRefusedException("probe-operations-not-admitted", identity);
        }

        var admitted = capabilities.Operations.Select(static operation => operation.FullyQualifiedMethod).ToHashSet(StringComparer.Ordinal);
        if (!plan.FullyQualifiedMethods.All(admitted.Contains))
            throw new ProbeRefusedException("probe-operations-not-admitted", identity);
        return identity;
    }

    private static bool MatchesTarget(Api.RuntimeIdentityEvidence? identity) =>
        identity is
        {
            MatchState: Api.RuntimeIdentityMatchState.ExactMatch,
            Source: Api.RuntimeIdentityEvidenceSource.RuntimeVerification or Api.RuntimeIdentityEvidenceSource.OperatorAttestation,
            Version: ProbeTarget.SpatialAnalyzerTarget
        };

    private static SessionIdentity ReadIdentity(Api.GetServerInfoResponse info)
    {
        var connectedSa = info.ConnectedSpatialAnalyzerIdentity;
        var sdk = MatchesTarget(info.ActivatedSdkIdentity) ? info.ActivatedSdkIdentity : null;
        return new SessionIdentity
        {
            ActivatedSdkVersion = sdk?.Version,
            ActivatedSdkEvidence = sdk?.Source switch
            {
                Api.RuntimeIdentityEvidenceSource.RuntimeVerification => "runtime-verified",
                Api.RuntimeIdentityEvidenceSource.OperatorAttestation => "operator-attested",
                _ => null
            },
            ServerVersion = info.Version is { HasBriosaVersion: true } build
                ? ExternalValues.Version(build.BriosaVersion) : null,
            ServerSourceRevision = info.Version is { HasSourceRevision: true } revision
                ? ExternalValues.Revision(revision.SourceRevision) : null,
            ConnectedSpatialAnalyzerEvidence = connectedSa?.Source is { } source && Enum.IsDefined(source) ? source : null,
            ConnectedSpatialAnalyzerRuntimeVersion = connectedSa is { Source: Api.RuntimeIdentityEvidenceSource.RuntimeVerification, HasVersion: true } &&
                WorkerSpatialAnalyzerVersion.IsCanonical(connectedSa.Version) ? connectedSa.Version : null
        };
    }

    public async Task<ProbeOutcome> ExecuteAsync(ProbeStep step, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (Abandoning())
        {
            return ProbeOutcome.Refused(_signals.Reason);
        }

        var timeout = step.ClientTimeout ?? (step.RequiresOperator ? _operatorTimeout : _stepTimeout);
        var options = new CallOptions(deadline: DateTime.UtcNow.Add(timeout), cancellationToken: cancellationToken);
        try
        {
            return await step.Operation.InvokePublicAsync(_channel.CreateCallInvoker(), step.Request, options).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return ProbeOutcome.Unknown("grpc:client-cancelled", "client-cancelled");
        }
    }

    // The public path sends nothing on disposal; after a stop signal it sends nothing at all.
    public void Abandon() => _abandoned = true;

    private bool Abandoning() => _abandoned || _signals.Raised;

    private void RefuseIfAbandoning(SessionIdentity? identity = null)
    {
        if (Abandoning())
            throw new ProbeRefusedException(_signals.Reason, identity);
    }

    public ValueTask DisposeAsync()
    {
        _channel.Dispose();
        return ValueTask.CompletedTask;
    }
}
