using System.Text.Json;
using System.Text.Json.Nodes;
using Google.Protobuf.Reflection;

namespace Briosa.Cli.Engine;

/// <summary>
/// Keeps the free text that the server or SpatialAnalyzer supplied out of a call's
/// envelope, for a caller that asked to keep its result local (the MCP server's
/// <c>keep_result_local</c>). Every text the server supplied goes into the result file
/// with the result, under <c>server_text</c>, keyed by where it stood in the envelope;
/// when no result file can hold it, it is dropped. In the envelope only what the CLI can
/// verify stays. The CLI never asks for this, so its envelope is unchanged.
/// <para>
/// <b>Stays, because it is verified.</b> A name stays only when it resolves in the
/// operation's own schema, the request and result messages of the method the call
/// named, from the CLI's compiled descriptors: a validation's
/// <c>failure.request_validation.field_path</c> and a denial's
/// <c>request_option_field</c> when every dot-separated segment is, in order, a field
/// of the request message (exactly, case included); an output row's
/// <c>execution.mp_execution.output_retrievals[].field_name</c> when it names a field of
/// the result as the CLI's output rule reads it (a field, a dotted path into one, or the
/// bare name of a field nested in one). A denial's <c>denied_flag</c> stays when it is
/// one of the fixed risk flag names, and its <c>caller_admission_profile</c> and
/// <c>caller_denied_flag</c> only when they equal what this call's own restriction
/// header sent. A server diagnostic code (<c>failure.diagnostic_code</c> of source
/// <c>server</c>, and each output row's <c>diagnostic_code</c>) stays only when it is one
/// of the server's reviewed codes; any other is replaced by
/// <see cref="DiagnosticVocabulary.ServerFallback"/>. Enum values always stay.
/// </para>
/// <para>
/// <b>Withheld, null in the envelope.</b> The server's identity claims
/// (<c>server.briosa_version</c>, <c>source_revision</c>, <c>protocol_package</c>,
/// <c>spatial_analyzer_target</c>, <c>interop_fingerprint</c>), the operation's MP step
/// (<c>data.operation.mp_step</c>), a denial's <c>admission_profile</c>, and any name
/// above that does not resolve or does not match.
/// </para>
/// <para>
/// <b>Stays only when it is exactly a compiled method's.</b> The operation's
/// <c>grpc_service</c>, <c>rpc</c>, and <c>fully_qualified_method</c> from the listing,
/// on every path, refusals included; and <c>transport.method</c>, which is otherwise a
/// discovery method.
/// </para>
/// <para>
/// Everything else in the envelope is the CLI's own: fixed codes, messages, and enum
/// names; numbers; the endpoint and attachment the caller configured; the operation ID,
/// which equals the one the caller gave, and its category, derived from it. The result
/// itself is only in the file.
/// </para>
/// </summary>
internal static class ServerText
{
    public const string KeptCode = "server-text-kept-local";
    public const string WithheldCode = "server-text-withheld";

    public const string KeptMessage =
        "keep_result_local is set, so text that the server or SpatialAnalyzer supplied for this envelope is not " +
        "returned unless it could be verified: it is in the result file named by data.result_file, under " +
        "server_text, keyed by where it stood here. Members that could not be verified are null here, and a server " +
        "diagnostic code that is not a reviewed one reads server-diagnostic.";

    public const string WithheldMessage =
        "keep_result_local is set, so text that the server or SpatialAnalyzer supplied for this envelope is not " +
        "returned unless it could be verified. No result file this call delivered holds it, so it was dropped. " +
        "Members that could not be verified are null here, and a server diagnostic code that is not a reviewed one " +
        "reads server-diagnostic.";

    /// <summary>The guidance of a validation failure whose field path was withheld.</summary>
    public const string WithheldFieldGuidance =
        "The server rejected the request before running it. failure.request_validation gives the constraint the " +
        "request broke; the field path the server gave could not be verified against the operation's schema, so it " +
        "was withheld. Correct the request and send it again.";

    private static readonly string[] ServerClaims =
        ["briosa_version", "source_revision", "protocol_package", "spatial_analyzer_target", "interop_fingerprint"];

