using System.Collections.Immutable;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.Values;

internal static class CollectionItemNameMapper
{
    private static WorkerCollectionItemNameValue ToWorker(
        Api.CollectionItemName value,
        string fieldName,
        WorkerItemTypeValue itemTypeWhenOmitted = WorkerItemTypeValue.Any)
    {
        // A reviewed operation-specific fallback may be supplied; other omissions use Any.
        // Explicit Unspecified is never a supported choice.
        var type = value.HasItemType ? (WorkerItemTypeValue)value.ItemType : itemTypeWhenOmitted;
        if (type == WorkerItemTypeValue.Unspecified || !Enum.IsDefined(type))
        {
            throw RequestFieldViolation.SupportedChoice(RequestFieldViolation.Path(fieldName, "item_type"));
        }

        return new(value.CollectionName, value.ItemName, type);
    }

    public static WorkerCollectionItemNameValue Required(
        Api.CollectionItemName? value,
        string fieldName,
        WorkerItemTypeValue itemTypeWhenOmitted = WorkerItemTypeValue.Any)
    {
        if (value is null)
            throw RequestFieldViolation.Required(fieldName);
        if (string.IsNullOrWhiteSpace(value.ItemName))
            throw RequestFieldViolation.NotBlank(RequestFieldViolation.Path(fieldName, "item_name"));

        return ToWorker(value, fieldName, itemTypeWhenOmitted);
    }

    // A 4.0 object field and its 4.1 item alternative name one MP input.
    // Convert a known legacy choice by name. Plane is object 17 but item 26.
    public static WorkerCollectionItemNameValue RequiredItemOrLegacyObject(
        Api.CollectionItemName? item, string itemField,
        Api.CollectionObjectName? legacy, string legacyField)
    {
        if (item is not null)
        {
            if (legacy is not null)
            {
                throw new ArgumentException("Supply only one encoding of the reference.", nameof(item));
            }

            return Required(item, itemField);
        }

        return FromLegacy(CollectionObjectNameMapper.Required(legacy, legacyField));
    }

    // Repeated fields have no presence. Exactly one list must contain entries.
    // Validate the components before converting, including the "::" delimiter.
    public static WorkerCollectionItemNameListValue RequiredItemsOrLegacyObjects(
        IReadOnlyList<Api.CollectionItemName> items, string itemField,
        IReadOnlyList<Api.CollectionObjectName> legacy, string legacyField)
    {
        if (items.Count != 0)
        {
            if (legacy.Count != 0)
            {
                throw new ArgumentException("Supply only one encoding of the list.", nameof(items));
            }

            return RequiredList(items, itemField);
        }

        var list = CollectionObjectNameMapper.RequiredList(legacy, legacyField);
        return new(list.Values.Select(FromLegacy).ToImmutableArray());
    }

    private static WorkerCollectionItemNameValue FromLegacy(WorkerCollectionObjectNameValue reference)
    {
        var type = Enum.Parse<WorkerItemTypeValue>(reference.ObjectType.ToString());
        return new(reference.CollectionName, reference.ObjectName, type);
    }

    public static WorkerCollectionItemNameValue RequiredDatum(Api.CollectionItemName? value, string fieldName)
    {
        var datum = Required(value, fieldName);
        // The datum setter uses the item representation with the narrower
        // object choices. Shared names have different numbers in the two enums.
        if (!Enum.IsDefined(typeof(WorkerObjectTypeValue), datum.ItemType.ToString()))
            throw RequestFieldViolation.SupportedChoice(RequestFieldViolation.Path(fieldName, "item_type"));

        return datum;
    }

    public static WorkerCollectionItemNameListValue RequiredList(
        IReadOnlyList<Api.CollectionItemName> values, string fieldName,
        WorkerItemTypeValue itemTypeWhenOmitted = WorkerItemTypeValue.Any, bool itemNameRequired = false)
    {
        if (values.Count == 0)
        {
            throw RequestFieldViolation.NotEmpty(fieldName);
        }

        return new(values.Select(value =>
            ListEntry(value, fieldName, itemTypeWhenOmitted, itemNameRequired)).ToImmutableArray());
    }

    // For item lists that once sent every entry as Any whatever its item_type. Each entry keeps
    // its type now, and a number the target does not define fails. An omitted type and an
    // explicit UNSPECIFIED both stay Any, because those lists accepted UNSPECIFIED.
    public static WorkerCollectionItemNameListValue RequiredListWithUnspecifiedAsAny(
        IReadOnlyList<Api.CollectionItemName> values, string fieldName, bool itemNameRequired)
    {
        if (values.Count == 0)
        {
            throw RequestFieldViolation.NotEmpty(fieldName);
        }

        return new(values.Select(value => ListEntry(value, fieldName, WorkerItemTypeValue.Any,
            itemNameRequired, unspecifiedAsAny: true)).ToImmutableArray());
    }

    public static WorkerCollectionItemNameListValue AllowEmptyList(
        IReadOnlyList<Api.CollectionItemName> values, string fieldName) =>
        new(values.Select(value => ListEntry(value, fieldName, WorkerItemTypeValue.Any, itemNameRequired: false)).ToImmutableArray());

    private static WorkerCollectionItemNameValue ListEntry(
        Api.CollectionItemName value, string fieldName, WorkerItemTypeValue itemTypeWhenOmitted,
        bool itemNameRequired, bool unspecifiedAsAny = false)
    {
        if (itemNameRequired && string.IsNullOrWhiteSpace(value.ItemName))
            throw RequestFieldViolation.NotBlank(RequestFieldViolation.Path(fieldName, "item_name"));

        JoinedReference.Component(value.CollectionName, fieldName, "collection_name");
        JoinedReference.Component(value.ItemName, fieldName, "item_name");
        return unspecifiedAsAny && value.HasItemType && value.ItemType == Api.ItemType.Unspecified
            ? new WorkerCollectionItemNameValue(value.CollectionName, value.ItemName, WorkerItemTypeValue.Any)
            : ToWorker(value, fieldName, itemTypeWhenOmitted);
    }

    public static Api.CollectionItemName ToProtocol(WorkerCollectionItemNameValue value) => new()
    {
        CollectionName = value.CollectionName,
        ItemName = value.ItemName,
        ItemType = (Api.ItemType)value.ItemType
    };
}
