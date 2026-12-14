using Briosa.Server.Operations.Values;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.ViewControl;

internal static class HighlightRelationshipsOperation
{
    public static OperationDescriptor Descriptor { get; } = new(
        "view_control.highlight_relationships", "Highlight Relationships", "briosa.ViewControl",
        "HighlightRelationships", "/briosa.ViewControl/HighlightRelationships", "state_mutation",
        Api.OperationExecutionScope.GlobalStateMutation, Api.ReplaySafety.Unsafe, []);
    public static IReadOnlyList<OperationOutputContract> OutputContracts { get; } = [];

    public static WorkerMpCommand CreateCommand(Api.HighlightRelationshipsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var highlight = request.HasHighLightRelationships && request.HighLightRelationships;
        var inputs = new List<WorkerMpInputArgument>(2);
        // #555 (licensed sessions 5 and 6 on this target): the SDK setter refuses a list with no
        // items before anything executes, and the step with this setter skipped and the flag
        // false cleared the highlights with MP code 2. So the request that clears all highlights,
        // an empty selection with the flag false or omitted, skips the setter. An empty
        // selection with the flag true was not observed and still sends the setter, as before.
        if (request.Relationships.Count > 0 || highlight)
        {
            inputs.Add(new("Relationships (Empty to clear all)", WorkerMpValueKind.CollectionItemNameList,
                CollectionItemNameMapper.AllowEmptyList(request.Relationships, "relationships"), "SetCollectionObjectNameRefListArg"));
        }

        inputs.Add(new("HighLight Relationships?", WorkerMpValueKind.Logical, new WorkerBooleanValue(highlight), "SetBoolArg"));
        return new(Descriptor.OperationId, Descriptor.MpStep, inputs, []);
    }

    public static Api.HighlightRelationshipsResult CreateResult(SuccessfulOperationExecution completed) =>
        new() { Execution = completed.Details };
}
