using Briosa.Server.Operations;
using Briosa.Server.Operations.CloudAndMeshOperations;
using Briosa.Server.Services;
using Briosa.Server.Workers;
using Briosa.Worker.Control;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Api = global::Briosa;

namespace Briosa.Server.Tests;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Tests retain xUnit synchronization behavior.")]
public sealed class TypedCloudProcessingTests
{
    private static readonly string[] DestructiveRiskFlags = ["destructive"];
    private static bool HasTargetOnlyVectorGroupFilterArgument =>
        string.Equals(SpatialAnalyzerApi.TargetVersion, "2026.1.0529.7", StringComparison.Ordinal);

    [Fact]
    public async Task GeneratedClientMapsInspectionFilteringAndMeshGenerationOperations()
    {
        var worker = new CloudProcessingWorker();
        var grpcHost = await GrpcTestHost.StartAsync<CloudAndMeshOperationsService>(worker).ConfigureAwait(true);
        await using var grpcLifetime = grpcHost.ConfigureAwait(true);
        var channel = grpcHost.Channel;
        var client = new Api.CloudAndMeshOperations.CloudAndMeshOperationsClient(channel);
        var options = new CallOptions(deadline: DateTime.UtcNow.AddSeconds(20));
        var cloud = Object("Scans", "CloudA");
        var clouds = new[] { cloud };
        var plane = Object("Geometry", "PlaneA");
        var surface = Object("Geometry", "SurfaceA");
        var group = Object("Results", "GroupA");
        var spline = Object("Geometry", "SplineA");
        var pointA = new Api.PointName { TargetName = "P1" };
        var pointB = new Api.PointName { TargetName = "P2" };

        var raster = await client.RasterScanEdgeInspectionAsync(new()
        {
            CloudNames = { clouds },
            EdgeSurfaceName = surface,
            BSplineEdgeList = { spline },
            PrefixForOutputGroups = group
        }, options);
        await client.NewRasterScanEdgeInspectionAsync(new()
        {
            EdgeCloudNames = { clouds },
            EdgeSurfaceName = surface,
            EdgeBSplineName = spline,
            OutputPrefix = group
        }, options);
        await client.NewRasterScanEdgeInspectionAsync(new()
        {
            EdgeCloudNames = { clouds },
            EdgeSurfaceName = surface,
            EdgeBSplineName = spline,
            OutputPrefix = group,
            IntermediateCalculationResultsFile = new() { Path = "C:\\temp\\inspection.json" }
        }, options);
        await client.FilterCloudsToPlaneAsync(new()
        {
            CloudNames = { clouds }, FilterPlaneName = plane, OutputGroupName = group
        }, options);
        await client.FilterCloudsToGroupAsync(new()
        {
            CloudNames = { clouds }, FilterGroupName = group, OutputGroupName = Object("Results", "ByGroup"),
            OutputType = Api.PointOutputType.CloudPoints
        }, options);
        await client.FilterCloudsToSurfaceAsync(new()
        {
            CloudNames = { clouds }, FilterSurfaceName = surface, OutputGroupName = Object("Results", "BySurface")
        }, options);
        await client.FilterCloudsToBSplinesAsync(new()
        {
            CloudNames = { clouds }, FilterBSplineNames = { spline }, OutputGroupName = Object("Results", "BySpline")
        }, options);
        await client.FilterCloudsToLineSegmentAsync(new()
        {
            CloudNames = { clouds }, FirstLineEndPoint = pointA, SecondLineEndPoint = pointB,
            OutputGroupName = Object("Results", "ByLine")
        }, options);
        await client.FilterCloudsToVectorGroupsResolvePointsAsync(new()
        {
            CloudNames = { clouds }, VectorGroupNames = { Object("Vectors", "VG1") },
            OutputGroupName = Object("Results", "ByVectors")
        }, options);
        await client.RGBCloudPointFilterAsync(new() { CloudsToBeFiltered = { clouds } }, options);
        await client.RGBCloudPointFilterAsync(new()
        {
            FilterName = "Blue Selection",
            CloudsToBeFiltered = { clouds },
            RedEnabled = false,
            RgbFilterOperation = Api.RGBFilterOperation.IncrementallyApplyFilter
        }, options);
        await client.DeleteCloudPointsByRadialDistanceFromPointsAsync(new()
        {
            CloudNames = { clouds }, Points = { pointA }
        }, options);
        await client.GenerateGeneralMeshAsync(new()
        {
            OutputMeshName = Object("Meshes", "MeshA"), CloudsToMesh = { clouds }
        }, options);
        await client.GenerateGeneralMeshAsync(new()
        {
            OutputMeshName = Object("Meshes", "MeshB"), CloudsToMesh = { clouds },
            JsonFile = new() { Path = "C:\\temp\\mesh.json" }
        }, options);

        Assert.Equal("Inspection completed", raster.SummaryResult);
        Assert.Equal(14, worker.Commands.Count);
        Assert.Equal(7, worker.Commands[0].InputArguments.Count);
        Assert.Equal(0, worker.Commands[0].InputArguments[4].RequireValue<WorkerDoubleValue>().Value);
        Assert.Equal(0, worker.Commands[0].InputArguments[5].RequireValue<WorkerIntegerValue>().Value);
        Assert.Equal(0, worker.Commands[0].InputArguments[6].RequireValue<WorkerDoubleValue>().Value);
        Assert.Single(worker.Commands[0].OutputArguments);

        Assert.Equal(10, worker.Commands[1].InputArguments.Count);
        Assert.Equal(0, worker.Commands[1].InputArguments[4].RequireValue<WorkerDoubleValue>().Value);
        Assert.False(worker.Commands[1].InputArguments[8].RequireValue<WorkerBooleanValue>().Value);
        Assert.DoesNotContain(worker.Commands[1].InputArguments,
            argument => argument.Kind == WorkerMpValueKind.FileReference);
        Assert.Equal("C:\\temp\\inspection.json",
            worker.Commands[2].InputArguments[10].RequireValue<WorkerFileReferenceValue>().Path);

        Assert.Equal("Both", worker.Commands[3].InputArguments[4].RequireValue<WorkerChoiceValue<WorkerOffsetDirectionTypeValue>>().Value.ToString());
        Assert.Equal("Points", worker.Commands[3].InputArguments[5].RequireValue<WorkerTextValue>().Value);
        Assert.Equal("Cloud Points", worker.Commands[4].InputArguments[5].RequireValue<WorkerTextValue>().Value);
        Assert.Equal(WorkerObjectTypeValue.BSpline,
            worker.Commands[6].InputArguments[1].RequireValue<WorkerCollectionObjectNameListValue>().Values[0].ObjectType);
        Assert.Equal(WorkerObjectTypeValue.PointGroup,
            worker.Commands[7].InputArguments[3].RequireValue<WorkerCollectionObjectNameValue>().ObjectType);
        Assert.Equal(HasTargetOnlyVectorGroupFilterArgument ? 9 : 8,
            worker.Commands[8].InputArguments.Count);
        if (HasTargetOnlyVectorGroupFilterArgument)
            Assert.False(worker.Commands[8].InputArguments[8].RequireValue<WorkerBooleanValue>().Value);

        var rgb = worker.Commands[9];
        Assert.Equal(23, rgb.InputArguments.Count);
        Assert.Equal("Default Filter", rgb.InputArguments[0].RequireValue<WorkerTextValue>().Value);
        Assert.True(rgb.InputArguments[2].RequireValue<WorkerBooleanValue>().Value);
        Assert.Equal(255, rgb.InputArguments[4].RequireValue<WorkerIntegerValue>().Value);
        Assert.Equal("Reset and Apply Filter", rgb.InputArguments[22].RequireValue<WorkerTextValue>().Value);
        Assert.Equal("Blue Selection", worker.Commands[10].InputArguments[0].RequireValue<WorkerTextValue>().Value);
        Assert.False(worker.Commands[10].InputArguments[2].RequireValue<WorkerBooleanValue>().Value);
        Assert.Equal("Incrementally Apply Filter", worker.Commands[10].InputArguments[22].RequireValue<WorkerTextValue>().Value);

        Assert.Equal(0, worker.Commands[11].InputArguments[2].RequireValue<WorkerDoubleValue>().Value);
        Assert.False(worker.Commands[11].InputArguments[3].RequireValue<WorkerBooleanValue>().Value);
        Assert.Equal(6, worker.Commands[12].InputArguments.Count);
        Assert.True(worker.Commands[12].InputArguments[4].RequireValue<WorkerBooleanValue>().Value);
        Assert.True(worker.Commands[12].InputArguments[5].RequireValue<WorkerBooleanValue>().Value);
        Assert.Equal("C:\\temp\\mesh.json", worker.Commands[13].InputArguments[6].RequireValue<WorkerTextValue>().Value);
    }

