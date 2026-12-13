using Briosa.Worker.Control;

namespace Briosa.LicensedProbes;

internal enum VariantKind
{
    // The exact sequence the shipped server sends for the request.
    Shipped,

    // The named setter is not called at all. Probe 47 alone may skip further named setters in
    // the same step (see CommandVariant.OmitAll); the plan accepts that only for the four
    // list setters of Set Relationship Associated Data.
    OmitArgument,

    // The named setter is called with a blank value of the same SDK binding.
    BlankArgument,

    // The named setter is called with a label that differs only by letter case.
    RecaseArgumentLabel,

    // SetStep receives different step text; every argument is unchanged.
    ReplaceStepText,

    // The named list setter is called with a list of no items and the same SDK binding. A
    // collection object name list may be emptied (probes 33 and 47); a point name list only
    // where the plan accepts it, Set Relationship Associated Data's Individual Points (probe 47).
    EmptyListArgument,

    // One entry of the named list keeps its collection and name and is sent with one named
    // item type; every other entry keeps its type. The list goes in the item-type domain with
    // the same SDK binding (probe 49). Only a shipped object name list whose entries are all
    // Any can be retyped, so this never combines with another variation.
    ReplaceListEntryItemType
}

/// <summary>
/// One explicit, reviewable difference from a shipped command. A variant never
/// changes more than one setter or the step text, and never changes a binding.
/// A retyped list entry changes one entry of one setter, and nothing else. The one
/// exception is <see cref="OmitAll"/>: it skips several named setters in one step, and
/// the plan accepts it only for probe 47's list setters.
/// </summary>
internal sealed record CommandVariant
{
    private CommandVariant(VariantKind kind, string? argumentLabel, string? replacement)
    {
        Kind = kind;
        ArgumentLabel = argumentLabel;
        Replacement = replacement;
    }

    public VariantKind Kind { get; }

    public string? ArgumentLabel { get; }

    public string? Replacement { get; }

    // The retyped entry's zero-based position and its item type (probe 49); null for other kinds.
    public int? EntryIndex { get; private init; }

    public WorkerItemTypeValue? ItemType { get; private init; }

    public static CommandVariant Shipped { get; } = new(VariantKind.Shipped, null, null);

    public static CommandVariant Omit(string label) => new(VariantKind.OmitArgument, Require(label), null);

    // The further shipped labels an OmitAll variant skips, after ArgumentLabel; empty for every
    // other variant.
    public IReadOnlyList<string> AlsoOmitted { get; private init; } = [];

    /// <summary>Every label whose setter this variant skips, in the order given.</summary>
    public IReadOnlyList<string> OmittedLabels => Kind == VariantKind.OmitArgument ? [ArgumentLabel!, .. AlsoOmitted] : [];

    /// <summary>
    /// Skips the setters of <paramref name="label"/> and of each of <paramref name="others"/> in
    /// one step (probe 47: a geometry relationship's associations with only some lists sent).
    /// Every label must name a distinct shipped input argument, as <see cref="Omit"/> requires
    /// of its one label; the plan accepts this variant only for Set Relationship Associated Data.
    /// </summary>
    public static CommandVariant OmitAll(string label, params string[] others)
    {
        Require(label);
        ArgumentNullException.ThrowIfNull(others);
        if (others.Length == 0)
        {
            throw new ArgumentException("Skipping one setter is CommandVariant.Omit; OmitAll names at least two labels.", nameof(others));
        }

        foreach (var other in others)
        {
            Require(other);
        }

        if (others.Prepend(label).Distinct(StringComparer.Ordinal).Count() != others.Length + 1)
        {
            throw new ArgumentException("Each skipped label must be named once.", nameof(others));
        }

        return new(VariantKind.OmitArgument, label, null) { AlsoOmitted = [.. others] };
    }

    public static CommandVariant Blank(string label) => new(VariantKind.BlankArgument, Require(label), null);

    public static CommandVariant EmptyList(string label) => new(VariantKind.EmptyListArgument, Require(label), null);

