using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Briosa.Cli.Engine;
using ModelContextProtocol;

namespace Briosa.Cli.Mcp;

/// <summary>
/// The first way a tool call's arguments break the tool's input schema. It names at most
/// one of the schema's own argument names and the rule it broke, never a value and never
/// a name the caller sent that the schema does not define.
/// </summary>
internal sealed record ArgumentViolation(string? Argument, string Rule, string Detail)
{
    public const string DuplicateArgument = "duplicate_argument";
    public const string UnknownArgument = "unknown_argument";
    public const string Required = "required";
    public const string Type = "type";
    public const string Enum = "enum";
    public const string Pattern = "pattern";
    public const string Length = "length";
    public const string Range = "range";
    public const string UniqueItems = "unique_items";

    public JsonObject ToJson() => new() { ["argument"] = Argument, ["rule"] = Rule };
}

/// <summary>
/// One tool call's arguments, read strictly against the tool's fixed input schema.
/// <para>
/// A <c>tools/call</c> whose envelope is malformed is a protocol error, JSON-RPC
/// <c>-32602</c> with a fixed message: its <c>arguments</c> member is not an object, or
/// cannot be read. Arguments that are an object but break the tool's schema are not: they
/// come back as an <see cref="ArgumentViolation"/>, which the server returns as a tool
/// result with <c>isError: true</c>, so that the model sees it and can correct itself,
/// as MCP asks for input validation errors. Only the first violation is reported, in this
/// order: an argument named more than once; an argument the schema does not define; a
/// required argument missing, in schema order; then each argument present, in schema
/// order, checked for its type first and then for its enum, pattern, length, range, or
/// distinct items.
/// </para>
/// The request of <c>briosa_query</c> is passed on as the caller wrote it, for the
/// engine's strict input rules to decide; their rejections are tool results too.
/// </summary>
internal sealed record ToolArguments(
    string? ReattachAttachmentId,
    OperationQuery? Query,
    string? OperationId,
    string? RequestJson,
    bool KeepResultLocal)
{
    private static readonly string[] Effects = ["read_only", "mutating", "unknown"];
    private static readonly string[] Tiers = ["read_only", "read_only_restricted", "mutating", "excluded"];

    /// <summary>
    /// Reads the arguments of one <c>tools/call</c>. The argument names come from the raw
    /// parameters, because the SDK's argument dictionary keeps only the last of two
    /// arguments with the same name; the values come from that dictionary, whose JSON
    /// elements keep the text exactly as it was received, escapes included. Returns null
    /// with the first <paramref name="violation"/> when the arguments break the schema;
    /// throws a protocol error when the envelope is malformed.
    /// </summary>
    public static ToolArguments? Read(McpTool tool, JsonNode? parameters, IDictionary<string, JsonElement>? parsed,
        out ArgumentViolation? violation)
    {
        var schema = Properties(tool);
        var names = ArgumentNames(parameters);
        if (names is null)
        {
            violation = new ArgumentViolation(null, ArgumentViolation.DuplicateArgument,
                "An argument is given more than once.");
            return null;
        }

        if (names.Any(name => !schema.Contains(name, StringComparer.Ordinal)))
        {
            violation = new ArgumentViolation(null, ArgumentViolation.UnknownArgument,
                "An argument that the tool's input schema does not define is present.");
            return null;
        }

        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (parsed is null || !parsed.TryGetValue(name, out var value))
            {
                throw new McpProtocolException("Invalid params: the arguments could not be read.", McpErrorCode.InvalidParams);
            }

            values[name] = value;
        }

        if (Required(tool).FirstOrDefault(name => !values.ContainsKey(name)) is { } missing)
        {
            violation = new ArgumentViolation(missing, ArgumentViolation.Required, missing + " is required.");
            return null;
        }

        var reader = new Reader(values);
        var arguments = tool switch
        {
            McpTool.Status => new ToolArguments(reader.AttachmentId("reattach_attachment_id"), null, null, null, false),
            McpTool.ListCategories => new ToolArguments(null, null, null, null, false),
            McpTool.SearchOperations => new ToolArguments(null, ReadQuery(reader), null, null, false),
            McpTool.DescribeOperation => new ToolArguments(null, null, reader.String("operation_id"), null, false),
            McpTool.Query => new ToolArguments(null, null, reader.String("operation_id"), reader.Object("request"),
                reader.Boolean("keep_result_local") ?? false),
            _ => throw new ArgumentOutOfRangeException(nameof(tool))
        };
        violation = reader.Violation;
        return violation is null ? arguments : null;
    }

    // The argument names as they were received, or null when a name repeats: a JSON
    // object read as a node refuses names that repeat. No arguments member is no
    // arguments, which MCP allows; an arguments member that is not an object is a
    // malformed envelope.
    private static List<string>? ArgumentNames(JsonNode? parameters)
    {
        if (parameters is not JsonObject members || !members.TryGetPropertyValue("arguments", out var arguments))
        {
            return [];
        }

        if (arguments is not JsonObject properties)
        {
            throw new McpProtocolException("Invalid params: tools/call needs an arguments object.", McpErrorCode.InvalidParams);
        }

        try
        {
            return properties.Select(property => property.Key).ToList();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    // Each tool's arguments in the order its input schema lists them.
    private static string[] Properties(McpTool tool) => tool switch
    {
        McpTool.Status => ["reattach_attachment_id"],
        McpTool.ListCategories => [],
        McpTool.SearchOperations =>
            ["query", "category", "effect", "risk_flags", "tier", "include_denied", "validated_only", "offset", "limit"],
        McpTool.DescribeOperation => ["operation_id"],
        McpTool.Query => ["operation_id", "request", "keep_result_local"],
        _ => throw new ArgumentOutOfRangeException(nameof(tool))
    };

    private static string[] Required(McpTool tool) => tool switch
    {
        McpTool.DescribeOperation => ["operation_id"],
        McpTool.Query => ["operation_id", "request"],
        _ => []
    };

    // Reads the search arguments in schema order; the reader stops at the first violation.
    private static OperationQuery ReadQuery(Reader reader)
    {
        var text = reader.String("query", minimumLength: 1, maximumLength: 200);
        var category = reader.String("category", pattern: IsCategory,
            patternDetail: "category must match ^[a-z][a-z0-9_]{0,63}$, for example file_operations.");
        var effect = reader.Choice("effect", Effects) switch
        {
            "read_only" => OperationEffect.ReadOnly,
            "mutating" => OperationEffect.Mutating,
            "unknown" => OperationEffect.Unknown,
            _ => (OperationEffect?)null
        };
        var flags = reader.RiskFlags("risk_flags");
        BridgeTier? tier = reader.Choice("tier", Tiers) is { } tierText && BridgeTiers.TryParse(tierText, out var parsed)
            ? parsed
            : null;
        var includeDenied = reader.Boolean("include_denied") ?? false;
        var validatedOnly = reader.Boolean("validated_only") ?? false;
        var offset = reader.Integer("offset", 0, int.MaxValue) ?? 0;
        var limit = reader.Integer("limit", 1, McpTools.MaximumSearchLimit) ?? McpTools.DefaultSearchLimit;
        return new OperationQuery(text, category, effect, flags, tier, includeDenied, validatedOnly, offset, limit);
    }

    private static bool IsCategory(string text) =>
        text.Length is > 0 and <= 64 && text[0] is >= 'a' and <= 'z' &&
        text.All(character => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_');

    private static bool IsAttachmentId(string text) =>
        text.Length == 16 && text.All(character => character is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    /// <summary>
    /// Reads argument values and records the first violation; once one is recorded, every
    /// later read returns nothing and checks nothing.
    /// </summary>
    private sealed class Reader(Dictionary<string, JsonElement> values)
    {
        public ArgumentViolation? Violation { get; private set; }

        public string? AttachmentId(string name) => String(name, pattern: IsAttachmentId,
            patternDetail: name + " must be 16 lowercase hexadecimal characters.");

        public string? String(string name, int minimumLength = 0, int maximumLength = int.MaxValue,
            Func<string, bool>? pattern = null, string? patternDetail = null)
        {
            if (!TryGet(name, out var value))
            {
                return null;
            }

            string? text = null;
            if (value.ValueKind == JsonValueKind.String)
            {
                try
                {
                    text = value.GetString();
                }
                catch (InvalidOperationException)
                {
                    // A lone surrogate escape is not a string.
                }
            }

            if (text is null)
            {
                return Fail<string>(name, ArgumentViolation.Type, name + " must be a string.");
            }

            if (text.Length < minimumLength || text.Length > maximumLength)
            {
                return Fail<string>(name, ArgumentViolation.Length, string.Create(CultureInfo.InvariantCulture,
                    $"{name} must be {minimumLength} to {maximumLength} characters long."));
            }

            return pattern is not null && !pattern(text) ? Fail<string>(name, ArgumentViolation.Pattern, patternDetail!) : text;
        }

        public string? Choice(string name, string[] choices)
        {
            var text = String(name);
            return text is null || choices.Contains(text, StringComparer.Ordinal)
                ? text
                : Fail<string>(name, ArgumentViolation.Enum, name + " must be one of " + string.Join(", ", choices) + ".");
        }

        // The JSON object's own text, exactly as it was received.
        public string? Object(string name)
        {
            if (!TryGet(name, out var value))
            {
                return null;
            }

            return value.ValueKind == JsonValueKind.Object
                ? value.GetRawText()
                : Fail<string>(name, ArgumentViolation.Type, name + " must be a JSON object.");
        }

        public bool? Boolean(string name)
        {
            if (!TryGet(name, out var value))
            {
                return null;
            }

            return value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => FailValue<bool>(name, ArgumentViolation.Type, name + " must be true or false.")
            };
        }

        // A JSON integer without a fraction or exponent, within the bounds.
        public int? Integer(string name, int minimum, int maximum)
        {
            if (!TryGet(name, out var value))
            {
                return null;
            }

            var raw = value.ValueKind == JsonValueKind.Number ? value.GetRawText() : string.Empty;
            if (raw.Length == 0 || !raw.All(character => character is (>= '0' and <= '9') or '-'))
            {
                return FailValue<int>(name, ArgumentViolation.Type, name + " must be an integer.");
            }

            return value.TryGetInt32(out var number) && number >= minimum && number <= maximum
                ? number
                : FailValue<int>(name, ArgumentViolation.Range, string.Create(CultureInfo.InvariantCulture,
                    $"{name} must be from {minimum} to {maximum}."));
        }

        public List<OperationRiskFlag> RiskFlags(string name)
        {
            List<OperationRiskFlag> flags = [];
            if (!TryGet(name, out var list))
            {
                return flags;
            }

            if (list.ValueKind != JsonValueKind.Array ||
                list.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
            {
                Fail<string>(name, ArgumentViolation.Type, name + " must be a list of strings.");
                return [];
            }

            foreach (var item in list.EnumerateArray())
            {
                if (!ProtocolJson.TryParseRiskFlag(item.GetString()!, out var flag))
                {
                    Fail<string>(name, ArgumentViolation.Enum,
                        name + " may contain only the risk flag names that the input schema lists.");
                    return [];
                }

                if (flags.Contains(flag))
                {
                    Fail<string>(name, ArgumentViolation.UniqueItems, name + " must not name the same flag twice.");
                    return [];
                }

                flags.Add(flag);
            }

            return flags;
        }

        private bool TryGet(string name, out JsonElement value)
        {
            value = default;
            return Violation is null && values.TryGetValue(name, out value);
        }

        private T? Fail<T>(string name, string rule, string detail)
            where T : class
        {
            Violation ??= new ArgumentViolation(name, rule, detail);
            return null;
        }

        private T? FailValue<T>(string name, string rule, string detail)
            where T : struct
        {
            Violation ??= new ArgumentViolation(name, rule, detail);
            return null;
        }
    }
}