    [Fact]
    public async Task MissingRequiredReferencesAndUnsupportedFilterEnumsAreRejected()
    {
        var worker = new CloudProcessingWorker();
        var grpcHost = await GrpcTestHost.StartAsync<CloudAndMeshOperationsService>(worker).ConfigureAwait(true);
        await using var grpcLifetime = grpcHost.ConfigureAwait(true);
        var channel = grpcHost.Channel;
        var client = new Api.CloudAndMeshOperations.CloudAndMeshOperationsClient(channel);
        var options = new CallOptions(deadline: DateTime.UtcNow.AddSeconds(20));
        var cloud = Object("Scans", "CloudA");

        await AssertInvalid(() => client.RasterScanEdgeInspectionAsync(new(), options).ResponseAsync);
        await AssertInvalid(() => client.FilterCloudsToPlaneAsync(new()
        {
            CloudNames = { cloud }, FilterPlaneName = Object("Geometry", "P"), OutputGroupName = Object("Results", "G"),
            OutputType = Api.PointOutputType.Unspecified
        }, options).ResponseAsync);
        await AssertInvalid(() => client.FilterCloudsToPlaneAsync(new()
        {
            CloudNames = { cloud }, FilterPlaneName = Object("Geometry", "P"), OutputGroupName = Object("Results", "G"),
            AllowableOffsetDirection = (Api.OffsetDirectionType)99
        }, options).ResponseAsync);
        await AssertInvalid(() => client.RGBCloudPointFilterAsync(new(), options).ResponseAsync);
        await AssertInvalid(() => client.RGBCloudPointFilterAsync(new()
        {
            CloudsToBeFiltered = { cloud }, RgbFilterOperation = Api.RGBFilterOperation.Unspecified
        }, options).ResponseAsync);
        await AssertInvalid(() => client.DeleteCloudPointsByRadialDistanceFromPointsAsync(new()
        {
            CloudNames = { cloud }
        }, options).ResponseAsync);
        await AssertInvalid(() => client.GenerateGeneralMeshAsync(new()
        {
            OutputMeshName = Object("Meshes", "M")
        }, options).ResponseAsync);
        Assert.Empty(worker.Commands);
    }

