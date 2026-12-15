using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.Values;

internal static class CollectionMachineIdMapper
{
    // A machine reference needs a collection name that is present and not blank, then a
    // present machine ID. A present ID of 0 is sent as given.
    public static WorkerCollectionMachineIdValue Required(Api.CollectionMachineId? value, string fieldName)
    {
        if (value is null)
            throw RequestFieldViolation.Required(fieldName);

        var collectionName = RequiredValueMapper.NonEmptyText(
            value.HasCollectionName,
            value.CollectionName,
            RequestFieldViolation.Path(fieldName, "collection_name")).Value;
        if (!value.HasMachineId)
            throw RequestFieldViolation.Required(RequestFieldViolation.Path(fieldName, "machine_id"));

        return new(collectionName, value.MachineId);
    }
}
