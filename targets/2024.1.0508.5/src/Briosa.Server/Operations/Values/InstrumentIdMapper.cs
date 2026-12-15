using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.Values;

internal static class InstrumentIdMapper
{
    // Request validation of an instrument reference lives in CollectionInstrumentIdMapper,
    // so every operation reports an unset or blank member the same way.
    public static WorkerCollectionInstrumentIdValue Required(Api.CollectionInstrumentId? value, string fieldName) =>
        CollectionInstrumentIdMapper.Required(value, fieldName);

    public static WorkerCollectionInstrumentIdListValue RequiredList(
        IReadOnlyList<Api.CollectionInstrumentId> values,
        string fieldName) =>
        CollectionInstrumentIdMapper.RequiredList(values, fieldName);

    public static Api.CollectionInstrumentId ToProtocol(WorkerCollectionInstrumentIdValue value) => new()
    {
        CollectionName = value.CollectionName,
        InstrumentId = value.InstrumentId
    };

    public static IEnumerable<Api.CollectionInstrumentId> ToProtocolList(WorkerCollectionInstrumentIdListValue value) =>
        value.Values.Select(ToProtocol);
}