    // Each omitted size sends its documented default (0.05 and 0.25) on its own,
    // and an explicit zero is still sent as zero.
    [Fact]
    public async Task GeneralMeshSendsEachOmittedSizeAsItsDefaultAndKeepsAnExplicitZero()
    {
        var worker = new CloudProcessingWorker();
        var grpcHost = await GrpcTestHost.StartAsync<CloudAndMeshOperationsService>(worker).ConfigureAwait(true);
        await using var grpcLifetime = grpcHost.ConfigureAwait(true);
        var client = new Api.CloudAndMeshOperations.CloudAndMeshOperationsClient(grpcHost.Channel);
        var options = new CallOptions(deadline: DateTime.UtcNow.AddSeconds(20));
        Api.GenerateGeneralMeshRequest Mesh() => new()
        {
            OutputMeshName = Object("Meshes", "MeshA"), CloudsToMesh = { Object("Scans", "CloudA") }
        };

        await client.GenerateGeneralMeshAsync(Mesh(), options);
        var triangleOnly = Mesh();
        triangleOnly.MaximumTriangleSize = 0.5;
        await client.GenerateGeneralMeshAsync(triangleOnly, options);
        var holeOnly = Mesh();
        holeOnly.SmallestHoleDiameter = 1.5;
        await client.GenerateGeneralMeshAsync(holeOnly, options);
        triangleOnly.MaximumTriangleSize = 0;
        await client.GenerateGeneralMeshAsync(triangleOnly, options);
        holeOnly.SmallestHoleDiameter = 0;
        await client.GenerateGeneralMeshAsync(holeOnly, options);
        var both = Mesh();
        both.MaximumTriangleSize = 0.75;
        both.SmallestHoleDiameter = 2.5;
        await client.GenerateGeneralMeshAsync(both, options);
        var zeros = Mesh();
        zeros.MaximumTriangleSize = 0;
        zeros.SmallestHoleDiameter = 0;
        await client.GenerateGeneralMeshAsync(zeros, options);

        Assert.Equal(
            [(0.05, 0.25), (0.5, 0.25), (0.05, 1.5), (0d, 0.25), (0.05, 0d), (0.75, 2.5), (0d, 0d)],
            worker.Commands.Select(command => (MeshSize(command, "Maximum Triangle Size"),
                MeshSize(command, "Smallest Hole Diameter"))));
    }

