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

    public static bool CoversFixture(MpExecutionDetails details, FixtureEncoding encoding) =>
        details.OutputRetrievals is [var row] &&
        (row.State != OutputRetrievalState.Retrieved || !row.HasDiagnosticCode) &&
        encoding switch
        {
            FixtureEncoding.Item => row.FieldName == "resulting_tcp_fixture_item",
            FixtureEncoding.Object => row.FieldName == "resulting_tcp_fixture",
            _ => false
        };

    // Check the value as well as its row. A successful MP step and a
    // Retrieved row cannot supply a missing name or type. List members
    // have their own rules, including deliberate wildcard components.
    public static bool Valid(IMessage response, MpExecutionDetails details, FixtureEncoding encoding)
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
            return details.OutputRetrievals.Count == 3 &&
                HasRow(details, "status.active") && HasRow(details, "status.focused_item") &&
                HasRow(details, "status.instrument") &&
                trapping.Status?.Instrument is { HasCollectionName: true, HasInstrumentId: true } &&
                ValidItem(trapping.Status.FocusedItem);
        }

        var fields = response.Descriptor.Fields.InFieldNumberOrder();
        foreach (var field in fields)
        {
            if (field.IsRepeated || field.FieldType != FieldType.Message)
            {
                continue;
            }

            if (field.MessageType == CollectionItemName.Descriptor)
            {
                if (details.OutputRetrievals.Count != fields.Count - 1 || !HasRow(details, field.Name) ||
                    !ValidItem(field.Accessor.GetValue(response) as CollectionItemName))
                {
                    return false;
                }
            }
            else if (field.MessageType == CollectionObjectName.Descriptor)
            {
                // Split getters preserve an explicit Any. Of the typed object
                // getters only a stored variable can itself contain Any.
                var allowsAny = response is GetCollectionObjectNameVariableResult or GetWorkingFramePropertiesResult
                    or GetGeomRelationshipAutoVectorsResult or GetIthVectorFromVectorNameRefListResult
                    or GetGeomRelationshipProjectionPlaneResult or MakeCollectionObjectNameEnsureUniqueResult;
                if (details.OutputRetrievals.Count != fields.Count - 1 || !HasRow(details, field.Name) ||
                    !ValidObject(field.Accessor.GetValue(response) as CollectionObjectName, allowsAny))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool HasRow(MpExecutionDetails details, string field)
    {
        var found = false;
        foreach (var row in details.OutputRetrievals)
        {
            if (row.FieldName != field)
            {
                continue;
            }

            if (found || row.HasDiagnosticCode)
            {
                return false;
            }

            found = true;
        }

        return found;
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
