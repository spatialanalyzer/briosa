using System.Diagnostics.CodeAnalysis;
using Briosa.Server.Operations;
using Briosa.Server.Operations.UtilityOperations;
using Briosa.Server.Security;
using Grpc.Core;
using Microsoft.Extensions.Configuration;
using Api = global::Briosa;

namespace Briosa.LicensedProbes;

/// <summary>The application and worker generations come from the successful external connection.</summary>
internal sealed record SilentReleaseConnection(
    SilentReleasePackage Package, int ApplicationGeneration, int SdkGeneration,
    bool AllowAttestedSdk, Api.SaInteractionMode RestoreMode);

/// <summary>Fixed check categories only. A failed observation does not diagnose a process or SDK fault.</summary>
internal enum SilentReleaseStop
{
    Cancelled, SessionDeadline, EvidenceDirectoryChanged, ApplicationCount, ServerCount, WorkerCount, SdkCount,
    InvalidSettings, Discovery, Admission, ApplicationState, WorkerState, SessionChanged, Sweep, Restore,
    ProcessCheckFailed
}

/// <summary>Only a verified result of the final MP can establish that the requested mode was set.</summary>
internal sealed record SilentReleaseResult(
    string Phase, Api.RuntimeIdentityEvidenceSource? SdkEvidence, SilentRegressionReport? Sweep,
    SilentRegressionDecision Restore, bool Stopped, SilentReleaseStop? Reason = null)
{
    public bool Passed => Phase == "complete" && !Stopped && Reason is null &&
        SdkEvidence is Api.RuntimeIdentityEvidenceSource.RuntimeVerification or Api.RuntimeIdentityEvidenceSource.OperatorAttestation &&
        Sweep is { Status: SilentRegressionStatus.Passed, SpatialAnalyzerTarget: SilentReleasePackage.Target } &&
        Restore == SilentRegressionDecision.Accepted &&
        Sweep.Records.Select(static record => record.Step).SequenceEqual(SilentRegressionSweep.Steps) &&
        Sweep.Records.All(static record => record.Decision == SilentRegressionDecision.Accepted);
}

