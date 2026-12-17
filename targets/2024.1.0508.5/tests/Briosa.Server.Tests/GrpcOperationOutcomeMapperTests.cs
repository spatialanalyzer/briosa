using global::Briosa;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Server.Workers;
using Briosa.Worker.Control;
using Grpc.Core;

namespace Briosa.Server.Tests;

public sealed class GrpcOperationOutcomeMapperTests
{
    private const string OperationId = "file_operations.get_working_directory";
    private static readonly OperationOutputContract[] Outputs =
    [
        new("directory", "Directory", WorkerMpValueKind.Text)
    ];
    private static readonly Dictionary<string, WorkerMpOutputValue> GetterFamilyOutputs =
        new(StringComparer.Ordinal)
        {
            ["collection_vector_group_name_list"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.CollectionVectorGroupNameList, new WorkerCollectionVectorGroupNameListValue([])),
            ["collection_instrument_id"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.CollectionInstrumentId, new WorkerCollectionInstrumentIdValue(
                    string.Empty,
                    InstrumentId: 0)),
            ["collection_instrument_id_list"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.CollectionInstrumentIdList, new WorkerCollectionInstrumentIdListValue([])),
            ["collection_item_name"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.CollectionItemName, new WorkerCollectionItemNameValue(
                    string.Empty,
                    string.Empty,
                    WorkerItemTypeValue.Any)),
            ["collection_item_name_list"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.CollectionItemNameList, new WorkerCollectionItemNameListValue([])),
            ["collection_name"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.CollectionName, new WorkerTextValue(string.Empty)),
            ["collection_object_name"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.CollectionObjectName, new WorkerCollectionObjectNameValue(
                    string.Empty,
                    string.Empty,
                    WorkerObjectTypeValue.Any)),
            ["collection_object_name_list"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.CollectionObjectNameList, new WorkerCollectionObjectNameListValue([])),
            ["double_array"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.DoubleArray, new WorkerDoubleArrayValue([])),
            ["edit_text"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.EditText, new WorkerStringListValue([])),
            ["file_reference"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.FileReference, new WorkerFileReferenceValue(
                    string.Empty,
                    EmbeddedFile: false)),
            ["fit_constraint_scalar_options"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.FitConstraintScalarOptions, new WorkerFitConstraintScalarOptionsValue(
                    new WorkerToleranceLimit(Enabled: false, Value: 0),
                    new WorkerToleranceLimit(Enabled: false, Value: 0))),
            ["floating_point"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.FloatingPoint, new WorkerDoubleValue(0)),
            ["logical"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.Logical, new WorkerBooleanValue(false)),
            ["point_name"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.PointName, new WorkerPointNameValue(
                    string.Empty,
                    string.Empty,
                    string.Empty)),
            ["point_name_list"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.PointNameList, new WorkerPointNameListValue([])),
            ["string"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.Text, new WorkerTextValue(string.Empty)),
            ["string_list"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.StringList, new WorkerStringListValue([])),
            ["tolerance_scalar_options"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.ToleranceScalarOptions, new WorkerToleranceScalarOptionsValue(
                    new WorkerToleranceLimit(Enabled: false, Value: 0),
                    new WorkerToleranceLimit(Enabled: false, Value: 0))),
            ["tolerance_vector_options"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.ToleranceVectorOptions, CreateDisabledVectorTolerance()),
            ["transform"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.Transform, new WorkerTransformValue(new double[16])),
            ["vector3"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.Vector, new WorkerVectorValue(X: 0, Y: 0, Z: 0)),
            ["vector_name_list"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.VectorNameList, new WorkerVectorNameListValue([])),
            ["whole_number"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.WholeNumber, new WorkerIntegerValue(0)),
            ["world_transform"] = new WorkerRetrievedOutput("Output", WorkerMpValueKind.WorldTransform, new WorkerWorldTransformValue(
                    new WorkerTransformValue(new double[16]),
                    ScaleFactor: 0))
        };

    [Theory]
    [InlineData((int)WorkerExecutionStatus.Completed, (int)WorkerExecutionDisposition.NotStarted, false)]
    [InlineData((int)WorkerExecutionStatus.Completed, (int)WorkerExecutionDisposition.Completed, false)]
    [InlineData((int)WorkerExecutionStatus.Completed, (int)WorkerExecutionDisposition.NotStarted, true)]
    [InlineData((int)WorkerExecutionStatus.PolicyDenied, (int)WorkerExecutionDisposition.Completed, false)]
    [InlineData((int)WorkerExecutionStatus.WatchdogTimeout, (int)WorkerExecutionDisposition.NotStarted, false)]
    [InlineData((int)WorkerExecutionStatus.Unavailable, (int)WorkerExecutionDisposition.NotStarted, true)]
    public void ContradictoryOuterOutcomesCannotBeConstructed(
        int status,
        int disposition,
        bool hasExecution)
    {
        WorkerMpExecutionResult? execution = hasExecution
            ? new WorkerMpResultAvailable(2, 1, [], null) : null;
        Assert.Throws<ArgumentException>(() => new WorkerExecutionOutcome(
            (WorkerExecutionStatus)status, (WorkerExecutionDisposition)disposition,
            execution, null, "test", 1));
    }

