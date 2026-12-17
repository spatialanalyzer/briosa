namespace Briosa.Cli.Tests;

/// <summary>
/// The CLI's public contract as literals, written here independently of the
/// production constants, so a test fails when production drifts from the contract
/// instead of following it.
/// </summary>
internal static class Wire
{
    public const string CallerRestrictionHeader = "briosa-caller-restriction";
    public const string ReadOnlyRestriction = "profile=read-only; deny=interactive_ui";
    public const string OperationErrorTrailer = "briosa-operation-error-bin";
    public const string Target = "2024.1.0508.5";

    /// <summary>The other SpatialAnalyzer release a Briosa server exists for.</summary>
    public const string OtherTarget = "2026.1.0529.7";

    /// <summary>The compatibility major a server must declare, which Server 0.14.0 is the first to declare.</summary>
    public const uint CompatibilityMajor = 4;

    /// <summary>How help, tool descriptions, and guidance name the servers this build works with.</summary>
    public const string ServerVersions = "Server 0.14.0 or later for SA " + Target;

    /// <summary>The diagnostic code of a server that declares any other compatibility major.</summary>
    public const string UnsupportedMajorCode = "server-compatibility-major-unsupported";

    /// <summary>The one guidance entry of a command that refused the server it reached.</summary>
    public const string IncompatibleServerGuidance =
        "The server that answered is not one this CLI works with, so nothing more was sent. This CLI needs " +
        ServerVersions + ". The Briosa.Cli.exe in a server package works with that package's server.";

    public const int MaximumInputBytes = 262_144;
    public const int MaximumDepth = 32;
    public const int MaximumEncodedRequestBytes = 65_536;
    public const int DefaultInlineCap = 65_536;

    public const string RequirednessStatement =
        "This schema lists the exact protobuf field names and the JSON form of each value. It does not " +
        "list all server requirements. Protobuf optional means explicit presence. A field can still be required. " +
        "For paired object and item fields, follow their descriptions. A conflict between the two has no " +
        "single offending field. For a field-specific rejection, see failure.request_validation.";
}

/// <summary>The public diagnostic codes the tests expect, as literals.</summary>
internal static class Codes
{
    public const string TooLarge = "input-too-large";
    public const string TooDeep = "input-too-deep";
    public const string MalformedJson = "input-malformed-json";
    public const string RootNotObject = "input-root-not-object";
    public const string UnknownField = "input-unknown-field";
    public const string FieldNameNotExact = "input-field-name-not-exact";
    public const string DuplicateField = "input-duplicate-field";
    public const string OneofConflict = "input-oneof-conflict";
    public const string Null = "input-null";
    public const string TypeMismatch = "input-type-mismatch";
    public const string NumberForm = "input-number-form";
    public const string OutOfRange = "input-out-of-range";
    public const string EnumNameRequired = "input-enum-name-required";
    public const string UnknownEnumName = "input-unknown-enum-name";
    public const string InvalidString = "input-invalid-string";
    public const string EncodedRequestTooLarge = "request-too-large";

    public const string ResultExecutionMissing = "result-execution-missing";
    public const string ResultExecutionContractViolation = "result-execution-contract-violation";
    public const string ResultOutputUnrelated = "result-output-unrelated";
    public const string ResultOutputMissing = "result-output-missing";
    public const string TrailerMalformed = "operation-error-trailer-malformed";
    public const string ErrorInconsistent = "operation-error-inconsistent";
    public const string ErrorUnrelated = "operation-error-unrelated";
    public const string ErrorEnumUnrecognized = "operation-error-enum-unrecognized";
    public const string SpillPermissionsUnsupported = "spill-permissions-unsupported";
    public const string ClientCancelled = "client-cancelled";
    public const string ClientDeadlineExceeded = "client-deadline-exceeded";
}
