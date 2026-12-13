using Google.Protobuf;

namespace Briosa.Cli.Engine;

/// <summary>
/// The one OK reply the CLI accepts although some of its output rows are FAILED: the
/// server's reviewed Get Relationship Associated Data reply for a relationship whose
/// three object list getters the SDK refused (#556). It is accepted only as a whole.
/// The call opted in on that operation, MP code 2 is in its own state, the five rows are the
/// operation's own in order, the type and the individual points are RETRIEVED and
/// present in the result, and the three object lists are FAILED with the server's
/// code for a refused getter and empty in the result. Any other reply with a row that
/// is not RETRIEVED stays conflicting evidence. <see cref="EvidenceConsistency.CheckResult"/>
/// checks the ordinary five-row success separately.
/// </summary>
internal static class ReviewedOutputGetterRefusals
{
    /// <summary>The server's code on each row whose getter the SDK refused.</summary>
    public const string DiagnosticCode = "sdk-output-getter-refused";

    /// <summary>The warning of a result that holds lists the SDK did not deliver.</summary>
    public const string WarningCode = "output-getters-refused";

    public const string WarningMessage =
        "The result holds the relationship type and the individual points. SpatialAnalyzer's SDK refused the " +
        "getters of point_groups, point_clouds, and objects (see execution.mp_execution.output_retrievals), so " +
        "those three lists are empty in the result because they were not delivered. That does not show that the " +
        "relationship has no such entries. The call is complete. Calling it again is a new call and is not known " +
        "to deliver them.";

    private const string OperationId = "relationship_operations.get_relationship_associated_data";
    private const string Method = "/briosa.RelationshipOperations/GetRelationshipAssociatedData";

    // The operation's five outputs in MP order, and whether the reviewed reply reports
    // the getter as refused.
    private static readonly (string FieldName, bool Refused)[] Rows =
    [
        ("relationship_type", false),
        ("individual_points", false),
        ("point_groups", true),
        ("point_clouds", true),
        ("objects", true)
    ];

    // All five outputs belong to one top-level result field. The generic field coverage
    // check alone cannot tell that the three list rows were removed from a partial reply.
    public static bool HasAllRetrievedRows(MpExecutionDetails details) =>
        RowsMatch(details, expectRefusals: false);

    public static bool Accepts(IMessage response, MpExecutionDetails details, MpCallContext call)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(call);
        if (!call.AllowPartialResults ||
            !string.Equals(call.OperationId, OperationId, StringComparison.Ordinal) ||
            !string.Equals(call.FullyQualifiedMethod, Method, StringComparison.Ordinal) ||
            !ReferenceEquals(call.ResultDescriptor, GetRelationshipAssociatedDataResult.Descriptor) ||
            details is not { State: MpExecutionState.Succeeded, HasMpResultCode: true, MpResultCode: 2 } ||
            !RowsMatch(details, expectRefusals: true))
        {
            return false;
        }

        // The rows alone are not enough: the values must be what the rows say.
        return response is GetRelationshipAssociatedDataResult { AssociatedData: { } data } &&
            !string.IsNullOrWhiteSpace(data.RelationshipType) &&
            data.IndividualPoints.Count > 0 &&
            data.IndividualPoints.All(static point => !string.IsNullOrWhiteSpace(point.TargetName)) &&
            data.PointGroups.Count == 0 &&
            data.PointClouds.Count == 0 &&
            data.Objects.Count == 0;
    }

    private static bool RowsMatch(MpExecutionDetails details, bool expectRefusals)
    {
        if (details.OutputRetrievals.Count != Rows.Length)
        {
            return false;
        }

        for (var index = 0; index < Rows.Length; index++)
        {
            var row = details.OutputRetrievals[index];
            var (fieldName, refused) = Rows[index];
            var fits = expectRefusals && refused
                ? row.State == OutputRetrievalState.Failed && row.HasDiagnosticCode &&
                  string.Equals(row.DiagnosticCode, DiagnosticCode, StringComparison.Ordinal)
                : row.State == OutputRetrievalState.Retrieved && !row.HasDiagnosticCode;
            if (!fits || !string.Equals(row.FieldName, fieldName, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}
