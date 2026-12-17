using Briosa.Cli.Engine;

namespace Briosa.Cli.Tests;

public sealed class TcpFixtureEvidenceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResultAndErrorRowsMustMatchTheRequestEvenWhenTheOtherEncodingIsWellFormed(bool legacy)
    {
        var operation = GenuineResponses.Operation("instrument_operations.construct_tcp_fixture");
        var request = new ConstructTcpFixtureRequest
        {
            RequestedTcpFixtureItem = new() { CollectionName = "C", ItemName = "I", ItemType = ItemType.TcpFixture }
        };
        var result = Assert.IsType<ConstructTcpFixtureResult>(GenuineResponses.Complete(operation, 2).Result);
        var row = Assert.Single(result.Execution.OutputRetrievals);
        var item = result.ResultingTcpFixtureItem;
        var shared = new CollectionObjectName { CollectionName = "C", ObjectName = "O", ObjectType = ObjectType.Plane };
        if (legacy)
        {
            request.RequestedTcpFixture = shared;
            request.RequestedTcpFixtureItem = null;
        }

        var call = operation.Context with { Fixture = SingleNameEvidence.EncodingFor(request) };
        const string itemField = "resulting_tcp_fixture_item";
        const string objectField = "resulting_tcp_fixture";

        void Select(bool asObject)
        {
            row.FieldName = asObject ? objectField : itemField;
            result.ResultingTcpFixture = asObject ? shared : null;
            result.ResultingTcpFixtureItem = asObject ? null : item;
        }

        string? CheckError()
        {
            var failure = GenuineResponses.ResultMappingFailure(operation, operation.ReplaySafety, result.Execution);
            var exception = Assert.IsType<Grpc.Core.RpcException>(failure.Error);
            var error = OperationError.Parser.ParseFrom(Assert.Single(exception.Trailers).ValueBytes);
            return EvidenceConsistency.CheckError(error, exception.StatusCode, call);
        }

        Select(legacy);
        Assert.Null(EvidenceConsistency.CheckResult(result.Execution, call, result));
        Assert.Null(CheckError());
        row.DiagnosticCode = "sdk-output-getter-refused";
        Assert.NotNull(EvidenceConsistency.CheckResult(result.Execution, call, result));
        Assert.NotNull(CheckError());
        row.ClearDiagnosticCode();
        Select(!legacy);
        Assert.NotNull(EvidenceConsistency.CheckResult(result.Execution, call, result));
        Assert.NotNull(CheckError());

        request.RequestedTcpFixtureItem = new();
        request.RequestedTcpFixture = new();
        Assert.Equal(FixtureEncoding.None, SingleNameEvidence.EncodingFor(request));
        Assert.Equal(FixtureEncoding.None, SingleNameEvidence.EncodingFor(new ConstructTcpFixtureRequest()));
    }

    [Fact]
    public void AnIncompleteFixtureIsStillCompletedAndHasOnlyOneOutput()
    {
        var operation = GenuineResponses.Operation("instrument_operations.construct_tcp_fixture");
        var reply = GenuineResponses.FirstOutputFailed(operation);
        var exception = Assert.IsType<Grpc.Core.RpcException>(reply.Error);
        var error = OperationError.Parser.ParseFrom(Assert.Single(exception.Trailers).ValueBytes);
        var row = Assert.Single(error.MpExecution.OutputRetrievals);
        Assert.Equal("resulting_tcp_fixture_item", row.FieldName);

        BridgeOutcome Outcome() => GenuineResponses.Classify(operation, exception.StatusCode, error).Outcome;
        Assert.Equal(BridgeOutcome.OutputsIncomplete, Outcome());
        row.FieldName = "resulting_tcp_fixture";
        Assert.Equal(BridgeOutcome.CompletionEvidenceUnavailable, Outcome());
        row.FieldName = "collection_name";
        Assert.Equal(BridgeOutcome.CompletionEvidenceUnavailable, Outcome());
        row.FieldName = "resulting_tcp_fixture";
        error.MpExecution.OutputRetrievals.Add(row.Clone());
        Assert.Equal(BridgeOutcome.CompletionEvidenceUnavailable, Outcome());
        error.MpExecution.OutputRetrievals.Clear();
        Assert.Equal(BridgeOutcome.CompletionEvidenceUnavailable, Outcome());
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void OnlyTheActualFixtureAndItsOwnSingleRetrievalRowAreAccepted(int code)
    {
        var expected = code == 2 ? BridgeOutcome.Succeeded : BridgeOutcome.PartialSuccess;
        var operation = GenuineResponses.Operation("instrument_operations.construct_tcp_fixture");
        var reply = GenuineResponses.Complete(operation, code);
        var result = Assert.IsType<ConstructTcpFixtureResult>(reply.Result);
        var item = Assert.IsType<CollectionItemName>(result.ResultingTcpFixtureItem);
        var row = Assert.Single(result.Execution.OutputRetrievals);
        Assert.Null(result.ResultingTcpFixture);
        Assert.Equal("resulting_tcp_fixture_item", row.FieldName);
        item.ItemType = ItemType.TcpFixture;
        Assert.Equal(expected, GenuineResponses.Classify(operation, reply).Outcome);

        void Refused() => Assert.Equal(BridgeOutcome.CompletionEvidenceUnavailable,
            GenuineResponses.Classify(operation, reply).Outcome);

        item.ItemType = (ItemType)12345;
        Refused();
        item.ClearItemType();
        Refused();
        item.ItemType = ItemType.TcpFixture;
        row.FieldName = "resulting_tcp_fixture";
        Refused();
        result.ResultingTcpFixture = new() { CollectionName = "L", ObjectName = "F", ObjectType = ObjectType.Plane };
        Refused();
        result.ResultingTcpFixtureItem = null;
        Refused();
        result.Execution.OutputRetrievals.Add(row.Clone());
        Refused();
        result.Execution.OutputRetrievals.RemoveAt(1);
        row.FieldName = "resulting_tcp_fixture_item";
        Refused();
        result.ResultingTcpFixture = null;
        Refused();
    }
}
