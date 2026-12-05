using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Briosa.Cli.Engine;

/// <summary>
/// The one result envelope every command returns. Every top-level member is always
/// present, null when it does not apply, so a reader never has to guess between
/// "absent" and "not applicable". The CLI writes it as one line of UTF-8 JSON; the
/// MCP server returns the same object without <c>exit_code</c>.
/// </summary>
internal sealed class BridgeEnvelope
{
    /// <summary>Raised when a member is added, removed, or changes meaning.</summary>
    public const int Version = 1;

    // The envelope is JSON for programs, never embedded in HTML, so HTML-sensitive
    // characters and non-ASCII text stay readable. Quotes, backslashes, and every
    // control character are still escaped, so text from SpatialAnalyzer cannot break
    // out of its string value or add a line.
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public BridgeEnvelope(string command, BridgeOutcome outcome)
    {
        Command = command;
        Outcome = outcome;
    }

    public string Command { get; }

    public BridgeOutcome Outcome { get; set; }

    /// <summary>The normalized loopback endpoint, when one was selected.</summary>
    public string? Endpoint { get; set; }

    /// <summary>The server's identity and compatibility as it reported them, and whether they were verified.</summary>
    public JsonObject? Server { get; set; }

    /// <summary>The gRPC method and canonical status of the last RPC the command depended on.</summary>
    public JsonObject? Transport { get; set; }

    /// <summary>Why the command did not succeed, kept apart from the execution dimensions.</summary>
    public JsonObject? Failure { get; set; }

    /// <summary>For <c>call</c>: what is known about whether and how the MP ran.</summary>
    public JsonObject? Execution { get; set; }

    /// <summary>The command's own payload.</summary>
    public JsonNode? Data { get; set; }

    public List<BridgeNotice> Warnings { get; } = [];

    /// <summary>
    /// Not written: whether this command verified the server in full on its connection,
    /// its identity, target, and compatibility from <c>GetServerInfo</c> and its listing
    /// from <c>ListCapabilities</c>. The MCP session attaches only to such a server.
    /// </summary>
    internal bool ServerVerifiedInFull { get; set; }

    /// <summary>Not written: whether text the server supplied was taken out of this envelope.</summary>
    internal bool ServerTextWithheld { get; set; }

    /// <summary>Not written: whether that text is in the result file this call delivered.</summary>
    internal bool ServerTextKeptInFile { get; set; }

    public List<string> Guidance { get; } = [];

    public JsonObject ToJson(int? exitCode)
    {
        var root = new JsonObject
        {
            ["envelope_version"] = Version,
            ["command"] = Command,
            ["outcome"] = BridgeOutcomes.Name(Outcome)
        };
        if (exitCode is { } code)
        {
            root["exit_code"] = code;
        }

        root["endpoint"] = Endpoint;
        root["server"] = Server;
        root["transport"] = Transport;
        root["failure"] = Failure;
        root["execution"] = Execution;
        root["data"] = Data;
        root["warnings"] = new JsonArray(Warnings.Select(warning => (JsonNode)new JsonObject
        {
            ["code"] = warning.Code,
            ["message"] = warning.Message
        }).ToArray());
        root["guidance"] = new JsonArray(Guidance.Select(text => (JsonNode)text).ToArray());
        return root;
    }

    /// <summary>One line of UTF-8 JSON without a byte order mark, ending in a newline.</summary>
    public byte[] ToUtf8(int? exitCode)
    {
        using var buffer = new MemoryStream();
        Write(ToJson(exitCode), buffer);
        buffer.WriteByte((byte)'\n');
        return buffer.ToArray();
    }

    /// <summary>
    /// A JSON node as the envelope is written: UTF-8 without a byte order mark, on one
    /// line, with quotes, backslashes, and every control character escaped.
    /// </summary>
    public static byte[] Serialize(JsonNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        using var buffer = new MemoryStream();
        Write(node, buffer);
        return buffer.ToArray();
    }

    private static void Write(JsonNode node, Stream destination)
    {
        using var writer = new Utf8JsonWriter(destination, WriterOptions);
        node.WriteTo(writer);
    }

    public void Warn(string code, string message) => Warnings.Add(new BridgeNotice(code, message));

    /// <summary>A value-free one-line summary for standard error.</summary>
    public string Diagnostic()
    {
        var builder = new StringBuilder("briosa-cli: ").Append(BridgeOutcomes.Name(Outcome));
        if (DiagnosticVocabulary.Printable(Failure?["source"]?.GetValue<string>(),
                Failure?["diagnostic_code"]?.GetValue<string>(),
                lifecycle: SdkLifecycleActions.Parse(Command) is not null ||
                    ApplicationLifecycleActions.Parse(Command) is not null) is { } code)
        {
            builder.Append(" (").Append(code).Append(')');
        }

        return builder.ToString();
    }
}

/// <summary>A fixed warning. Its message never contains text from SpatialAnalyzer or the caller.</summary>
internal sealed record BridgeNotice(string Code, string Message);
