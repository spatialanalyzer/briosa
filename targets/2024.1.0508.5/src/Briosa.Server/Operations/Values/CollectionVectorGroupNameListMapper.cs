using System.Collections.Immutable;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.Values;

internal static class CollectionVectorGroupNameListMapper
{
    public static WorkerCollectionVectorGroupNameListValue RequiredList(
        IReadOnlyList<Api.CollectionVectorGroupName> values, string fieldName)
    {
        if (values.Count == 0)
            throw RequestFieldViolation.NotEmpty(fieldName);
        return new(values.Select(value => new WorkerCollectionVectorGroupNameValue(
            JoinedReference.Component(value.CollectionName, fieldName, "collection_name"),
            JoinedReference.Component(value.VectorGroupName, fieldName, "vector_group_name"))).ToImmutableArray());
    }
}
