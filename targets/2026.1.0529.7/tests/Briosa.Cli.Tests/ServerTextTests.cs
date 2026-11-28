using System.Text.Json.Nodes;
using Briosa.Cli.Engine;

namespace Briosa.Cli.Tests;

/// <summary>
/// With <c>keep_result_local</c>, a name the server supplied stays in the envelope only
/// when it resolves in the operation's own schema, from the CLI's compiled descriptors,
/// or, for the caller fields of a denial, equals what this call's restriction sent.
/// Every text is recorded for the result file, verified or not.
/// </summary>
public sealed class ServerTextTests
{
    public static TheoryData<string, string, bool> Names() => new()
    {
        // kind, value, stays
        { "field_path", "group_name", true },
        { "field_path", "group_name.object_name", true },
        { "field_path", "group_name.object_type", true },
        { "field_path", "point_index", true },
        { "field_path", "", false },
        { "field_path", "Group_name.object_name", false },
        { "field_path", "group_name.Object_name", false },
        { "field_path", "group_name.object_name.extra", false },
        { "field_path", "point_index.value", false },
        { "field_path", "group_name.object-name", false },
        { "field_path", "group_name..object_name", false },
        { "field_path", "group_name.", false },
        { "field_path", ".group_name", false },
        { "field_path", "group name", false },
        { "field_path", "group_name\n", false },
        { "field_path", "zz-sentinel", false },
        { "output", "complete_point_name", true },
        { "output", "point_name_only", true },
        { "output", "complete_point_name.target_name", true },
        { "output", "vector_in_working.x", true },
        { "output", "target_name", true },
        { "output", "", false },
        { "output", "Complete_point_name", false },
        { "output", "complete_point_name.Target_name", false },
        { "output", "complete_point_name.extra", false },
        { "output", "point-name-only", false },
        { "output", "execution", false },
        { "output", "execution.state", false },
        { "output", "complete_point_name..target_name", false },
        { "output", "zz-sentinel", false },
        { "request_option_field", "point_index", true },
        { "request_option_field", "group_name.object_name", true },
        { "request_option_field", "Point_index", false },
        { "request_option_field", "show_results_dialog", false },
        { "caller_admission_profile", "read-only", true },
        { "caller_admission_profile", "Read-only", false },
        { "caller_admission_profile", "read-only ", false },
        { "caller_admission_profile", "standard", false },
        { "caller_denied_flag", "interactive_ui", true },
        { "caller_denied_flag", "filesystem_write", false },
        { "caller_denied_flag", "Interactive_ui", false },
        { "denied_flag", "filesystem_write", true },
        { "denied_flag", "interactive_ui", true },
        { "denied_flag", "zz-flag", false },
        { "admission_profile", "standard", false },
        { "admission_profile", "read-only", false }
    };

    [Theory]
    [MemberData(nameof(Names))]
    public void ANameStaysOnlyWhenItResolvesInTheOperationsOwnSchema(string kind, string value, bool stays)
    {
        var envelope = Envelope(schema: true);
        var (owner, member, place) = Plant(envelope, kind, value);

        var recorded = ServerText.Withhold(envelope, out var moved);

        Assert.Equal(stays ? value : null, owner[member]?.GetValue<string>());
        Assert.Equal(value, recorded[place]!.GetValue<string>());
        Assert.Equal(stays ? 0 : 1, moved);
        Assert.Equal(0, ServerText.Withhold(envelope, out var again).Count(entry => entry.Value is null));
        Assert.Equal(0, again);
    }

    [Theory]
    [InlineData("field_path", "group_name")]
    [InlineData("output", "complete_point_name")]
    [InlineData("request_option_field", "point_index")]
    [InlineData("caller_admission_profile", "read-only")]
    [InlineData("caller_denied_flag", "interactive_ui")]
    public void WithoutTheOperationsSchemaOrRestrictionNothingCanBeVerified(string kind, string value)
    {
        var envelope = Envelope(schema: false);
        var (owner, member, place) = Plant(envelope, kind, value);

        var recorded = ServerText.Withhold(envelope, out var moved);

        Assert.Null(owner[member]);
        Assert.Equal(value, recorded[place]!.GetValue<string>());
        Assert.Equal(1, moved);
    }

