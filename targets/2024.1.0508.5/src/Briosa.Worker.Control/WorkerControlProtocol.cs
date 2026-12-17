namespace Briosa.Worker.Control;

public static class WorkerControlProtocol
{
    // 29 reads typed single item names and distinguishes a stored Any from a
    // concrete selection. It carries each single-name getter's failure reason.
    // Reject older peers before they can execute a mutation.
    // 28 distinguishes a refused reference-list getter from an undecodable list.
    // A version 27 peer would reject these reasons after the step had run.
    // 27: VerifyExecution carries the exact target version and whether the host
    // holds a matching connected-SA attestation; the worker reads the connected SA
    // version with the readiness probe and arms execution only when the identity
    // rule allows it. 26: the response budget is 1 MiB. A host and worker that
    // disagree on the version fail at Ready, before any command runs.
    public const int CurrentVersion = 29;

    /// <summary>
    /// The private request budget: the largest encoded frame the host may send
    /// the worker (<see cref="WorkerControlMessageKind.Ping"/>,
    /// <see cref="WorkerControlMessageKind.Stop"/>,
    /// <see cref="WorkerControlMessageKind.Execute"/>,
    /// <see cref="WorkerControlMessageKind.Connect"/> and
    /// <see cref="WorkerControlMessageKind.VerifyExecution"/>). It is
    /// independent of the public gRPC receive limit and of
    /// <see cref="MaximumResponseBytes"/>.
    /// </summary>
    public const int MaximumRequestBytes = 64 * 1024;

    /// <summary>
    /// The private response budget: the largest encoded frame the worker may
    /// send the host, including every execution result. A result that does not
    /// fit is replaced by the bounded fallback in
    /// <see cref="WorkerExecutionDelivery"/>. Changing it moves neither
    /// <see cref="MaximumRequestBytes"/> nor the public gRPC receive limit.
    /// </summary>
    public const int MaximumResponseBytes = 1024 * 1024;

    /// <summary>
    /// The largest frame either direction may carry. A receiver that does not
    /// name its peer's direction bounds a frame by this value before it can read
    /// the frame's kind.
    /// </summary>
    public const int MaximumFrameBytes =
        MaximumRequestBytes > MaximumResponseBytes ? MaximumRequestBytes : MaximumResponseBytes;

    /// <summary>Whether <paramref name="kind"/> travels from the host to the worker.</summary>
    public static bool IsRequest(WorkerControlMessageKind kind) =>
        kind is WorkerControlMessageKind.Ping or
            WorkerControlMessageKind.Stop or
            WorkerControlMessageKind.Execute or
            WorkerControlMessageKind.Connect or
            WorkerControlMessageKind.VerifyExecution;

    /// <summary>The budget that bounds one encoded frame of <paramref name="kind"/>.</summary>
    public static int MaximumBytesFor(WorkerControlMessageKind kind) =>
        IsRequest(kind) ? MaximumRequestBytes : MaximumResponseBytes;
}
