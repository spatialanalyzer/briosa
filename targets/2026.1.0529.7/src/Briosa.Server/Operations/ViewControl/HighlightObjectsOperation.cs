using Briosa.Server.Operations.Values;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.ViewControl;

internal static class HighlightObjectsOperation
{
    public static OperationDescriptor Descriptor { get; } = new(
        "view_control.highlight_objects", "Highlight Objects", "briosa.ViewControl",
        "HighlightObjects", "/briosa.ViewControl/HighlightObjects", "state_mutation",
        Api.OperationExecutionScope.GlobalStateMutation, Api.ReplaySafety.Unsafe, []);
    public static IReadOnlyList<OperationOutputContract> OutputContracts { get; } = [];

    public static WorkerMpCommand CreateCommand(Api.HighlightObjectsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var highlight = request.HasHighLightObjects && request.HighLightObjects;
        var inputs = new List<WorkerMpInputArgument>(2);
        // #555 (licensed sessions 5 and 6 on this target): the SDK setter refuses a list with no
        // items before anything executes, and the step with this setter skipped and the flag
        // false cleared the highlights with MP code 2. So the request that clears all highlights,
        // an empty selection with the flag false or omitted, skips the setter. An empty
        // selection with the flag true was not observed and still sends the setter, as before.
        if (request.ObjectNames.Count > 0 || highlight)
        {
            inputs.Add(new("Object Names (Empty to clear all)", WorkerMpValueKind.CollectionObjectNameList,
                CollectionObjectNameMapper.AllowEmptyList(request.ObjectNames, "object_names"), "SetCollectionObjectNameRefListArg"));
        }

        inputs.Add(new("HighLight Objects?", WorkerMpValueKind.Logical, new WorkerBooleanValue(highlight), "SetBoolArg"));
        return new(Descriptor.OperationId, Descriptor.MpStep, inputs, []);
    }

    public static Api.HighlightObjectsResult CreateResult(SuccessfulOperationExecution completed) =>
        new() { Execution = completed.Details };
}
