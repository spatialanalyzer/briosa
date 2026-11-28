using System.Text.Json;
using System.Text.Json.Nodes;

namespace Briosa.Cli.Engine;

/// <summary>
/// Keeps the free text that the server or SpatialAnalyzer supplied out of a call's
/// envelope, for a caller that asked to keep its result local (the MCP server's
/// <c>keep_result_local</c>). The text goes into the result file with the result, under
/// <c>server_text</c>, keyed by where it stood in the envelope; when no result file can
/// hold it, it is dropped. It never comes back in the envelope. The CLI never asks for
/// this, so its envelope is unchanged.
/// <para>
/// Withheld, set to null in the envelope: the server's identity claims
/// (<c>server.briosa_version</c>, <c>source_revision</c>, <c>protocol_package</c>,
/// <c>spatial_analyzer_target</c>, <c>interop_fingerprint</c>), the operation's MP step
/// (<c>data.operation.mp_step</c>), every text member of a policy denial
/// (<c>failure.policy_denial</c> and <c>data.operation.policy_denial</c>), the field path
/// of a request validation (<c>failure.request_validation.field_path</c>), and each output
/// row's field name (<c>execution.mp_execution.output_retrievals[].field_name</c>). A
/// diagnostic code the server sent (<c>failure.diagnostic_code</c> of source
/// <c>server</c>, and each output row's <c>diagnostic_code</c>) stays only when it is one
/// of the server's reviewed codes (<see cref="DiagnosticVocabulary"/>); any other is
/// withheld and replaced by <see cref="DiagnosticVocabulary.ServerFallback"/>. A policy
/// denial's flag stays only when it is one of the fixed risk flag names.
/// </para>
/// <para>
/// Everything else in the envelope is the CLI's own: fixed codes, messages, and enum
/// names; numbers; the endpoint and attachment the caller configured; and the operation
/// ID, category, service, RPC, and method, which the CLI checked against the operation ID
/// the caller gave and its own compiled protocol before it sent anything. The result
/// itself is only in the file.
/// </para>
/// </summary>
internal static class ServerText
{
    public const string KeptCode = "server-text-kept-local";
    public const string WithheldCode = "server-text-withheld";

    public const string KeptMessage =
        "keep_result_local is set, so text that the server or SpatialAnalyzer supplied for this envelope is not " +
        "returned: it is in the result file named by data.result_file, under server_text, keyed by where it stood " +
        "here. Those members are null here, and a server diagnostic code that is not a reviewed one reads " +
        "server-diagnostic.";

    public const string WithheldMessage =
        "keep_result_local is set, so text that the server or SpatialAnalyzer supplied for this envelope is not " +
        "returned. No result file this call delivered holds it, so it was dropped. Those members are null here, and a " +
        "server diagnostic code that is not a reviewed one reads server-diagnostic.";

    private static readonly string[] ServerClaims =
        ["briosa_version", "source_revision", "protocol_package", "spatial_analyzer_target", "interop_fingerprint"];

    private static readonly string[] DenialTexts = ["request_option_field", "admission_profile", "caller_admission_profile"];

    private static readonly string[] DenialFlags = ["denied_flag", "caller_denied_flag"];

    /// <summary>
    /// Removes every withheld text from the envelope, and returns it keyed by its place
    /// in the envelope; an empty object when there is none. Running it again finds nothing
    /// more.
    /// </summary>
    public static JsonObject Withhold(BridgeEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var withheld = new JsonObject();
        if (envelope.Server is { } server)
        {
            foreach (var name in ServerClaims)
            {
                Take(server, name, "server." + name, withheld);
            }
        }

        if (envelope.Failure is { } failure)
        {
            if (failure["source"] is JsonValue source && source.TryGetValue<string>(out var origin) && origin == "server")
            {
                Code(failure, "diagnostic_code", "failure.diagnostic_code", withheld);
            }

            Denial(failure["policy_denial"] as JsonObject, "failure.policy_denial", withheld);
            if (failure["request_validation"] is JsonObject validation)
            {
                Take(validation, "field_path", "failure.request_validation.field_path", withheld);
            }
        }

        if (envelope.Execution?["mp_execution"]?["output_retrievals"] is JsonArray rows)
        {
            for (var index = 0; index < rows.Count; index++)
            {
                if (rows[index] is JsonObject row)
                {
                    var place = "execution.mp_execution.output_retrievals[" + index + "]";
                    Take(row, "field_name", place + ".field_name", withheld);
                    Code(row, "diagnostic_code", place + ".diagnostic_code", withheld);
                }
            }
        }

        if (envelope.Data?["operation"] is JsonObject operation)
        {
            Take(operation, "mp_step", "data.operation.mp_step", withheld);
            Denial(operation["policy_denial"] as JsonObject, "data.operation.policy_denial", withheld);
        }

        return withheld;
    }

    /// <summary>
    /// The bytes of a result file that keeps server text: one JSON object with the
    /// result, as the CLI formats it, and the withheld text.
    /// </summary>
    /// <summary>
    /// Takes whatever text is still in the envelope out of it, and says once where the
    /// text went: into the result file, or nowhere.
    /// </summary>
    public static void Finish(BridgeEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (Withhold(envelope).Count > 0)
        {
            envelope.ServerTextWithheld = true;
            envelope.ServerTextKeptInFile = false;
        }

        if (envelope.ServerTextWithheld)
        {
            if (envelope.ServerTextKeptInFile)
            {
                envelope.Warn(KeptCode, KeptMessage);
            }
            else
            {
                envelope.Warn(WithheldCode, WithheldMessage);
            }
        }
    }

    public static string WithResult(string resultJson, JsonObject withheld)
    {
        ArgumentNullException.ThrowIfNull(withheld);
        var document = new JsonObject
        {
            ["result"] = JsonNode.Parse(resultJson),
            ["server_text"] = withheld.DeepClone()
        };
        return document.ToJsonString(FileOptions);
    }

    private static readonly JsonSerializerOptions FileOptions = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static void Denial(JsonObject? denial, string place, JsonObject withheld)
    {
        if (denial is null)
        {
            return;
        }

        foreach (var name in DenialTexts)
        {
            Take(denial, name, place + "." + name, withheld);
        }

        foreach (var name in DenialFlags)
        {
            if (denial[name] is JsonValue value && value.TryGetValue<string>(out var flag) &&
                !ProtocolJson.TryParseRiskFlag(flag, out _))
            {
                Take(denial, name, place + "." + name, withheld);
            }
        }
    }

    // A server diagnostic code: kept when reviewed, otherwise withheld and replaced.
    private static void Code(JsonObject owner, string name, string place, JsonObject withheld)
    {
        if (owner[name] is JsonValue value && value.TryGetValue<string>(out var code) && code.Length > 0 &&
            DiagnosticVocabulary.Printable("server", code) != code)
        {
            withheld[place] = code;
            owner[name] = DiagnosticVocabulary.ServerFallback;
        }
    }

    private static void Take(JsonObject owner, string name, string place, JsonObject withheld)
    {
        if (owner[name] is JsonValue value && value.TryGetValue<string>(out var text))
        {
            withheld[place] = text;
            owner[name] = null;
        }
    }
}
