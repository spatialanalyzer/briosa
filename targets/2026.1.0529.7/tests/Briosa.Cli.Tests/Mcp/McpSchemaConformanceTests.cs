using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Briosa.Cli.Mcp;

namespace Briosa.Cli.Tests.Mcp;

/// <summary>
/// The argument validator accepts exactly what each advertised input schema accepts. The
/// cases are derived from the schemas the server advertises: for every property, a broad
/// set of values of every JSON type and of lengths and magnitudes around every bound. An
/// independent evaluator of the JSON Schema keywords the schemas use decides whether each
/// value is valid, with ECMAScript pattern semantics, lengths in Unicode code points, and
/// integers as values rather than spellings. For an invalid value the validator must name
/// the property and the first broken rule in the documented order.
/// </summary>
public sealed class McpSchemaConformanceTests
{
    // The documented order of the rules within one argument.
    private static readonly string[] RuleOrder = ["type", "length", "enum", "pattern", "range", "unique_items"];

    public static TheoryData<string, string, string> Cases()
    {
        var cases = new TheoryData<string, string, string>();
        foreach (var tool in McpTools.List())
        {
            var schema = JsonNode.Parse(tool.InputSchema.GetRawText())!.AsObject();
            foreach (var (name, property) in schema["properties"]!.AsObject())
            {
                foreach (var value in Candidates(property!.AsObject()).Distinct(StringComparer.Ordinal))
                {
                    cases.Add(tool.Name, name, value);
                }
            }
        }

        return cases;
    }

