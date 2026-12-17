using Briosa.Server.Operations.InstrumentOperations;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Grpc.Core;
using Api = global::Briosa;

namespace Briosa.Server.Tests;

public sealed class TcpFixtureItemGrpcTests
{
    private static DateTime Deadline => DateTime.UtcNow.AddSeconds(20);
    private static Api.CollectionItemName Fixture() => new()
    {
        CollectionName = "Parts", ItemName = "Fixture", ItemType = Api.ItemType.TcpFixture
    };

    private static Api.CollectionObjectName Legacy() => new()
    {
        CollectionName = "Parts", ObjectName = "Legacy", ObjectType = Api.ObjectType.Plane
    };

    private static Api.OperationError ErrorOf(RpcException exception) =>
        Api.OperationError.Parser.ParseFrom(Assert.Single(exception.Trailers,
            entry => entry.Key == GrpcOperationOutcomeMapper.ErrorTrailerName).ValueBytes);

    private static ScriptedAdapterWorker Worker(string answer, int code = 2)
    {
        var script = new SdkScript { MpResultCode = code };
        script.MethodGetters[("GetObjectNameArg", "Resulting TCP Fixture")] = SdkGetter.Delivers(answer);
        script.MethodGetters[("GetCollectionObjectNameArg", "Resulting TCP Fixture")] = SdkGetter.DeliversBuffers("Parts", "Bare");
        return new(script);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task ConstructDeliversAnItemToAllThreeConsumers(int code)
    {
        var worker = FixtureSequence(code);
        var host = await GrpcTestHost.StartAsync<InstrumentOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var client = new Api.InstrumentOperations.InstrumentOperationsClient(host.Channel);
        var result = await client.ConstructTcpFixtureAsync(new()
        {
            RequestedTcpFixtureItem = Fixture(),
            PointMatchThreshold = 0.25,
            ReplaceExistingTcpFixture = true
        }, deadline: Deadline);

        Assert.Null(result.ResultingTcpFixture);
        var item = result.ResultingTcpFixtureItem;
        Assert.Equal(new Api.CollectionItemName { CollectionName = "Output", ItemName = "New", ItemType = Api.ItemType.TcpFixture }, item);
        Assert.Equal(40, (int)item.ItemType);
        Assert.Equal(code, result.Execution.MpResultCode);
        var row = Assert.Single(result.Execution.OutputRetrievals);
        Assert.Equal("resulting_tcp_fixture_item", row.FieldName);
        Assert.Equal(Api.OutputRetrievalState.Retrieved, row.State);
        Assert.Equal(
            [
                "SetStep(\"Construct TCP Fixture\")",
                "SetCollectionObjectNameArg2(\"Requested TCP Fixture\", \"Parts\", \"Fixture\", \"TCP Fixture\")",
                "SetDoubleArg(\"Point Match Threshold\", 0.25)",
                "SetBoolArg(\"Replace Existing TCP Fixture\", true)",
                "ExecuteStep()", "GetMPStepResult()", "GetObjectNameArg(\"Resulting TCP Fixture\")"
            ], Assert.Single(worker.SdkCalls));

        var added = await client.AddNominalPointToTcpFixtureAsync(new()
        {
            TcpFixtureItem = item, NominalPointLocation = new Api.Vector { X = 1, Y = 2, Z = 3 }
        }, deadline: Deadline);
        var calculated = await client.CalculateTcpFixtureUncertaintiesAsync(new()
        {
            TcpFixtureItem = item,
            TcpInWorking = new Api.Transform { Values = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 } },
            TcpMeasurements = { new Api.PointName { CollectionName = "Parts", GroupName = "G", TargetName = "P" } }
        }, deadline: Deadline);
        var covariance = await client.GetLastSolvedTcpFixtureUncertaintyCovarianceMatrixAsync(
            new() { TcpFixtureItem = item }, deadline: Deadline);

        Assert.Equal(code, added.Execution.MpResultCode);
        Assert.Equal(code, calculated.Execution.MpResultCode);
        Assert.True(calculated.Uncertainties.SolutionValid);
        Assert.Equal(code, covariance.Execution.MpResultCode);
        Assert.Equal(6, covariance.CovarianceMatrix.Row6.Values[5]);
        Assert.Equal(
            [
                "instrument_operations.construct_tcp_fixture",
                "instrument_operations.add_nominal_point_to_tcp_fixture",
                "instrument_operations.calculate_tcp_fixture_uncertainties",
                "instrument_operations.get_last_solved_tcp_fixture_uncertainty_covariance_matrix"
            ], worker.Commands.Select(command => command.OperationId));
        foreach (var calls in worker.SdkCalls.Skip(1))
        {
            Assert.Equal("SetCollectionObjectNameArg2(\"TCP Fixture\", \"Output\", \"New\", \"TCP Fixture\")", calls[1]);
            Assert.Single(calls, call => call == "ExecuteStep()");
        }
    }

