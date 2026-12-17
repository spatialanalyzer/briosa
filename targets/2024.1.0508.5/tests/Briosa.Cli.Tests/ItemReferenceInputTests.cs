using System.Text;
using System.Text.Json.Nodes;
using Briosa.Cli.Engine;
using Briosa.Cli.Tests.Mcp;
using Google.Protobuf;

namespace Briosa.Cli.Tests;

public sealed class ItemReferenceInputTests
{
    private const string Operation = "relationship_operations.get_relationship_type";
    private const string Request =
        """{"relationship_item":{"collection_name":"C","item_name":"R","item_type":"ITEM_TYPE_RELATIONSHIP"}}""";

    [Fact]
    public async Task BothToolsDescribeBothEncodingsAndSendOnlyTheRequestedItemOnce()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var result = GenuineResponses.Complete(GenuineResponses.Operation(Operation), 2).Result!;
        server.Reply = _ => FakeReply.Ok(result);
        await using var mcp = McpRun.Start(server.Endpoint);
        await mcp.InitializeAsync();

        const string description = """{"operation_id":"relationship_operations.get_relationship_type"}""";
        var cli = await CliRun.RunAsync(["ops", "describe", Operation, "--endpoint", server.Endpoint]);
        var tool = await mcp.ToolAsync(10, "briosa_describe_operation", description);
        Assert.Equal(0, cli.ExitCode);
        Assert.Equal("succeeded", tool.Outcome);
        var schema = cli.Data["request_schema"]!;
        Assert.True(JsonNode.DeepEquals(schema, tool.Data["request_schema"]));
        var properties = schema["$defs"]!["briosa.GetRelationshipTypeRequest"]!["properties"]!;
        Assert.Equal("#/$defs/briosa.CollectionItemName", properties["relationship_item"]!["$ref"]!.GetValue<string>());
        Assert.Equal("#/$defs/briosa.CollectionObjectName", properties["relationship_name"]!["$ref"]!.GetValue<string>());
        var rule = "Supply exactly one of relationship_name and relationship_item.";
        Assert.Contains(rule, properties["relationship_name"]!["description"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains(rule, properties["relationship_item"]!["description"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Empty(server.MpCalls);

        var call = await CliRun.RunAsync(["call", Operation, "--json", Request, "--endpoint", server.Endpoint]);
        Assert.Equal(0, call.ExitCode);
        Check(Assert.Single(server.MpCalls));
        var query = await mcp.ToolAsync(11, "briosa_query",
            """{"operation_id":"relationship_operations.get_relationship_type","request":""" + Request + "}");
        Assert.Equal("succeeded", query.Outcome);
        Assert.Equal(0, await mcp.CloseAsync());
        Assert.Collection(server.MpCalls, Check, Check);

        static void Check(ReceivedCall sent)
        {
            Assert.Equal("/briosa.RelationshipOperations/GetRelationshipType", sent.Path);
            Assert.Equal(new GetRelationshipTypeRequest
            {
                RelationshipItem = new() { CollectionName = "C", ItemName = "R", ItemType = ItemType.Relationship }
            }.ToByteArray(), sent.Payload);
        }
    }

    [Fact]
    public async Task ARejectedPairNamesTheTwoSchemaFieldsWithoutClaimingAServerField()
    {
        const string request = """{"relationship_name":{"object_name":"Old"},"relationship_item":{"item_name":"New"}}""";
        var op = GenuineResponses.Operation(Operation);
        var failure = GenuineResponses.Validation(op, "request-validation-failed", op.ReplaySafety, null);
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.FromRpcException(failure.Error!);
        await using var mcp = McpRun.Start(server.Endpoint);
        await mcp.InitializeAsync();

        var cli = await CliRun.RunAsync(["call", Operation, "--json", request, "--endpoint", server.Endpoint]);
        var tool = await mcp.ToolAsync(11, "briosa_query",
            """{"operation_id":"relationship_operations.get_relationship_type","keep_result_local":true,"request":""" +
            request + "}");

        Assert.Equal(0, await mcp.CloseAsync());
        Assert.Equal((7, "invalid_request"), (cli.ExitCode, cli.Outcome));
        McpQueryOutcomeTests.AssertResult(tool, "invalid_request", isError: true, doNotRetry: false);
        foreach (var report in new[] { cli.Envelope, tool.Structured })
        {
            Assert.Null(report["failure"]!["request_validation"]);
            Assert.Equal("EXECUTION_DISPOSITION_NOT_STARTED", report["execution"]!["disposition"]!.GetValue<string>());
            Assert.Contains(report["guidance"]!.AsArray(),
                line => line!.GetValue<string>() == "Supply exactly one of relationship_name and relationship_item.");
        }

        Assert.Equal(2, server.MpCalls.Count);
    }

    [Fact]
    public void TheSameEnumNumberHasDifferentMeaningsInTheTwoFields()
    {
        var legacy = Parse("""{"relationship_name":{"object_name":"A","object_type":"OBJECT_TYPE_PLANE"}}""");
        Assert.Null(legacy.RelationshipItem);
        Assert.Equal(ObjectType.Plane, legacy.RelationshipName.ObjectType);
        var typed = Parse("""{"relationship_item":{"item_name":"A","item_type":"ITEM_TYPE_ELLIPSE"}}""");
        Assert.Null(typed.RelationshipName);
        Assert.Equal(ItemType.Ellipse, typed.RelationshipItem.ItemType);
        Assert.Equal(17, (int)typed.RelationshipItem.ItemType);
        Assert.Equal(17, (int)legacy.RelationshipName.ObjectType);

        static GetRelationshipTypeRequest Parse(string request) =>
            Assert.IsType<GetRelationshipTypeRequest>(StrictJsonInput.Parse(
                Encoding.UTF8.GetBytes(request), GetRelationshipTypeRequest.Descriptor).Message);
    }

    [Fact]
    public void ReportEntriesKeepTheirOrderAndOwnTypeIncludingOmission()
    {
        var parsed = StrictJsonInput.Parse("""
            {"report_item":{"item_name":"Report","item_type":"ITEM_TYPE_SA_REPORT"},
             "report_items":[{"item_name":"E","item_type":"ITEM_TYPE_EVENT"},
                             {"item_name":"D","item_type":"ITEM_TYPE_DIMENSION"},
                             {"item_name":"U"}]}
            """u8, AppendItemsToSaReportRequest.Descriptor);
        var request = Assert.IsType<AppendItemsToSaReportRequest>(parsed.Message);
        Assert.Null(request.ReportName);
        Assert.Empty(request.ItemsToReport);
        Assert.Equal(ItemType.SaReport, request.ReportItem.ItemType);
        Assert.Equal(["E", "D", "U"], request.ReportItems.Select(entry => entry.ItemName));
        Assert.Equal(ItemType.Event, request.ReportItems[0].ItemType);
        Assert.Equal(ItemType.Dimension, request.ReportItems[1].ItemType);
        Assert.False(request.ReportItems[2].HasItemType);
    }

    [Theory]
    [InlineData("""{"relationship_item":{"object_name":"A"}}""", InputRejectionCodes.UnknownField)]
    [InlineData("""{"relationship_item":{"item_type":"OBJECT_TYPE_PLANE"}}""", InputRejectionCodes.UnknownEnumName)]
    [InlineData("""{"relationship_name":{"object_type":"ITEM_TYPE_EVENT"}}""", InputRejectionCodes.UnknownEnumName)]
    [InlineData("""{"relationship_item":{"item_type":17}}""", InputRejectionCodes.EnumNameRequired)]
    public void AReferenceCannotUseTheOtherSchemaOrANumber(string json, string code)
    {
        var parsed = StrictJsonInput.Parse(Encoding.UTF8.GetBytes(json), GetRelationshipTypeRequest.Descriptor);
        Assert.Null(parsed.Message);
        Assert.Equal(code, parsed.Rejection?.Code);
    }
}
