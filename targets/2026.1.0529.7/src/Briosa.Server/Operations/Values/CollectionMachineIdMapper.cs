using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.Values;

internal static class CollectionMachineIdMapper
{
    // A machine reference needs a non-blank collection name and a present machine ID.
    // A present ID of 0 is sent as given.
    public static WorkerCollectionMachineIdValue Required(Api.CollectionMachineId? value, string fieldName)
    {
        if (value is null)
            throw RequestFieldViolation.Required(fieldName);
        if (string.IsNullOrWhiteSpace(value.CollectionName))
            throw RequestFieldViolation.NotBlank(RequestFieldViolation.Path(fieldName, "collection_name"));
        if (!value.HasMachineId)
            throw RequestFieldViolation.Required(RequestFieldViolation.Path(fieldName, "machine_id"));

        return new(value.CollectionName, value.MachineId);
    }
}
