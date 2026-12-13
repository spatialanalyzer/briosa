using System.Collections.Immutable;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.Values;

internal static class VectorNameMapper
{
    public static WorkerVectorNameListValue RequiredList(IReadOnlyList<Api.VectorName> values, string fieldName)
    {
        if (values.Count == 0)
        {
            throw RequestFieldViolation.NotEmpty(fieldName);
        }

        return new(values.Select(value => new WorkerVectorNameValue(
            JoinedReference.Component(value.CollectionName, fieldName, "collection_name"),
            JoinedReference.Component(value.GroupName, fieldName, "group_name"),
            JoinedReference.Component(value.Name, fieldName, "name"))).ToImmutableArray());
    }

    public static Api.VectorName ToProtocol(WorkerVectorNameValue value) => new()
    {
        CollectionName = value.CollectionName,
        GroupName = value.GroupName,
        Name = value.VectorName
    };
}