    // The JSON file argument is a plain string, so an embedded file cannot be sent.
    // Such a request fails validation before dispatch and names the field; an external
    // file, with embedded_file false or unset, is still sent as its path.
    [Theory]
    [InlineData("mesh.json")]
    [InlineData("")]
    [InlineData(null)]
    public async Task GeneralMeshRejectsAnEmbeddedJsonFileBeforeDispatchAndSendsAnExternalOne(string? path)
    {
        var worker = new CloudProcessingWorker();
        var grpcHost = await GrpcTestHost.StartAsync<CloudAndMeshOperationsService>(worker).ConfigureAwait(true);
        await using var grpcLifetime = grpcHost.ConfigureAwait(true);
        var client = new Api.CloudAndMeshOperations.CloudAndMeshOperationsClient(grpcHost.Channel);
        var options = new CallOptions(deadline: DateTime.UtcNow.AddSeconds(20));
        Api.GenerateGeneralMeshRequest Mesh(Api.FileReference jsonFile) => new()
        {
            OutputMeshName = Object("Meshes", "MeshA"), CloudsToMesh = { Object("Scans", "CloudA") },
            JsonFile = jsonFile
        };

        var embedded = new Api.FileReference { EmbeddedFile = true };
        if (path is not null) embedded.Path = path;
        var exception = await Assert.ThrowsAsync<RpcException>(() => client.GenerateGeneralMeshAsync(
            Mesh(embedded), options).ResponseAsync);

        Assert.Empty(worker.Commands);
        Assert.Equal(StatusCode.InvalidArgument, exception.StatusCode);
        Assert.Equal("The request is invalid.", exception.Status.Detail);
        var trailer = Assert.Single(exception.Trailers, entry => entry.Key == GrpcOperationOutcomeMapper.ErrorTrailerName);
        var operation = GenerateGeneralMeshOperation.Descriptor;
        Assert.Equal(new Api.OperationError
        {
            OperationId = operation.OperationId,
            Kind = Api.OperationFailureKind.Validation,
            DiagnosticCode = "request-validation-failed",
            WorkerGeneration = 0,
            ExecutionDisposition = Api.ExecutionDisposition.NotStarted,
            RecoveryGuidance = Api.RecoveryGuidance.None,
            ReplayGuidance = Api.ReplayGuidance.DoNotReplay,
            ReplaySafety = operation.ReplaySafety,
            RequestValidation = new()
            {
                FieldPath = "json_file.embedded_file",
                Constraint = Api.RequestFieldConstraint.SupportedChoice
            }
        }, Api.OperationError.Parser.ParseFrom(trailer.ValueBytes));
        // The trailer is the failure sent without detail, followed by the detail alone.
        var withoutDetail = Assert.Single(GrpcOperationOutcomeMapper.CreateValidationFailure(
            operation.OperationId, "request-validation-failed", replaySafety: operation.ReplaySafety).Trailers).ValueBytes;
        Assert.Equal(withoutDetail, trailer.ValueBytes[..withoutDetail.Length]);

        await client.GenerateGeneralMeshAsync(Mesh(new() { Path = "mesh.json", EmbeddedFile = false }), options);
        await client.GenerateGeneralMeshAsync(Mesh(new() { Path = "mesh.json" }), options);

        Assert.Equal(2, worker.Commands.Count);
        Assert.All(worker.Commands, command =>
        {
            var jsonFile = Assert.Single(command.InputArguments, argument => argument.Name == "JSON File(optional)");
            Assert.Equal(WorkerMpValueKind.Text, jsonFile.Kind);
            Assert.Equal("SetStringArg", jsonFile.SdkBinding);
            Assert.Equal("mesh.json", jsonFile.RequireValue<WorkerTextValue>().Value);
        });
    }