    // Script the other operations' replies so the same constructed item passes
    // through all four gRPC routes, control frames and production SDK calls.
    private static ScriptedAdapterWorker FixtureSequence(int code)
    {
        var script = new SdkScript { MpResultCode = code };
        script.MethodGetters[("GetObjectNameArg", "Resulting TCP Fixture")] = SdkGetter.Delivers("Output,New,TCP Fixture,");
        script.MethodGetters[("GetCollectionObjectNameArg", "Resulting TCP Fixture")] = SdkGetter.DeliversBuffers("Parts", "Bare");
        script.Getters["Solution Valid"] = SdkGetter.Delivers(true);
        var identity = Array.CreateInstance(typeof(double), 4, 4);
        for (var index = 0; index < 4; index++)
        {
            identity.SetValue(1d, index, index);
        }

        script.Getters["Refined TCP In Working Frame"] = SdkGetter.Delivers(identity);
        script.Getters["Uncertainties in TCP Fixture Frame"] = SdkGetter.DeliversBuffers(6, new double[6]);
        script.Getters["Uncertainties in Working Frame"] = SdkGetter.DeliversBuffers(6, new double[6]);
        script.Getters["RMS Error"] = SdkGetter.Delivers(0.5);
        script.Getters["MAX Abs Error"] = SdkGetter.Delivers(1d);
        script.Getters["Goodness Of Fit"] = SdkGetter.Delivers(0.8);
        script.Getters["Robustness"] = SdkGetter.Delivers(0.9);
        script.Getters["Result Notes"] = SdkGetter.DeliversList("Fit converged");
        for (var index = 0; index < 6; index++)
        {
            var row = new double[6];
            row[index] = index + 1;
            script.Getters[$"Covar Row {index + 1}"] = SdkGetter.DeliversBuffers(6, row);
        }

        return new(script);
    }

    [Fact]
    public void EveryLegacyObjectKeepsItsSpellingInTheItemDomain()
    {
        var oldTypes = Enum.GetValues<Api.ObjectType>();
        // Enhanced Cloud is reserved on this release.
        Assert.Equal(26, oldTypes.Length);
        Assert.DoesNotContain((Api.ObjectType)5, oldTypes);
        Assert.False(Enum.IsDefined((Api.ItemType)10));
        foreach (var old in oldTypes)
        {
            var request = new Api.ConstructTcpFixtureRequest
            {
                RequestedTcpFixture = new() { CollectionName = "C", ObjectName = "F", ObjectType = old }
            };
            var command = ConstructTcpFixtureOperation.CreateCommand(request);
            var reference = command.InputArguments[0].RequireValue<WorkerCollectionItemNameValue>();
            Assert.Equal(old == Api.ObjectType.Unspecified ? "Any" : old.ToString(), reference.ItemType.ToString());
        }
    }

    [Fact]
    public void ItemSeventeenIsEllipseAndAnOmittedTypeRemainsAny()
    {
        var reference = Fixture();
        reference.ItemType = (Api.ItemType)17;
        Assert.Equal("SetCollectionObjectNameArg2(\"TCP Fixture\", \"Parts\", \"Fixture\", \"Ellipse\")", Setter());
        reference.ClearItemType();
        Assert.Equal("SetCollectionObjectNameArg2(\"TCP Fixture\", \"Parts\", \"Fixture\", \"Any\")", Setter());

        string Setter() => ProductionWorkerAdapterRecorder.Record(
            GetLastSolvedTcpFixtureUncertaintyCovarianceMatrixOperation.CreateCommand(
                new() { TcpFixtureItem = reference }))[1];
    }

