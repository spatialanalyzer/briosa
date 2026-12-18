using Google.Protobuf;
using Google.Protobuf.Reflection;

namespace Briosa.Cli.Engine;

// The two wire encodings name one input and select one output contract.
internal enum FixtureEncoding
{
    None,
    Object,
    Item
}

internal static class SingleNameEvidence
{
    public static FixtureEncoding EncodingFor(IMessage? request) => request switch
    {
        ConstructTcpFixtureRequest { RequestedTcpFixtureItem: not null, RequestedTcpFixture: null } => FixtureEncoding.Item,
        ConstructTcpFixtureRequest { RequestedTcpFixtureItem: null, RequestedTcpFixture: not null } => FixtureEncoding.Object,
        _ => FixtureEncoding.None
    };

    public static bool IsSingleName(FieldDescriptor field) =>
        !field.IsRepeated && field.FieldType == FieldType.Message &&
        (field.MessageType == CollectionItemName.Descriptor || field.MessageType == CollectionObjectName.Descriptor);

    // A successful reply and a failure trailer must identify the same getters.
    // In particular, a component of a reference cannot stand in for the whole getter.
    // The server writes a diagnostic code only on a FAILED row.
    public static bool CoversExactly(MpExecutionDetails details, IEnumerable<string> expected)
    {
        var missing = new HashSet<string>(expected, StringComparer.Ordinal);
        foreach (var row in details.OutputRetrievals)
        {
            if (!missing.Remove(row.FieldName) ||
                (row.State != OutputRetrievalState.Failed && row.HasDiagnosticCode))
            {
                return false;
            }
        }

        return missing.Count == 0;
    }

    // Check the value as well as its row. A successful MP step and a
    // Retrieved row cannot supply a missing name or type. List members
    // have their own rules, including deliberate wildcard components.
    public static bool Valid(IMessage response, FixtureEncoding encoding)
    {
        if (response is ConstructTcpFixtureResult fixture)
        {
            return encoding switch
            {
                FixtureEncoding.Item => fixture.ResultingTcpFixture is null && ValidItem(fixture.ResultingTcpFixtureItem),
                FixtureEncoding.Object => fixture.ResultingTcpFixtureItem is null && ValidObject(fixture.ResultingTcpFixture, true),
                _ => false
            };
        }

        if (response is GetCurrentTrappingStatusResult trapping)
        {
            return trapping.Status?.Instrument is { HasCollectionName: true, HasInstrumentId: true } &&
                ValidItem(trapping.Status.FocusedItem);
        }

        var fields = response.Descriptor.Fields.InFieldNumberOrder()
            .Where(static field => field.FieldNumber != ProtocolCatalog.ExecutionFieldNumber).ToArray();
        if (!fields.Any(IsSingleName))
        {
            return true;
        }

        foreach (var field in fields)
        {
            if (!IsSingleName(field))
            {
                // The server assigns every other output of these results from its
                // retrieved value, so zero, false and "" are present and absence is not.
                if (field.HasPresence && !field.Accessor.HasValue(response))
                {
                    return false;
                }
            }
            else if (field.MessageType == CollectionItemName.Descriptor)
            {
                if (!ValidItem(field.Accessor.GetValue(response) as CollectionItemName))
                {
                    return false;
                }
            }
            else
            {
                // Split getters preserve an explicit Any. Of the typed object
                // getters only a stored variable can itself contain Any.
                var allowsAny = response is GetCollectionObjectNameVariableResult or GetWorkingFramePropertiesResult
                    or GetGeomRelationshipAutoVectorsResult or GetIthVectorFromVectorNameRefListResult
                    or GetGeomRelationshipProjectionPlaneResult or MakeCollectionObjectNameEnsureUniqueResult;
                if (!ValidObject(field.Accessor.GetValue(response) as CollectionObjectName, allowsAny))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool ValidItem(CollectionItemName? value) =>
        value is not null && !string.IsNullOrWhiteSpace(value.CollectionName) &&
        !string.IsNullOrWhiteSpace(value.ItemName) &&
        value.ItemType != ItemType.Unspecified && Enum.IsDefined(value.ItemType);

    private static bool ValidObject(CollectionObjectName? value, bool allowsAny) =>
        value is not null && !string.IsNullOrWhiteSpace(value.CollectionName) &&
        !string.IsNullOrWhiteSpace(value.ObjectName) &&
        value.ObjectType != ObjectType.Unspecified && Enum.IsDefined(value.ObjectType) &&
        (allowsAny || value.ObjectType != ObjectType.Any);
}