    [Fact]
    public void ProcessingOperationsAreTypedAndCloudPointDeletionIsMarkedDestructive()
    {
        var operations = new[]
        {
            RasterScanEdgeInspectionOperation.Descriptor,
            NewRasterScanEdgeInspectionOperation.Descriptor,
            FilterCloudsToPlaneOperation.Descriptor,
            FilterCloudsToGroupOperation.Descriptor,
            FilterCloudsToSurfaceOperation.Descriptor,
            FilterCloudsToBSplinesOperation.Descriptor,
            FilterCloudsToLineSegmentOperation.Descriptor,
            FilterCloudsToVectorGroupsResolvePointsOperation.Descriptor,
            RGBCloudPointFilterOperation.Descriptor,
            DeleteCloudPointsByRadialDistanceFromPointsOperation.Descriptor,
            GenerateGeneralMeshOperation.Descriptor
        };

        foreach (var operation in operations)
        {
            Assert.Single(SpatialAnalyzerApi.Operations, candidate => candidate.OperationId == operation.OperationId);
            Assert.Equal(Api.OperationExecutionScope.GlobalStateMutation, operation.ExecutionScope);
            Assert.Equal(Api.ReplaySafety.Unsafe, operation.ReplaySafety);
        }

        Assert.Equal(DestructiveRiskFlags, DeleteCloudPointsByRadialDistanceFromPointsOperation.Descriptor.RiskFlags);
    }



    private static async Task AssertInvalid(Func<Task> action)
    {
        var exception = await Assert.ThrowsAsync<RpcException>(action).ConfigureAwait(false);
        Assert.Equal(StatusCode.InvalidArgument, exception.StatusCode);
    }

    // The size the command sends with the exact setter, by MP argument name.
    private static double MeshSize(WorkerMpCommand command, string name)
    {
        var size = Assert.Single(command.InputArguments, argument => argument.Name == name);
        Assert.Equal(WorkerMpValueKind.FloatingPoint, size.Kind);
        Assert.Equal("SetDoubleArg", size.SdkBinding);
        return size.RequireValue<WorkerDoubleValue>().Value;
    }

    private static Api.CollectionObjectName Object(string collection, string name) => new()
    {
        CollectionName = collection,
        ObjectName = name
    };

    private sealed class CloudProcessingWorker : IWorkerCommandExecutor
    {
        public List<WorkerMpCommand> Commands { get; } = [];

        public Task<WorkerExecutionOutcome> ExecuteAsync(WorkerMpCommand command,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command);
            WorkerMpOutputValue[] outputs = command.OperationId is
                "cloud_and_mesh_operations.raster_scan_edge_inspection" or
                "cloud_and_mesh_operations.new_raster_scan_edge_inspection"
                ? [new WorkerRetrievedOutput("Summary Result", WorkerMpValueKind.Text, new WorkerTextValue("Inspection completed"))]
                : [];
            var execution = WorkerMpExecutionResult.FromEvidence(true, true, true, 2, 1, outputs, "completed");
            return Task.FromResult(new WorkerExecutionOutcome(WorkerExecutionStatus.Completed,
                WorkerExecutionDisposition.Completed, execution, null, "completed", 1));
        }
    }
}
