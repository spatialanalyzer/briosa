using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.Values;

internal static class InstrumentIdMapper
{
    public static WorkerCollectionInstrumentIdValue Required(Api.CollectionInstrumentId? value, string fieldName)
    {
        if (value is null)
            throw RequestFieldViolation.Required(fieldName);

        return ToWorker(value, fieldName);
    }

    public static WorkerCollectionInstrumentIdListValue RequiredList(
        IReadOnlyList<Api.CollectionInstrumentId> values,
        string fieldName)
    {
        if (values.Count == 0)
            throw RequestFieldViolation.NotEmpty(fieldName);

        return new(values.Select(value =>
        {
            var instrument = ToWorker(value, fieldName);
            JoinedReference.Component(instrument.CollectionName, fieldName, "collection_name");
            return instrument;
        }).ToArray());
    }

    // An instrument reference needs a non-blank collection name and a present instrument
    // ID. A present ID of 0 is sent as given. An element of a list reports the list's path.
    private static WorkerCollectionInstrumentIdValue ToWorker(Api.CollectionInstrumentId value, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value.CollectionName))
            throw RequestFieldViolation.NotBlank(RequestFieldViolation.Path(fieldName, "collection_name"));
        if (!value.HasInstrumentId)
            throw RequestFieldViolation.Required(RequestFieldViolation.Path(fieldName, "instrument_id"));

        return new(value.CollectionName, value.InstrumentId);
    }

    public static Api.CollectionInstrumentId ToProtocol(WorkerCollectionInstrumentIdValue value) => new()
    {
        CollectionName = value.CollectionName,
        InstrumentId = value.InstrumentId
    };

    public static IEnumerable<Api.CollectionInstrumentId> ToProtocolList(WorkerCollectionInstrumentIdListValue value) =>
        value.Values.Select(ToProtocol);
}