    public static TheoryData<
        int,
        int,
        bool,
        bool,
        ReplaySafety,
        StatusCode,
        OperationFailureKind,
        ExecutionDisposition,
        RecoveryGuidance,
        ReplayGuidance> TransportFailures =>
        new()
        {
            {
                (int)WorkerExecutionStatus.Unavailable,
                (int)WorkerExecutionDisposition.NotStarted,
                false,
                true,
                ReplaySafety.Safe,
                StatusCode.Unavailable,
                OperationFailureKind.SpatialAnalyzerUnavailable,
                ExecutionDisposition.NotStarted,
                RecoveryGuidance.WaitForReadiness,
                ReplayGuidance.MayReplay
            },
            {
                (int)WorkerExecutionStatus.Unavailable,
                (int)WorkerExecutionDisposition.NotStarted,
                false,
                false,
                ReplaySafety.Safe,
                StatusCode.Unavailable,
                OperationFailureKind.WorkerUnavailable,
                ExecutionDisposition.NotStarted,
                RecoveryGuidance.WaitForReadiness,
                ReplayGuidance.MayReplay
            },
            {
                (int)WorkerExecutionStatus.ClientCancelled,
                (int)WorkerExecutionDisposition.NotStarted,
                false,
                false,
                ReplaySafety.Unknown,
                StatusCode.Cancelled,
                OperationFailureKind.CallerCancelled,
                ExecutionDisposition.NotStarted,
                RecoveryGuidance.None,
                ReplayGuidance.MayReplay
            },
            {
                (int)WorkerExecutionStatus.ClientCancelled,
                (int)WorkerExecutionDisposition.StartedOutcomeUnknown,
                true,
                false,
                ReplaySafety.Unsafe,
                StatusCode.DeadlineExceeded,
                OperationFailureKind.CallerDeadlineExceeded,
                ExecutionDisposition.StartedOutcomeUnknown,
                RecoveryGuidance.None,
                ReplayGuidance.ReconcileBeforeReplay
            },
            {
                (int)WorkerExecutionStatus.WatchdogTimeout,
                (int)WorkerExecutionDisposition.StartedOutcomeUnknown,
                false,
                false,
                ReplaySafety.Unsafe,
                StatusCode.Unavailable,
                OperationFailureKind.WorkerWatchdogTimeout,
                ExecutionDisposition.StartedOutcomeUnknown,
                RecoveryGuidance.WorkerReplacement,
                ReplayGuidance.ReconcileBeforeReplay
            },
            {
                (int)WorkerExecutionStatus.WatchdogTimeout,
                (int)WorkerExecutionDisposition.StartedOutcomeUnknown,
                false,
                false,
                ReplaySafety.Safe,
                StatusCode.Unavailable,
                OperationFailureKind.WorkerWatchdogTimeout,
                ExecutionDisposition.StartedOutcomeUnknown,
                RecoveryGuidance.WorkerReplacement,
                ReplayGuidance.MayReplay
            },
            {
                (int)WorkerExecutionStatus.WorkerFailure,
                (int)WorkerExecutionDisposition.StartedOutcomeUnknown,
                false,
                false,
                ReplaySafety.Unknown,
                StatusCode.Unavailable,
                OperationFailureKind.WorkerFailure,
                ExecutionDisposition.StartedOutcomeUnknown,
                RecoveryGuidance.WorkerReplacement,
                ReplayGuidance.ReconcileBeforeReplay
            },
            {
                (int)WorkerExecutionStatus.PolicyDenied,
                (int)WorkerExecutionDisposition.NotStarted,
                false,
                false,
                ReplaySafety.Safe,
                StatusCode.PermissionDenied,
                OperationFailureKind.PolicyDenied,
                ExecutionDisposition.NotStarted,
                RecoveryGuidance.None,
                ReplayGuidance.DoNotReplay
            }
        };

    [Theory]
    [MemberData(nameof(TransportFailures))]
    public void TransportFailuresSeparateExecutionRecoveryAndReplay(
        int executionStatus,
        int workerDisposition,
        bool deadlineExceeded,
        bool spatialAnalyzerUnavailable,
        ReplaySafety replaySafety,
        StatusCode expectedStatus,
        OperationFailureKind expectedKind,
        ExecutionDisposition expectedDisposition,
        RecoveryGuidance expectedRecoveryGuidance,
        ReplayGuidance expectedReplayGuidance)
    {
        var workerExecutionStatus = (WorkerExecutionStatus)executionStatus;
        var connection = spatialAnalyzerUnavailable
            ? Connection(WorkerConnectionState.Faulted)
            : null;
        var outcome = new WorkerExecutionOutcome(
            workerExecutionStatus,
            (WorkerExecutionDisposition)workerDisposition,
            Execution: null,
            connection,
            Diagnostic(workerExecutionStatus, spatialAnalyzerUnavailable),
            Generation: 7,
            PolicyDenial: workerExecutionStatus == WorkerExecutionStatus.PolicyDenied
                ? OperationPolicyDenial.Override()
                : null);

        var exception = Assert.Throws<RpcException>(() =>
            GrpcOperationOutcomeMapper.RequireSuccess(
                outcome,
                OperationId,
                replaySafety,
                Outputs,
                deadlineExceeded));
        var error = Error(exception);

        Assert.Equal(expectedStatus, exception.StatusCode);
        Assert.Equal(expectedKind, error.Kind);
        Assert.Equal(expectedDisposition, error.ExecutionDisposition);
        Assert.Equal(expectedRecoveryGuidance, error.RecoveryGuidance);
        Assert.Equal(expectedReplayGuidance, error.ReplayGuidance);
        Assert.Equal(replaySafety, error.ReplaySafety);
        Assert.Equal(OperationId, error.OperationId);
        Assert.True(error.HasWorkerGeneration);
        Assert.Equal(7, error.WorkerGeneration);
        Assert.Null(error.MpExecution);
        // Only a policy denial carries the step that decided.
        Assert.Equal(
            workerExecutionStatus == WorkerExecutionStatus.PolicyDenied
                ? new PolicyDenialDetails { Rule = PolicyDenialRule.Override }
                : null,
            error.PolicyDenial);
        // A worker-side rejection, like every transport failure, names no request field.
        Assert.Null(error.RequestValidation);
    }

    [Fact]
    public void ValidationAndUnsupportedFailuresUseCanonicalStatuses()
    {
        var invalid = GrpcOperationOutcomeMapper.CreateValidationFailure(
            OperationId,
            "request-validation-failed");
        var unsupported = GrpcOperationOutcomeMapper.CreateUnsupportedFailure(
            OperationId,
            "operation-unsupported");

        Assert.Equal(StatusCode.InvalidArgument, invalid.StatusCode);
        Assert.Equal("The request is invalid.", invalid.Status.Detail);
        Assert.Equal(OperationFailureKind.Validation, Error(invalid).Kind);
        Assert.Null(Error(invalid).RequestValidation);
        Assert.Equal(ExecutionDisposition.NotStarted, Error(invalid).ExecutionDisposition);
        Assert.Equal(ReplayGuidance.DoNotReplay, Error(invalid).ReplayGuidance);
        Assert.Equal(StatusCode.Unimplemented, unsupported.StatusCode);
        Assert.Equal(OperationFailureKind.Unsupported, Error(unsupported).Kind);
        Assert.Equal(ExecutionDisposition.NotStarted, Error(unsupported).ExecutionDisposition);
        Assert.Equal(ReplayGuidance.DoNotReplay, Error(unsupported).ReplayGuidance);
    }

    [Fact]
    public void QuarantinedTargetRequiresOperatorRecoveryWithoutChangingReplayPolicy()
    {
        var outcome = new WorkerExecutionOutcome(
            WorkerExecutionStatus.Unavailable,
            WorkerExecutionDisposition.NotStarted,
            Execution: null,
            new WorkerConnectionSnapshot(
                WorkerConnectionState.Connected,
                WorkerExecutionReadinessState.OperatorRecoveryRequired,
                StatusCode: 0,
                Attempt: 1,
                MaximumAttempts: 1,
                "execution-readiness-operator-recovery-required",
                DateTimeOffset.UnixEpoch),
            "execution-readiness-operator-recovery-required",
            Generation: 7);

        var exception = Assert.Throws<RpcException>(() =>
            GrpcOperationOutcomeMapper.RequireSuccess(
                outcome,
                OperationId,
                ReplaySafety.Unsafe,
                Outputs,
                callerDeadlineExceeded: false));
        var error = Error(exception);

        Assert.Equal(ExecutionDisposition.NotStarted, error.ExecutionDisposition);
        Assert.Equal(
            RecoveryGuidance.OperatorInterventionRequired,
            error.RecoveryGuidance);
        Assert.Equal(ReplayGuidance.MayReplay, error.ReplayGuidance);
    }

