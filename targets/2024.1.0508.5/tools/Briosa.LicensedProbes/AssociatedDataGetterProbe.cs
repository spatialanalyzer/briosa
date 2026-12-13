using Briosa.Worker.Control;
using Api = global::Briosa;
using ReadData = Briosa.Server.Operations.RelationshipOperations.GetRelationshipAssociatedDataOperation;

namespace Briosa.LicensedProbes;

internal static partial class ProbeCatalog
{
    public const string AssociatedDataReadProbe = "56";

    // Reproduce only the initial read from probe 47. None of the setter cases belongs
    // to this run. The plane must come from this run's own successful fit.
    private static void AddAssociatedDataReadProbe(StepList steps)
    {
        var fit = new Api.MakeGeometryFitOnlyRelationshipRequest
        {
            RelationshipName = Relationship("R56"),
            GeometryType = Api.GeometryType.Plane
        };
        fit.PointGroupsToFit.Add(Object(FixtureNames.GroupOne, Api.ObjectType.PointGroup));
        steps.Add(RequiresMpCodeTwo(steps.NewProbe("p56-plane", AssociatedDataReadProbe,
            "Fit a new plane to the harness point group", ProbeOperations.MakeGeometryFitOnlyRelationship, fit)));
        steps.Add(steps.NewProbe("p56-read", AssociatedDataReadProbe,
            "Classify the five getters before any change to the associations", ProbeOperations.AssociatedDataGetters,
            new Api.GetRelationshipAssociatedDataRequest { RelationshipName = fit.RelationshipName.Clone() }) with
        {
            Prerequisites = ["p56-plane"],
            Acceptable = ProbeOutcomes.Succeeded | ProbeOutcomes.OutputRetrievalFailed,
            Requirement = new ProbeRequirement("MP code 2, relationship type and five getter categories",
                static (_, result) => result is { ExecuteStepReturned: true, MpResultRetrieved: true, MpResultCode: 2 } &&
                    result.Observations.Count == 5 && result.Fact("relationship_type") == "retrieved")
        });
    }
}

internal static partial class ProbeOperations
{
    public static ProbeOperation AssociatedDataGetters { get; } =
        Op<Api.GetRelationshipAssociatedDataRequest, Api.GetRelationshipAssociatedDataResult>(
            ReadData.Descriptor, ReadData.CreateCommand,
            static (invoker, request, options) => Relationship(invoker).GetRelationshipAssociatedDataAsync(request, options),
            static result => result.Execution,
            observeWorker: static (_, outputs) => GetterCategories(outputs),
            observeUnretrievedWorker: static (_, outputs) => GetterCategories(outputs));

    // A refusal and a decoding failure are different observations. Neither alone
    // proves which data the application associated with this fixture.
    private static IReadOnlyDictionary<string, string> GetterCategories(IReadOnlyList<WorkerMpOutputValue> outputs)
    {
        var expected = ReadData.OutputContracts;
        if (outputs.Count != expected.Count)
            return Observations.Of(("observation", "unreadable-output-shape"));

        var categories = new SortedDictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < outputs.Count; i++)
        {
            var output = outputs[i];
            if (output.Name != expected[i].ArgumentName || output.Kind != expected[i].Kind)
                return Observations.Of(("observation", "unreadable-output-shape"));

            categories.Add(expected[i].FieldName, output switch
            {
                WorkerUnavailableOutput => AssociatedDataComparison.UnavailableReason(output),
                WorkerRetrievedOutput { Value: WorkerPointNameListValue { Values.Count: 0 } or
                    WorkerCollectionObjectNameListValue { Values.Count: 0 } } => "retrieved-empty",
                WorkerRetrievedOutput { Value: WorkerTextValue } => "retrieved",
                _ => "retrieved-nonempty"
            });
        }

        return categories;
    }
}
