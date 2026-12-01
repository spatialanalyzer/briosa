using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Briosa;
using Google.Protobuf.Reflection;
using Grpc.Core;
using Grpc.Net.Client;
using TargetProtocol = Briosa;

if (args.Contains("--licensed-reporting-frame", StringComparer.Ordinal))
    return await LicensedReportingFrameScenarios.RunAsync(args).ConfigureAwait(false);

return args.Contains("--licensed-instrument", StringComparer.Ordinal)
    ? await LicensedInstrumentScenarios.RunAsync(args).ConfigureAwait(false)
    : await SmokeClientProgram.RunAsync(args).ConfigureAwait(false);

internal static class SmokeClientProgram
{
    private const string ExpectedSpatialAnalyzerTarget = "2024.1.0508.5";
    private const string ExpectedProtocolPackage = "briosa";
    private const string ExpectedAdmissionProfile = "standard";
    private const string ExpectedFileOperation =
        "/briosa.FileOperations/GetWorkingDirectory";
    private const string ErrorTrailerName = "briosa-operation-error-bin";
    private const string SdkLifecycleErrorTrailerName =
        "briosa-spatial-analyzer-sdk-lifecycle-error-bin";

    // lifecycle-cancellation (#305): the fake worker holds its first ConnectEx reply
    // for 3 s, so this caller deadline expires after the server accepted the Connect
    // and well before the detached exchange finishes.
    private static readonly TimeSpan InterruptedConnectDeadline = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DetachedConnectReadinessLimit = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan SdkStatePollInterval = TimeSpan.FromMilliseconds(100);

