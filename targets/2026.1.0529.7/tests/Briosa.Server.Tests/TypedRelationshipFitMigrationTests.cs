using Briosa.Server.Operations;
using Briosa.Server.Operations.RelationshipOperations;
using Briosa.Server.Services;
using Briosa.Server.Workers;
using Briosa.Worker.Control;
using Grpc.Core;
using Api = global::Briosa;

namespace Briosa.Server.Tests;

public sealed class TypedRelationshipFitMigrationTests
{
    [Fact]
    public void UncertaintyAndSummaryMapDistinctReferenceKinds()
    {
        var uncertainty = ComputeGeometryRelationshipUncertaintiesOperation.CreateCommand(
            new() { RelationshipName = Item() });
        Assert.Equal("SetCollectionObjectNameArg2", uncertainty.InputArguments[0].SdkBinding);
        Assert.False(uncertainty.InputArguments[1].RequireValue<WorkerBooleanValue>().Value);
        Assert.Throws<RequestFieldViolation>(() => ComputeGeometryRelationshipUncertaintiesOperation.CreateCommand(new()));

        var summary = new Api.GenerateGeometryRelationshipSummaryRequest();
        summary.RelationshipRefList.Add(Item());
        var command = GenerateGeometryRelationshipSummaryOperation.CreateCommand(summary);
        Assert.Equal(WorkerMpValueKind.CollectionItemNameList, command.InputArguments[0].Kind);
        Assert.Equal("Geometry Relationship Summary", command.InputArguments[1].RequireValue<WorkerTextValue>().Value);
        Assert.Throws<RequestFieldViolation>(() => GenerateGeometryRelationshipSummaryOperation.CreateCommand(new()));
    }

    [Fact]
    public void FitPreservesBindingsOutputsAndRequiredLists()
    {
        var request = new Api.DoRelationshipFitRequest
        {
            CollectionContainingRelationships = "Relationships", MotionToAllow = new()
        };
        request.ObjectsToMove.Add(Object("Cloud"));
        request.InstrumentsToMove.Add(new Api.CollectionInstrumentId { CollectionName = "Instruments", InstrumentId = 1 });
        var command = DoRelationshipFitOperation.CreateCommand(request);
        Assert.Equal("Do Relationship Fit", command.StepName);
        Assert.Equal(["SetCollectionNameArg", "SetCollectionObjectNameRefListArg", "SetColInstIdRefListArg",
            "SetStringArg", "SetFitDofOptionsArg", "SetBoolArg",  "SetBoolArg"],
            command.InputArguments.Select(argument => argument.SdkBinding));
        Assert.Equal("Gauss-Newton", command.InputArguments[3].RequireValue<WorkerTextValue>().Value);
        Assert.Equal(["GetTransformArg", "GetWorldTransformArg", "GetWorldTransformArg", "GetDoubleArg"],
            command.OutputArguments.Select(argument => argument.SdkBinding));
        request.InstrumentsToMove.Clear();
        Assert.Throws<RequestFieldViolation>(() => DoRelationshipFitOperation.CreateCommand(request));
    }

    [Fact]
    public void OutlierFilterKeepsTenTypedMetricsAndSigmaDefault()
    {
        var command = FilterGeometryRelationshipOutlierCloudPointsOperation.CreateCommand(
            new() { RelationshipName = Item() });
        Assert.Equal(3d, command.InputArguments[1].RequireValue<WorkerDoubleValue>().Value);
        Assert.Equal(10, command.OutputArguments.Count);
        Assert.Equal("GetIntegerArg", command.OutputArguments[9].SdkBinding);
        Assert.Throws<RequestFieldViolation>(() =>
            FilterGeometryRelationshipOutlierCloudPointsOperation.CreateCommand(new()));
    }

