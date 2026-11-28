using System.Text.Json;
using System.Text.Json.Nodes;
using Briosa.Cli.Engine;
using ModelContextProtocol;

namespace Briosa.Cli.Mcp;

/// <summary>
/// One tool call's arguments, read strictly against the tool's fixed input schema.
/// A call whose arguments do not fit the schema is a protocol error, answered with
/// JSON-RPC <c>-32602</c> and a fixed message that names at most one of the tool's own
/// argument names, never a value or a name the caller sent. The request of
/// <c>briosa_query</c> is passed on as the caller wrote it, for the engine's strict
/// input rules to decide, and its rejections are tool results.
/// </summary>
internal sealed record ToolArguments(
    string? ReattachAttachmentId,
    OperationQuery? Query,
    string? OperationId,
    string? RequestJson,
    bool KeepResultLocal)
{
    private static readonly JsonDocumentOptions DocumentOptions = new() { MaxDepth = 256 };

    private static readonly string[] Effects = ["read_only", "mutating", "unknown"];

    /// <summary>
    /// Reads the arguments from the raw <c>tools/call</c> parameters. The raw text is
    /// used, not the SDK's argument dictionary, because the dictionary keeps only the
    /// last of two arguments with the same name.
    /// </summary>
    public static ToolArguments Read(McpTool tool, JsonNode? parameters)
    {
        using var document = ArgumentsDocument(parameters);
        var arguments = document?.RootElement;
        var names = Allowed(tool);
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (arguments is { } root)
        {
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw Invalid("the arguments must be a JSON object.");
            }

            foreach (var property in root.EnumerateObject())
            {
                if (!names.Contains(property.Name))
                {
                    throw Invalid("this tool has no argument with that name.");
                }

                if (!values.TryAdd(property.Name, property.Value))
                {
                    throw Invalid("an argument appears more than once.");
                }

                if (property.Value.ValueKind == JsonValueKind.Null)
                {
                    throw Invalid("null is not accepted; omit the argument instead.");
                }
            }
        }

        return tool switch
        {
            McpTool.Status => new ToolArguments(ReadAttachmentId(values), null, null, null, false),
            McpTool.ListCategories => new ToolArguments(null, null, null, null, false),
            McpTool.SearchOperations => new ToolArguments(null, ReadQuery(values), null, null, false),
            McpTool.DescribeOperation => new ToolArguments(null, null, RequiredString(values, "operation_id"), null, false),
            McpTool.Query => new ToolArguments(null, null, RequiredString(values, "operation_id"),
                RequiredObject(values, "request"), Boolean(values, "keep_result_local") ?? false),
            _ => throw new ArgumentOutOfRangeException(nameof(tool))
        };
    }

    // The arguments member as its own document, or null when it is absent, which MCP
    // allows for a tool without required arguments.
    private static JsonDocument? ArgumentsDocument(JsonNode? parameters)
    {
        if (parameters is not JsonObject members || !members.TryGetPropertyValue("arguments", out var arguments))
        {
            return null;
        }

        if (arguments is null)
        {
            throw Invalid("the arguments must be a JSON object.");
        }

        try
        {
            return JsonDocument.Parse(arguments.ToJsonString(), DocumentOptions);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException)
        {
            throw Invalid("the arguments could not be read.");
        }
    }

    private static HashSet<string> Allowed(McpTool tool) => tool switch
    {
        McpTool.Status => ["reattach_attachment_id"],
        McpTool.ListCategories => [],
        McpTool.SearchOperations =>
            ["query", "category", "effect", "risk_flags", "tier", "include_denied", "validated_only", "offset", "limit"],
        McpTool.DescribeOperation => ["operation_id"],
        McpTool.Query => ["operation_id", "request", "keep_result_local"],
        _ => throw new ArgumentOutOfRangeException(nameof(tool))
    };

    private static string? ReadAttachmentId(Dictionary<string, JsonElement> values)
    {
        var text = String(values, "reattach_attachment_id");
        if (text is not null && (text.Length != 16 || !text.All(character => character is (>= '0' and <= '9') or (>= 'a' and <= 'f'))))
        {
            throw Invalid("reattach_attachment_id must be 16 lowercase hexadecimal characters.");
        }

        return text;
    }

    private static OperationQuery ReadQuery(Dictionary<string, JsonElement> values)
    {
        var text = String(values, "query");
        if (text is { Length: 0 or > 200 })
        {
            throw Invalid("query must be 1 to 200 characters.");
        }

        var category = String(values, "category");
        if (category is not null && !IsCategory(category))
        {
            throw Invalid("category must be an operation category, for example file_operations.");
        }

        OperationEffect? effect = String(values, "effect") switch
        {
            null => null,
            "read_only" => OperationEffect.ReadOnly,
            "mutating" => OperationEffect.Mutating,
            "unknown" => OperationEffect.Unknown,
            _ => throw Invalid("effect must be one of " + string.Join(", ", Effects) + ".")
        };
        BridgeTier? tier = null;
        if (String(values, "tier") is { } tierText)
        {
            if (!BridgeTiers.TryParse(tierText, out var parsed))
            {
                throw Invalid("tier must be one of read_only, read_only_restricted, mutating, excluded.");
            }

            tier = parsed;
        }

        List<OperationRiskFlag> flags = [];
        if (values.TryGetValue("risk_flags", out var list))
        {
            if (list.ValueKind != JsonValueKind.Array)
            {
                throw Invalid("risk_flags must be a list of distinct risk flag names.");
            }

            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String ||
                    !ProtocolJson.TryParseRiskFlag(item.GetString()!, out var flag) || flags.Contains(flag))
                {
                    throw Invalid("risk_flags must be a list of distinct risk flag names.");
                }

                flags.Add(flag);
            }
        }

        var offset = Integer(values, "offset", 0, int.MaxValue) ?? 0;
        var limit = Integer(values, "limit", 1, McpTools.MaximumSearchLimit) ?? McpTools.DefaultSearchLimit;
        return new OperationQuery(text, category, effect, flags, tier, Boolean(values, "include_denied") ?? false,
            Boolean(values, "validated_only") ?? false, offset, limit);
    }

    private static string RequiredString(Dictionary<string, JsonElement> values, string name) =>
        String(values, name) ?? throw Invalid(name + " is required.");

    // The request object's own JSON text, exactly as it was received.
    private static string RequiredObject(Dictionary<string, JsonElement> values, string name)
    {
        if (!values.TryGetValue(name, out var value))
        {
            throw Invalid(name + " is required.");
        }

        return value.ValueKind == JsonValueKind.Object ? value.GetRawText() : throw Invalid(name + " must be a JSON object.");
    }

    private static string? String(Dictionary<string, JsonElement> values, string name)
    {
        if (!values.TryGetValue(name, out var value))
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw Invalid(name + " must be a string.");
        }

        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            // A lone surrogate escape is not a string.
            throw Invalid(name + " must be a string.");
        }
    }

    private static bool? Boolean(Dictionary<string, JsonElement> values, string name) =>
        !values.TryGetValue(name, out var value) ? null
        : value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Invalid(name + " must be true or false.")
        };

    // A JSON integer without a fraction or exponent, within the bounds.
    private static int? Integer(Dictionary<string, JsonElement> values, string name, int minimum, int maximum)
    {
        if (!values.TryGetValue(name, out var value))
        {
            return null;
        }

        var raw = value.ValueKind == JsonValueKind.Number ? value.GetRawText() : string.Empty;
        return raw.Length > 0 && raw.All(character => character is (>= '0' and <= '9') or '-') &&
            value.TryGetInt32(out var number) && number >= minimum && number <= maximum
            ? number
            : throw Invalid(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{name} must be an integer from {minimum} to {maximum}."));
    }

    private static bool IsCategory(string text) =>
        text.Length is > 0 and <= 64 && text[0] is >= 'a' and <= 'z' &&
        text.All(character => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_');

    private static McpProtocolException Invalid(string reason) =>
        new("Invalid arguments: " + reason, McpErrorCode.InvalidParams);
}
