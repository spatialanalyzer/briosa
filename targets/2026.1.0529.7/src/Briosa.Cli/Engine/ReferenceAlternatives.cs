using System.Collections;
using Google.Protobuf;
using Google.Protobuf.Reflection;

namespace Briosa.Cli.Engine;

// These are alternative encodings of the same MP input, not a protobuf
// oneof. Both fields must reach the server so it can reject a conflict.
// Only names present together on the request's own descriptor can match.
internal static class ReferenceAlternatives
{
    private static readonly (string Legacy, string Item)[] Names =
    [
        ("requested_tcp_fixture", "requested_tcp_fixture_item"),
        ("tcp_fixture", "tcp_fixture_item"),
        ("dimension_name", "dimension_item"),
        ("event_name", "event_item"),
        ("original_event_name", "original_event_item"),
        ("new_event_name", "new_event_item"),
        ("scale_bar_name", "scale_bar_item"),
        ("calibration_appliance_node", "calibration_appliance_node_item"),
        ("calibration_appliance_node_to_add", "calibration_appliance_node_to_add_item"),
        ("calibration_appliance_node_to_delete", "calibration_appliance_node_to_delete_item"),
        ("geometry_relationships", "geometry_relationship_items"),
        ("report_name", "report_item"),
        ("items_to_report", "report_items"),
        ("item_name", "item"),
        ("output_sa_report_name", "output_sa_report_item"),
        ("chart_name", "chart_item"),
        ("report_template_name", "report_template_item"),
        ("report_template", "report_template_item"),
        ("new_sa_report_name", "new_sa_report_item"),
        ("sa_report_template", "sa_report_template_item"),
        ("relationship_name", "relationship_item"),
        ("relationship_watch_window_properties", "relationship_watch_window_properties_item")
    ];

    public static string? Describe(FieldDescriptor field)
    {
        if (field.FieldType != FieldType.Message ||
            (field.MessageType != CollectionObjectName.Descriptor && field.MessageType != CollectionItemName.Descriptor))
        {
            return null;
        }

        foreach (var (legacy, item) in Pairs(field.ContainingType))
        {
            if (field == legacy || field == item)
            {
                return Rule(legacy, item);
            }
        }

        return null;
    }

    // Do not infer which rule the server checked first or invent a field
    // path. Explain a conflict that is visible in the submitted request.
    public static string? Conflict(IMessage request)
    {
        foreach (var (legacy, item) in Pairs(request.Descriptor))
        {
            if (Supplied(legacy) && Supplied(item))
            {
                return Rule(legacy, item);
            }
        }

        return null;

        bool Supplied(FieldDescriptor field) => field.IsRepeated
            ? ((IList)field.Accessor.GetValue(request)).Count != 0
            : field.Accessor.HasValue(request);
    }

    private static string Rule(FieldDescriptor legacy, FieldDescriptor item)
    {
        if (legacy.IsRepeated)
        {
            return $"Supply entries in exactly one of {legacy.Name} and {item.Name}.";
        }

        return legacy.ContainingType == MakeNewSaReportRequest.Descriptor &&
            legacy.FieldNumber == MakeNewSaReportRequest.SaReportTemplateFieldNumber
            ? $"Supply at most one of {legacy.Name} and {item.Name}. Both may be omitted."
            : $"Supply exactly one of {legacy.Name} and {item.Name}.";
    }

    private static IEnumerable<(FieldDescriptor Legacy, FieldDescriptor Item)> Pairs(MessageDescriptor request)
    {
        foreach (var (oldName, newName) in Names)
        {
            if (request.FindFieldByName(oldName) is { FieldType: FieldType.Message } legacy &&
                legacy.MessageType == CollectionObjectName.Descriptor &&
                request.FindFieldByName(newName) is { FieldType: FieldType.Message } item &&
                item.MessageType == CollectionItemName.Descriptor && legacy.IsRepeated == item.IsRepeated)
            {
                yield return (legacy, item);
            }
        }
    }
}