    [Fact]
    public async Task ConsumersRefuseConflictingReferencesWithoutDispatch()
    {
        var worker = Worker("Parts,NotUsed,TCP Fixture");
        var host = await GrpcTestHost.StartAsync<InstrumentOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var client = new Api.InstrumentOperations.InstrumentOperationsClient(host.Channel);
        await Refused(client.AddNominalPointToTcpFixtureAsync(new()
        {
            TcpFixtureItem = Fixture(), TcpFixture = Legacy(),
            NominalPointLocation = new Api.Vector { X = 1, Y = 2, Z = 3 }
        }, deadline: Deadline).ResponseAsync);
        await Refused(client.CalculateTcpFixtureUncertaintiesAsync(new()
        {
            TcpFixtureItem = Fixture(), TcpFixture = Legacy(),
            TcpInWorking = new Api.Transform { Values = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 } },
            TcpMeasurements = { new Api.PointName { CollectionName = "Parts", GroupName = "G", TargetName = "P" } }
        }, deadline: Deadline).ResponseAsync);
        await Refused(client.GetLastSolvedTcpFixtureUncertaintyCovarianceMatrixAsync(new()
        {
            TcpFixtureItem = Fixture(), TcpFixture = Legacy()
        }, deadline: Deadline).ResponseAsync);
        Assert.Empty(worker.Commands);

