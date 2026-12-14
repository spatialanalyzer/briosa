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
    // collection object name list may be emptied (probes 33, 47 and 53); a point name list only
    // where the plan accepts it, Set Relationship Associated Data's Individual Points (probe 47);
    // an item name list only as the list of Highlight Relationships (probe 53).
    EmptyListArgument,

    // One entry of the named list keeps its collection and name and is sent with one named
    // item type; every other entry keeps its type. The list goes in the item-type domain with
    // the same SDK binding (probe 49). Only a shipped object name list whose entries are all
    // Any can be retyped, so this never combines with another variation.
    ReplaceListEntryItemType,

    // The named axis setter is called with the unsigned name of the same axis ("X Axis" in
    // place of the shipped "+X Axis"), with the same label and the same SDK binding (probe 51).
    // Only a shipped positive axis choice can be sent this way; the plan accepts it only on the
    // two reviewed operations and labels.
    UnsignedAxisName,

    // The reverse, for an operation whose shipped sequence sends the unsigned name (probe 51):
    // the named axis setter is called with the positive signed name of the same axis ("+X Axis"
    // in place of the shipped "X Axis"), with the same label and the same SDK binding. Only a
    // shipped unsigned axis choice can be sent this way, on the same two operations and labels.
    SignedAxisName
}

/// <summary>
/// The two families of names one axis name setter can receive (probe 51). Which family an
/// operation's shipped sequence sends is read from the shipped command, never assumed.
/// </summary>
internal enum AxisNameFamily
{
    // A signed axis choice with a plus sign, for example "+X Axis".
    Signed,

    // An unsigned axis choice, for example "X Axis".
    Unsigned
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

    /// <summary>
    /// Sends the named axis argument as the unsigned name of the axis the shipped sequence sends
    /// with a plus sign (probe 51). The label and the SDK binding stay as shipped.
    /// </summary>
    public static CommandVariant UnsignedAxis(string label) => new(VariantKind.UnsignedAxisName, Require(label), null);

    /// <summary>
    /// Sends the named axis argument as the positive signed name of the axis the shipped sequence
    /// sends unsigned (probe 51). The label and the SDK binding stay as shipped.
    /// </summary>
    public static CommandVariant SignedAxis(string label) => new(VariantKind.SignedAxisName, Require(label), null);

    /// <summary>
    /// The variation that sends the named axis argument in <paramref name="family"/> (probe 51).
    /// It applies only to a shipped sequence that sends the other family.
    /// </summary>
    public static CommandVariant AxisName(string label, AxisNameFamily family) => family switch
    {
        AxisNameFamily.Signed => SignedAxis(label),
        AxisNameFamily.Unsigned => UnsignedAxis(label),
        _ => throw new ArgumentOutOfRangeException(nameof(family))
    };

    /// <summary>The family of axis name this variant sends in place of the shipped one; null for every other kind.</summary>
    public AxisNameFamily? SentAxisNameFamily => Kind switch
    {
        VariantKind.SignedAxisName => AxisNameFamily.Signed,
        VariantKind.UnsignedAxisName => AxisNameFamily.Unsigned,
        _ => null
    };