/// <summary>
/// Uses an existing, exclusively reserved loopback server. This command does not start, reconnect,
/// replace or stop any process. A stop or an uncertain outcome also rules out automatic cleanup.
/// </summary>
internal sealed class SilentReleaseSession(
    CallInvoker invoker, SilentReleaseConnection expected, Func<bool> stopRequested,
    Action<SilentRegressionRecord> progress, CancellationToken cancellationToken)
{
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(60);
    private static readonly SilentRegressionOperation<Api.SetInteractionModeRequest, Api.SetInteractionModeResult> RestoreMode =
        new(SetInteractionModeOperation.Descriptor,
            static (channel, request, options) => new Api.UtilityOperations.UtilityOperationsClient(channel)
                .SetInteractionModeAsync(request, options), static result => result.Execution);

    private static readonly Lazy<string> Policy = new(static () =>
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([
                new("Briosa:Security:Operations:Profile", "standard"),
                new("Briosa:Security:Operations:Overrides:utility_operations:set_interaction_mode", "allow")
            ]).Build();
        using var lifetime = configuration as IDisposable;
        return OperationPolicy.Create(configuration, SpatialAnalyzerApi.Operations).Fingerprint;
    });

    internal static string ReleasePolicy => Policy.Value;

    private readonly SilentRegressionCaller _caller = new(invoker, CallTimeout, stopRequested, cancellationToken);

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "The evidence must distinguish a withheld restore from a lost reply, without recording exception text.")]
    public async Task<SilentReleaseResult> RunAsync()
    {
        var phase = "preflight";
        var reason = SilentReleaseStop.InvalidSettings;
        void Checking(SilentReleaseStop next) => reason = next;
        SilentReleaseStop? firstFailure = null;
        var restore = SilentRegressionDecision.NotReached;
        SilentRegressionReport? sweep = null;
        Api.RuntimeIdentityEvidenceSource? sdk = null;
        try
        {
            if (expected.ApplicationGeneration <= 0 || expected.SdkGeneration <= 0 ||
                expected.RestoreMode is not (Api.SaInteractionMode.Manual or Api.SaInteractionMode.Automatic) ||
                await CheckServerAsync(Checking).ConfigureAwait(false) is not { } observed)
                return Result(true);
            sdk = observed;

            phase = "sweep";
            reason = SilentReleaseStop.Sweep;
            sweep = await SilentRegressionSweep.RunAsync(invoker, CallTimeout, stopRequested, Report, cancellationToken)
                .ConfigureAwait(false);
            if (sweep.Status != SilentRegressionStatus.Passed ||
                !sweep.Records.Select(static record => record.Step).SequenceEqual(SilentRegressionSweep.Steps) ||
                sweep.Records.Any(static record => record.Decision != SilentRegressionDecision.Accepted))
                return Result(true);

            // A prior success cannot authorize an extra mutation on a replacement worker or application generation.
            phase = "before-restore";
            var current = await CheckServerAsync(Checking).ConfigureAwait(false);
            if (current is null) return Result(true);
            reason = SilentReleaseStop.SessionChanged;
            if (current != sdk || _caller.StopDecision() is not null)
                return Result(true);

            phase = "restore";
            reason = SilentReleaseStop.Restore;
            restore = SilentRegressionDecision.OutcomeUnknown;
            try
            {
                await _caller.CallAsync(RestoreMode, new()
                {
                    SaInteractionMode = expected.RestoreMode,
                    MeasurementPlanInteractionMode = InteractionModeSettings.MpInteractionMode,
                    MeasurementPlanDialogInteractionMode = InteractionModeSettings.MpDialogInteractionMode
                }).ConfigureAwait(false);
                restore = SilentRegressionDecision.Accepted;
            }
            catch (SilentRegressionStopException stopped)
            {
                restore = stopped.Decision;
                return Result(true);
            }

            // The launcher owns the final directory and process observation.
            // Keep a cancellation that arrived with the reply and the reply itself.
            if (cancellationToken.IsCancellationRequested) return Result(true);
            phase = "complete";
            return Result(false);
        }
        catch (Exception)
        {
            return Result(true);
        }

        SilentReleaseStop ObservedReason() =>
            cancellationToken.IsCancellationRequested ? SilentReleaseStop.Cancelled : reason;

        void Report(SilentRegressionRecord record)
        {
            // Output can block. Preserve the cause before handing a failed step to the writer.
            if (record.Decision is not (SilentRegressionDecision.Started or SilentRegressionDecision.Accepted))
                firstFailure ??= ObservedReason();
            progress(record);
        }

        SilentReleaseResult Result(bool stopped) =>
            new(phase, sdk, sweep, restore, stopped, stopped ? firstFailure ?? ObservedReason() : null);
    }

    private async Task<Api.RuntimeIdentityEvidenceSource?> CheckServerAsync(Action<SilentReleaseStop> checking)
    {
        checking(SilentReleaseStop.Discovery);
        var discovery = new Api.DiscoveryService.DiscoveryServiceClient(invoker);
        var application = new Api.SpatialAnalyzerLifecycle.SpatialAnalyzerLifecycleClient(invoker);
        var worker = new Api.SpatialAnalyzerSdkLifecycle.SpatialAnalyzerSdkLifecycleClient(invoker);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        if (_caller.StopDecision() is not null)
            return null;
        var info = await ReadAsync(discovery.GetServerInfoAsync(new Api.GetServerInfoRequest(),
            deadline: deadline, cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (!Matches(info) || _caller.StopDecision() is not null)
            return null;

        checking(SilentReleaseStop.Admission);
        var capabilities = await ReadAsync(discovery.ListCapabilitiesAsync(new Api.ListCapabilitiesRequest(),
            deadline: deadline, cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (!AdmitsPlan(capabilities) || _caller.StopDecision() is not null)
            return null;

        checking(SilentReleaseStop.ApplicationState);
        var app = await ReadAsync(application.GetSpatialAnalyzerStateAsync(new Api.GetSpatialAnalyzerStateRequest(),
            deadline: deadline, cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (app.State is not
            {
                ApplicationState: Api.SpatialAnalyzerApplicationState.Running,
                Ownership: Api.SpatialAnalyzerOwnership.External, HasApplicationGeneration: true,
                DiagnosticCode: "external-spatial-analyzer-running"
            } ||
            app.State.ApplicationGeneration != expected.ApplicationGeneration || _caller.StopDecision() is not null)
            return null;

        checking(SilentReleaseStop.WorkerState);
        var response = await ReadAsync(worker.GetSpatialAnalyzerSdkStateAsync(new Api.GetSpatialAnalyzerSdkStateRequest(),
            deadline: deadline, cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (response.State is not
            {
                SdkState: Api.SpatialAnalyzerSdkState.Ready,
                ConnectionState: Api.SpatialAnalyzerConnectionState.Connected,
                ExecutionReadinessState: Api.SpatialAnalyzerExecutionReadinessState.ExecutionReady,
                ReadyForMp: true, HasApplicationGeneration: true, HasSdkGeneration: true,
                RecoveryState: Api.SpatialAnalyzerSdkRecoveryState.NotRequired, LastIncident: null,
                DiagnosticCode: "worker-execution-ready"
            } || response.State.SdkGeneration != expected.SdkGeneration ||
            response.State.ApplicationGeneration != expected.ApplicationGeneration || _caller.StopDecision() is not null)
            return null;

        return info.ActivatedSdkIdentity.Source;
    }

    private static async Task<T> ReadAsync<T>(AsyncUnaryCall<T> call)
    {
        using (call)
        {
            var result = await call.ResponseAsync.ConfigureAwait(false);
            if (call.GetStatus().StatusCode != StatusCode.OK || call.GetTrailers().GetAll(PublicOutcomes.ErrorTrailerName).Any())
                throw new InvalidDataException("Contradictory server evidence.");
            return result;
        }
    }

    private bool Matches(Api.GetServerInfoResponse info) =>
        info is
        {
            Version:
            {
                ProtocolPackage: "briosa", SpatialAnalyzerTarget: SilentReleasePackage.Target,
                BriosaVersion: SilentReleasePackage.Version, InteropFingerprint: SilentReleasePackage.InteropFingerprint
            },
            Compatibility: { Major: 4, Revision: 0 },
            ConfiguredSpatialAnalyzerInteractionMode: Api.ConfiguredSpatialAnalyzerInteractionMode.Silent,
            TargetIsolationMode: Api.TargetIsolationMode.SingleTenant,
            WorkerState: Api.WorkerRuntimeState.Ready, ReadyForMp: true,
            SpatialAnalyzerConnectionState: Api.SpatialAnalyzerConnectionState.Connected,
            SpatialAnalyzerExecutionReadinessState: Api.SpatialAnalyzerExecutionReadinessState.ExecutionReady,
            ConnectedSpatialAnalyzerVersion: SilentReleasePackage.Target,
            ConnectedSpatialAnalyzerVersionState: Api.ConnectedSpatialAnalyzerVersionState.VerifiedMatch,
            ConnectedSpatialAnalyzerIdentity:
            {
                Source: Api.RuntimeIdentityEvidenceSource.RuntimeVerification,
                Version: SilentReleasePackage.Target, MatchState: Api.RuntimeIdentityMatchState.ExactMatch
            },
            ActivatedSdkIdentity: { Version: SilentReleasePackage.Target, MatchState: Api.RuntimeIdentityMatchState.ExactMatch }
        } && info.Version.SourceRevision == expected.Package.Revision &&
        (info.ActivatedSdkIdentity.Source == Api.RuntimeIdentityEvidenceSource.RuntimeVerification ||
            (expected.AllowAttestedSdk && info.ActivatedSdkIdentity.Source == Api.RuntimeIdentityEvidenceSource.OperatorAttestation));

    private static bool AdmitsPlan(Api.ListCapabilitiesResponse capabilities)
    {
        if (capabilities.SpatialAnalyzerTarget != SilentReleasePackage.Target || capabilities.ProtocolPackage != "briosa" ||
            capabilities.AdmissionProfile != "standard" || capabilities.PolicyFingerprint != ReleasePolicy)
            return false;

        var admitted = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var operation in capabilities.Operations)
        {
            if (operation.Admission != Api.OperationAdmission.Admitted ||
                operation.PolicyDenial is not null ||
                !admitted.TryAdd(operation.FullyQualifiedMethod, operation.OperationId))
                return false;

            // The operation alone can be admitted while the Manual and Automatic option is denied.
            if (operation.FullyQualifiedMethod == RestoreMode.FullyQualifiedMethod &&
                (operation.RequestOptions?.Options is not
                [
                {
                    FieldName: "sa_interaction_mode", Effect: Api.OperationRequestOptionEffect.InteractiveUi,
                    Condition: Api.OperationRequestOptionCondition.WhenOneOf,
                    Omission: Api.OperationRequestOptionOmission.Required,
                    Admission: Api.OperationAdmission.Admitted, PolicyDenial: null
                } option] || !option.EnablingEnumValues.SequenceEqual(
                    ["SA_INTERACTION_MODE_MANUAL", "SA_INTERACTION_MODE_AUTOMATIC"])))
                return false;
        }

        return admitted.GetValueOrDefault(RestoreMode.FullyQualifiedMethod) == RestoreMode.OperationId &&
            SilentRegressionSweep.Steps.All(step => admitted.GetValueOrDefault(step.FullyQualifiedMethod) == step.OperationId);
    }
}