    // Waiting cannot make a retired generation ready. The refusal names the worker
    // replacement that the lifecycle recovery request performs, whatever connection
    // the retired generation last reported and whatever the operation's replay safety.
    [Theory]
    [InlineData(false, ReplaySafety.Safe)]
    [InlineData(true, ReplaySafety.Safe)]
    [InlineData(true, ReplaySafety.Unsafe)]
    [InlineData(false, ReplaySafety.Unknown)]
    public void ARecoverableRetiredGenerationRefusalNamesWorkerReplacement(
        bool faultedConnection, ReplaySafety replaySafety)
    {
        var outcome = new WorkerExecutionOutcome(
            WorkerExecutionStatus.Unavailable,
            WorkerExecutionDisposition.NotStarted,
            Execution: null,
            faultedConnection ? Connection(WorkerConnectionState.Faulted) : null,
            "sdk-recovery-required",
            Generation: 7);

        var exception = Assert.Throws<RpcException>(() =>
            GrpcOperationOutcomeMapper.RequireSuccess(
                outcome, OperationId, replaySafety, Outputs, callerDeadlineExceeded: false));
        var error = Error(exception);

        Assert.Equal(StatusCode.Unavailable, exception.StatusCode);
        Assert.Equal(
            "The SpatialAnalyzer worker was retired and requires explicit recovery before another call.",
            exception.Status.Detail);
        Assert.Equal(OperationFailureKind.WorkerUnavailable, error.Kind);
        Assert.Equal("sdk-recovery-required", error.DiagnosticCode);
        Assert.Equal(ExecutionDisposition.NotStarted, error.ExecutionDisposition);
        Assert.Equal(RecoveryGuidance.WorkerReplacement, error.RecoveryGuidance);
        Assert.Equal(ReplayGuidance.MayReplay, error.ReplayGuidance);
        Assert.Equal(replaySafety, error.ReplaySafety);
        Assert.Equal(7, error.WorkerGeneration);
        Assert.Null(error.MpExecution);
    }

    // On an unavailable outcome the recovery diagnostic names one refusal. It cannot
    // describe a call that may have started or an operator hold, so the mapper can
    // never pair worker replacement with them. Each shape is valid under another code.
    [Theory]
    [InlineData((int)WorkerExecutionDisposition.StartedOutcomeUnknown, false)]
    [InlineData((int)WorkerExecutionDisposition.StartedOutcomeUnknown, true)]
    [InlineData((int)WorkerExecutionDisposition.NotStarted, true)]
    public void TheRecoveryDiagnosticCannotDescribeAnyOtherUnavailableOutcome(int disposition, bool operatorHold)
    {
        WorkerExecutionOutcome Create(string diagnostic) => new(
            WorkerExecutionStatus.Unavailable,
            (WorkerExecutionDisposition)disposition,
            Execution: null,
            operatorHold
                ? Connection(WorkerConnectionState.Faulted) with
                {
                    ExecutionReadinessState = WorkerExecutionReadinessState.OperatorRecoveryRequired
                }
                : null,
            diagnostic,
            Generation: 7);

        Assert.Equal("worker-not-ready", Create("worker-not-ready").DiagnosticCode);
        Assert.Throws<ArgumentException>(() => Create("sdk-recovery-required"));
    }

    [Fact]
    public void AWorkerHoldWithoutAConnectionCanOnlyDescribeARefusalBeforeDispatch()
    {
        WorkerExecutionOutcome Create(WorkerExecutionDisposition disposition, WorkerConnectionSnapshot? connection) =>
            new(WorkerExecutionStatus.Unavailable, disposition, null, connection, "sdk-operator-action-required", 3);

        Assert.Throws<ArgumentException>(() => Create(WorkerExecutionDisposition.StartedOutcomeUnknown, null));
        Assert.Throws<ArgumentException>(() => Create(WorkerExecutionDisposition.NotStarted,
            Connection(WorkerConnectionState.Disconnected)));
        var outcome = FromWorker(new WorkerExecutionResponse(WorkerExecutionResponseStatus.Unavailable, null,
            Connection(WorkerConnectionState.Disconnected), "sdk-operator-action-required"));
        Assert.Equal("sdk-connection-not-ready", outcome.DiagnosticCode);
    }

    // Every other status keeps its own kind and guidance, whatever its diagnostic says.
    [Theory]
    [InlineData((int)WorkerExecutionStatus.WorkerFailure, (int)WorkerExecutionDisposition.StartedOutcomeUnknown,
        OperationFailureKind.WorkerFailure, RecoveryGuidance.WorkerReplacement)]
    [InlineData((int)WorkerExecutionStatus.WatchdogTimeout, (int)WorkerExecutionDisposition.StartedOutcomeUnknown,
        OperationFailureKind.WorkerWatchdogTimeout, RecoveryGuidance.WorkerReplacement)]
    [InlineData((int)WorkerExecutionStatus.ClientCancelled, (int)WorkerExecutionDisposition.NotStarted,
        OperationFailureKind.CallerCancelled, RecoveryGuidance.None)]
    [InlineData((int)WorkerExecutionStatus.Overloaded, (int)WorkerExecutionDisposition.NotStarted,
        OperationFailureKind.Overloaded, RecoveryGuidance.None)]
    public void TheRecoveryDiagnosticChangesNoOtherStatus(
        int status, int disposition, OperationFailureKind kind, RecoveryGuidance guidance)
    {
        var outcome = new WorkerExecutionOutcome(
            (WorkerExecutionStatus)status,
            (WorkerExecutionDisposition)disposition,
            Execution: null,
            Connection: null,
            "sdk-recovery-required",
            Generation: 7);

        var exception = Assert.Throws<RpcException>(() =>
            GrpcOperationOutcomeMapper.RequireSuccess(
                outcome, OperationId, ReplaySafety.Safe, Outputs, callerDeadlineExceeded: false));
        var error = Error(exception);
        Assert.Equal(kind, error.Kind);
        Assert.Equal(guidance, error.RecoveryGuidance);
    }