    /// <summary>
    /// Removes every text that cannot be verified from the envelope, and returns every
    /// text the server supplied, verified or not, keyed by its place in the envelope.
    /// <paramref name="moved"/> counts the texts removed or replaced. Running it again
    /// removes nothing more.
    /// </summary>
    public static JsonObject Withhold(BridgeEnvelope envelope, out int moved)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var pass = new Pass(Schema.Of(envelope));
        if (envelope.Server is { } server)
        {
            foreach (var name in ServerClaims)
            {
                pass.Take(server, name, "server." + name);
            }
        }

        if (envelope.Failure is { } failure)
        {
            if (failure["source"] is JsonValue source && source.TryGetValue<string>(out var origin) && origin == "server")
            {
                pass.Code(failure, "diagnostic_code", "failure.diagnostic_code");
            }

            pass.Denial(failure["policy_denial"] as JsonObject, "failure.policy_denial");
            if (failure["request_validation"] is JsonObject validation)
            {
                pass.KeepIf(validation, "field_path", "failure.request_validation.field_path", pass.Schema.InRequest);
            }
        }

        if (envelope.Execution?["mp_execution"]?["output_retrievals"] is JsonArray rows)
        {
            for (var index = 0; index < rows.Count; index++)
            {
                if (rows[index] is JsonObject row)
                {
                    var place = "execution.mp_execution.output_retrievals[" + index + "]";
                    pass.KeepIf(row, "field_name", place + ".field_name", pass.Schema.InResult);
                    pass.Code(row, "diagnostic_code", place + ".diagnostic_code");
                }
            }
        }

        if (envelope.Transport is { } transport)
        {
            pass.KeepIf(transport, "method", "transport.method", Schema.IsKnownMethod);
        }

        if (envelope.Data?["operation"] is JsonObject operation)
        {
            pass.Take(operation, "mp_step", "data.operation.mp_step");
            pass.Denial(operation["policy_denial"] as JsonObject, "data.operation.policy_denial");
            // The listing's service, RPC, and method stay only when they are exactly a
            // compiled method's; a refused call can reach here with names that are not.
            pass.KeepIf(operation, "grpc_service", "data.operation.grpc_service", _ => pass.Schema.ExactMethod);
            pass.KeepIf(operation, "rpc", "data.operation.rpc", _ => pass.Schema.ExactMethod);
            pass.KeepIf(operation, "fully_qualified_method", "data.operation.fully_qualified_method",
                _ => pass.Schema.ExactMethod);
        }