    /// <summary>
    /// The family of the axis name <paramref name="command"/> sends for <paramref name="label"/>,
    /// and the axis it names (0, 1 or 2 for X, Y or Z): a positive signed choice or an unsigned
    /// choice, sent through the axis name setter. Null for anything else: a negative axis, which
    /// has no unsigned name for the same direction, another setter, a value that is not an axis
    /// choice, or a label the command does not have exactly once.
    /// </summary>
    public static (AxisNameFamily Family, int Axis)? AxisNameOf(WorkerMpCommand command, string label)
    {
        ArgumentNullException.ThrowIfNull(command);
        Require(label);
        var arguments = command.InputArguments.Where(argument => string.Equals(argument.Name, label, StringComparison.Ordinal)).ToList();
        return arguments.Count == 1 ? AxisNameOf(arguments[0]) : null;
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
                VariantKind.UnsignedAxisName => "unsigned",
                VariantKind.SignedAxisName => "signed",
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
                case VariantKind.UnsignedAxisName:
                    arguments.Add(OtherAxisName(argument, AxisNameFamily.Unsigned));
                    break;
                case VariantKind.SignedAxisName:
                    arguments.Add(OtherAxisName(argument, AxisNameFamily.Signed));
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

    // Empty keeps the SDK binding and the value kind: a collection object name list (probes 33,
    // 47 and 53), a point name list (probe 47's Individual Points) or an item name list (probe
    // 53's relationships) becomes a list of no items. The plan accepts the empty point name list
    // and the empty item name list only on those labels.
    private static WorkerMpValue EmptyValue(WorkerMpInputArgument argument) => argument.Value switch
    {
        WorkerCollectionObjectNameListValue => new WorkerCollectionObjectNameListValue([]),
        WorkerPointNameListValue => new WorkerPointNameListValue([]),
        WorkerCollectionItemNameListValue => new WorkerCollectionItemNameListValue([]),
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

    // The SDK binding both axis families share. Any other binding is not an axis name setter.
    internal const string AxisNameBinding = "SetAxisNameArg";

    // The two shipped forms of the axis choices probe 51 varies: a signed axis choice with a
    // plus sign, or an unsigned axis choice, each sent through the axis name setter with the
    // value kind of its own family. Anything else has no family and no axis here.
    private static (AxisNameFamily Family, int Axis)? AxisNameOf(WorkerMpInputArgument argument)
    {
        if (!string.Equals(argument.SdkBinding, AxisNameBinding, StringComparison.Ordinal))
        {
            return null;
        }

        return (argument.Kind, argument.Value) switch
        {
            (WorkerMpValueKind.AxisIdentifier, WorkerChoiceValue<WorkerAxisIdentifierValue> signed) => signed.Value switch
            {
                WorkerAxisIdentifierValue.PositiveX => (AxisNameFamily.Signed, 0),
                WorkerAxisIdentifierValue.PositiveY => (AxisNameFamily.Signed, 1),
                WorkerAxisIdentifierValue.PositiveZ => (AxisNameFamily.Signed, 2),
                _ => null
            },
            (WorkerMpValueKind.WcfAxisIdentifier, WorkerChoiceValue<WorkerWcfAxisIdentifierValue> unsigned) => unsigned.Value switch
            {
                WorkerWcfAxisIdentifierValue.X => (AxisNameFamily.Unsigned, 0),
                WorkerWcfAxisIdentifierValue.Y => (AxisNameFamily.Unsigned, 1),
                WorkerWcfAxisIdentifierValue.Z => (AxisNameFamily.Unsigned, 2),
                _ => null
            },
            _ => null
        };
    }

    // The same axis, named in the other family, with the label and the SDK binding as shipped.
    // The shipped argument must be an axis name of the family that is not sent: a negative
    // axis, an argument that already has the sent family (as after this same variation), one
    // sent through another setter, or one that is not an axis choice is refused.
    private static WorkerMpInputArgument OtherAxisName(WorkerMpInputArgument argument, AxisNameFamily sent)
    {
        if (AxisNameOf(argument) is not { } shipped || shipped.Family == sent)
        {
            throw new InvalidOperationException(sent == AxisNameFamily.Unsigned
                ? "Only a shipped positive signed axis choice sent through the axis name setter can be sent unsigned."
                : "Only a shipped unsigned axis choice sent through the axis name setter can be sent signed.");
        }

        return sent == AxisNameFamily.Unsigned
            ? new WorkerMpInputArgument(argument.Name, WorkerMpValueKind.WcfAxisIdentifier,
                new WorkerChoiceValue<WorkerWcfAxisIdentifierValue>(shipped.Axis switch
                {
                    0 => WorkerWcfAxisIdentifierValue.X,
                    1 => WorkerWcfAxisIdentifierValue.Y,
                    _ => WorkerWcfAxisIdentifierValue.Z
                }), argument.SdkBinding)
            : new WorkerMpInputArgument(argument.Name, WorkerMpValueKind.AxisIdentifier,
                new WorkerChoiceValue<WorkerAxisIdentifierValue>(shipped.Axis switch
                {
                    0 => WorkerAxisIdentifierValue.PositiveX,
                    1 => WorkerAxisIdentifierValue.PositiveY,
                    _ => WorkerAxisIdentifierValue.PositiveZ
                }), argument.SdkBinding);
    }

    private static string Require(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return value;
    }
}