    // The recovery diagnostic is the supervisor's statement about its own retired
    // generation. A worker reply that states it, with or without an MP result, is
    // read as a reply without a diagnostic.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWorkerReplyCannotStateTheRecoveryDiagnostic(bool completed)
    {
        var outcome = FromWorker(new WorkerExecutionResponse(
            completed ? WorkerExecutionResponseStatus.Completed : WorkerExecutionResponseStatus.Unavailable,
            completed ? new WorkerMpResultAvailable(0, 5, [], "sdk-recovery-required") : null,
            Connection(completed ? WorkerConnectionState.Connected : WorkerConnectionState.Disconnected),
            "sdk-recovery-required"));

        Assert.Equal(completed ? "worker-execution-completed" : "sdk-connection-not-ready", outcome.DiagnosticCode);
        var exception = Assert.Throws<RpcException>(() =>
            GrpcOperationOutcomeMapper.RequireSuccess(
                outcome, OperationId, ReplaySafety.Safe, Outputs, callerDeadlineExceeded: false));
        Assert.Equal(completed ? RecoveryGuidance.None : RecoveryGuidance.WaitForReadiness, Error(exception).RecoveryGuidance);
    }

    // An operator hold on a retired generation keeps its own guidance. Recovery
    // cannot clear what only an operator can.
    [Fact]
    public void AnOperatorHoldOnARetiredGenerationNeverNamesWorkerReplacement()
    {
        var outcome = new WorkerExecutionOutcome(
            WorkerExecutionStatus.Unavailable,
            WorkerExecutionDisposition.NotStarted,
            Execution: null,
            Connection(WorkerConnectionState.Faulted) with
            {
                ExecutionReadinessState = WorkerExecutionReadinessState.OperatorRecoveryRequired
            },
            "worker-not-ready",
            Generation: 7);

        var exception = Assert.Throws<RpcException>(() =>
            GrpcOperationOutcomeMapper.RequireSuccess(
                outcome, OperationId, ReplaySafety.Safe, Outputs, callerDeadlineExceeded: false));
        var error = Error(exception);

        Assert.Equal(StatusCode.Unavailable, exception.StatusCode);
        Assert.Equal(OperationFailureKind.SpatialAnalyzerUnavailable, error.Kind);
        Assert.Equal("worker-not-ready", error.DiagnosticCode);
        Assert.Equal(ExecutionDisposition.NotStarted, error.ExecutionDisposition);
        Assert.Equal(RecoveryGuidance.OperatorInterventionRequired, error.RecoveryGuidance);
        Assert.Equal(ReplayGuidance.MayReplay, error.ReplayGuidance);
    }

    [Theory]
    [InlineData(false, true, OperationFailureKind.ExecuteStepRejected, MpExecutionState.ExecuteStepRejected, ExecutionDisposition.StartedOutcomeUnknown, ReplayGuidance.MayReplay)]
    [InlineData(true, false, OperationFailureKind.MpFailure, MpExecutionState.Failed, ExecutionDisposition.Completed, ReplayGuidance.DoNotReplay)]
    public void MpFailuresPreserveResultAndMarkOutputsNotAttempted(
        bool executeStepReturned,
        bool mpSucceeded,
        OperationFailureKind expectedKind,
        MpExecutionState expectedState,
        ExecutionDisposition expectedDisposition,
        ReplayGuidance expectedReplayGuidance)
    {
        var outcome = Completed(
            executeStepReturned,
            mpSucceeded,
            outputs: [],
            diagnosticCode: mpSucceeded ? "execute-step-rejected" : "mp-command-failed");

        var exception = Assert.Throws<RpcException>(() =>
            GrpcOperationOutcomeMapper.RequireSuccess(
                outcome,
                OperationId,
                ReplaySafety.Safe,
                Outputs,
                callerDeadlineExceeded: false));
        var error = Error(exception);

        Assert.Equal(StatusCode.FailedPrecondition, exception.StatusCode);
        Assert.Equal(expectedKind, error.Kind);
        Assert.Equal(expectedDisposition, error.ExecutionDisposition);
        Assert.Equal(expectedReplayGuidance, error.ReplayGuidance);
        Assert.NotNull(error.MpExecution);
        Assert.Equal(expectedState, error.MpExecution.State);
        Assert.Equal(executeStepReturned, error.MpExecution.HasMpResultCode);
        if (executeStepReturned)
        {
            Assert.Equal(3, error.MpExecution.MpResultCode);
        }
        var retrieval = Assert.Single(error.MpExecution.OutputRetrievals);
        Assert.Equal("directory", retrieval.FieldName);
        Assert.Equal(OutputRetrievalState.NotAttempted, retrieval.State);
    }

    [Fact]
    public void SetterRejectionProvesExecutionDidNotStart()
    {
        var outcome = Completed(
            executeStepReturned: false,
            mpSucceeded: false,
            outputs: [],
            diagnosticCode: "sdk-argument-rejected");

        var exception = Assert.Throws<RpcException>(() =>
            GrpcOperationOutcomeMapper.RequireSuccess(
                outcome,
                OperationId,
                ReplaySafety.Unsafe,
                Outputs,
                callerDeadlineExceeded: false));
        var error = Error(exception);

        Assert.Equal(OperationFailureKind.SdkArgumentRejected, error.Kind);
        Assert.Equal(MpExecutionState.ArgumentRejected, error.MpExecution.State);
        Assert.Equal(ExecutionDisposition.NotStarted, error.ExecutionDisposition);
        Assert.Equal(ReplayGuidance.DoNotReplay, error.ReplayGuidance);
    }

