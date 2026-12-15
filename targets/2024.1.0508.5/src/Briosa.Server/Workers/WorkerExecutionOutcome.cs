using Briosa.Server.Security;
using Briosa.Worker.Control;

namespace Briosa.Server.Workers;

internal sealed record WorkerExecutionOutcome
{
    public WorkerExecutionOutcome(
        WorkerExecutionStatus Status,
        WorkerExecutionDisposition ExecutionDisposition,
        WorkerMpExecutionResult? Execution,
        WorkerConnectionSnapshot? Connection,
        string DiagnosticCode,
        int Generation,
        Guid CorrelationId = default,
        OperationPolicyDenial? PolicyDenial = null)
    {
        var shapeIsValid = Status switch
        {
            WorkerExecutionStatus.Completed =>
                Execution is not null && ExecutionDisposition == DispositionFor(Execution),
            WorkerExecutionStatus.PolicyDenied or WorkerExecutionStatus.Unsupported or
                WorkerExecutionStatus.RequestRejected or WorkerExecutionStatus.Overloaded =>
                Execution is null && ExecutionDisposition == WorkerExecutionDisposition.NotStarted,
            WorkerExecutionStatus.WatchdogTimeout =>
                Execution is null && ExecutionDisposition == WorkerExecutionDisposition.StartedOutcomeUnknown,
            WorkerExecutionStatus.Unavailable or WorkerExecutionStatus.ClientCancelled or
                WorkerExecutionStatus.WorkerFailure =>
                Execution is null && ExecutionDisposition != WorkerExecutionDisposition.Completed,
            _ => false
        };
        // On an unavailable outcome the recovery diagnostic describes one refusal only,
        // a call that never started with no operator hold on its connection.
        var recoveryIsValid = Status != WorkerExecutionStatus.Unavailable ||
            DiagnosticCode != WorkerProcessSupervisor.SdkRecoveryRequiredDiagnosticCode ||
            ExecutionDisposition == WorkerExecutionDisposition.NotStarted &&
            Connection?.ExecutionReadinessState != WorkerExecutionReadinessState.OperatorRecoveryRequired;
        // Every policy denial carries the structured record of the step that decided.
        if (!Enum.IsDefined(ExecutionDisposition) || Generation < 0 ||
            string.IsNullOrWhiteSpace(DiagnosticCode) || !shapeIsValid || !recoveryIsValid ||
            (Status == WorkerExecutionStatus.PolicyDenied) != (PolicyDenial is not null))
        {
            throw new ArgumentException("The worker execution outcome is contradictory.");
        }

        this.Status = Status;
        this.ExecutionDisposition = ExecutionDisposition;
        this.Execution = Execution;
        this.Connection = Connection;
        this.DiagnosticCode = DiagnosticCode;
        this.Generation = Generation;
        this.CorrelationId = CorrelationId;
        this.PolicyDenial = PolicyDenial;
    }

    public WorkerExecutionStatus Status { get; }
    public WorkerExecutionDisposition ExecutionDisposition { get; }
    public WorkerMpExecutionResult? Execution { get; }
    public WorkerConnectionSnapshot? Connection { get; }
    public string DiagnosticCode { get; }
    public int Generation { get; }
    public Guid CorrelationId { get; }

    /// <summary>The step that denied the request; present exactly when the status is policy denied.</summary>
    public OperationPolicyDenial? PolicyDenial { get; }

    /// <summary>
    /// Whether the supervisor refused the call before dispatch on a retired generation that
    /// explicit SDK recovery can replace. The constructor admits no other unavailable
    /// outcome with this diagnostic.
    /// </summary>
    public bool SdkRecoveryRequired =>
        Status == WorkerExecutionStatus.Unavailable &&
        DiagnosticCode == WorkerProcessSupervisor.SdkRecoveryRequiredDiagnosticCode;

    public WorkerExecutionOutcome WithGeneration(int generation) =>
        new(Status, ExecutionDisposition, Execution, Connection, DiagnosticCode,
            generation, CorrelationId, PolicyDenial);

    public static WorkerExecutionOutcome FromWorkerResponse(
        WorkerExecutionResponse response,
        int generation,
        Guid correlationId)
    {
        ArgumentNullException.ThrowIfNull(response);
        var completed = response.Status == WorkerExecutionResponseStatus.Completed;
        return new(
            completed ? WorkerExecutionStatus.Completed : WorkerExecutionStatus.Unavailable,
            DispositionFor(response),
            response.Execution,
            response.Connection,
            // Both diagnostics are optional on the wire, so a blank one counts as absent
            // and the fallback follows the reply's status. The recovery diagnostic is the
            // supervisor's own, so a reply that states it counts as absent too.
            ReplyCode(response.DiagnosticCode) ?? ReplyCode(response.Execution?.DiagnosticCode) ??
                (completed ? "worker-execution-completed" : "sdk-connection-not-ready"),
            generation,
            correlationId);
    }

    // Classifies a decoded reply without building an outcome, so it cannot throw.
    internal static WorkerExecutionDisposition DispositionFor(WorkerExecutionResponse response) =>
        response.Execution is null ? WorkerExecutionDisposition.NotStarted : DispositionFor(response.Execution);

    private static string? ReplyCode(string? diagnosticCode) =>
        string.IsNullOrWhiteSpace(diagnosticCode) ||
        diagnosticCode == WorkerProcessSupervisor.SdkRecoveryRequiredDiagnosticCode
            ? null
            : diagnosticCode;

    // An SDK call fault proves its phase: before ExecuteStep nothing started, and
    // only an output-getter fault follows a retrieved MP result.
    private static WorkerExecutionDisposition DispositionFor(WorkerMpExecutionResult execution) =>
        execution is WorkerArgumentsRejected or
            WorkerSdkCallFaulted { Phase: WorkerSdkCallPhase.BeforeExecute }
            ? WorkerExecutionDisposition.NotStarted
            : execution.MpResultRetrieved
                ? WorkerExecutionDisposition.Completed
                : WorkerExecutionDisposition.StartedOutcomeUnknown;
}
