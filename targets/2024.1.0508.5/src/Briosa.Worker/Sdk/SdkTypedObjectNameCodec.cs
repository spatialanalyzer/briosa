using Briosa.Worker.Control;

namespace Briosa.Worker.Sdk;

/// <summary>
/// The answer of <c>GetObjectNameArg</c> for one object: its collection, its name and its own
/// object type in one string, separated by commas, with or without one comma after the type.
/// </summary>
internal static class SdkTypedObjectNameCodec
{
    public const string Getter = "GetObjectNameArg";

    /// <summary>
    /// True only for a collection object name that names this getter and carries no type to
    /// assume. The getter answers with the type, so an assumed type would contradict it. That
    /// combination, and this getter named for any other kind of value, is left to the ordinary
    /// binding check, which refuses it without an SDK call.
    /// </summary>
    public static bool Selects(WorkerMpOutputArgument argument) =>
        argument.Kind == WorkerMpValueKind.CollectionObjectName &&
        argument.ObjectTypeWhenOmitted is null &&
        string.Equals(argument.SdkBinding, Getter, StringComparison.Ordinal);

    /// <summary>
    /// Decodes exactly one collection, one object name and one object type. Nothing is trimmed,
    /// and the type is an exact literal of the object domain: <c>Any</c> is a filter and the
    /// item-only types name no object, so neither is accepted. An answer with more fields than
    /// one object has, such as one whose name holds a comma, has no single reading and is
    /// refused with no narrower diagnostic.
    /// </summary>
    public static bool TryParse(
        string? answer,
        out WorkerCollectionObjectNameValue? result,
        out string? diagnosticCode)
    {
        result = null;
        var fields = (answer ?? string.Empty).Split(',', StringSplitOptions.None);
        var count = fields.Length > 1 && fields[^1].Length == 0
            ? fields.Length - 1
            : fields.Length;
        if (count > 3)
        {
            diagnosticCode = null;
            return false;
        }

        if (string.IsNullOrWhiteSpace(fields[0]))
        {
            diagnosticCode = "sdk-output-collection-object-collection-missing";
            return false;
        }

        if (count < 2 || string.IsNullOrWhiteSpace(fields[1]))
        {
            diagnosticCode = "sdk-output-collection-object-name-missing";
            return false;
        }

        if (count < 3 || string.IsNullOrWhiteSpace(fields[2]))
        {
            diagnosticCode = "sdk-output-collection-object-type-omitted";
            return false;
        }

        if (!SdkSpecializedValueCodec.TryParseObjectType(fields[2], out var objectType) ||
            objectType is WorkerObjectTypeValue.Any or WorkerObjectTypeValue.Unspecified)
        {
            diagnosticCode = "sdk-output-collection-object-type-unrecognized";
            return false;
        }

        result = new WorkerCollectionObjectNameValue(fields[0], fields[1], objectType);
        diagnosticCode = null;
        return true;
    }
}