    public static CommandVariant Recase(string label, string recased)
    {
        Require(label);
        Require(recased);
        if (string.Equals(label, recased, StringComparison.Ordinal) ||
            !string.Equals(label, recased, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("A recased label must differ from the shipped label only by letter case.", nameof(recased));
        }

        return new(VariantKind.RecaseArgumentLabel, label, recased);
    }

    public static CommandVariant StepText(string stepText) => new(VariantKind.ReplaceStepText, null, Require(stepText));

    /// <summary>
    /// Sends entry <paramref name="entryIndex"/> of the named list with <paramref name="itemType"/>
    /// in place of the shipped Any (probe 49). One entry, one specific type.
    /// </summary>
    public static CommandVariant RetypeListEntry(string label, int entryIndex, WorkerItemTypeValue itemType)
    {
        Require(label);
        ArgumentOutOfRangeException.ThrowIfNegative(entryIndex);
        if (!Enum.IsDefined(itemType) || itemType is WorkerItemTypeValue.Unspecified or WorkerItemTypeValue.Any)
        {
            throw new ArgumentException("A retyped list entry needs one specific item type.", nameof(itemType));
        }

        return new(VariantKind.ReplaceListEntryItemType, label, itemType.ToString()) { EntryIndex = entryIndex, ItemType = itemType };
    }

    public WorkerMpCommand Apply(WorkerMpCommand shipped)
    {
        ArgumentNullException.ThrowIfNull(shipped);
        return Kind switch
        {
            VariantKind.Shipped => shipped,
            VariantKind.ReplaceStepText => new WorkerMpCommand(
                shipped.OperationId, Replacement!, shipped.InputArguments, shipped.OutputArguments),
            _ => new WorkerMpCommand(
                shipped.OperationId, shipped.StepName, ReplaceArgument(shipped), shipped.OutputArguments)
        };
    }

    /// <summary>How the variant treats a shipped input label, for planning and records.</summary>
    public string TreatmentOf(string shippedLabel) =>
        !string.Equals(shippedLabel, ArgumentLabel, StringComparison.Ordinal)
            ? AlsoOmitted.Contains(shippedLabel, StringComparer.Ordinal) ? "omitted" : "value"
            : Kind switch
            {
                VariantKind.OmitArgument => "omitted",
                VariantKind.BlankArgument => "blank",
                VariantKind.RecaseArgumentLabel => "recased",
                VariantKind.EmptyListArgument => "empty",
                VariantKind.ReplaceListEntryItemType => "retyped",
                _ => "value"
            };

    private List<WorkerMpInputArgument> ReplaceArgument(WorkerMpCommand shipped)
    {
        // Each label the variant names, its one label or every label OmitAll skips, must name
        // exactly one shipped input argument.
        foreach (var label in AlsoOmitted.Prepend(ArgumentLabel!))
        {
            var matches = shipped.InputArguments.Count(argument =>
                string.Equals(argument.Name, label, StringComparison.Ordinal));
            if (matches != 1)
            {
                throw new InvalidOperationException("A variant must name exactly one shipped input argument for each label it changes.");
            }
        }

        var arguments = new List<WorkerMpInputArgument>(shipped.InputArguments.Count);
        foreach (var argument in shipped.InputArguments)
        {
            if (AlsoOmitted.Contains(argument.Name, StringComparer.Ordinal))
            {
                continue;
            }

            if (!string.Equals(argument.Name, ArgumentLabel, StringComparison.Ordinal))
            {
                arguments.Add(argument);
                continue;
            }

            switch (Kind)
            {
                case VariantKind.OmitArgument:
                    break;
                case VariantKind.BlankArgument:
                    arguments.Add(new WorkerMpInputArgument(
                        argument.Name, argument.Kind, BlankValue(argument), argument.SdkBinding));
                    break;
                case VariantKind.RecaseArgumentLabel:
                    arguments.Add(new WorkerMpInputArgument(
                        Replacement!, argument.Kind, argument.Value, argument.SdkBinding));
                    break;
                case VariantKind.EmptyListArgument:
                    arguments.Add(new WorkerMpInputArgument(
                        argument.Name, argument.Kind, EmptyValue(argument), argument.SdkBinding));
                    break;
                case VariantKind.ReplaceListEntryItemType:
                    arguments.Add(new WorkerMpInputArgument(
                        argument.Name, WorkerMpValueKind.CollectionItemNameList, RetypedValue(argument), argument.SdkBinding));
                    break;
                default:
                    throw new InvalidOperationException("The variant does not replace an argument.");
            }
        }

        return arguments;
    }

    // Blank keeps the SDK binding and any embedded object type; only text becomes empty.
    private static WorkerMpValue BlankValue(WorkerMpInputArgument argument) => argument.Value switch
    {
        WorkerCollectionObjectNameValue value => new WorkerCollectionObjectNameValue(string.Empty, string.Empty, value.ObjectType),
        WorkerFileReferenceValue => new WorkerFileReferenceValue(string.Empty, EmbeddedFile: false),
        WorkerTextValue => new WorkerTextValue(string.Empty),
        _ => throw new InvalidOperationException("No reviewed blank value exists for this argument kind.")
    };

    // Empty keeps the SDK binding and the value kind: a collection object name list (probes 33
    // and 47) or a point name list (probe 47's Individual Points) becomes a list of no items.
    // The plan accepts the empty point name list only on that one label.
    private static WorkerMpValue EmptyValue(WorkerMpInputArgument argument) => argument.Value switch
    {
        WorkerCollectionObjectNameListValue => new WorkerCollectionObjectNameListValue([]),
        WorkerPointNameListValue => new WorkerPointNameListValue([]),
        _ => throw new InvalidOperationException("No reviewed empty value exists for this argument kind.")
    };

    // The shipped form of the item-list operations when no entry names its item type: an item
    // name list whose entries are all Any. Anything else, including a list another variation
    // already changed, is refused.
    private WorkerCollectionItemNameListValue RetypedValue(WorkerMpInputArgument argument)
    {
        if (argument.Kind != WorkerMpValueKind.CollectionItemNameList ||
            argument.Value is not WorkerCollectionItemNameListValue list ||
            list.Values.Any(static entry => entry.ItemType != WorkerItemTypeValue.Any))
        {
            throw new InvalidOperationException("Only a shipped item name list whose entries are all Any can have one entry retyped.");
        }

        if (EntryIndex is not { } index || index >= list.Values.Count || ItemType is not { } type)
        {
            throw new InvalidOperationException("The retyped entry is not in the shipped list.");
        }

        return new WorkerCollectionItemNameListValue([.. list.Values.Select((entry, position) =>
            new WorkerCollectionItemNameValue(entry.CollectionName, entry.ItemName, position == index ? type : WorkerItemTypeValue.Any))]);
    }

    private static string Require(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return value;
    }
}