    [Fact]
    public void AReviewedCodeStaysAndIsRecordedAndAnyOtherIsReplaced()
    {
        var envelope = Envelope(schema: true);
        envelope.Failure!["diagnostic_code"] = "operation-policy-denied";
        var row = new JsonObject { ["field_name"] = "point_name_only", ["diagnostic_code"] = "zz-row-code" };
        envelope.Execution!["mp_execution"] = new JsonObject { ["output_retrievals"] = new JsonArray(row) };

        var recorded = ServerText.Withhold(envelope, out var moved);

        Assert.Equal("operation-policy-denied", envelope.Failure["diagnostic_code"]!.GetValue<string>());
        Assert.Equal("server-diagnostic", row["diagnostic_code"]!.GetValue<string>());
        Assert.Equal("operation-policy-denied", recorded["failure.diagnostic_code"]!.GetValue<string>());
        Assert.Equal("zz-row-code", recorded["execution.mp_execution.output_retrievals[0].diagnostic_code"]!.GetValue<string>());
        Assert.Equal(1, moved);
    }

    public static TheoryData<string, string, string, bool> Methods() => new()
    {
        // service, rpc, method, stay
        { "briosa.AnalysisOperations", "GetIthPointFromGroup", "/briosa.AnalysisOperations/GetIthPointFromGroup", true },
        { "briosa.AnalysisOperations", "GetIthPointFROMGroup", "/briosa.AnalysisOperations/GetIthPointFROMGroup", false },
        { "briosa.analysisoperations", "GetIthPointFromGroup", "/briosa.analysisoperations/GetIthPointFromGroup", false },
        { "briosa.AnalysisOperations", "GetIthPointFromGroup", "/briosa.AnalysisOperations/GetIthPointFROMGroup", false },
        { "briosa.AnalysisOperations", "zz-sentinel", "/briosa.AnalysisOperations/GetIthPointFromGroup", false }
    };

    [Theory]
    [MemberData(nameof(Methods))]
    public void TheOperationsMethodNamesStayOnlyWhenTheyAreExactlyACompiledMethods(string service, string rpc,
        string method, bool stay)
    {
        var envelope = Envelope(schema: false);
        var operation = new JsonObject { ["grpc_service"] = service, ["rpc"] = rpc, ["fully_qualified_method"] = method };
        envelope.Data = new JsonObject { ["operation"] = operation };

        var recorded = ServerText.Withhold(envelope, out _);

        Assert.Equal(stay ? service : null, operation["grpc_service"]?.GetValue<string>());
        Assert.Equal(stay ? rpc : null, operation["rpc"]?.GetValue<string>());
        Assert.Equal(stay ? method : null, operation["fully_qualified_method"]?.GetValue<string>());
        Assert.Equal(rpc, recorded["data.operation.rpc"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("/briosa.DiscoveryService/GetServerInfo", true)]
    [InlineData("/briosa.DiscoveryService/ListCapabilities", true)]
    [InlineData("/briosa.AnalysisOperations/GetIthPointFromGroup", true)]
    [InlineData("/briosa.AnalysisOperations/GetIthPointFROMGroup", false)]
    [InlineData("/briosa.DiscoveryService/Zz", false)]
    public void TheTransportMethodStaysOnlyWhenItIsAKnownMethod(string method, bool stay)
    {
        var envelope = Envelope(schema: false);
        envelope.Transport = new JsonObject { ["method"] = method, ["status"] = "OK" };

        ServerText.Withhold(envelope, out _);

        Assert.Equal(stay ? method : null, envelope.Transport["method"]?.GetValue<string>());
        Assert.Equal("OK", envelope.Transport["status"]!.GetValue<string>());
    }

    private static BridgeEnvelope Envelope(bool schema)
    {
        var envelope = new BridgeEnvelope("call", BridgeOutcome.NotStarted)
        {
            Failure = new JsonObject { ["source"] = "server", ["diagnostic_code"] = null },
            Execution = new JsonObject()
        };
        if (schema)
        {
            envelope.Data = new JsonObject
            {
                ["operation"] = new JsonObject
                {
                    ["grpc_service"] = "briosa.AnalysisOperations",
                    ["rpc"] = "GetIthPointFromGroup",
                    ["fully_qualified_method"] = CallOutcomeTests.Method
                }
            };
            envelope.Execution["caller_restriction"] = Wire.ReadOnlyRestriction;
        }

        return envelope;
    }

    private static (JsonObject Owner, string Member, string Place) Plant(BridgeEnvelope envelope, string kind, string value)
    {
        switch (kind)
        {
            case "field_path":
                var validation = new JsonObject { ["field_path"] = value };
                envelope.Failure!["request_validation"] = validation;
                return (validation, "field_path", "failure.request_validation.field_path");
            case "output":
                var row = new JsonObject { ["field_name"] = value };
                envelope.Execution!["mp_execution"] = new JsonObject { ["output_retrievals"] = new JsonArray(row) };
                return (row, "field_name", "execution.mp_execution.output_retrievals[0].field_name");
            default:
                var denial = new JsonObject { [kind] = value };
                envelope.Failure!["policy_denial"] = denial;
                return (denial, kind, "failure.policy_denial." + kind);
        }
    }
}
