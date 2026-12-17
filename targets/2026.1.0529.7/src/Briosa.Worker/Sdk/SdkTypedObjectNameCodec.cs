using Briosa.Worker.Control;
using Reason = Briosa.Worker.Control.WorkerUnavailableOutputReason;

namespace Briosa.Worker.Sdk;

/// <summary>Decodes a single name. Reference lists have a different grammar.</summary>
internal static class SdkTypedObjectNameCodec
{
    public const string Getter = "GetObjectNameArg";

    public static bool Selects(WorkerMpOutputArgument argument) =>
        argument.Kind is WorkerMpValueKind.CollectionObjectName or WorkerMpValueKind.CollectionItemName &&
        argument.ObjectTypeWhenOmitted is null &&
        string.Equals(argument.SdkBinding, Getter, StringComparison.Ordinal);

    // One comma after the type is optional. Extra fields make the name ambiguous.
    // Do not trim, infer a type from the request, or coerce between enum numbers.
    public static WorkerMpOutputValue Decode(WorkerMpOutputArgument argument, string? answer)
    {
        var fields = (answer ?? string.Empty).Split(',');
        if (fields.Length > 4 || fields.Length == 4 && fields[3].Length != 0)
        {
            return new WorkerUnavailableOutput(argument.Name, argument.Kind);
        }

        var item = argument.Kind == WorkerMpValueKind.CollectionItemName;
        if (string.IsNullOrWhiteSpace(fields[0]))
        {
            return Failure(argument, Reason.NameCollectionMissing);
        }

        if (fields.Length < 2 || string.IsNullOrWhiteSpace(fields[1]))
        {
            return Failure(argument, Reason.NameMissing);
        }

        if (fields.Length < 3 || string.IsNullOrWhiteSpace(fields[2]))
        {
            return Failure(argument, Reason.NameTypeOmitted);
        }

        if (item)
        {
            return SdkSpecializedValueCodec.TryParseItemType(fields[2], out var type) &&
                (type != WorkerItemTypeValue.Any || argument.AllowAnyNameType)
                ? new WorkerRetrievedOutput(argument.Name, argument.Kind,
                    new WorkerCollectionItemNameValue(fields[0], fields[1], type))
                : Failure(argument, Reason.NameTypeUnrecognized);
        }

        return ObjectWithType(argument, fields[0], fields[1], fields[2], argument.AllowAnyNameType);
    }

    // The two-string getter can supply just the name. Only the exact output's
    // reviewed default covers that case. A malformed suffix is never an omission.
    public static WorkerMpOutputValue DecodeSplitObject(
        WorkerMpOutputArgument argument, string? collection, string? answer)
    {
        if (string.IsNullOrWhiteSpace(collection))
        {
            return Failure(argument, Reason.NameCollectionMissing);
        }

        var fields = (answer ?? string.Empty).Split(',');
        if (string.IsNullOrWhiteSpace(fields[0]))
        {
            return Failure(argument, Reason.NameMissing);
        }

        if (fields.Length == 1)
        {
            return argument.ObjectTypeWhenOmitted is { } type
                ? new WorkerRetrievedOutput(argument.Name, argument.Kind,
                    new WorkerCollectionObjectNameValue(collection, fields[0], type))
                : Failure(argument, Reason.NameTypeOmitted);
        }

        if (fields.Length > 3 || fields.Length == 3 && fields[2].Length != 0)
        {
            return new WorkerUnavailableOutput(argument.Name, argument.Kind);
        }

        return ObjectWithType(argument, collection, fields[0], fields[1], allowAny: true);
    }

    private static WorkerMpOutputValue ObjectWithType(
        WorkerMpOutputArgument argument, string collection, string name, string literal, bool allowAny) =>
        SdkSpecializedValueCodec.TryParseObjectType(literal, out var type) &&
        (type != WorkerObjectTypeValue.Any || allowAny)
            ? new WorkerRetrievedOutput(argument.Name, argument.Kind,
                new WorkerCollectionObjectNameValue(collection, name, type))
            : Failure(argument, Reason.NameTypeUnrecognized);

    private static WorkerUnavailableOutput Failure(WorkerMpOutputArgument argument, Reason reason) =>
        new(argument.Name, argument.Kind, reason: reason);
}
