using Briosa.Server.Services;
using Api = global::Briosa;
using ReadData = Briosa.Server.Operations.RelationshipOperations.GetRelationshipAssociatedDataOperation;

namespace Briosa.LicensedProbes;

internal static partial class ProbeCatalog
{
    public const string AssociatedDataPartialReadProbe = "60";

    // One instance each, so that validation can compare a plan's requirements with them.
    private static readonly ProbeRequirement MpSuccess = WithMpSuccess(new("no output rows",
        static (_, outcome) => outcome.Outputs.Count == 0));
    private static readonly ProbeRequirement CountCanRise = WithMpSuccess(new("a retrieved nonnegative collection count that can increase by one",
        static (_, outcome) => AxisEvidence.CanAddCollection(ProbePhase.PublicApi, outcome)));
    private static readonly ProbeRequirement CountRose = WithMpSuccess(new("collection_count increased by exactly one", CollectionCountIncreased));
    private static readonly ProbeRequirement ReviewedPartialReply = new(
        "an opted-in reply with MP code 2, the five outputs in order, a nonblank type, named points and three refused lists without data",
        static (_, outcome) => AssociatedDataReply.IsReviewedPartial(outcome));

    // Probe 60 (#616): the read of probe 56 through the public API. It needs only a new
    // collection, four coplanar corners in one group, one plane fit to that group and one
    // opted-in read.
    internal static IReadOnlyList<ProbeStep> CreateAssociatedDataPartialRead()
    {
        var steps = new StepList(ProbePhase.PublicApi);
        AddCollectionGuard(steps);
        AddPointGroup(steps, FixtureNames.GroupFit, FitPoints);
        var fixture = steps.ToList().Select(static step => step.Id);
        steps.Add(steps.NewControl("p60-plane", AssociatedDataPartialReadProbe, "Fit a new plane relationship to the one harness point group",
            ProbeOperations.MakeGeometryFitOnlyRelationship, new Api.MakeGeometryFitOnlyRelationshipRequest
            {
                RelationshipName = Relationship("R60"),
                PointGroupsToFit = { Object(FixtureNames.GroupFit, Api.ObjectType.PointGroup) },
                GeometryType = Api.GeometryType.Plane
            }) with
        { Prerequisites = [.. fixture] });
        steps.Add(steps.NewControl("p60-read", AssociatedDataPartialReadProbe, "Read that relationship once with allow_partial_results true",
            ProbeOperations.AssociatedDataPartialRead, new Api.GetRelationshipAssociatedDataRequest
            {
                RelationshipName = Relationship("R60"),
                AllowPartialResults = true
            }) with
        { Prerequisites = ["p60-plane"] });
        return [.. steps.ToList().Select(static step => step with
        {
            ChecksScratchJob = true,
            Checkpoints = OperatorCheckpoint.Before | OperatorCheckpoint.After,
            Operation = step.Request is Api.GetNumberOfCollectionsRequest ? ProbeOperations.AxisCollectionCount : step.Operation,
            Requirement = step.Id switch
            {
                "g-collections-before" => CountCanRise,
                "g-collections-after" => CountRose,
                "p60-read" => ReviewedPartialReply,
                _ => MpSuccess
            }
        })];
    }

    // Every field of every step, including the request values, must be the prepared plan's.
    internal static void ValidateAssociatedDataPartialRead(ProbePhase phase, IReadOnlyList<ProbeStep> steps)
    {
        var expected = CreateAssociatedDataPartialRead();
        if (phase != ProbePhase.PublicApi || steps.Count != expected.Count || steps.Zip(expected).Any(static pair =>
            !pair.First.Prerequisites.SequenceEqual(pair.Second.Prerequisites, StringComparer.Ordinal) ||
            pair.First with { Prerequisites = pair.Second.Prerequisites } != pair.Second))
        {
            throw new InvalidOperationException("The public associated data read requires its own complete plan.");
        }
    }
}

internal static partial class ProbeOperations
{
    public static ProbeOperation AssociatedDataPartialRead { get; } =
        Op<Api.GetRelationshipAssociatedDataRequest, Api.GetRelationshipAssociatedDataResult>(
            ReadData.Descriptor, ReadData.CreateCommand,
            static (invoker, request, options) => Relationship(invoker).GetRelationshipAssociatedDataAsync(request, options),
            static result => result.Execution,
            AssociatedDataReply.Observe,
            outputNames: AssociatedDataReply.OutputNames);
}

/// <summary>
/// Probe 60: what one public associated data reply states about each output, as words from a
/// closed list. No type text, name or count leaves the reply.
/// </summary>
internal static class AssociatedDataReply
{
    public static IReadOnlyList<string> OutputNames { get; } = [.. ReadData.OutputContracts.Select(static output => output.FieldName)];

    private static readonly IReadOnlyDictionary<string, string> ReviewedPartial = Observations.Of(
        ("partial_requested", "true"),
        ("relationship_type", "retrieved-nonblank"),
        ("individual_points", "retrieved-named"),
        ("point_groups", "getter-refused-no-data"),
        ("point_clouds", "getter-refused-no-data"),
        ("objects", "getter-refused-no-data"));

    /// <summary>The server's one reviewed partial reply. An ordinary complete reply is not one.</summary>
    public static bool IsReviewedPartial(ProbeOutcome outcome) =>
        outcome is
        {
            Kind: ProbeOutcomeKind.Succeeded, Transport: "grpc:OK", ExecuteStepReturned: true, MpResultRetrieved: true,
            MpResultCode: 2, ExecutionState: nameof(Api.MpExecutionState.Succeeded), CompletionUnknown: false
        } &&
        outcome.Observations.SequenceEqual(ReviewedPartial);

    public static IReadOnlyDictionary<string, string> Observe(
        Api.GetRelationshipAssociatedDataRequest request, Api.GetRelationshipAssociatedDataResult result)
    {
        // The outcome keeps the rows as the reply ordered them, whatever this comparison says.
        if (result is not { AssociatedData: { } data, Execution.OutputRetrievals: { } rows } ||
            !rows.Select(static row => row.FieldName).SequenceEqual(OutputNames, StringComparer.Ordinal))
        {
            return Observations.Of(("observation", "unreadable-output-shape"));
        }

        static string List(int count) => count == 0 ? "no-data" : "with-data";
        string[] contents =
        [
            string.IsNullOrWhiteSpace(data.RelationshipType) ? "blank" : "nonblank",
            data.IndividualPoints.Count == 0 ? "no-data"
                : data.IndividualPoints.All(static point => point.HasCollectionName && point.HasGroupName &&
                    !string.IsNullOrWhiteSpace(point.TargetName)) ? "named" : "unnamed",
            List(data.PointGroups.Count), List(data.PointClouds.Count), List(data.Objects.Count)
        ];
        return Observations.Of([
            ("partial_requested", Observations.Flag(request is { HasAllowPartialResults: true, AllowPartialResults: true })),
            .. rows.Zip(contents, static (row, content) => (row.FieldName, $"{Retrieval(row)}-{content}"))]);
    }

    private static string Retrieval(Api.OutputRetrievalDetails row) => row switch
    {
        { State: Api.OutputRetrievalState.Retrieved, HasDiagnosticCode: false } => "retrieved",
        { State: Api.OutputRetrievalState.Failed, DiagnosticCode: ReviewedOutputGetterRefusals.DiagnosticCode } => "getter-refused",
        { State: Api.OutputRetrievalState.Failed, DiagnosticCode: ReviewedOutputGetterRefusals.RetrievalFailure } => "retrieval-failed",
        _ => "inconsistent"
    };
}
