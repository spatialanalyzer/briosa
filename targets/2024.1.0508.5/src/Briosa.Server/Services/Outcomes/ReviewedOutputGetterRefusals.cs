using Briosa.Worker.Control;

namespace Briosa.Server.Services;

/// <summary>
/// The one reviewed case in which an opted-in call returns its result although the SDK refused
/// some output getters (#556). Get Relationship Associated Data, after MP code 2, with a
/// relationship type and at least one individual point retrieved, when the getters of
/// Point Groups, Point Clouds and Objects each returned false: that is what licensed
/// SpatialAnalyzer returned for a new plane fit made from one point group.
/// The result then leaves those three lists empty and reports each of them as failed.
/// A getter that returns false does not say why, so the result does not claim that the
/// relationship has no such entries. Every other operation, and every other pattern of
/// this one, keeps the output retrieval failure. This list is not part of the policy
/// fingerprint.
/// </summary>
internal static class ReviewedOutputGetterRefusals
{
    /// <summary>The code of each output whose getter returned false in the reviewed case.</summary>
    public const string DiagnosticCode = "sdk-output-getter-refused";

    public const string RetrievalFailure = "sdk-output-retrieval-failed";

    private const string OperationId = "relationship_operations.get_relationship_associated_data";

    // Compared with the contracts of the call, so a change to the operation's outputs
    // ends the acceptance instead of widening it.
    private static readonly OperationOutputContract[] Contracts =
    [
        new("relationship_type", "Relationship Type", WorkerMpValueKind.Text),
        new("individual_points", "Individual Points", WorkerMpValueKind.PointNameList),
        new("point_groups", "Point Groups", WorkerMpValueKind.CollectionObjectNameList),
        new("point_clouds", "Point Clouds", WorkerMpValueKind.CollectionObjectNameList),
        new("objects", "Objects", WorkerMpValueKind.CollectionObjectNameList)
    ];

    public static bool Accepts(
        string operationId,
        IReadOnlyList<OperationOutputContract> contracts,
        WorkerMpExecutionResult execution)
    {
        ArgumentNullException.ThrowIfNull(contracts);
        ArgumentNullException.ThrowIfNull(execution);

        // Only a retrieved code 2 with its outputs: not code 4, a faulted getter or
        // withheld outputs.
        if (!string.Equals(operationId, OperationId, StringComparison.Ordinal) ||
            execution is not WorkerMpResultAvailable
            {
                ResultCode: WorkerMpResultCodes.Success,
                DiagnosticCode: RetrievalFailure
            } result ||
            !contracts.SequenceEqual(Contracts) ||
            result.Outputs.Count != Contracts.Length)
        {
            return false;
        }

        for (var index = 0; index < Contracts.Length; index++)
        {
            if (result.Outputs[index].Name != Contracts[index].ArgumentName ||
                result.Outputs[index].Kind != Contracts[index].Kind)
            {
                return false;
            }
        }

        return result.Outputs[0] is WorkerRetrievedOutput { Value: WorkerTextValue { Value: var type } } &&
            !string.IsNullOrWhiteSpace(type) &&
            result.Outputs[1] is WorkerRetrievedOutput { Value: WorkerPointNameListValue { Values: { Count: > 0 } points } } &&
            points.All(static point => point is { CollectionName: not null, GroupName: not null } &&
                !string.IsNullOrWhiteSpace(point.TargetName)) &&
            result.Outputs.Skip(2).All(static output =>
                output is WorkerUnavailableOutput { Reason: WorkerUnavailableOutputReason.GetterRefused });
    }
}