        static async Task Refused(Task response)
        {
            var exception = await Assert.ThrowsAsync<RpcException>(() => response).ConfigureAwait(true);
            Assert.Equal(StatusCode.InvalidArgument, exception.StatusCode);
            var error = ErrorOf(exception);
            Assert.Equal(Api.ExecutionDisposition.NotStarted, error.ExecutionDisposition);
            // Neither reference is invalid on its own.
            Assert.Null(error.RequestValidation);
        }
    }

    [Fact]
    public async Task OriginalObjectFieldKeepsItsOwnNumbersAndOutputRow()
    {
        // Original field 1 contains Parts, Legacy and object 17 (Plane).
        byte[] wire = [10, 17, 10, 5, 80, 97, 114, 116, 115, 18, 6, 76, 101, 103, 97, 99, 121, 24, 17];
        var request = Api.ConstructTcpFixtureRequest.Parser.ParseFrom(wire);
        Assert.Equal(Legacy(), request.RequestedTcpFixture);
        var worker = Worker("Parts,Returned,Plane");
        var host = await GrpcTestHost.StartAsync<InstrumentOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var client = new Api.InstrumentOperations.InstrumentOperationsClient(host.Channel);
        var result = await client.ConstructTcpFixtureAsync(request, deadline: Deadline);
        Assert.Null(result.ResultingTcpFixtureItem);
        Assert.Equal("Returned", result.ResultingTcpFixture.ObjectName);
        Assert.Equal(17, (int)result.ResultingTcpFixture.ObjectType);
        Assert.Equal("resulting_tcp_fixture", Assert.Single(result.Execution.OutputRetrievals).FieldName);
        Assert.Equal("SetCollectionObjectNameArg2(\"Requested TCP Fixture\", \"Parts\", \"Legacy\", \"Plane\")",
            Assert.Single(worker.SdkCalls)[1]);
        Assert.Equal(26, (int)Assert.Single(worker.Commands).InputArguments[0].RequireValue<WorkerCollectionItemNameValue>().ItemType);
    }

    [Fact]
    public async Task LegacyResultCannotMisrepresentAnItemOnlyType()
    {
        var worker = Worker("Parts,Returned,TCP Fixture");
        var host = await GrpcTestHost.StartAsync<InstrumentOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var client = new Api.InstrumentOperations.InstrumentOperationsClient(host.Channel);
        var exception = await Assert.ThrowsAsync<RpcException>(() => client.ConstructTcpFixtureAsync(
            new() { RequestedTcpFixture = Legacy() }, deadline: Deadline).ResponseAsync);
        Assert.Equal(StatusCode.DataLoss, exception.StatusCode);
        var error = ErrorOf(exception);
        Assert.Equal("result-mapping-failed", error.DiagnosticCode);
        Assert.Equal(Api.ExecutionDisposition.Completed, error.ExecutionDisposition);
        Assert.Equal(Api.ReplaySafety.Unsafe, error.ReplaySafety);
        Assert.Equal(Api.ReplayGuidance.DoNotReplay, error.ReplayGuidance);
        Assert.Equal(2, error.MpExecution.MpResultCode);
        var row = Assert.Single(error.MpExecution.OutputRetrievals);
        Assert.Equal("resulting_tcp_fixture", row.FieldName);
        Assert.Equal(Api.OutputRetrievalState.Retrieved, row.State);
        Assert.Single(Assert.Single(worker.SdkCalls), call => call == "ExecuteStep()");
    }

    [Theory]
    [InlineData("Parts,Returned")]
    [InlineData("Parts,Returned,Enhanced Cloud")]
    [InlineData("Parts,Returned,Future Type")]
    [InlineData("Parts,Returned,TCP Fixture,Other")]
    public async Task IncompleteItemIsNotInferredFromTheRequestedFixture(string answer)
    {
        var worker = Worker(answer);
        var host = await GrpcTestHost.StartAsync<InstrumentOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var client = new Api.InstrumentOperations.InstrumentOperationsClient(host.Channel);
        var exception = await Assert.ThrowsAsync<RpcException>(() => client.ConstructTcpFixtureAsync(
            new() { RequestedTcpFixtureItem = Fixture() }, deadline: Deadline).ResponseAsync);
        var error = ErrorOf(exception);
        Assert.Equal(StatusCode.DataLoss, exception.StatusCode);
        Assert.Equal(Api.OperationFailureKind.OutputRetrievalFailure, error.Kind);
        Assert.Equal(Api.ExecutionDisposition.Completed, error.ExecutionDisposition);
        Assert.Equal(Api.ReplayGuidance.DoNotReplay, error.ReplayGuidance);
        Assert.Equal("resulting_tcp_fixture_item", Assert.Single(error.MpExecution.OutputRetrievals).FieldName);
        Assert.Single(Assert.Single(worker.SdkCalls), call => call.StartsWith("Get", StringComparison.Ordinal) &&
            call != "GetMPStepResult()");
    }

    [Fact]
    public async Task ConflictingOrInvalidReferencesAreRefusedBeforeDispatch()
    {
        var worker = Worker("Parts,Returned,TCP Fixture");
        var host = await GrpcTestHost.StartAsync<InstrumentOperationsService>(worker);
        await using var running = host.ConfigureAwait(true);
        var client = new Api.InstrumentOperations.InstrumentOperationsClient(host.Channel);
        foreach (var request in new Api.ConstructTcpFixtureRequest[]
        {
            new(),
            new() { RequestedTcpFixture = Legacy(), RequestedTcpFixtureItem = Fixture() },
            new() { RequestedTcpFixtureItem = new() { ItemName = " " } },
            new() { RequestedTcpFixtureItem = new() { ItemName = "F", ItemType = Api.ItemType.Unspecified } },
            new() { RequestedTcpFixtureItem = new() { ItemName = "F", ItemType = (Api.ItemType)10 } },
            new() { RequestedTcpFixture = new() { ObjectName = "F", ObjectType = (Api.ObjectType)5 } },
            new() { RequestedTcpFixtureItem = new() { ItemName = "F", ItemType = (Api.ItemType)791 } },
            new() { RequestedTcpFixture = new() { ObjectName = "F", ObjectType = (Api.ObjectType)40 } }
        })
        {
            var exception = await Assert.ThrowsAsync<RpcException>(() =>
                client.ConstructTcpFixtureAsync(request, deadline: Deadline).ResponseAsync);
            Assert.Equal(StatusCode.InvalidArgument, exception.StatusCode);
            Assert.Equal(Api.ExecutionDisposition.NotStarted, ErrorOf(exception).ExecutionDisposition);
        }

        Assert.Empty(worker.Commands);
    }
}