    [Fact]
    public void TheCasesCoverEveryPropertyOfEveryToolOnBothSidesOfItsBounds()
    {
        var cases = Cases().Select(row => ((string)row[0], (string)row[1], (string)row[2])).ToArray();
        foreach (var tool in McpTools.List())
        {
            var schema = JsonNode.Parse(tool.InputSchema.GetRawText())!.AsObject();
            foreach (var (name, property) in schema["properties"]!.AsObject())
            {
                var verdicts = cases.Where(row => row.Item1 == tool.Name && row.Item2 == name)
                    .Select(row => Evaluate(property!.AsObject(), JsonNode.Parse(row.Item3)).Count == 0)
                    .ToArray();
                Assert.Contains(true, verdicts);
                Assert.Contains(false, verdicts);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void TheValidatorAgreesWithTheAdvertisedSchema(string toolName, string property, string value)
    {
        Assert.True(McpTools.TryFind(toolName, out var tool));
        var schema = JsonNode.Parse(McpTools.List().Single(item => item.Name == toolName).InputSchema.GetRawText())!.AsObject();
        var arguments = Defaults(schema);
        arguments[property] = JsonNode.Parse(value);
        var failing = Evaluate(schema["properties"]![property]!.AsObject(), JsonNode.Parse(value));
        Assert.Empty(Evaluate(schema, arguments).Except(failing));

        var parameters = new JsonObject { ["name"] = toolName, ["arguments"] = arguments.DeepClone() };
        using var document = JsonDocument.Parse(arguments.ToJsonString());
        var parsed = document.RootElement.EnumerateObject()
            .ToDictionary(member => member.Name, member => member.Value.Clone(), StringComparer.Ordinal);

        var read = ToolArguments.Read(tool, parameters, parsed, out var violation);

        if (failing.Count == 0)
        {
            Assert.Null(violation);
            Assert.NotNull(read);
        }
        else
        {
            Assert.Null(read);
            Assert.NotNull(violation);
            Assert.Equal(property, violation.Argument);
            Assert.Equal(RuleOrder.First(failing.Contains), violation.Rule);
        }
    }

    // A valid value for every required property, so that only the property under test varies.
    private static JsonObject Defaults(JsonObject schema)
    {
        var arguments = new JsonObject();
        foreach (var name in schema["required"]?.AsArray().Select(item => item!.GetValue<string>()) ?? [])
        {
            var property = schema["properties"]![name]!.AsObject();
            arguments[name] = Candidates(property).Select(value => JsonNode.Parse(value))
                .First(value => Evaluate(property, value).Count == 0);
        }

        return arguments;
    }

    // Values of every JSON type, and strings and numbers around every bound the schemas use.
    private static IEnumerable<string> Candidates(JsonObject property)
    {
        string[] others = ["null", "true", "false", "7", "7.5", "\"7\"", "[]", "{}", "[\"a\"]", "{\"a\":1}"];
        foreach (var other in others)
        {
            yield return other;
        }

        int[] lengths = [1, 2, 3, 15, 16, 17, 63, 64, 65, 66, 127, 128, 129, 130, 199, 200, 201];
        IEnumerable<string> strings =
        [
            "", "a", "a.b", "a..b", "1a.b", "a.b.c", "a_.b_", "A.b", "a.B", ".a", "a.", "a-b", "a b", "\n", "a\n", "a\nb",
            "file_operations.get_working_directory", "file_operations.get_working_directory\n",
            "\nfile_operations.get_working_directory", "file_operations", "file_operations\n",
            "0123456789abcdef", "0123456789ABCDEF", "0123456789abcdef\n", "0123456789abcdeg",
            .. lengths.Select(length => new string('a', length)),
            .. lengths.Select(length => new string('0', length)),
            .. lengths.Select(length => new string('A', length)),
            .. lengths.Where(length => length >= 3).Select(length => "a." + new string('b', length - 2)),
            .. lengths.Select(length => string.Concat(Enumerable.Repeat("\U0001F600", length))),
            .. lengths.Select(length => "a" + string.Concat(Enumerable.Repeat("é", length - 1)))
        ];
        if (property["enum"] is JsonArray choices)
        {
            strings = strings.Concat(choices.SelectMany(choice => new[]
            {
                choice!.GetValue<string>(), choice.GetValue<string>().ToUpperInvariant(), choice.GetValue<string>() + "\n",
                " " + choice.GetValue<string>()
            }));
        }

        foreach (var text in strings)
        {
            yield return JsonSerializer.Serialize(text);
        }

        string[] numbers =
        [
            "-1", "0", "-0", "1", "10", "24", "25", "26", "2147483646", "2147483647", "2147483648", "-2147483649",
            "0.0", "1.0", "1e1", "1E1", "1e+1", "2.5e1", "2.6e1", "250e-1", "260e-1", "1.5", "1e-1", "0.5",
            "1e400", "-1e400", "1e-400", "1.0000000000000000000001", "99999999999", "1.00", "-1.0", "2147483647.0",
            "2.147483647e9", "2.1474836475e9", "0e5", "-0.0"
        ];
        foreach (var number in numbers)
        {
            yield return number;
        }

        if (property["items"] is JsonObject items)
        {
            var names = items["enum"]!.AsArray().Select(choice => JsonSerializer.Serialize(choice!.GetValue<string>())).ToArray();
            yield return "[" + names[0] + "]";
            yield return "[" + names[0] + "," + names[1] + "]";
            yield return "[" + string.Join(",", names) + "]";
            yield return "[" + names[0] + "," + names[0] + "]";
            yield return "[" + names[0] + ",7]";
            yield return "[7," + names[0] + "]";
            yield return "[\"zz\",7]";
            yield return "[7,\"zz\"]";
            yield return "[" + names[0] + "," + names[0] + ",7]";
            yield return "[" + names[0] + "," + names[0] + ",\"zz\"]";
            yield return "[\"zz\"," + names[0] + "," + names[0] + "]";
            yield return "[null]";
            yield return "[[" + names[0] + "]]";
            yield return "[" + JsonSerializer.Serialize(items["enum"]![0]!.GetValue<string>().ToUpperInvariant()) + "]";
        }
    }

    // The keywords a value breaks, by the rule names the validator reports. An object
    // schema reports its properties' violations, and additional or missing properties.
    private static List<string> Evaluate(JsonObject schema, JsonNode? value)
    {
        List<string> failing = [];
        var type = schema["type"]!.GetValue<string>();
        if (!HasType(type, value))
        {
            failing.Add("type");
            return failing;
        }

        switch (type)
        {
            case "object" when schema["properties"] is JsonObject properties:
                var members = value!.AsObject();
                foreach (var (name, member) in members)
                {
                    failing.AddRange(properties[name] is JsonObject property
                        ? Evaluate(property, member)
                        : ["unknown_argument"]);
                }

                failing.AddRange((schema["required"]?.AsArray() ?? []).Where(name => !members.ContainsKey(name!.GetValue<string>()))
                    .Select(_ => "required"));
                break;
            case "string":
                var text = value!.GetValue<string>();
                var length = text.EnumerateRunes().Count();
                if ((schema["minLength"] is { } minimum && length < minimum.GetValue<int>()) ||
                    (schema["maxLength"] is { } maximum && length > maximum.GetValue<int>()))
                {
                    failing.Add("length");
                }

                if (schema["enum"] is JsonArray choices && !choices.Any(choice => choice!.GetValue<string>() == text))
                {
                    failing.Add("enum");
                }

                if (schema["pattern"] is { } pattern && !EcmaScriptPattern(pattern.GetValue<string>()).IsMatch(text))
                {
                    failing.Add("pattern");
                }

                break;
            case "integer":
                var number = Integer(value!.ToJsonString())!.Value;
                if ((schema["minimum"] is { } low && number < low.GetValue<long>()) ||
                    (schema["maximum"] is { } high && number > high.GetValue<long>()))
                {
                    failing.Add("range");
                }

                break;
            case "array":
                var elements = value!.AsArray();
                var items = schema["items"]!.AsObject();
                failing.AddRange(elements.SelectMany(element => Evaluate(items, element)));
                if (schema["uniqueItems"]?.GetValue<bool>() == true &&
                    elements.Select(element => element?.ToJsonString()).Distinct(StringComparer.Ordinal).Count() != elements.Count)
                {
                    failing.Add("unique_items");
                }

                break;
        }

        return failing;
    }

    private static bool HasType(string type, JsonNode? value) => type switch
    {
        "object" => value is JsonObject,
        "array" => value is JsonArray,
        "string" => value is JsonValue && value.GetValueKind() == JsonValueKind.String,
        "boolean" => value is JsonValue && value.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
        "integer" => value is JsonValue && value.GetValueKind() == JsonValueKind.Number && Integer(value.ToJsonString()) is not null,
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    // A JSON number's value when it is a whole number, saturated far outside every bound;
    // null when it has a fractional part.
    private static BigInteger? Integer(string text)
    {
        var match = Regex.Match(text, @"\A(-?)([0-9]+)(?:\.([0-9]+))?(?:[eE]([+-]?[0-9]+))?\z");
        Assert.True(match.Success, text);
        var digits = match.Groups[2].Value + match.Groups[3].Value;
        var scale = BigInteger.Parse(match.Groups[4].Success ? match.Groups[4].Value : "0", CultureInfo.InvariantCulture) -
            match.Groups[3].Value.Length;
        var significand = BigInteger.Parse(digits, CultureInfo.InvariantCulture);
        if (significand.IsZero)
        {
            return BigInteger.Zero;
        }

        while (scale < 0 && significand % 10 == 0)
        {
            significand /= 10;
            scale++;
        }

        if (scale < 0)
        {
            return null;
        }

        var magnitude = scale > 40 ? BigInteger.Pow(10, 60) : significand * BigInteger.Pow(10, (int)scale);
        return match.Groups[1].Value == "-" ? -magnitude : magnitude;
    }

    // An ECMAScript pattern without flags: ^ and $ match only at the ends of the input.
    private static Regex EcmaScriptPattern(string pattern)
    {
        var translated = new StringBuilder();
        var inClass = false;
        for (var index = 0; index < pattern.Length; index++)
        {
            var character = pattern[index];
            if (character == '\\')
            {
                translated.Append(character).Append(pattern[++index]);
                continue;
            }

            inClass = character switch
            {
                '[' => true,
                ']' => false,
                _ => inClass
            };
            translated.Append(!inClass && character == '^' ? @"\A" : !inClass && character == '$' ? @"\z" : character.ToString());
        }

        return new Regex(translated.ToString(), RegexOptions.CultureInvariant);
    }
}