        moved = pass.Moved;
        return pass.Recorded;
    }

    /// <summary>
    /// Takes whatever unverified text is still in the envelope out of it, and says once
    /// where the text went: into the result file, or nowhere.
    /// </summary>
    public static void Finish(BridgeEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        Withhold(envelope, out var moved);
        if (moved > 0)
        {
            envelope.ServerTextWithheld = true;
            envelope.ServerTextKeptInFile = false;
        }

        // A validation's guidance says which field the server named, or that it named none;
        // once the path is withheld, it says so instead of describing a path the envelope
        // does not return.
        if (envelope.Failure?["request_validation"] is JsonObject validation && validation["field_path"] is null)
        {
            var index = envelope.Guidance.FindIndex(text =>
                text is MpOutcome.NamedFieldGuidance or MpOutcome.UnnamedFieldGuidance);
            if (index >= 0)
            {
                envelope.Guidance[index] = WithheldFieldGuidance;
            }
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

    /// <summary>
    /// The bytes of a result file that keeps server text: one JSON object with the
    /// result, as the CLI formats it, and every text the server supplied.
    /// </summary>
    public static string WithResult(string resultJson, JsonObject recorded)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        var document = new JsonObject
        {
            ["result"] = JsonNode.Parse(resultJson),
            ["server_text"] = recorded.DeepClone()
        };
        return document.ToJsonString(FileOptions);
    }

    private static readonly JsonSerializerOptions FileOptions = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// The operation's own schema, from the CLI's compiled descriptors, and what this
    /// call's restriction header sent; empty when the call did not get that far.
    /// </summary>
    internal sealed record Schema(MessageDescriptor? Request, MessageDescriptor? Result, string? Profile, string[] Denied,
        bool ExactMethod)
    {
        private static readonly string[] DiscoveryMethods =
            ["/briosa.DiscoveryService/GetServerInfo", "/briosa.DiscoveryService/ListCapabilities"];

        public static Schema Of(BridgeEnvelope envelope)
        {
            var operation = envelope.Data?["operation"];
            var method = Text(operation?["fully_qualified_method"]) is { } name
                ? ProtocolCatalog.Instance.FindMethod(name)
                : null;
            // The method is the operation's only when the listing named it exactly.
            var exact = method is not null &&
                string.Equals(Text(operation?["grpc_service"]), method.Service.FullName, StringComparison.Ordinal) &&
                string.Equals(Text(operation?["rpc"]), method.Name, StringComparison.Ordinal);
            var (profile, denied) = Text(envelope.Execution?["caller_restriction"]) is { } restriction
                ? EvidenceConsistency.ReadRestriction(restriction)
                : (null, []);
            return exact
                ? new Schema(method!.InputType, method.OutputType, profile, denied, true)
                : new Schema(null, null, profile, denied, false);
        }

        /// <summary>A discovery method, or a method of the CLI's compiled protocol.</summary>
        public static bool IsKnownMethod(string name) =>
            DiscoveryMethods.Contains(name, StringComparer.Ordinal) || ProtocolCatalog.Instance.FindMethod(name) is not null;

        private static string? Text(JsonNode? node) =>
            node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

        /// <summary>Every dot-separated segment is, in order, a field of the request message.</summary>
        public bool InRequest(string path)
        {
            if (Request is null || path.Length == 0)
            {
                return false;
            }

            MessageDescriptor? message = Request;
            foreach (var segment in path.Split('.'))
            {
                if (message?.FindFieldByName(segment) is not { } field)
                {
                    return false;
                }

                message = field.FieldType == FieldType.Message ? field.MessageType : null;
            }

            return true;
        }

        /// <summary>The name names an output field of the result message.</summary>
        public bool InResult(string name) => Result is not null && EvidenceConsistency.NamesOutput(name, Result);
    }

    // One pass over an envelope: what it recorded, and how many texts it removed or replaced.
    private sealed class Pass(Schema schema)
    {
        public Schema Schema { get; } = schema;

        public JsonObject Recorded { get; } = new();

        public int Moved { get; private set; }

        public void Denial(JsonObject? denial, string place)
        {
            if (denial is null)
            {
                return;
            }

            KeepIf(denial, "request_option_field", place + ".request_option_field", Schema.InRequest);
            Take(denial, "admission_profile", place + ".admission_profile");
            KeepIf(denial, "caller_admission_profile", place + ".caller_admission_profile",
                profile => Schema.Profile is not null && string.Equals(profile, Schema.Profile, StringComparison.Ordinal));
            KeepIf(denial, "denied_flag", place + ".denied_flag", flag => ProtocolJson.TryParseRiskFlag(flag, out _));
            KeepIf(denial, "caller_denied_flag", place + ".caller_denied_flag",
                flag => Schema.Denied.Contains(flag, StringComparer.Ordinal));
        }

        // A server diagnostic code: kept when reviewed, otherwise replaced. Recorded either way.
        public void Code(JsonObject owner, string name, string place)
        {
            // A code that is present is recorded and checked, even an empty one.
            if (owner[name] is JsonValue value && value.TryGetValue<string>(out var code))
            {
                if (DiagnosticVocabulary.Printable("server", code) == code)
                {
                    Recorded[place] = code;
                    return;
                }

                Recorded[place] = code;
                owner[name] = DiagnosticVocabulary.ServerFallback;
                Moved++;
            }
        }

        // A text that stays when it is verified, and is recorded either way.
        public void KeepIf(JsonObject owner, string name, string place, Func<string, bool> verified)
        {
            if (owner[name] is JsonValue value && value.TryGetValue<string>(out var text))
            {
                if (verified(text))
                {
                    Recorded[place] = text;
                    return;
                }

                Take(owner, name, place);
            }
        }

        public void Take(JsonObject owner, string name, string place)
        {
            if (owner[name] is JsonValue value && value.TryGetValue<string>(out var text))
            {
                Recorded[place] = text;
                owner[name] = null;
                Moved++;
            }
        }
    }
}