    // The smoke and licensed reads. The packaged standard profile must admit
    // them (the default-profile contract decided on #242).
    private static readonly IReadOnlyList<string> SmokeReadMethods =
        [
            ExpectedFileOperation,
            "/briosa.UtilityOperations/GetActiveUnits",
            "/briosa.UtilityOperations/GetWorkingFrameProperties",
            "/briosa.ConstructionOperations/GetActiveCollectionName",
            "/briosa.AnalysisOperations/GetNumberOfCollections",
            "/briosa.AnalysisOperations/GetIthCollectionName",
            "/briosa.AnalysisOperations/GetObjectReportingFrame",
            "/briosa.RelationshipOperations/GetRelationshipReportingFrame"
        ];
    private static readonly IReadOnlyList<ServiceDescriptor> MpServices =
        [
            TargetProtocol.AnalysisOperations.Descriptor,
            TargetProtocol.CloudAndMeshOperations.Descriptor,
            TargetProtocol.ConstructionOperations.Descriptor,
            TargetProtocol.DimensionOperations.Descriptor,
            TargetProtocol.EventOperations.Descriptor,
            TargetProtocol.FileOperations.Descriptor,
            TargetProtocol.GdtOperations.Descriptor,
            TargetProtocol.InstrumentOperations.Descriptor,
            TargetProtocol.MpSubroutines.Descriptor,
            TargetProtocol.MpTaskOverview.Descriptor,
            TargetProtocol.ProcessFlowOperations.Descriptor,
            TargetProtocol.RelationshipOperations.Descriptor,
            TargetProtocol.ReportingOperations.Descriptor,
            TargetProtocol.RobotCalibrationApplianceNodeOperations.Descriptor,
            TargetProtocol.RobotOperations.Descriptor,
            TargetProtocol.ScaleBarOperations.Descriptor,
            TargetProtocol.UtilityOperations.Descriptor,
            TargetProtocol.Variables.Descriptor,
            TargetProtocol.VectorOperations.Descriptor,
            TargetProtocol.ViewControl.Descriptor
        ];
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "The external probe must emit only a stable, value-free failure code.")]
    public static async Task<int> RunAsync(string[] arguments)
    {
        SmokeOptions? options = null;
        try
        {
            options = SmokeOptions.Parse(arguments);
            using var timeout = new CancellationTokenSource(options.Timeout);
            using var channel = GrpcChannel.ForAddress(options.Address);
            var discoveryClient = new DiscoveryService.DiscoveryServiceClient(channel);
            var sdkLifecycleClient = new TargetProtocol.SpatialAnalyzerSdkLifecycle
                .SpatialAnalyzerSdkLifecycleClient(channel);
            var fileClient = new TargetProtocol.FileOperations.FileOperationsClient(channel);
            var analysisClient =
                new TargetProtocol.AnalysisOperations.AnalysisOperationsClient(channel);
            var constructionClient =
                new TargetProtocol.ConstructionOperations.ConstructionOperationsClient(
                    channel);
            var utilityClient =
                new TargetProtocol.UtilityOperations.UtilityOperationsClient(channel);
            var deadline = DateTime.UtcNow.Add(options.Timeout);
            var serverInfo = await discoveryClient.GetServerInfoAsync(
                    new GetServerInfoRequest(),
                    deadline: deadline,
                    cancellationToken: timeout.Token)
                .ResponseAsync.ConfigureAwait(false);
            var capabilities = await discoveryClient.ListCapabilitiesAsync(
                    new ListCapabilitiesRequest(),
                    deadline: deadline,
                    cancellationToken: timeout.Token)
                .ResponseAsync.ConfigureAwait(false);
            var allCapabilities = await discoveryClient.ListCapabilitiesAsync(
                    new ListCapabilitiesRequest { IncludeDenied = true },
                    deadline: deadline,
                    cancellationToken: timeout.Token)
                .ResponseAsync.ConfigureAwait(false);

            ValidateIdentity(
                serverInfo,
                capabilities,
                options.ExpectOperation);
            ValidateCapabilityClassification(
                capabilities,
                allCapabilities,
                options.ExpectOperation);
            var outcome = await ExecuteScenario(
                    options,
                    channel,
                    sdkLifecycleClient,
                    fileClient,
                    analysisClient,
                    constructionClient,
                    utilityClient,
                    serverInfo,
                    timeout.Token)
                .ConfigureAwait(false);
            WriteReport(options, serverInfo, outcome);
            return 0;
        }
        catch (SmokeFailureException exception)
        {
            WriteFailure(options, exception.DiagnosticCode);
            return 1;
        }
        catch (RpcException exception)
        {
            WriteFailure(options, $"unexpected-rpc-{exception.StatusCode}");
            return 1;
        }
        catch (Exception)
        {
            WriteFailure(options, "smoke-client-unexpected-failure");
            return 1;
        }
    }

    private static void ValidateIdentity(
        GetServerInfoResponse serverInfo,
        ListCapabilitiesResponse capabilities,
        bool expectOperation)
    {
        if (serverInfo.Version is null ||
            serverInfo.Version.SpatialAnalyzerTarget != ExpectedSpatialAnalyzerTarget ||
            serverInfo.Version.ProtocolPackage != ExpectedProtocolPackage)
        {
            throw new SmokeFailureException("server-target-identity-mismatch");
        }

        if (capabilities.SpatialAnalyzerTarget != ExpectedSpatialAnalyzerTarget ||
            capabilities.ProtocolPackage != ExpectedProtocolPackage)
        {
            throw new SmokeFailureException("capability-target-identity-mismatch");
        }

        // The packaged profile admits a reviewed subset of the protocol. Every
        // advertised operation must be a protocol method, advertised once, and
        // never an exclusive workflow; the smoke reads must be present unless the
        // scenario denies GetWorkingDirectory with a per-operation override.
        var protocolMethods = ProtocolMethods();
        var advertisedOperations = capabilities.Operations
            .Select(operation => operation.FullyQualifiedMethod)
            .ToArray();
        var advertised = advertisedOperations.ToHashSet(StringComparer.Ordinal);
        var expectedReads = SmokeReadMethods
            .Where(method => expectOperation || method != ExpectedFileOperation);
        if (advertised.Count != advertisedOperations.Length ||
            !advertised.IsSubsetOf(protocolMethods) ||
            !expectedReads.All(advertised.Contains) ||
            advertised.Contains(ExpectedFileOperation) != expectOperation ||
            capabilities.Operations.Any(operation =>
                operation.ExecutionScope is not (OperationExecutionScope.SelfContained or
                    OperationExecutionScope.GlobalStateRead or OperationExecutionScope.GlobalStateMutation)))
        {
            throw new SmokeFailureException("operation-policy-capability-mismatch");
        }
    }

    // Discovery reports the packaged standard profile, a value-free fingerprint,
    // and each operation's reviewed classification. Denied operations, including
    // every exclusive workflow, appear only when the request sets include_denied.
    private static void ValidateCapabilityClassification(
        ListCapabilitiesResponse capabilities,
        ListCapabilitiesResponse allCapabilities,
        bool expectOperation)
    {
        if (capabilities.AdmissionProfile != ExpectedAdmissionProfile ||
            !Regex.IsMatch(capabilities.PolicyFingerprint, "^sha256:[0-9A-F]{64}$") ||
            allCapabilities.AdmissionProfile != capabilities.AdmissionProfile ||
            allCapabilities.PolicyFingerprint != capabilities.PolicyFingerprint ||
            allCapabilities.SpatialAnalyzerTarget != capabilities.SpatialAnalyzerTarget ||
            allCapabilities.ProtocolPackage != capabilities.ProtocolPackage)
        {
            throw new SmokeFailureException("capability-policy-identity-mismatch");
        }

        var workingDirectory = capabilities.Operations.SingleOrDefault(operation =>
            operation.FullyQualifiedMethod == ExpectedFileOperation);
        if (capabilities.Operations.Any(operation =>
                operation.Admission != OperationAdmission.Admitted ||
                !HasReviewedClassification(operation)) ||
            !capabilities.Operations.Any(operation => operation.RiskFlags.Count > 0) ||
            (workingDirectory is not null &&
                (workingDirectory.RiskFlags.Count != 1 ||
                    workingDirectory.RiskFlags[0] != OperationRiskFlag.FilesystemMetadata ||
                    workingDirectory.DurationClass != OperationDurationClass.Quick)))
        {
            throw new SmokeFailureException("capability-classification-mismatch");
        }

        var listed = allCapabilities.Operations
            .Select(operation => operation.FullyQualifiedMethod)
            .ToArray();
        var deniedWorkingDirectory = allCapabilities.Operations.SingleOrDefault(operation =>
            operation.FullyQualifiedMethod == ExpectedFileOperation);
        if (!allCapabilities.Operations
                .Where(operation => operation.Admission == OperationAdmission.Admitted)
                .SequenceEqual(capabilities.Operations) ||
            listed.Length <= capabilities.Operations.Count ||
            listed.Distinct(StringComparer.Ordinal).Count() != listed.Length ||
            !listed.ToHashSet(StringComparer.Ordinal).IsSubsetOf(ProtocolMethods()) ||
            allCapabilities.Operations.Any(operation =>
                !Enum.IsDefined(operation.Admission) ||
                operation.Admission == OperationAdmission.Unspecified ||
                !HasReviewedClassification(operation) ||
                (operation.ExecutionScope == OperationExecutionScope.ExclusiveWorkflow) !=
                    (operation.Admission == OperationAdmission.DeniedExclusive)) ||
            !allCapabilities.Operations.Any(operation =>
                operation.Admission == OperationAdmission.DeniedExclusive) ||
            deniedWorkingDirectory?.Admission !=
                (expectOperation ? OperationAdmission.Admitted : OperationAdmission.DeniedOverride))
        {
            throw new SmokeFailureException("denied-capability-mismatch");
        }
    }

    private static bool HasReviewedClassification(OperationCapability operation) =>
        Enum.IsDefined(operation.DurationClass) &&
        operation.DurationClass != OperationDurationClass.Unspecified &&
        Enum.IsDefined(operation.ValidationStatus) &&
        operation.ValidationStatus != OperationValidationStatus.Unspecified &&
        operation.RiskFlags.All(flag => Enum.IsDefined(flag) && flag != OperationRiskFlag.Unspecified) &&
        operation.RiskFlags.Distinct().Count() == operation.RiskFlags.Count;

    private static HashSet<string> ProtocolMethods() =>
        MpServices
            .SelectMany(service => service.Methods.Select(method =>
                $"/{service.FullName}/{method.Name}"))
            .ToHashSet(StringComparer.Ordinal);

    private static async Task<ScenarioOutcome> ExecuteScenario(
        SmokeOptions options,
        GrpcChannel channel,
        TargetProtocol.SpatialAnalyzerSdkLifecycle
            .SpatialAnalyzerSdkLifecycleClient sdkLifecycleClient,
        TargetProtocol.FileOperations.FileOperationsClient fileClient,
        TargetProtocol.AnalysisOperations.AnalysisOperationsClient analysisClient,
        TargetProtocol.ConstructionOperations.ConstructionOperationsClient
            constructionClient,
        TargetProtocol.UtilityOperations.UtilityOperationsClient utilityClient,
        GetServerInfoResponse serverInfo,
        CancellationToken cancellationToken) =>
        options.Scenario switch
        {
            SmokeScenario.Ready => await ExecuteReady(
                fileClient,
                analysisClient,
                constructionClient,
                utilityClient,
                serverInfo,
                options.Timeout,
                cancellationToken).ConfigureAwait(false),
            SmokeScenario.Unavailable => await ExecuteUnavailable(
                fileClient,
                serverInfo,
                options.Timeout,
                cancellationToken).ConfigureAwait(false),
            SmokeScenario.MpFailure => await ExecuteExpectedFailure(
                fileClient,
                serverInfo,
                options.Timeout,
                StatusCode.FailedPrecondition,
                OperationFailureKind.MpFailure,
                OutputRetrievalState.NotAttempted,
                cancellationToken).ConfigureAwait(false),
            SmokeScenario.OutputFailure => await ExecuteExpectedFailure(
                fileClient,
                serverInfo,
                options.Timeout,
                StatusCode.DataLoss,
                OperationFailureKind.OutputRetrievalFailure,
                OutputRetrievalState.Failed,
                cancellationToken).ConfigureAwait(false),
            SmokeScenario.SdkCallFaulted => await ExecuteSdkCallFaulted(
                fileClient,
                serverInfo,
                options.Timeout,
                cancellationToken).ConfigureAwait(false),
            SmokeScenario.MpPartialSuccess => await ExecuteMpPartialSuccess(
                fileClient,
                serverInfo,
                options.Timeout,
                cancellationToken).ConfigureAwait(false),
            SmokeScenario.Deadline => await ExecuteInterrupted(
                fileClient,
                serverInfo,
                useDeadline: true,
                options.Timeout,
                cancellationToken).ConfigureAwait(false),
            SmokeScenario.Cancellation => await ExecuteInterrupted(
                fileClient,
                serverInfo,
                useDeadline: false,
                options.Timeout,
                cancellationToken).ConfigureAwait(false),
            SmokeScenario.LifecycleCancellation => await ExecuteLifecycleCancellation(
                channel,
                sdkLifecycleClient,
                fileClient,
                serverInfo,
                options.Timeout,
                cancellationToken).ConfigureAwait(false),
            SmokeScenario.WatchdogRecovery => await ExecuteWatchdogRecovery(
                sdkLifecycleClient,
                fileClient,
                serverInfo,
                options.Timeout,
                cancellationToken).ConfigureAwait(false),
            SmokeScenario.PolicyDenied => await ExecutePolicyDenied(
                fileClient,
                serverInfo,
                options.Timeout,
                cancellationToken).ConfigureAwait(false),
            SmokeScenario.UnsupportedService => await ExecuteUnsupportedService(
                channel,
                serverInfo,
                options.Timeout,
                cancellationToken).ConfigureAwait(false),
            SmokeScenario.LargeResult => await ExecuteLargeResult(
                fileClient,
                serverInfo,
                options,
                cancellationToken).ConfigureAwait(false),
            _ => throw new SmokeFailureException("unsupported-smoke-scenario")
        };

    // The large-result worker returns a working directory just under the 1 MiB
    // response budget. The generated client with its default 4 MiB receive limit
    // must get all of it: the UTF-8 length and SHA-256 must equal the values the
    // conformance contract publishes.
    private static async Task<ScenarioOutcome> ExecuteLargeResult(
        TargetProtocol.FileOperations.FileOperationsClient client,
        GetServerInfoResponse serverInfo,
        SmokeOptions options,
        CancellationToken cancellationToken)
    {
        RequireReady(serverInfo);
        var result = await client.GetWorkingDirectoryAsync(
                new TargetProtocol.GetWorkingDirectoryRequest(),
                deadline: DateTime.UtcNow.Add(options.Timeout),
                cancellationToken: cancellationToken)
            .ResponseAsync.ConfigureAwait(false);
        if (!result.HasDirectory ||
            result.Execution is null ||
            result.Execution.State != MpExecutionState.Succeeded)
        {
            throw new SmokeFailureException("unexpected-operation-success-shape");
        }

        var bytes = Encoding.UTF8.GetBytes(result.Directory);
        if (bytes.LongLength != options.ExpectedUtf8Length)
        {
            throw new SmokeFailureException("large-result-length-mismatch");
        }

        if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), options.ExpectedSha256,
                StringComparison.Ordinal))
        {
            throw new SmokeFailureException("large-result-content-mismatch");
        }

        return new ScenarioOutcome(
            OperationSucceeded: true,
            StatusCode.OK,
            TypedErrorObserved: false,
            FailureKind: null,
            RecoverySucceeded: false);
    }

    private static async Task<ScenarioOutcome> ExecuteReady(
        TargetProtocol.FileOperations.FileOperationsClient fileClient,
        TargetProtocol.AnalysisOperations.AnalysisOperationsClient analysisClient,
        TargetProtocol.ConstructionOperations.ConstructionOperationsClient
            constructionClient,
        TargetProtocol.UtilityOperations.UtilityOperationsClient utilityClient,
        GetServerInfoResponse serverInfo,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        RequireReady(serverInfo);
        await RequireSuccessfulOperation(fileClient, timeout, cancellationToken)
            .ConfigureAwait(false);
        await RequireSuccessfulCollectionEnumeration(
                analysisClient,
                timeout,
                cancellationToken)
            .ConfigureAwait(false);
        await RequireSuccessfulActiveContext(
                constructionClient,
                utilityClient,
                timeout,
                cancellationToken)
            .ConfigureAwait(false);
        return new ScenarioOutcome(
            OperationSucceeded: true,
            StatusCode.OK,
            TypedErrorObserved: false,
            FailureKind: null,
            RecoverySucceeded: false);
    }

    private static async Task<ScenarioOutcome> ExecuteUnavailable(
        TargetProtocol.FileOperations.FileOperationsClient client,
        GetServerInfoResponse serverInfo,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (serverInfo.ReadyForMp)
        {
            throw new SmokeFailureException("server-unexpectedly-ready");
        }

        var error = await RequireFailure(
                client,
                timeout,
                StatusCode.Unavailable,
                cancellationToken)
            .ConfigureAwait(false);
        if (error.Kind is not (
                OperationFailureKind.SpatialAnalyzerUnavailable or
                OperationFailureKind.WorkerUnavailable))
        {
            throw new SmokeFailureException("unexpected-unavailable-kind");
        }

        return new ScenarioOutcome(
            OperationSucceeded: false,
            StatusCode.Unavailable,
            TypedErrorObserved: true,
            error.Kind.ToString(),
            RecoverySucceeded: false);
    }

    private static async Task<ScenarioOutcome> ExecutePolicyDenied(
        TargetProtocol.FileOperations.FileOperationsClient client,
        GetServerInfoResponse serverInfo,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        RequireReady(serverInfo);
        var error = await RequireFailure(
                client,
                timeout,
                StatusCode.PermissionDenied,
                cancellationToken)
            .ConfigureAwait(false);
        if (error.Kind != OperationFailureKind.PolicyDenied ||
            error.ExecutionDisposition != ExecutionDisposition.NotStarted ||
            error.RecoveryGuidance != RecoveryGuidance.None ||
            error.ReplayGuidance != ReplayGuidance.DoNotReplay ||
            error.ReplaySafety != ReplaySafety.Safe ||
            error.MpExecution is not null)
        {
            throw new SmokeFailureException("unexpected-policy-denial-shape");
        }

        return new ScenarioOutcome(
            OperationSucceeded: false,
            StatusCode.PermissionDenied,
            TypedErrorObserved: true,
            error.Kind.ToString(),
            RecoverySucceeded: false);
    }

    private static async Task<ScenarioOutcome> ExecuteExpectedFailure(
        TargetProtocol.FileOperations.FileOperationsClient client,
        GetServerInfoResponse serverInfo,
        TimeSpan timeout,
        StatusCode expectedStatus,
        OperationFailureKind expectedKind,
        OutputRetrievalState expectedRetrieval,
        CancellationToken cancellationToken)
    {
        RequireReady(serverInfo);
        var error = await RequireFailure(
                client,
                timeout,
                expectedStatus,
                cancellationToken)
            .ConfigureAwait(false);
        if (error.Kind != expectedKind ||
            error.MpExecution is null ||
            error.MpExecution.OutputRetrievals.Count != 1 ||
            error.MpExecution.OutputRetrievals[0].State != expectedRetrieval)
        {
            throw new SmokeFailureException("unexpected-operation-failure-shape");
        }

        return new ScenarioOutcome(
            OperationSucceeded: false,
            expectedStatus,
            TypedErrorObserved: true,
            error.Kind.ToString(),
            RecoverySucceeded: false);
    }

    private static async Task<ScenarioOutcome> ExecuteSdkCallFaulted(
        TargetProtocol.FileOperations.FileOperationsClient client,
        GetServerInfoResponse serverInfo,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        RequireReady(serverInfo);
        var error = await RequireFailure(
                client,
                timeout,
                StatusCode.Internal,
                cancellationToken)
            .ConfigureAwait(false);
        if (error.Kind != OperationFailureKind.SdkCallFaulted ||
            error.DiagnosticCode != "sdk-execute-step-faulted" ||
            error.ExecutionDisposition != ExecutionDisposition.StartedOutcomeUnknown ||
            error.RecoveryGuidance != RecoveryGuidance.None ||
            error.ReplayGuidance != ReplayGuidance.ReconcileBeforeReplay ||
            error.MpExecution is not { State: MpExecutionState.ResultUnavailable } ||
            error.MpExecution.HasMpResultCode)
        {
            throw new SmokeFailureException("unexpected-sdk-call-fault-shape");
        }

        // A per-call SDK fault keeps the worker generation in service.
        await RequireSuccessfulOperation(client, timeout, cancellationToken)
            .ConfigureAwait(false);
        return new ScenarioOutcome(
            OperationSucceeded: false,
            StatusCode.Internal,
            TypedErrorObserved: true,
            error.Kind.ToString(),
            RecoverySucceeded: false);
    }

    // MP code 4 (PARTIAL SUCCESS) is a completed success: the output is returned
    // and the execution says it was partial. The next call reports full success,
    // so the state belongs to each call. The third call returns code 4 without its
    // output: the typed output failure still reports PartialSuccess and the code.
    private static async Task<ScenarioOutcome> ExecuteMpPartialSuccess(
        TargetProtocol.FileOperations.FileOperationsClient client,
        GetServerInfoResponse serverInfo,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        RequireReady(serverInfo);
        var result = await client.GetWorkingDirectoryAsync(
                new TargetProtocol.GetWorkingDirectoryRequest(),
                deadline: DateTime.UtcNow.Add(timeout),
                cancellationToken: cancellationToken)
            .ResponseAsync.ConfigureAwait(false);
        if (!result.HasDirectory ||
            result.Execution is not { State: MpExecutionState.PartialSuccess, HasMpResultCode: true, MpResultCode: 4 } ||
            result.Execution.OutputRetrievals.Count != 1 ||
            result.Execution.OutputRetrievals[0].State != OutputRetrievalState.Retrieved)
        {
            throw new SmokeFailureException("unexpected-partial-success-shape");
        }

        await RequireSuccessfulOperation(client, timeout, cancellationToken)
            .ConfigureAwait(false);
        var error = await RequireFailure(
                client,
                timeout,
                StatusCode.DataLoss,
                cancellationToken)
            .ConfigureAwait(false);
        if (error.Kind != OperationFailureKind.OutputRetrievalFailure ||
            error.ExecutionDisposition != ExecutionDisposition.Completed ||
            error.ReplayGuidance != ReplayGuidance.DoNotReplay ||
            error.MpExecution is not { State: MpExecutionState.PartialSuccess, HasMpResultCode: true, MpResultCode: 4 } ||
            error.MpExecution.OutputRetrievals.Count != 1 ||
            error.MpExecution.OutputRetrievals[0].State != OutputRetrievalState.Failed)
        {
            throw new SmokeFailureException("unexpected-partial-success-failure-shape");
        }

        return new ScenarioOutcome(
            OperationSucceeded: true,
            StatusCode.OK,
            TypedErrorObserved: true,
            error.Kind.ToString(),
            RecoverySucceeded: false);
    }

    private static async Task<ScenarioOutcome> ExecuteInterrupted(
        TargetProtocol.FileOperations.FileOperationsClient client,
        GetServerInfoResponse serverInfo,
        bool useDeadline,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        RequireReady(serverInfo);
        var expectedStatus = useDeadline
            ? StatusCode.DeadlineExceeded
            : StatusCode.Cancelled;
        try
        {
            if (useDeadline)
            {
                _ = await client.GetWorkingDirectoryAsync(
                        new TargetProtocol.GetWorkingDirectoryRequest(),
                        deadline: DateTime.UtcNow.AddMilliseconds(50),
                        cancellationToken: cancellationToken)
                    .ResponseAsync.ConfigureAwait(false);
            }
            else
            {
                using var callerCancellation =
                    CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                callerCancellation.CancelAfter(TimeSpan.FromMilliseconds(50));
                _ = await client.GetWorkingDirectoryAsync(
                        new TargetProtocol.GetWorkingDirectoryRequest(),
                        cancellationToken: callerCancellation.Token)
                    .ResponseAsync.ConfigureAwait(false);
            }

            throw new SmokeFailureException("interrupted-call-unexpectedly-succeeded");
        }
        catch (RpcException exception) when (exception.StatusCode == expectedStatus)
        {
        }

        await RequireSuccessfulOperation(client, timeout, cancellationToken)
            .ConfigureAwait(false);
        return new ScenarioOutcome(
            OperationSucceeded: false,
            expectedStatus,
            TypedErrorObserved: false,
            FailureKind: null,
            RecoverySucceeded: true);
    }

    // #305: an accepted Connect continues after its caller stops waiting. The caller
    // sees only its own deadline. A second Connect learns that the transition still
    // runs, and refreshing state shows the same generation ready, neither faulted nor
    // quarantined. The scenario starts the SDK itself against an external application.
    private static async Task<ScenarioOutcome> ExecuteLifecycleCancellation(
        GrpcChannel channel,
        TargetProtocol.SpatialAnalyzerSdkLifecycle
            .SpatialAnalyzerSdkLifecycleClient sdkLifecycleClient,
        TargetProtocol.FileOperations.FileOperationsClient fileClient,
        GetServerInfoResponse serverInfo,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (serverInfo.ReadyForMp)
        {
            throw new SmokeFailureException("server-unexpectedly-ready");
        }

        var applicationClient =
            new TargetProtocol.SpatialAnalyzerLifecycle.SpatialAnalyzerLifecycleClient(channel);
        var application = await GetApplicationState(
                applicationClient,
                timeout,
                cancellationToken)
            .ConfigureAwait(false);
        if (application.ApplicationState != TargetProtocol.SpatialAnalyzerApplicationState.Running ||
            application.Ownership != TargetProtocol.SpatialAnalyzerOwnership.External ||
            !application.HasApplicationGeneration)
        {
            throw new SmokeFailureException("external-spatial-analyzer-required");
        }

        var started = (await sdkLifecycleClient.StartSpatialAnalyzerSdkAsync(
                    new TargetProtocol.StartSpatialAnalyzerSdkRequest(),
                    deadline: DateTime.UtcNow.Add(timeout),
                    cancellationToken: cancellationToken)
                .ResponseAsync.ConfigureAwait(false)).State;
        if (started.SdkState != TargetProtocol.SpatialAnalyzerSdkState.Running ||
            started.ConnectionState != TargetProtocol.SpatialAnalyzerConnectionState.Disconnected ||
            !started.HasSdkGeneration ||
            started.ReadyForMp)
        {
            throw new SmokeFailureException("sdk-did-not-start-disconnected");
        }

        var generation = started.SdkGeneration;
        var connect = new TargetProtocol.ConnectToSpatialAnalyzerRequest
        {
            ExpectedSdkGeneration = generation
        };

        // 1. The deadline ends only this caller's wait. It sees its own deadline,
        //    never a typed lifecycle outcome, and does not retry.
        var elapsed = Stopwatch.StartNew();
        try
        {
            _ = await sdkLifecycleClient.ConnectToSpatialAnalyzerAsync(
                    connect,
                    deadline: DateTime.UtcNow.Add(InterruptedConnectDeadline),
                    cancellationToken: cancellationToken)
                .ResponseAsync.ConfigureAwait(false);
            throw new SmokeFailureException("interrupted-connect-unexpectedly-completed");
        }
        catch (RpcException exception) when (exception.StatusCode == StatusCode.DeadlineExceeded)
        {
        }

        var interrupted = elapsed.ElapsedMilliseconds;

        // 2. The accepted Connect still holds the lifecycle, so another Connect is
        //    rejected as a transition in progress.
        TargetProtocol.SpatialAnalyzerSdkLifecycleError inProgress;
        try
        {
            _ = await sdkLifecycleClient.ConnectToSpatialAnalyzerAsync(
                    connect,
                    deadline: DateTime.UtcNow.Add(timeout),
                    cancellationToken: cancellationToken)
                .ResponseAsync.ConfigureAwait(false);
            throw new SmokeFailureException("concurrent-connect-unexpectedly-completed");
        }
        catch (RpcException exception) when (exception.StatusCode == StatusCode.Aborted)
        {
            inProgress = RequireSdkLifecycleError(exception);
        }

        var rejected = elapsed.ElapsedMilliseconds;
        if (inProgress.Rpc != "ConnectToSpatialAnalyzer" ||
            inProgress.Kind != TargetProtocol.SpatialAnalyzerSdkLifecycleFailureKind.StateConflict ||
            inProgress.DiagnosticCode != "sdk-lifecycle-transition-in-progress" ||
            inProgress.RecoveryGuidance != TargetProtocol.LifecycleRecoveryGuidance.RefreshState ||
            inProgress.State is not { HasSdkGeneration: true } ||
            inProgress.State.SdkGeneration != generation ||
            inProgress.State.SdkState is not (TargetProtocol.SpatialAnalyzerSdkState.Connecting or
                TargetProtocol.SpatialAnalyzerSdkState.Verifying))
        {
            throw new SmokeFailureException("unexpected-transition-in-progress-shape");
        }

        // 3. Refreshing state shows the detached Connect finish on the same generation.
        var ready = await WaitForDetachedConnect(
                sdkLifecycleClient,
                generation,
                timeout,
                cancellationToken)
            .ConfigureAwait(false);
        var readyObserved = elapsed.ElapsedMilliseconds;
        if (!ready.ReadyForMp ||
            ready.ConnectionState != TargetProtocol.SpatialAnalyzerConnectionState.Connected ||
            ready.ExecutionReadinessState != TargetProtocol.SpatialAnalyzerExecutionReadinessState.ExecutionReady ||
            ready.RecoveryState != TargetProtocol.SpatialAnalyzerSdkRecoveryState.NotRequired ||
            ready.LastIncident is not null ||
            !ready.HasApplicationGeneration ||
            ready.ApplicationGeneration != application.ApplicationGeneration)
        {
            throw new SmokeFailureException("unexpected-detached-connect-ready-shape");
        }

        // 4. MP work runs on that generation.
        await RequireSuccessfulOperation(fileClient, timeout, cancellationToken)
            .ConfigureAwait(false);

        // 5. A clean stop leaves the external application running.
        var stopped = (await sdkLifecycleClient.StopSpatialAnalyzerSdkAsync(
                    new TargetProtocol.StopSpatialAnalyzerSdkRequest
                    {
                        ExpectedSdkGeneration = generation
                    },
                    deadline: DateTime.UtcNow.Add(timeout),
                    cancellationToken: cancellationToken)
                .ResponseAsync.ConfigureAwait(false)).State;
        var applicationAfterStop = await GetApplicationState(
                applicationClient,
                timeout,
                cancellationToken)
            .ConfigureAwait(false);
        if (stopped.SdkState != TargetProtocol.SpatialAnalyzerSdkState.Stopped ||
            stopped.ReadyForMp ||
            applicationAfterStop.ApplicationState != TargetProtocol.SpatialAnalyzerApplicationState.Running ||
            applicationAfterStop.Ownership != TargetProtocol.SpatialAnalyzerOwnership.External ||
            applicationAfterStop.ApplicationGeneration != application.ApplicationGeneration)
        {
            throw new SmokeFailureException("lifecycle-shutdown-not-clean");
        }

        return new ScenarioOutcome(
            OperationSucceeded: false,
            StatusCode.DeadlineExceeded,
            TypedErrorObserved: true,
            inProgress.Kind.ToString(),
            RecoverySucceeded: true,
            new Dictionary<string, long>(StringComparer.Ordinal)
            {
                ["interrupted_connect"] = interrupted,
                ["transition_in_progress"] = rejected,
                ["ready"] = readyObserved
            });
    }

    // Refreshes SDK state until the detached Connect publishes readiness. Only the
    // Connect's own phases may come first; any other state means it ended unready.
    private static async Task<TargetProtocol.SpatialAnalyzerSdkLifecycleState> WaitForDetachedConnect(
        TargetProtocol.SpatialAnalyzerSdkLifecycle
            .SpatialAnalyzerSdkLifecycleClient client,
        int generation,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var polling = Stopwatch.StartNew();
        while (true)
        {
            var state = (await client.GetSpatialAnalyzerSdkStateAsync(
                        new TargetProtocol.GetSpatialAnalyzerSdkStateRequest(),
                        deadline: DateTime.UtcNow.Add(timeout),
                        cancellationToken: cancellationToken)
                    .ResponseAsync.ConfigureAwait(false)).State;
            if (!state.HasSdkGeneration || state.SdkGeneration != generation)
            {
                throw new SmokeFailureException("detached-connect-generation-changed");
            }

            if (state.SdkState == TargetProtocol.SpatialAnalyzerSdkState.Ready)
            {
                return state;
            }

            if (state.SdkState is not (TargetProtocol.SpatialAnalyzerSdkState.Connecting or
                TargetProtocol.SpatialAnalyzerSdkState.Verifying))
            {
                throw new SmokeFailureException("detached-connect-ended-unready");
            }

            if (polling.Elapsed >= DetachedConnectReadinessLimit)
            {
                throw new SmokeFailureException("detached-connect-readiness-timeout");
            }

            await Task.Delay(SdkStatePollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<TargetProtocol.SpatialAnalyzerLifecycleState> GetApplicationState(
        TargetProtocol.SpatialAnalyzerLifecycle.SpatialAnalyzerLifecycleClient client,
        TimeSpan timeout,
        CancellationToken cancellationToken) =>
        (await client.GetSpatialAnalyzerStateAsync(
                new TargetProtocol.GetSpatialAnalyzerStateRequest(),
                deadline: DateTime.UtcNow.Add(timeout),
                cancellationToken: cancellationToken)
            .ResponseAsync.ConfigureAwait(false)).State;

    private static TargetProtocol.SpatialAnalyzerSdkLifecycleError RequireSdkLifecycleError(
        RpcException exception)
    {
        var detail = exception.Trailers.SingleOrDefault(
            entry => entry.Key == SdkLifecycleErrorTrailerName);
        if (detail is null)
        {
            throw new SmokeFailureException("sdk-lifecycle-error-detail-missing");
        }

        return TargetProtocol.SpatialAnalyzerSdkLifecycleError.Parser.ParseFrom(detail.ValueBytes);
    }

    private static async Task<ScenarioOutcome> ExecuteWatchdogRecovery(
        TargetProtocol.SpatialAnalyzerSdkLifecycle
            .SpatialAnalyzerSdkLifecycleClient sdkLifecycleClient,
        TargetProtocol.FileOperations.FileOperationsClient client,
        GetServerInfoResponse serverInfo,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        RequireReady(serverInfo);
        var error = await RequireFailure(
                client,
                timeout,
                StatusCode.Unavailable,
                cancellationToken)
            .ConfigureAwait(false);
        if (error.Kind != OperationFailureKind.WorkerWatchdogTimeout ||
            error.ExecutionDisposition != ExecutionDisposition.StartedOutcomeUnknown ||
            error.RecoveryGuidance != RecoveryGuidance.WorkerReplacement ||
            error.ReplayGuidance != ReplayGuidance.MayReplay ||
            error.ReplaySafety != ReplaySafety.Safe)
        {
            throw new SmokeFailureException("unexpected-watchdog-failure-shape");
        }

        var state = await sdkLifecycleClient.GetSpatialAnalyzerSdkStateAsync(
                new TargetProtocol.GetSpatialAnalyzerSdkStateRequest(),
                deadline: DateTime.UtcNow.Add(timeout),
                cancellationToken: cancellationToken)
            .ResponseAsync.ConfigureAwait(false);
        if (state.State.SdkState != TargetProtocol.SpatialAnalyzerSdkState.Faulted ||
            !state.State.HasSdkGeneration)
        {
            throw new SmokeFailureException("watchdog-sdk-state-not-faulted");
        }

        var recovered = await sdkLifecycleClient.RecoverSpatialAnalyzerSdkAsync(
                new TargetProtocol.RecoverSpatialAnalyzerSdkRequest
                {
                    ExpectedSdkGeneration = state.State.SdkGeneration,
                    Mode = TargetProtocol.SpatialAnalyzerSdkRecoveryMode.ReplaceWithoutReplay
                },
                deadline: DateTime.UtcNow.Add(timeout),
                cancellationToken: cancellationToken)
            .ResponseAsync.ConfigureAwait(false);
        var connected = await sdkLifecycleClient.ConnectToSpatialAnalyzerAsync(
                new TargetProtocol.ConnectToSpatialAnalyzerRequest
                {
                    ExpectedSdkGeneration = recovered.State.SdkGeneration
                },
                deadline: DateTime.UtcNow.Add(timeout),
                cancellationToken: cancellationToken)
            .ResponseAsync.ConfigureAwait(false);
        if (!connected.State.ReadyForMp)
        {
            throw new SmokeFailureException("watchdog-sdk-recovery-not-ready");
        }

        await RequireSuccessfulOperation(client, timeout, cancellationToken)
            .ConfigureAwait(false);
        return new ScenarioOutcome(
            OperationSucceeded: false,
            StatusCode.Unavailable,
            TypedErrorObserved: true,
            error.Kind.ToString(),
            RecoverySucceeded: true);
    }

    private static async Task<ScenarioOutcome> ExecuteUnsupportedService(
        GrpcChannel channel,
        GetServerInfoResponse serverInfo,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        RequireReady(serverInfo);
        var marshaller = Marshallers.Create(
            static (byte[] value) => value,
            static value => value);
        var method = new Method<byte[], byte[]>(
            MethodType.Unary,
            "briosa.UnsupportedOperations",
            "GetWorkingDirectory",
            marshaller,
            marshaller);
        using var call = channel.CreateCallInvoker().AsyncUnaryCall(
            method,
            host: null,
            new CallOptions(
                deadline: DateTime.UtcNow.Add(timeout),
                cancellationToken: cancellationToken),
            []);
        try
        {
            _ = await call.ResponseAsync.ConfigureAwait(false);
            throw new SmokeFailureException("unsupported-service-unexpectedly-succeeded");
        }
        catch (RpcException exception) when (
            exception.StatusCode == StatusCode.Unimplemented)
        {
        }

        return new ScenarioOutcome(
            OperationSucceeded: false,
            StatusCode.Unimplemented,
            TypedErrorObserved: false,
            OperationFailureKind.Unsupported.ToString(),
            RecoverySucceeded: false);
    }

    private static async Task RequireSuccessfulOperation(
        TargetProtocol.FileOperations.FileOperationsClient client,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var result = await client.GetWorkingDirectoryAsync(
                new TargetProtocol.GetWorkingDirectoryRequest(),
                deadline: DateTime.UtcNow.Add(timeout),
                cancellationToken: cancellationToken)
            .ResponseAsync.ConfigureAwait(false);
        if (!result.HasDirectory ||
            result.Execution is null ||
            result.Execution.State != MpExecutionState.Succeeded ||
            result.Execution.OutputRetrievals.Count != 1 ||
            result.Execution.OutputRetrievals[0].State !=
                OutputRetrievalState.Retrieved)
        {
            throw new SmokeFailureException("unexpected-operation-success-shape");
        }
    }

    private static async Task RequireSuccessfulCollectionEnumeration(
        TargetProtocol.AnalysisOperations.AnalysisOperationsClient client,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var countResult = await client.GetNumberOfCollectionsAsync(
                new TargetProtocol.GetNumberOfCollectionsRequest(),
                deadline: DateTime.UtcNow.Add(timeout),
                cancellationToken: cancellationToken)
            .ResponseAsync.ConfigureAwait(false);
        if (!countResult.HasTotalCount ||
            countResult.TotalCount <= 0 ||
            countResult.Execution is null ||
            countResult.Execution.State != MpExecutionState.Succeeded ||
            countResult.Execution.OutputRetrievals.Count != 1 ||
            countResult.Execution.OutputRetrievals[0].State !=
                OutputRetrievalState.Retrieved)
        {
            throw new SmokeFailureException(
                "unexpected-collection-count-success-shape");
        }

        var nameResult = await client.GetIthCollectionNameAsync(
                new TargetProtocol.GetIthCollectionNameRequest
                {
                    CollectionIndex = 0
                },
                deadline: DateTime.UtcNow.Add(timeout),
                cancellationToken: cancellationToken)
            .ResponseAsync.ConfigureAwait(false);
        if (!nameResult.HasResultantName ||
            nameResult.Execution is null ||
            nameResult.Execution.State != MpExecutionState.Succeeded ||
            nameResult.Execution.OutputRetrievals.Count != 1 ||
            nameResult.Execution.OutputRetrievals[0].State !=
                OutputRetrievalState.Retrieved)
        {
            throw new SmokeFailureException(
                "unexpected-collection-name-success-shape");
        }
    }

    private static async Task RequireSuccessfulActiveContext(
        TargetProtocol.ConstructionOperations.ConstructionOperationsClient
            constructionClient,
        TargetProtocol.UtilityOperations.UtilityOperationsClient utilityClient,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        TargetProtocol.GetActiveCollectionNameResult collectionResult;
        try
        {
            collectionResult = await constructionClient.GetActiveCollectionNameAsync(
                    new TargetProtocol.GetActiveCollectionNameRequest(),
                    deadline: DateTime.UtcNow.Add(timeout),
                    cancellationToken: cancellationToken)
                .ResponseAsync.ConfigureAwait(false);
        }
        catch (RpcException exception)
        {
            throw UnexpectedOperationFailure("active-collection", exception);
        }
        if (!collectionResult.HasCurrentlyActiveCollectionName)
        {
            throw new SmokeFailureException(
                "unexpected-active-collection-success-shape");
        }
        RequireSuccessfulRetrievals(
            collectionResult.Execution,
            expectedCount: 1,
            "unexpected-active-collection-success-shape");

        TargetProtocol.GetActiveUnitsResult unitsResult;
        try
        {
            unitsResult = await utilityClient.GetActiveUnitsAsync(
                    new TargetProtocol.GetActiveUnitsRequest(),
                    deadline: DateTime.UtcNow.Add(timeout),
                    cancellationToken: cancellationToken)
                .ResponseAsync.ConfigureAwait(false);
        }
        catch (RpcException exception)
        {
            throw UnexpectedOperationFailure("active-units", exception);
        }
        if (!unitsResult.HasLength ||
            !unitsResult.HasAngular ||
            !unitsResult.HasTemperature)
        {
            throw new SmokeFailureException("unexpected-active-units-success-shape");
        }
        RequireSuccessfulRetrievals(
            unitsResult.Execution,
            expectedCount: 3,
            "unexpected-active-units-success-shape");

        TargetProtocol.GetWorkingFramePropertiesResult frameResult;
        try
        {
            frameResult = await utilityClient.GetWorkingFramePropertiesAsync(
                    new TargetProtocol.GetWorkingFramePropertiesRequest(),
                    deadline: DateTime.UtcNow.Add(timeout),
                    cancellationToken: cancellationToken)
                .ResponseAsync.ConfigureAwait(false);
        }
        catch (RpcException exception)
        {
            throw UnexpectedOperationFailure("working-frame", exception);
        }
        if (!frameResult.HasFrameName ||
            !frameResult.HasCollectionName ||
            frameResult.WorkingFrame is null ||
            !frameResult.WorkingFrame.HasCollectionName ||
            !frameResult.WorkingFrame.HasObjectName ||
            frameResult.WorkingFrame.ObjectType == TargetProtocol.ObjectType.Unspecified)
        {
            throw new SmokeFailureException("unexpected-working-frame-success-shape");
        }
        RequireSuccessfulRetrievals(
            frameResult.Execution,
            expectedCount: 3,
            "unexpected-working-frame-success-shape");
    }

    private static void RequireSuccessfulRetrievals(
        MpExecutionDetails? execution,
        int expectedCount,
        string diagnosticCode)
    {
        if (execution is null ||
            execution.State != MpExecutionState.Succeeded ||
            execution.OutputRetrievals.Count != expectedCount ||
            execution.OutputRetrievals.Any(retrieval =>
                retrieval.State != OutputRetrievalState.Retrieved))
        {
            throw new SmokeFailureException(diagnosticCode);
        }
    }

    private static SmokeFailureException UnexpectedOperationFailure(
        string operation,
        RpcException exception)
    {
        var detail = exception.Trailers.SingleOrDefault(
            entry => entry.Key == ErrorTrailerName);
        if (detail is not null)
        {
            try
            {
                var kind = OperationError.Parser.ParseFrom(detail.ValueBytes).Kind;
                if (kind != OperationFailureKind.Unspecified && Enum.IsDefined(kind))
                {
                    return new SmokeFailureException($"{operation}-failure-{kind}");
                }
            }
            catch (Google.Protobuf.InvalidProtocolBufferException)
            {
            }
        }

        return new SmokeFailureException(
            $"{operation}-rpc-{exception.StatusCode}");
    }

    private static async Task<OperationError> RequireFailure(
        TargetProtocol.FileOperations.FileOperationsClient client,
        TimeSpan timeout,
        StatusCode expectedStatus,
        CancellationToken cancellationToken)
    {
        try
        {
            _ = await client.GetWorkingDirectoryAsync(
                    new TargetProtocol.GetWorkingDirectoryRequest(),
                    deadline: DateTime.UtcNow.Add(timeout),
                    cancellationToken: cancellationToken)
                .ResponseAsync.ConfigureAwait(false);
            throw new SmokeFailureException("operation-unexpectedly-succeeded");
        }
        catch (RpcException exception) when (exception.StatusCode == expectedStatus)
        {
            var detail = exception.Trailers.SingleOrDefault(
                entry => entry.Key == ErrorTrailerName);
            if (detail is null)
            {
                throw new SmokeFailureException("operation-error-detail-missing");
            }

            return OperationError.Parser.ParseFrom(detail.ValueBytes);
        }
    }

    private static void RequireReady(GetServerInfoResponse serverInfo)
    {
        if (!serverInfo.ReadyForMp ||
            serverInfo.WorkerState != WorkerRuntimeState.Ready ||
            serverInfo.SpatialAnalyzerConnectionState !=
                SpatialAnalyzerConnectionState.Connected)
        {
            throw new SmokeFailureException("server-not-ready-for-mp");
        }
    }

    private static void WriteReport(
        SmokeOptions options,
        GetServerInfoResponse serverInfo,
        ScenarioOutcome outcome) =>
        Console.WriteLine(JsonSerializer.Serialize(
            new
            {
                schema_version = 1,
                success = true,
                scenario = options.ScenarioName,
                spatial_analyzer_target =
                    serverInfo.Version.SpatialAnalyzerTarget,
                worker_state = serverInfo.WorkerState.ToString(),
                spatial_analyzer_connection_state =
                    serverInfo.SpatialAnalyzerConnectionState.ToString(),
                ready_for_mp = serverInfo.ReadyForMp,
                connected_spatial_analyzer_identity =
                    serverInfo.ConnectedSpatialAnalyzerIdentity is { } identity
                        ? new { source = ToCanonicalName(identity.Source.ToString()) }
                        : null,
                grpc_status = ToCanonicalStatusName(outcome.GrpcStatus),
                operation_succeeded = outcome.OperationSucceeded,
                typed_error_observed = outcome.TypedErrorObserved,
                failure_kind = outcome.FailureKind,
                recovery_succeeded = outcome.RecoverySucceeded,
                timing_milliseconds = outcome.TimingMilliseconds
            },
            JsonOptions));

    private static string ToCanonicalStatusName(StatusCode status) =>
        ToCanonicalName(status.ToString());

    private static string ToCanonicalName(string value) =>
        Regex.Replace(value, "([a-z0-9])([A-Z])", "$1_$2")
            .ToUpperInvariant();

    private static void WriteFailure(SmokeOptions? options, string diagnosticCode) =>
        Console.Error.WriteLine(JsonSerializer.Serialize(
            new
            {
                schema_version = 1,
                success = false,
                scenario = options?.ScenarioName,
                diagnostic_code = diagnosticCode
            },
            JsonOptions));

    private enum SmokeScenario
    {
        Ready,
        Unavailable,
        MpFailure,
        OutputFailure,
        SdkCallFaulted,
        MpPartialSuccess,
        Deadline,
        Cancellation,
        LifecycleCancellation,
        WatchdogRecovery,
        UnsupportedService,
        PolicyDenied,
        LargeResult
    }

    private sealed record SmokeOptions(
        Uri Address,
        SmokeScenario Scenario,
        string ScenarioName,
        bool ExpectOperation,
        TimeSpan Timeout,
        long? ExpectedUtf8Length = null,
        string? ExpectedSha256 = null)
    {
        public static SmokeOptions Parse(string[] arguments)
        {
            var address = new Uri(
                GetArgument(arguments, "--address") ?? "http://127.0.0.1:50051",
                UriKind.Absolute);
            if (!address.IsLoopback || address.Scheme != Uri.UriSchemeHttp)
            {
                throw new SmokeFailureException("smoke-address-must-be-loopback-http");
            }

            var scenarioName = GetArgument(arguments, "--scenario") ?? "ready";
            var scenario = scenarioName switch
            {
                "ready" or "runtime-verified-match" => SmokeScenario.Ready,
                "unavailable" or "runtime-verified-mismatch" => SmokeScenario.Unavailable,
                "mp-failure" => SmokeScenario.MpFailure,
                "output-failure" => SmokeScenario.OutputFailure,
                "sdk-call-faulted" => SmokeScenario.SdkCallFaulted,
                "mp-partial-success" => SmokeScenario.MpPartialSuccess,
                "deadline" => SmokeScenario.Deadline,
                "cancellation" => SmokeScenario.Cancellation,
                "lifecycle-cancellation" => SmokeScenario.LifecycleCancellation,
                "watchdog-recovery" => SmokeScenario.WatchdogRecovery,
                "unsupported-service" => SmokeScenario.UnsupportedService,
                "policy-denied" => SmokeScenario.PolicyDenied,
                "large-result" => SmokeScenario.LargeResult,
                _ => throw new SmokeFailureException("unsupported-smoke-scenario")
            };
            var timeoutSecondsText = GetArgument(arguments, "--timeout-seconds");
            var timeoutSeconds = timeoutSecondsText is null
                ? 15
                : int.Parse(
                    timeoutSecondsText,
                    System.Globalization.CultureInfo.InvariantCulture);
            if (timeoutSeconds is < 1 or > 120)
            {
                throw new SmokeFailureException("smoke-timeout-out-of-range");
            }

            var expectedLengthText = GetArgument(arguments, "--expected-utf8-length");
            var expectedSha256 = GetArgument(arguments, "--expected-sha256");
            if (scenario == SmokeScenario.LargeResult &&
                (expectedLengthText is null || expectedSha256 is null))
            {
                throw new SmokeFailureException("large-result-expectation-missing");
            }

            return new SmokeOptions(
                address,
                scenario,
                scenarioName,
                scenario != SmokeScenario.PolicyDenied,
                TimeSpan.FromSeconds(timeoutSeconds),
                expectedLengthText is null
                    ? null
                    : long.Parse(expectedLengthText, System.Globalization.CultureInfo.InvariantCulture),
                expectedSha256);
        }

        private static string? GetArgument(string[] arguments, string name)
        {
            var index = Array.IndexOf(arguments, name);
            return index >= 0 && index + 1 < arguments.Length
                ? arguments[index + 1]
                : null;
        }
    }

    // TimingMilliseconds holds a scenario's own step timings, measured from its
    // timing-sensitive call, so a slow run shows its remaining headroom.
    private sealed record ScenarioOutcome(
        bool OperationSucceeded,
        StatusCode GrpcStatus,
        bool TypedErrorObserved,
        string? FailureKind,
        bool RecoverySucceeded,
        IReadOnlyDictionary<string, long>? TimingMilliseconds = null);

    [SuppressMessage(
        "Design",
        "CA1032:Implement standard exception constructors",
        Justification = "The private exception carries one stable diagnostic code inside this process.")]
    private sealed class SmokeFailureException(string diagnosticCode) : Exception
    {
        public string DiagnosticCode { get; } = diagnosticCode;
    }
}