    // Phase injection: each SDK call phase reaches the host through the private
    // worker channel and maps to SdkCallFaulted with the disposition and replay
    // guidance that phase proves. Reviewed replay safety never upgrades it.
    [Theory]
    [InlineData((int)WorkerSdkCallPhase.BeforeExecute, (int)ReplaySafety.Safe, (int)StatusCode.Internal, (int)ExecutionDisposition.NotStarted, (int)ReplayGuidance.DoNotReplay)]
    [InlineData((int)WorkerSdkCallPhase.BeforeExecute, (int)ReplaySafety.Unsafe, (int)StatusCode.Internal, (int)ExecutionDisposition.NotStarted, (int)ReplayGuidance.DoNotReplay)]
    [InlineData((int)WorkerSdkCallPhase.ExecuteStep, (int)ReplaySafety.Safe, (int)StatusCode.Internal, (int)ExecutionDisposition.StartedOutcomeUnknown, (int)ReplayGuidance.ReconcileBeforeReplay)]
    [InlineData((int)WorkerSdkCallPhase.ExecuteStep, (int)ReplaySafety.Unknown, (int)StatusCode.Internal, (int)ExecutionDisposition.StartedOutcomeUnknown, (int)ReplayGuidance.ReconcileBeforeReplay)]
    [InlineData((int)WorkerSdkCallPhase.MpResultRetrieval, (int)ReplaySafety.Safe, (int)StatusCode.Internal, (int)ExecutionDisposition.StartedOutcomeUnknown, (int)ReplayGuidance.ReconcileBeforeReplay)]
    [InlineData((int)WorkerSdkCallPhase.MpResultRetrieval, (int)ReplaySafety.Unsafe, (int)StatusCode.Internal, (int)ExecutionDisposition.StartedOutcomeUnknown, (int)ReplayGuidance.ReconcileBeforeReplay)]
    [InlineData((int)WorkerSdkCallPhase.OutputGetter, (int)ReplaySafety.Safe, (int)StatusCode.DataLoss, (int)ExecutionDisposition.Completed, (int)ReplayGuidance.DoNotReplay)]
    [InlineData((int)WorkerSdkCallPhase.OutputGetter, (int)ReplaySafety.Unsafe, (int)StatusCode.DataLoss, (int)ExecutionDisposition.Completed, (int)ReplayGuidance.DoNotReplay)]
    public void SdkCallFaultReportsTheKindDispositionAndReplayGuidanceItsPhaseProves(
        int phase, int replaySafety, int status, int disposition, int replayGuidance)
    {
        var sdkPhase = (WorkerSdkCallPhase)phase;
        var outcome = FromWorker(OverPrivateChannel(SdkCallFault(sdkPhase)));

        var exception = Assert.Throws<RpcException>(() =>
            GrpcOperationOutcomeMapper.RequireSuccess(
                outcome,
                OperationId,
                (ReplaySafety)replaySafety,
                Outputs,
                callerDeadlineExceeded: false));
        var error = Error(exception);

        Assert.Equal((StatusCode)status, exception.StatusCode);
        Assert.Equal(OperationFailureKind.SdkCallFaulted, error.Kind);
        Assert.Equal(WorkerSdkFaultDiagnosticCodes.For(sdkPhase), error.DiagnosticCode);
        Assert.Equal((ExecutionDisposition)disposition, error.ExecutionDisposition);
        Assert.Equal(RecoveryGuidance.None, error.RecoveryGuidance);
        Assert.Equal((ReplayGuidance)replayGuidance, error.ReplayGuidance);
        Assert.Equal((ReplaySafety)replaySafety, error.ReplaySafety);
        Assert.Equal(7, error.WorkerGeneration);
        Assert.Contains("SDK call failed", exception.Status.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("argument", exception.Status.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SdkCallFaultBeforeExecuteIsNotStartedWithoutMpDetails()
    {
        var outcome = FromWorker(OverPrivateChannel(SdkCallFault(WorkerSdkCallPhase.BeforeExecute)));

        var error = Error(Assert.Throws<RpcException>(() =>
            GrpcOperationOutcomeMapper.RequireSuccess(
                outcome,
                OperationId,
                ReplaySafety.Safe,
                Outputs,
                callerDeadlineExceeded: false)));

        Assert.Equal(WorkerExecutionDisposition.NotStarted, outcome.ExecutionDisposition);
        Assert.Equal("sdk-call-faulted-before-execute", error.DiagnosticCode);
        Assert.Null(error.MpExecution);
        var audit = OperationAuditSummary.Create(outcome, OperationId);
        Assert.Equal("not_started", audit.ExecutionDisposition);
        Assert.Equal("sdk_call_faulted", audit.MpOutcome);
        Assert.Equal("not_attempted", audit.OutputRetrievalOutcome);
    }

    [Theory]
    [InlineData((int)WorkerSdkCallPhase.ExecuteStep, "sdk-execute-step-faulted")]
    [InlineData((int)WorkerSdkCallPhase.MpResultRetrieval, "sdk-mp-result-retrieval-faulted")]
    public void SdkCallFaultDuringExecutionLeavesTheMpResultUnavailable(int phase, string diagnosticCode)
    {
        var outcome = FromWorker(OverPrivateChannel(SdkCallFault((WorkerSdkCallPhase)phase)));

        var error = Error(Assert.Throws<RpcException>(() =>
            GrpcOperationOutcomeMapper.RequireSuccess(
                outcome,
                OperationId,
                ReplaySafety.Safe,
                Outputs,
                callerDeadlineExceeded: false)));

        Assert.Equal(WorkerExecutionDisposition.StartedOutcomeUnknown, outcome.ExecutionDisposition);
        Assert.Equal(OperationFailureKind.SdkCallFaulted, error.Kind);
        Assert.Equal(diagnosticCode, error.DiagnosticCode);
        Assert.Equal(MpExecutionState.ResultUnavailable, error.MpExecution.State);
        Assert.False(error.MpExecution.HasMpResultCode);
        Assert.Equal(OutputRetrievalState.NotAttempted, Assert.Single(error.MpExecution.OutputRetrievals).State);
        var audit = OperationAuditSummary.Create(outcome, OperationId);
        Assert.Equal("started_outcome_unknown", audit.ExecutionDisposition);
        Assert.Equal("sdk_call_faulted", audit.MpOutcome);
        Assert.Equal("not_attempted", audit.OutputRetrievalOutcome);
        Assert.Null(audit.MpResultCode);
    }

    [Fact]
    public void SdkCallFaultInAGetterCompletesWithOnlyThatOutputUnavailable()
    {
        OperationOutputContract[] outputs =
        [
            new("directory", "Directory", WorkerMpValueKind.Text),
            new("count", "Count", WorkerMpValueKind.WholeNumber)
        ];
        var outcome = FromWorker(OverPrivateChannel(new WorkerSdkCallFaulted(
            WorkerSdkCallPhase.OutputGetter,
            5,
            [
                new WorkerUnavailableOutput("Directory", WorkerMpValueKind.Text,
                    WorkerSdkFaultDiagnosticCodes.OutputGetter, WorkerUnavailableOutputReason.SdkCallFaulted),
                new WorkerRetrievedOutput("Count", WorkerMpValueKind.WholeNumber, new WorkerIntegerValue(3))
            ],
            WorkerSdkFaultDiagnosticCodes.OutputGetter,
            resultCode: 2)));

        var error = Error(Assert.Throws<RpcException>(() =>
            GrpcOperationOutcomeMapper.RequireSuccess(
                outcome,
                OperationId,
                ReplaySafety.Safe,
                outputs,
                callerDeadlineExceeded: false)));

        Assert.Equal(WorkerExecutionDisposition.Completed, outcome.ExecutionDisposition);
        Assert.Equal(OperationFailureKind.SdkCallFaulted, error.Kind);
        Assert.Equal(MpExecutionState.Succeeded, error.MpExecution.State);
        Assert.Equal(2, error.MpExecution.MpResultCode);
        Assert.Collection(
            error.MpExecution.OutputRetrievals,
            failed =>
            {
                Assert.Equal("directory", failed.FieldName);
                Assert.Equal(OutputRetrievalState.Failed, failed.State);
                Assert.Equal("sdk-output-getter-faulted", failed.DiagnosticCode);
            },
            retrieved =>
            {
                Assert.Equal("count", retrieved.FieldName);
                Assert.Equal(OutputRetrievalState.Retrieved, retrieved.State);
                Assert.False(retrieved.HasDiagnosticCode);
            });
        var audit = OperationAuditSummary.Create(outcome, OperationId);
        Assert.Equal("completed", audit.ExecutionDisposition);
        Assert.Equal("succeeded", audit.MpOutcome);
        Assert.Equal("sdk_call_faulted", audit.OutputRetrievalOutcome);
        Assert.Equal(2, audit.MpResultCode);
    }

    [Fact]
    public void SdkCallFaultInAGetterWithAMismatchedOutputShapeIsInternal()
    {
        var outcome = FromWorker(new WorkerSdkCallFaulted(
            WorkerSdkCallPhase.OutputGetter,
            5,
            [new WorkerUnavailableOutput("Other", WorkerMpValueKind.Text)],
            WorkerSdkFaultDiagnosticCodes.OutputGetter,
            resultCode: 2));

        var exception = Assert.Throws<RpcException>(() =>
            GrpcOperationOutcomeMapper.RequireSuccess(
                outcome,
                OperationId,
                ReplaySafety.Safe,
                Outputs,
                callerDeadlineExceeded: false));
        var error = Error(exception);

        Assert.Equal(StatusCode.Internal, exception.StatusCode);
        Assert.Equal(OperationFailureKind.Internal, error.Kind);
        Assert.Equal("worker-output-shape-invalid", error.DiagnosticCode);
        Assert.Equal(ExecutionDisposition.Completed, error.ExecutionDisposition);
    }

    // A getter fault together with an oversized or non-finite value: the channel
    // rejects the full result before writing, the worker's bounded fallback
    // keeps the fault, and the host still reports SdkCallFaulted with each
    // output's own status.
    [Theory]
    [InlineData("oversized")]
    [InlineData("non-finite")]
    public void GetterFaultWithAnUndeliverableValueStillMapsToSdkCallFaulted(string undeliverable)
    {
        var fault = new WorkerSdkCallFaulted(
            WorkerSdkCallPhase.OutputGetter,
            5,
            UndeliverableValues(undeliverable,
                new WorkerUnavailableOutput("Count", WorkerMpValueKind.WholeNumber,
                    WorkerSdkFaultDiagnosticCodes.OutputGetter, WorkerUnavailableOutputReason.SdkCallFaulted)),
            WorkerSdkFaultDiagnosticCodes.OutputGetter,
            resultCode: 2);

        var outcome = FromWorker(ThroughBoundedDelivery(fault));
        var exception = Assert.Throws<RpcException>(() =>
            GrpcOperationOutcomeMapper.RequireSuccess(
                outcome,
                OperationId,
                ReplaySafety.Safe,
                UndeliverableContract,
                callerDeadlineExceeded: false));
        var error = Error(exception);

        Assert.Equal(StatusCode.DataLoss, exception.StatusCode);
        Assert.Equal(OperationFailureKind.SdkCallFaulted, error.Kind);
        Assert.Equal("sdk-output-getter-faulted", error.DiagnosticCode);
        Assert.Equal(ExecutionDisposition.Completed, error.ExecutionDisposition);
        Assert.Equal(RecoveryGuidance.None, error.RecoveryGuidance);
        Assert.Equal(ReplayGuidance.DoNotReplay, error.ReplayGuidance);
        Assert.Equal(MpExecutionState.Succeeded, error.MpExecution.State);
        Assert.Equal(2, error.MpExecution.MpResultCode);
        var undeliverableField = undeliverable == "oversized" ? "result" : "offset";
        var retrievedField = undeliverable == "oversized" ? "offset" : "result";
        var states = error.MpExecution.OutputRetrievals.ToDictionary(retrieval => retrieval.FieldName);
        Assert.Equal(3, states.Count);
        Assert.Equal(OutputRetrievalState.Failed, states[undeliverableField].State);
        Assert.Equal("worker-output-encoding-rejected", states[undeliverableField].DiagnosticCode);
        Assert.Equal(OutputRetrievalState.Retrieved, states[retrievedField].State);
        Assert.False(states[retrievedField].HasDiagnosticCode);
        Assert.Equal(OutputRetrievalState.Failed, states["count"].State);
        Assert.Equal("sdk-output-getter-faulted", states["count"].DiagnosticCode);
        var audit = OperationAuditSummary.Create(outcome, OperationId);
        Assert.Equal("succeeded", audit.MpOutcome);
        Assert.Equal("sdk_call_faulted", audit.OutputRetrievalOutcome);
    }

    // Without an SDK call fault, the same undeliverable values keep today's
    // OutputRetrievalFailure.
    [Theory]
    [InlineData("oversized")]
    [InlineData("non-finite")]
    public void UndeliverableValueWithoutAFaultStaysOutputRetrievalFailure(string undeliverable)
    {
        var execution = new WorkerMpResultAvailable(
            2,
            5,
            UndeliverableValues(undeliverable,
                new WorkerRetrievedOutput("Count", WorkerMpValueKind.WholeNumber, new WorkerIntegerValue(3))),
            null);

        var outcome = FromWorker(ThroughBoundedDelivery(execution));
        var exception = Assert.Throws<RpcException>(() =>
            GrpcOperationOutcomeMapper.RequireSuccess(
                outcome,
                OperationId,
                ReplaySafety.Safe,
                UndeliverableContract,
                callerDeadlineExceeded: false));
        var error = Error(exception);

        Assert.Equal(StatusCode.DataLoss, exception.StatusCode);
        Assert.Equal(OperationFailureKind.OutputRetrievalFailure, error.Kind);
        Assert.Equal("worker-output-encoding-rejected", error.DiagnosticCode);
        Assert.Equal(ExecutionDisposition.Completed, error.ExecutionDisposition);
        Assert.Equal(ReplayGuidance.DoNotReplay, error.ReplayGuidance);
        Assert.All(error.MpExecution.OutputRetrievals,
            retrieval => Assert.Equal(OutputRetrievalState.Failed, retrieval.State));
    }

    // Fail closed: when not even a value-free output list fits the response
    // budget, the fault arrives with its per-output evidence withheld and every
    // requested output is reported as failed. The kind stays SdkCallFaulted.
    // The names follow the budget, so 80 of them never fit it.
    [Fact]
    public void SdkCallFaultWhosePerOutputEvidenceCannotFitIsStillSdkCallFaulted()
    {
        var names = Enumerable.Range(0, 80)
            .Select(index => $"{index:D2}{new string('n', WorkerControlProtocol.MaximumResponseBytes / 64)}")
            .ToArray();
        OperationOutputContract[] contract =
        [
            .. names.Select((name, index) => new OperationOutputContract($"field_{index}", name, WorkerMpValueKind.Text))
        ];
        WorkerMpOutputValue[] values =
        [
            .. names[..^1].Select(name => new WorkerRetrievedOutput(name, WorkerMpValueKind.Text, new WorkerTextValue("ok"))),
            new WorkerUnavailableOutput(names[^1], WorkerMpValueKind.Text,
                WorkerSdkFaultDiagnosticCodes.OutputGetter, WorkerUnavailableOutputReason.SdkCallFaulted)
        ];
        var fault = new WorkerSdkCallFaulted(
            WorkerSdkCallPhase.OutputGetter, 5, values, WorkerSdkFaultDiagnosticCodes.OutputGetter, resultCode: 2);

        var delivered = ThroughBoundedDelivery(fault);
        Assert.Empty(Assert.IsType<WorkerSdkCallFaulted>(delivered.Execution).Outputs);
        var error = Error(Assert.Throws<RpcException>(() =>
            GrpcOperationOutcomeMapper.RequireSuccess(
                FromWorker(delivered),
                OperationId,
                ReplaySafety.Safe,
                contract,
                callerDeadlineExceeded: false)));

        Assert.Equal(OperationFailureKind.SdkCallFaulted, error.Kind);
        Assert.Equal("sdk-output-getter-faulted", error.DiagnosticCode);
        Assert.Equal(ExecutionDisposition.Completed, error.ExecutionDisposition);
        Assert.Equal(80, error.MpExecution.OutputRetrievals.Count);
        Assert.All(error.MpExecution.OutputRetrievals, retrieval =>
        {
            Assert.Equal(OutputRetrievalState.Failed, retrieval.State);
            Assert.Equal("worker-output-encoding-rejected", retrieval.DiagnosticCode);
        });
    }

    [Fact]
    public void MpResultRetrievalFailureIsExplicitAndHasNoResultCode()
    {
        var outcome = new WorkerExecutionOutcome(
            WorkerExecutionStatus.Completed,
            WorkerExecutionDisposition.StartedOutcomeUnknown,
            WorkerMpExecutionResult.FromEvidence(
                executeStepReturned: true,
                mpResultRetrieved: false,
                mpSucceeded: false,
                mpResultCode: null,
                durationMilliseconds: 5,
                outputValues: [],
                diagnosticCode: "sdk-mp-result-retrieval-failed"),
            Connection(WorkerConnectionState.Connected),
            "sdk-mp-result-retrieval-failed",
            Generation: 7);

        var exception = Assert.Throws<RpcException>(() =>
            GrpcOperationOutcomeMapper.RequireSuccess(
                outcome,
                OperationId,
                ReplaySafety.Safe,
                Outputs,
                callerDeadlineExceeded: false));
        var error = Error(exception);

        Assert.Equal(StatusCode.Internal, exception.StatusCode);
        Assert.Equal(OperationFailureKind.MpResultRetrievalFailure, error.Kind);
        Assert.Equal(ExecutionDisposition.StartedOutcomeUnknown, error.ExecutionDisposition);
        Assert.Equal(ReplayGuidance.ReconcileBeforeReplay, error.ReplayGuidance);
        Assert.Equal(MpExecutionState.ResultUnavailable, error.MpExecution.State);
        Assert.False(error.MpExecution.HasMpResultCode);
        Assert.Equal(
            OutputRetrievalState.NotAttempted,
            Assert.Single(error.MpExecution.OutputRetrievals).State);
    }

    [Fact]
    public void GetterFailureIsDataLossWithoutLeakingTheReturnedValue()
    {
        const string sensitiveValue = @"C:\Sensitive\Customer";
        var outcome = Completed(
            executeStepReturned: true,
            mpSucceeded: true,
            [
                new WorkerUnavailableOutput("Directory", WorkerMpValueKind.Text)
            ],
            "sdk-output-retrieval-failed");

        var exception = Assert.Throws<RpcException>(() =>
            GrpcOperationOutcomeMapper.RequireSuccess(
                outcome,
                OperationId,
                ReplaySafety.Safe,
                Outputs,
                callerDeadlineExceeded: false));
        var error = Error(exception);

        Assert.Equal(StatusCode.DataLoss, exception.StatusCode);
        Assert.Equal(OperationFailureKind.OutputRetrievalFailure, error.Kind);
        Assert.Equal(ExecutionDisposition.Completed, error.ExecutionDisposition);
        Assert.Equal(ReplayGuidance.DoNotReplay, error.ReplayGuidance);
        var retrieval = Assert.Single(error.MpExecution.OutputRetrievals);
        Assert.Equal(OutputRetrievalState.Failed, retrieval.State);
        Assert.Equal("sdk-output-retrieval-failed", retrieval.DiagnosticCode);
        Assert.DoesNotContain(sensitiveValue, exception.Status.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(sensitiveValue, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void SuccessfulOutputHasExplicitRetrievalStateAndTypedValue()
    {
        var output = new WorkerRetrievedOutput("Directory", WorkerMpValueKind.Text, new WorkerTextValue(string.Empty));
        var outcome = Completed(
            executeStepReturned: true,
            mpSucceeded: true,
            [output],
            diagnosticCode: null);

        var result = GrpcOperationOutcomeMapper.RequireSuccess(
            outcome,
            OperationId,
            ReplaySafety.Safe,
            Outputs,
            callerDeadlineExceeded: false);

        Assert.Same(output, Assert.Single(result.Execution.OutputValues));
        Assert.Equal(MpExecutionState.Succeeded, result.Details.State);
        Assert.True(result.Details.HasMpResultCode);
        Assert.Equal(2, result.Details.MpResultCode);
        Assert.Equal(
            OutputRetrievalState.Retrieved,
            Assert.Single(result.Details.OutputRetrievals).State);
    }

    [Fact]
    public void UsableGetterFamiliesPreserveDefaultLikeAndEmptyPresentValues()
    {
        foreach (var (familyId, output) in GetterFamilyOutputs)
        {
            var outcome = Completed(
                executeStepReturned: true,
                mpSucceeded: true,
                [output],
                diagnosticCode: null);
            SuccessfulOperationExecution? result = null;

            var exception = Record.Exception(() =>
                result = GrpcOperationOutcomeMapper.RequireSuccess(
                    outcome,
                    OperationId,
                    ReplaySafety.Safe,
                    [new OperationOutputContract("value", output.Name, output.Kind)],
                    callerDeadlineExceeded: false));

            Assert.True(exception is null, $"Getter family '{familyId}' failed: {exception}");
            var successful = result ??
                throw new InvalidOperationException($"Getter family '{familyId}' returned no result.");
            Assert.Same(output, Assert.Single(successful.Execution.OutputValues));
            Assert.Equal(MpExecutionState.Succeeded, successful.Details.State);
            Assert.True(successful.Details.HasMpResultCode);
            Assert.Equal(2, successful.Details.MpResultCode);
            Assert.Equal(
                OutputRetrievalState.Retrieved,
                Assert.Single(successful.Details.OutputRetrievals).State);
        }
    }

    [Fact]
    public void MissingOutputIsAnInternalShapeFailure()
    {
        var outcome = Completed(
            executeStepReturned: true,
            mpSucceeded: true,
            outputs: [],
            diagnosticCode: null);

        var exception = Assert.Throws<RpcException>(() =>
            GrpcOperationOutcomeMapper.RequireSuccess(
                outcome,
                OperationId,
                ReplaySafety.Safe,
                Outputs,
                callerDeadlineExceeded: false));

        Assert.Equal(StatusCode.Internal, exception.StatusCode);
        Assert.Equal(OperationFailureKind.Internal, Error(exception).Kind);
    }

    private static WorkerExecutionOutcome Completed(
        bool executeStepReturned,
        bool mpSucceeded,
        IReadOnlyList<WorkerMpOutputValue> outputs,
        string? diagnosticCode) =>
        new(
            WorkerExecutionStatus.Completed,
            diagnosticCode == "sdk-argument-rejected"
                ? WorkerExecutionDisposition.NotStarted
                : executeStepReturned
                    ? WorkerExecutionDisposition.Completed
                    : WorkerExecutionDisposition.StartedOutcomeUnknown,
            WorkerMpExecutionResult.FromEvidence(
                executeStepReturned,
                mpResultRetrieved: executeStepReturned,
                mpSucceeded: executeStepReturned && mpSucceeded,
                mpResultCode: executeStepReturned ? (mpSucceeded ? 2 : 3) : null,
                durationMilliseconds: 5,
                outputs,
                diagnosticCode),
            Connection(WorkerConnectionState.Connected),
            diagnosticCode ?? "completed",
            Generation: 7);

    private static readonly OperationOutputContract[] UndeliverableContract =
    [
        new("offset", "Planar Offset", WorkerMpValueKind.FloatingPoint),
        new("result", "Result", WorkerMpValueKind.Text),
        new("count", "Count", WorkerMpValueKind.WholeNumber)
    ];

    private static WorkerMpOutputValue[] UndeliverableValues(string undeliverable, WorkerMpOutputValue count) =>
    [
        new WorkerRetrievedOutput("Planar Offset", WorkerMpValueKind.FloatingPoint,
            new WorkerDoubleValue(undeliverable == "non-finite" ? double.NaN : 1.25)),
        new WorkerRetrievedOutput("Result", WorkerMpValueKind.Text, new WorkerTextValue(
            undeliverable == "oversized" ? new string('x', WorkerControlProtocol.MaximumResponseBytes + 1) : "ok")),
        count
    ];

    // Sends the result as the production worker host does: the channel rejects
    // an unencodable result before writing any bytes, and WorkerExecutionDelivery
    // supplies the bounded replacement that crosses the channel instead.
    internal static WorkerExecutionResponse ThroughBoundedDelivery(WorkerMpExecutionResult execution)
    {
        var correlationId = Guid.NewGuid();
        var response = new WorkerExecutionResponse(
            WorkerExecutionResponseStatus.Completed,
            execution,
            Connection(WorkerConnectionState.Connected),
            DiagnosticCode: null);
        using var stream = new MemoryStream();
        using var channel = new WorkerControlChannel(stream, leaveOpen: true);
        Assert.Throws<WorkerMessageRejectedException>(() =>
            channel.Send(WorkerControlMessage.ExecutionResult(correlationId, response)));
        Assert.Equal(0, stream.Length);
        channel.Send(WorkerExecutionDelivery.Undeliverable(correlationId, response));
        stream.Position = 0;
        return channel.Receive().ExecutionResponse!;
    }

    private static WorkerExecutionOutcome FromWorker(WorkerExecutionResponse response) =>
        WorkerExecutionOutcome.FromWorkerResponse(response, generation: 7, Guid.NewGuid());

    private static WorkerSdkCallFaulted SdkCallFault(WorkerSdkCallPhase phase) =>
        new(
            phase,
            5,
            phase == WorkerSdkCallPhase.OutputGetter
                ? [new WorkerUnavailableOutput("Directory", WorkerMpValueKind.Text,
                    WorkerSdkFaultDiagnosticCodes.OutputGetter, WorkerUnavailableOutputReason.SdkCallFaulted)]
                : [],
            WorkerSdkFaultDiagnosticCodes.For(phase),
            phase == WorkerSdkCallPhase.OutputGetter ? 2 : null);

    // Sends the worker result through the production private-channel encoding.
    private static WorkerMpExecutionResult OverPrivateChannel(WorkerMpExecutionResult execution)
    {
        using var stream = new MemoryStream();
        using var channel = new WorkerControlChannel(stream, leaveOpen: true);
        channel.Send(WorkerControlMessage.ExecutionResult(Guid.NewGuid(), new WorkerExecutionResponse(
            WorkerExecutionResponseStatus.Completed,
            execution,
            Connection(WorkerConnectionState.Connected),
            DiagnosticCode: null)));
        stream.Position = 0;
        return channel.Receive().ExecutionResponse!.Execution!;
    }

    private static WorkerExecutionOutcome FromWorker(WorkerMpExecutionResult execution) =>
        WorkerExecutionOutcome.FromWorkerResponse(
            new WorkerExecutionResponse(
                WorkerExecutionResponseStatus.Completed,
                execution,
                Connection(WorkerConnectionState.Connected),
                DiagnosticCode: null),
            generation: 7,
            Guid.NewGuid());

    private static WorkerToleranceVectorOptionsValue CreateDisabledVectorTolerance()
    {
        var disabled = new WorkerToleranceLimit(Enabled: false, Value: 0);
        return new(
            disabled,
            disabled,
            disabled,
            disabled,
            disabled,
            disabled,
            disabled,
            disabled);
    }

    private static WorkerConnectionSnapshot Connection(WorkerConnectionState state) =>
        new(
            state,
            state == WorkerConnectionState.Connected
                ? WorkerExecutionReadinessState.ExecutionReady
                : WorkerExecutionReadinessState.Unverified,
            StatusCode: state == WorkerConnectionState.Connected ? 0 : -1,
            Attempt: 1,
            MaximumAttempts: 3,
            DiagnosticCode: state == WorkerConnectionState.Connected
                ? "sdk-connected"
                : "sdk-connection-not-ready",
            DateTimeOffset.UnixEpoch);

    private static string Diagnostic(
        WorkerExecutionStatus status,
        bool spatialAnalyzerUnavailable) =>
        spatialAnalyzerUnavailable
            ? "sdk-connection-not-ready"
            : status switch
            {
                WorkerExecutionStatus.ClientCancelled => "client-wait-cancelled",
                WorkerExecutionStatus.WatchdogTimeout => "worker-execution-watchdog-timeout",
                WorkerExecutionStatus.WorkerFailure => "worker-execution-control-failed",
                WorkerExecutionStatus.PolicyDenied => "operation-policy-denied",
                WorkerExecutionStatus.Unsupported => "operation-unsupported",
                _ => "worker-not-ready"
            };

    private static OperationError Error(RpcException exception)
    {
        var entry = Assert.Single(
            exception.Trailers,
            item => item.Key == GrpcOperationOutcomeMapper.ErrorTrailerName);
        return OperationError.Parser.ParseFrom(entry.ValueBytes);
    }
}
