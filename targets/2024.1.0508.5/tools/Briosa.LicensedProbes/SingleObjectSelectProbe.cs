using Api = global::Briosa;
using SingleSelect = Briosa.Server.Operations.ConstructionOperations.MakeCollectionObjectNameRuntimeSelectOperation;

namespace Briosa.LicensedProbes;

internal static partial class ProbeCatalog
{
    public const string SingleObjectSelectProbe = "57";

    public const string SingleObjectSelectConcreteStep = "p57-select-concrete";
    public const string SingleObjectSelectAnyStep = "p57-select-any";

    // The type the harness gave the plane when the shared setup made it. The check compares the
    // returned type with this constant and never with a request's filter.
    public const Api.ObjectType SingleObjectSelectType = Api.ObjectType.Plane;

    // Probe 57 (#543, #573): the single-object runtime select, sent twice in a run of its own.
    // The operator selects the same harness plane each time, first with the plane's own type as
    // the filter and then with the any-type filter. Each step has a checkpoint before and after
    // it and keeps its own record, so one filter's result never stands in for the other's.
    private static void AddSingleObjectSelectProbe(StepList steps)
    {
        void Select(string id, string purpose, string filter, Api.ObjectType objectType) =>
            steps.Add(steps.NewProbe(id, SingleObjectSelectProbe, purpose, ProbeOperations.SingleObjectRuntimeSelect,
                new Api.MakeCollectionObjectNameRuntimeSelectRequest
                {
                    UserPrompt = SingleObjectSelectPrompt(filter),
                    ObjectType = objectType
                }) with
            {
                RequiresOperator = true,
                Checkpoints = OperatorCheckpoint.Before | OperatorCheckpoint.After,
                Hypotheses =
                [
                    new ProbeHypothesis("MP code 2", ProbeOutcome.FactPrefix + "mp_result_code", "2"),
                    new ProbeHypothesis("the result names the harness plane in the harness collection",
                        ProbeOperations.SelectedIdentityKey, Observations.Flag(true)),
                    new ProbeHypothesis("the result itself states the plane's concrete type",
                        ProbeOperations.ReturnedTypeKey, Observations.Flag(true))
                ]
            });

        Select(SingleObjectSelectConcreteStep,
            "Single object runtime select with the plane type as the filter; the operator selects the harness plane",
            "first of two, plane filter", SingleObjectSelectType);
        Select(SingleObjectSelectAnyStep,
            "Single object runtime select with the any-type filter; the operator selects the same harness plane",
            "second of two, any-type filter", Api.ObjectType.Any);
    }

    // The prompt SA shows during a probe 57 step. It names the harness plane, never a manifest
    // value, and reaches no record.
    public static string SingleObjectSelectPrompt(string filter) =>
        $"Briosa probe 57 ({filter}): select only plane {FixtureNames.Collection}::{FixtureNames.PlaneA}. " +
        "If it is not offered, select nothing and create the operator stop file.";
}

internal static partial class ProbeOperations
{
    public const string SelectedIdentityKey = "selected_identity_matches";
    public const string ReturnedTypeKey = "returned_type_matches";

    public static ProbeOperation SingleObjectRuntimeSelect { get; } =
        Op<Api.MakeCollectionObjectNameRuntimeSelectRequest, Api.MakeCollectionObjectNameRuntimeSelectResult>(
            SingleSelect.Descriptor, SingleSelect.CreateCommand,
            static (invoker, request, options) => Construction(invoker).MakeCollectionObjectNameRuntimeSelectAsync(request, options),
            static result => result.Execution,
            static (_, result) => SingleObjectMatch(result.ResultantCollectionObjectName));

    // Two flags from the result alone. The identity is the harness collection and plane, both
    // present and exact. The type is the one the result states: an absent or unspecified type
    // and the any-type value are not the plane's type, whatever filter the request sent.
    internal static IReadOnlyDictionary<string, string> SingleObjectMatch(Api.CollectionObjectName? returned) =>
        Observations.Of(
            (SelectedIdentityKey, Observations.Flag(returned is { HasCollectionName: true, HasObjectName: true } &&
                string.Equals(returned.CollectionName, FixtureNames.Collection, StringComparison.Ordinal) &&
                string.Equals(returned.ObjectName, FixtureNames.PlaneA, StringComparison.Ordinal))),
            (ReturnedTypeKey, Observations.Flag(returned is { ObjectType: ProbeCatalog.SingleObjectSelectType })));
}
