using System.Diagnostics.CodeAnalysis;

namespace Briosa.LicensedProbes;

/// <summary>What one fixed step of the Silent regression sweep is about.</summary>
internal enum SilentRegressionCategory
{
    InitialCollections,
    InitialActiveCollection,
    ScratchCollections,
    CollectionDelta,
    ActiveCollection,
    PointConstruction,
    PointCoordinates,
    PointNames,
    ObjectNames,
    PlaneFit,
    PlaneProperties,
    FrameConstruction,
    FrameTransform,
    BooleanVariable,
    IntegerVariable,
    DoubleVariable,
    TextVariable,
    VectorVariable,
    StringListVariable,
    DoubleListVariable,
    TransformVariable,
    TransformDecomposition,
    PointNameVariable,
    PointNameListVariable,
    ObjectNameListVariable,
    ItemNames,
    ObjectNameVariable
}

/// <summary>The fixed words that say how a step, or the whole sweep, ended.</summary>
internal enum SilentRegressionDecision
{
    /// <summary>An earlier step stopped the sweep; nothing was sent for this step.</summary>
    NotReached,

    /// <summary>Progress only: the step is about to send its first call.</summary>
    Started,

    /// <summary>Every reply was complete and every observation matched.</summary>
    Accepted,

    /// <summary>The caller's stop check was raised before a call was sent.</summary>
    StopRequested,

    /// <summary>The caller's stop check threw, which is treated as raised.</summary>
    StopCheckFailed,

    /// <summary>The caller's progress sink threw; nothing more is sent.</summary>
    ProgressSinkFailed,

    /// <summary>The token was already cancelled before a call was sent.</summary>
    CancelledBeforeCall,

    /// <summary>A typed error proves that the MP did not start.</summary>
    NotStarted,

    /// <summary>A typed error proves that the SDK refused an argument, so the MP did not start.</summary>
    ArgumentRejected,

    /// <summary>A typed error proves that the MP completed and failed.</summary>
    MpFailed,

    /// <summary>A typed error proves that the MP completed, but an output was not delivered.</summary>
    OutputNotRetrieved,

    /// <summary>
    /// A typed error proves that the MP completed and that every output was retrieved, but the server
    /// could not map a value to the result.
    /// </summary>
    ResultNotMapped,

    /// <summary>The MP completed with partial success, which this sweep never accepts.</summary>
    PartialSuccess,

    /// <summary>The MP completed, but its output record or its typed outputs are incomplete.</summary>
    OutputContradictory,

    /// <summary>The MP completed, but the returned state is not the state the sweep set up.</summary>
    ObservationContradictory,

    /// <summary>
    /// A reply was delivered, but the status of its call, an error trailer or its execution record
    /// contradicts a successful MP.
    /// </summary>
    ExecutionContradictory,

    /// <summary>Whether the MP ran, or finished, is not known.</summary>
    OutcomeUnknown
}

/// <summary>The status a decision implies. An unknown outcome is never reported as a failure.</summary>
internal enum SilentRegressionStatus
{
    NotRun,
    Running,
    Passed,
    Failed,
    Uncertain,
    Stopped
}

/// <summary>
/// One step of the fixed plan: its place, its category and the one operation it calls. Every part is
/// known before the sweep starts. A step that calls its operation several times is still one step, so
/// a record never shows how many collections the job holds.
/// </summary>
internal sealed record SilentRegressionStep(
    int Position,
    SilentRegressionCategory Category,
    string OperationId,
    string FullyQualifiedMethod);

/// <summary>How one step ended. It holds no name, path, message, count, coordinate or returned value.</summary>
internal sealed record SilentRegressionRecord(SilentRegressionStep Step, SilentRegressionDecision Decision)
{
    public SilentRegressionStatus Status => SilentRegressionDecisions.StatusOf(Decision);
}

/// <summary>
/// The result of one sweep. <see cref="Records"/> always holds every step of the fixed plan in order.
/// Only <see cref="SilentRegressionStatus.Passed"/> means that the whole plan ran and matched.
/// </summary>
internal sealed record SilentRegressionReport(
    string SpatialAnalyzerTarget,
    SilentRegressionDecision Decision,
    IReadOnlyList<SilentRegressionRecord> Records)
{
    public SilentRegressionStatus Status => SilentRegressionDecisions.StatusOf(Decision);
}

internal static class SilentRegressionDecisions
{
    public static SilentRegressionStatus StatusOf(SilentRegressionDecision decision) => decision switch
    {
        SilentRegressionDecision.NotReached => SilentRegressionStatus.NotRun,
        SilentRegressionDecision.Started => SilentRegressionStatus.Running,
        SilentRegressionDecision.Accepted => SilentRegressionStatus.Passed,
        SilentRegressionDecision.StopRequested or
            SilentRegressionDecision.StopCheckFailed or
            SilentRegressionDecision.ProgressSinkFailed or
            SilentRegressionDecision.CancelledBeforeCall => SilentRegressionStatus.Stopped,
        SilentRegressionDecision.NotStarted or
            SilentRegressionDecision.ArgumentRejected or
            SilentRegressionDecision.MpFailed or
            SilentRegressionDecision.OutputNotRetrieved or
            SilentRegressionDecision.ResultNotMapped or
            SilentRegressionDecision.PartialSuccess or
            SilentRegressionDecision.OutputContradictory or
            SilentRegressionDecision.ObservationContradictory => SilentRegressionStatus.Failed,
        // Includes any decision added later without a status: unknown is the safe reading.
        _ => SilentRegressionStatus.Uncertain
    };
}

/// <summary>Ends the sweep at the current step. It carries one fixed word and never an inner exception.</summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors",
    Justification = "The exception carries only a fixed decision and never wraps another exception or its text.")]
internal sealed class SilentRegressionStopException(SilentRegressionDecision decision)
    : Exception("The Silent regression sweep stopped: " + decision)
{
    public SilentRegressionDecision Decision { get; } = decision;
}