    [Fact]
    public async Task OutlierRetrievalsIdentifyTheSameMetricOnSuccessAndFailure()
    {
        var worker = new RecordingWorker();
        var host = await GrpcTestHost.StartAsync<RelationshipOperationsService>(worker).ConfigureAwait(true);
        await using var hostLifetime = host.ConfigureAwait(true);
        var client = new Api.RelationshipOperations.RelationshipOperationsClient(host.Channel);
        var request = new Api.FilterGeometryRelationshipOutlierCloudPointsRequest { RelationshipName = Item() };
        var result = await client.FilterGeometryRelationshipOutlierCloudPointsAsync(request);
        Assert.Equal(3d, result.Metrics.FirstPassMinimumError);

        worker.Unavailable = "First Pass Minimum Error";
        var failure = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.FilterGeometryRelationshipOutlierCloudPointsAsync(request));
        Assert.Equal(StatusCode.DataLoss, failure.StatusCode);
        var trailer = Assert.Single(failure.Trailers, entry => entry.Key == GrpcOperationOutcomeMapper.ErrorTrailerName);
        var error = Api.OperationError.Parser.ParseFrom(trailer.ValueBytes);
        var rows = error.MpExecution.OutputRetrievals;
        Assert.Equal(10, rows.Count);
        Assert.Equal(result.Execution.OutputRetrievals.Select(row => row.FieldName), rows.Select(row => row.FieldName));
        Assert.Equal("metrics.first_pass_minimum_error",
            Assert.Single(rows, row => row.State == Api.OutputRetrievalState.Failed).FieldName);
        Assert.Equal(2, worker.Commands.Count);
    }

    [Fact]
    public void CollectionFitMapsOptionalEmptyListAndSolverChoice()
    {
        var request = new Api.MoveCollectionsByMinimizingRelationshipsRequest
        {
            MotionToAllow = new(), SolverMode = Api.SolverMode.DirectSearch
        };
        request.RelationshipsToMinimize.Add(Item());
        var command = MoveCollectionsByMinimizingRelationshipsOperation.CreateCommand(request);
        Assert.Empty(command.InputArguments[0].RequireValue<WorkerStringListValue>().Values);
        Assert.Equal("Direct Search", command.InputArguments[2].RequireValue<WorkerTextValue>().Value);
        request.SolverMode = (Api.SolverMode)999;
        Assert.Throws<RequestFieldViolation>(() =>
            MoveCollectionsByMinimizingRelationshipsOperation.CreateCommand(request));
        request.SolverMode = Api.SolverMode.GaussNewton;
        request.RelationshipsToMinimize.Clear();
        Assert.Throws<RequestFieldViolation>(() =>
            MoveCollectionsByMinimizingRelationshipsOperation.CreateCommand(request));
    }
    [Fact]
    public void GeometryExtractionIs2026OnlyAndRequiresTypedGeometry()
    {
        var request = new Api.ExtractGeometryFromPointCloudsRequest
        {
            RelationshipName = Item(), GeometryType = Api.GeometryType.Plane,
            CloudName = Object("Cloud"), BoundingPoints = new()
        };
        request.BoundingPoints.Values.Add(new Api.PointName { CollectionName = "Points", GroupName = "G", TargetName = "P1" });
        request.SeedPoints.Add(new Api.PointName { CollectionName = "Points", GroupName = "G", TargetName = "P2" });
        var command = ExtractGeometryFromPointCloudsOperation.CreateCommand(request);
        Assert.Equal(8, command.InputArguments.Count);
        Assert.Equal(0.1, command.InputArguments[5].RequireValue<WorkerDoubleValue>().Value);
        Assert.Equal(1000, command.InputArguments[7].RequireValue<WorkerIntegerValue>().Value);
        request.GeometryType = (Api.GeometryType)999;
        Assert.Throws<RequestFieldViolation>(() =>
            ExtractGeometryFromPointCloudsOperation.CreateCommand(request));
    }

    [Fact]
    public async Task GeometryExtractionSkipsOnlyAnOmittedBoundary()
    {
        var worker = new RecordingWorker();
        var host = await GrpcTestHost.StartAsync<RelationshipOperationsService>(worker).ConfigureAwait(true);
        await using var hostLifetime = host.ConfigureAwait(true);
        var client = new Api.RelationshipOperations.RelationshipOperationsClient(host.Channel);
        var request = new Api.ExtractGeometryFromPointCloudsRequest
        {
            RelationshipName = Item(),
            GeometryType = Api.GeometryType.Plane,
            CloudName = Object("Cloud"),
            SeedPoints = { new Api.PointName { CollectionName = "Points", GroupName = "Seeds", TargetName = "S" } }
        };

        var unbounded = await client.ExtractGeometryFromPointCloudsAsync(request);
        Assert.Equal(Api.MpExecutionState.Succeeded, unbounded.Execution.State);
        var withoutBoundary = ProductionWorkerAdapterRecorder.Record(Assert.Single(worker.Commands));
        const string seed = "SetPointNameRefListArg(\"Seed Points\", [\"Points::Seeds::S\"])";
        Assert.Equal([seed], withoutBoundary.Where(IsPointList));

        request.BoundingPoints = new();
        request.BoundingPoints.Values.Add(new Api.PointName { CollectionName = "Points", GroupName = "Bounds", TargetName = "B1" });
        request.BoundingPoints.Values.Add(new Api.PointName { CollectionName = "Points", GroupName = "Bounds", TargetName = "B2" });
        var bounded = await client.ExtractGeometryFromPointCloudsAsync(request);
        Assert.Equal(Api.MpExecutionState.Succeeded, bounded.Execution.State);
        Assert.Equal(2, worker.Commands.Count);
        var withBoundary = ProductionWorkerAdapterRecorder.Record(worker.Commands[1]);
        const string bounds = "SetPointNameRefListArg(\"Bounding Points\", [\"Points::Bounds::B1\", \"Points::Bounds::B2\"])";
        Assert.Equal([bounds, seed], withBoundary.Where(IsPointList));
        Assert.Equal(withoutBoundary, withBoundary.Where(call => call != bounds));

        static bool IsPointList(string call) => call.StartsWith("SetPointNameRefListArg(", StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("bounding_points.values", Api.RequestFieldConstraint.NotEmpty)]
    [InlineData("seed_points", Api.RequestFieldConstraint.NotEmpty)]
    [InlineData("geometry_type", Api.RequestFieldConstraint.Required)]
    public async Task GeometryExtractionRejectsInvalidInputsBeforeDispatch(
        string field, Api.RequestFieldConstraint constraint)
    {
        var request = new Api.ExtractGeometryFromPointCloudsRequest
        {
            RelationshipName = Item(), GeometryType = Api.GeometryType.Plane, CloudName = Object("Cloud")
        };
        if (field == "bounding_points.values")
            request.BoundingPoints = new();
        if (field != "seed_points")
            request.SeedPoints.Add(new Api.PointName { CollectionName = "Points", GroupName = "Seeds", TargetName = "S" });
        if (field == "geometry_type")
            request.ClearGeometryType();

        var violation = Assert.Throws<RequestFieldViolation>(() =>
            ExtractGeometryFromPointCloudsOperation.CreateCommand(request));
        Assert.Equal((field, constraint), (violation.FieldPath, violation.Constraint));

        var worker = new RecordingWorker();
        var host = await GrpcTestHost.StartAsync<RelationshipOperationsService>(worker).ConfigureAwait(true);
        await using var hostLifetime = host.ConfigureAwait(true);
        var client = new Api.RelationshipOperations.RelationshipOperationsClient(host.Channel);
        var error = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.ExtractGeometryFromPointCloudsAsync(request));
        Assert.Equal(StatusCode.InvalidArgument, error.StatusCode);
        var detail = Api.OperationError.Parser.ParseFrom(Assert.Single(error.Trailers,
            entry => entry.Key == GrpcOperationOutcomeMapper.ErrorTrailerName).ValueBytes);
        Assert.Equal(Api.ExecutionDisposition.NotStarted, detail.ExecutionDisposition);
        Assert.Equal(new Api.RequestValidationDetails { FieldPath = field, Constraint = constraint }, detail.RequestValidation);
        Assert.Empty(worker.Commands);
    }

    [Fact]
    public async Task GeneratedClientReachesTypedUncertaintyRoute()
    {
        var worker = new RecordingWorker();
        var host = await GrpcTestHost.StartAsync<RelationshipOperationsService>(worker).ConfigureAwait(true);
        await using var hostLifetime = host.ConfigureAwait(true);
        var client = new Api.RelationshipOperations.RelationshipOperationsClient(host.Channel);
        var result = await client.ComputeGeometryRelationshipUncertaintiesAsync(
            new() { RelationshipName = Item() });
        Assert.Equal(Api.MpExecutionState.Succeeded, result.Execution.State);
        Assert.Equal("relationship_operations.compute_geometry_relationship_uncertainties",
            Assert.Single(worker.Commands).OperationId);
        var invalid = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.ComputeGeometryRelationshipUncertaintiesAsync(new()));
        Assert.Equal(StatusCode.InvalidArgument, invalid.StatusCode);
    }

    private static Api.CollectionObjectName Object(string name) =>
        new() { CollectionName = "Objects", ObjectName = name };

    private static Api.CollectionItemName Item() =>
        new() { CollectionName = "Relationships", ItemName = "Fit" };

    private sealed class RecordingWorker : IWorkerCommandExecutor
    {
        public List<WorkerMpCommand> Commands { get; } = [];
        public string? Unavailable { get; set; }

        public Task<WorkerExecutionOutcome> ExecuteAsync(WorkerMpCommand command,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command);
            var outputs = command.OutputArguments.Select<WorkerMpOutputArgument, WorkerMpOutputValue>(
                (argument, index) => argument.Name == Unavailable
                    ? new WorkerUnavailableOutput(argument.Name, argument.Kind)
                    : new WorkerRetrievedOutput(argument.Name, argument.Kind,
                        argument.Kind == WorkerMpValueKind.WholeNumber
                            ? new WorkerIntegerValue(index + 1)
                            : new WorkerDoubleValue(index + 1))).ToArray();
            var execution = new WorkerMpResultAvailable(2, 1, outputs,
                Unavailable == null ? null : "sdk-output-retrieval-failed");
            return Task.FromResult(new WorkerExecutionOutcome(WorkerExecutionStatus.Completed,
                WorkerExecutionDisposition.Completed, execution, null, "completed", 1));
        }
    }
}
