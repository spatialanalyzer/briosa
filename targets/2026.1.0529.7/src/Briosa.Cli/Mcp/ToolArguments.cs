using System.Globalization;
using System.Numerics;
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
/// order, checked for its type first. A string is then checked for its length, counted
/// in Unicode code points as JSON Schema counts it, and then for its enum or pattern; an
/// integer, which may be written in any JSON form whose value is a whole number, such as
/// <c>10</c>, <c>10.0</c>, or <c>1e1</c>, for its range; and <c>risk_flags</c> for every
/// element's type, then every element's enum, then distinct items. Every check is done
/// before the session is touched.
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
    public int ExpectedGeneration { get; init; }
    public bool StartMinimized { get; init; }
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
            McpTool.ListCategories or McpTool.LifecycleStatus => new ToolArguments(null, null, null, null, false),
            McpTool.SearchOperations => new ToolArguments(null, ReadQuery(reader), null, null, false),
            McpTool.DescribeOperation => new ToolArguments(null, null, reader.OperationId("operation_id"), null, false),
            McpTool.Query => new ToolArguments(null, null, reader.OperationId("operation_id"), reader.Object("request"),
                reader.Boolean("keep_result_local") ?? false),
            McpTool.StartSdk => new ToolArguments(null, null, null, null, false),
            McpTool.LaunchApplication => new ToolArguments(null, null, null, null, false)
            {
                StartMinimized = reader.Boolean(McpLifecycleTools.StartMinimizedArgument) ?? false
            },
            McpTool.CloseApplication => new ToolArguments(null, null, null, null, false)
            {
                ExpectedGeneration = reader.Integer(McpLifecycleTools.ApplicationGenerationArgument, 1, int.MaxValue) ?? 0
            },
            _ when McpLifecycleTools.Action(tool) is not null => new ToolArguments(null, null, null, null, false)
            {
                ExpectedGeneration = reader.Integer(McpLifecycleTools.GenerationArgument, 1, int.MaxValue) ?? 0
            },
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
        McpTool.ListCategories or McpTool.LifecycleStatus or McpTool.StartSdk => [],
        McpTool.SearchOperations =>
            ["query", "category", "effect", "risk_flags", "tier", "include_denied", "validated_only", "offset", "limit"],
        McpTool.DescribeOperation => ["operation_id"],
        McpTool.Query => ["operation_id", "request", "keep_result_local"],
        McpTool.LaunchApplication => [McpLifecycleTools.StartMinimizedArgument],
        McpTool.CloseApplication => [McpLifecycleTools.ApplicationGenerationArgument],
        _ when McpLifecycleTools.Action(tool) is not null => [McpLifecycleTools.GenerationArgument],
        _ => throw new ArgumentOutOfRangeException(nameof(tool))
    };

    private static string[] Required(McpTool tool) => tool switch
    {
        McpTool.DescribeOperation => ["operation_id"],
        McpTool.Query => ["operation_id", "request"],
        McpTool.CloseApplication => [McpLifecycleTools.ApplicationGenerationArgument],
        _ when tool != McpTool.StartSdk && McpLifecycleTools.Action(tool) is not null => [McpLifecycleTools.GenerationArgument],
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

        // The engine refuses the same IDs, but only after the session has attached.
        public string? OperationId(string name) => String(name, maximumLength: 128, pattern: BridgeEngine.IsOperationId,
            patternDetail: name + @" must match ^[a-z][a-z0-9_]*\.[a-z][a-z0-9_]*$, for example " +
                "file_operations.get_working_directory.");

        public string? String(string name, int minimumLength = 0, int maximumLength = int.MaxValue,
            Func<string, bool>? pattern = null, string? patternDetail = null)
        {
            if (!TryGet(name, out var value))
            {
                return null;
            }

            if (StringOf(value) is not { } text)
            {
                return Fail<string>(name, ArgumentViolation.Type, name + " must be a string.");
            }

            // JSON Schema counts the characters of a string in Unicode code points, so a
            // character outside the Basic Multilingual Plane counts once, not twice.
            var length = text.EnumerateRunes().Count();
            if (length < minimumLength || length > maximumLength)
            {
                return Fail<string>(name, ArgumentViolation.Length, minimumLength == 0
                    ? string.Create(CultureInfo.InvariantCulture,
                        $"{name} must be at most {maximumLength} Unicode characters long.")
                    : string.Create(CultureInfo.InvariantCulture,
                        $"{name} must be {minimumLength} to {maximumLength} Unicode characters long."));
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

        // A JSON number whose value is a whole number, in whatever form it is written,
        // within the bounds. JSON Schema's integer is a value, not a spelling.
        public int? Integer(string name, int minimum, int maximum)
        {
            if (!TryGet(name, out var value))
            {
                return null;
            }

            var whole = value.ValueKind == JsonValueKind.Number ? WholeNumber(value.GetRawText()) : null;
            if (whole is null)
            {
                return FailValue<int>(name, ArgumentViolation.Type, name + " must be an integer.");
            }

            return whole.Value >= minimum && whole.Value <= maximum
                ? (int)whole.Value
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

            // Every element's type, then every element's name, then distinct items, so the
            // violation reported does not depend on where in the list a problem is.
            var texts = list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Select(StringOf).ToList()
                : null;
            if (texts is null || texts.Any(text => text is null))
            {
                Fail<string>(name, ArgumentViolation.Type, name + " must be a list of strings.");
                return [];
            }

            foreach (var text in texts)
            {
                if (!ProtocolJson.TryParseRiskFlag(text!, out var flag))
                {
                    Fail<string>(name, ArgumentViolation.Enum,
                        name + " may contain only the risk flag names that the input schema lists.");
                    return [];
                }

                flags.Add(flag);
            }

            if (flags.Distinct().Count() != flags.Count)
            {
                Fail<string>(name, ArgumentViolation.UniqueItems, name + " must not name the same flag twice.");
                return [];
            }

            return flags;
        }

        // A JSON string's text; null for anything else, and for a string with a lone
        // surrogate escape, which is not text.
        private static string? StringOf(JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            try
            {
                return value.GetString();
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        // The value of a JSON number's text when it is a whole number, clamped to the
        // range of a long; null when it has a fractional part. The text is valid JSON.
        private static long? WholeNumber(string raw)
        {
            var exponentAt = raw.IndexOfAny(['e', 'E']);
            var mantissa = exponentAt < 0 ? raw : raw[..exponentAt];
            var exponent = exponentAt < 0
                ? BigInteger.Zero
                : BigInteger.Parse(raw[(exponentAt + 1)..].TrimStart('+'), NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture);
            var negative = mantissa.StartsWith('-');
            var unsigned = negative ? mantissa[1..] : mantissa;
            var point = unsigned.IndexOf('.', StringComparison.Ordinal);
            var digits = (point < 0 ? unsigned : unsigned.Remove(point, 1)).TrimStart('0');
            exponent -= point < 0 ? 0 : unsigned.Length - point - 1;
            var significant = digits.TrimEnd('0');
            if (significant.Length == 0)
            {
                return 0;
            }

            exponent += digits.Length - significant.Length;
            if (exponent < 0)
            {
                return null;
            }

            // More than nineteen digits is outside every range this reader checks.
            if (significant.Length + exponent > 19)
            {
                return negative ? long.MinValue : long.MaxValue;
            }

            var magnitude = BigInteger.Parse(significant, CultureInfo.InvariantCulture) *
                BigInteger.Pow(10, (int)exponent);
            var number = negative ? -magnitude : magnitude;
            return number > long.MaxValue ? long.MaxValue : number < long.MinValue ? long.MinValue : (long)number;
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
