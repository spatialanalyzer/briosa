using Briosa.Server.Operations.ConstructionOperations;
using Briosa.Server.Workers;
using Briosa.Worker.Control;
using Grpc.Core;
using Api = global::Briosa;

namespace Briosa.Server.Tests;

/// <summary>
/// Construct Points at Projection on Surfaces - Radial from WCF Axis, from the generated
/// client to the SDK setters. A recording worker keeps the command the service dispatched, and
/// that same command, unchanged, goes through the production worker's SDK adapter against a
/// managed recorder. Nothing here activates COM.
/// <list type="bullet">
/// <item>The public X, Y and Z reach the axis setter as "X Axis", "Y Axis" and "Z Axis".</item>
/// <item>The parallel projection has the same public axis and keeps its own signed names.</item>
/// </list>
/// </summary>
public sealed class RadialProjectionAxisNameGrpcTests
{
    private const string RadialStep = "Construct Points at Projection on Surfaces - Radial from WCF Axis";

    private const string ParallelStep = "Construct Points at Projection on Surfaces - Parallel to WCF Axis";

    private static DateTime Deadline => DateTime.UtcNow.AddSeconds(20);

    [Theory]
    [InlineData(Api.WcfAxis.X, 1, WorkerWcfAxisIdentifierValue.X, "X Axis")]
    [InlineData(Api.WcfAxis.Y, 2, WorkerWcfAxisIdentifierValue.Y, "Y Axis")]
    [InlineData(Api.WcfAxis.Z, 3, WorkerWcfAxisIdentifierValue.Z, "Z Axis")]
    public async Task EachPublicAxisReachesTheSetterByItsUnsignedName(
        Api.WcfAxis axis, int number, WorkerWcfAxisIdentifierValue expected, string text)
    {
        Assert.Equal(number, (int)axis);
        var worker = new RecordingWorker();
        var host = await GrpcTestHost.StartAsync<ConstructionOperationsService>(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        // Every value differs from every other, so no argument can stand in for another.
        var result = await Client(host).ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisAsync(new()
        {
            SurfaceList =
            {
                new Api.CollectionObjectName { CollectionName = "Parts", ObjectName = "Skin", ObjectType = Api.ObjectType.Surface },
                new Api.CollectionObjectName { CollectionName = "Tools", ObjectName = "Plate" }
            },
            PointNames =
            {
                new Api.PointName { CollectionName = "Survey", GroupName = "Nominal", TargetName = "P1" },
                new Api.PointName { CollectionName = "Audit", GroupName = "Measured", TargetName = "P2" }
            },
            GroupNameToContainNewPoints = "Projected",
            PointNamePrefix = "before-",
            PointNameSuffix = "-after",
            Axis = axis
        }, deadline: Deadline);

        Assert.Equal((Api.MpExecutionState.Succeeded, 2), (result.Execution.State, result.Execution.MpResultCode));
        var command = Assert.Single(worker.Commands);
        Assert.Equal("construction_operations.construct_points_at_projection_on_surfaces_radial_from_wcf_axis", command.OperationId);
        Assert.Equal(RadialStep, command.StepName);
        Assert.Equal(
            [
                ("Surface List", WorkerMpValueKind.CollectionObjectNameList, "SetCollectionObjectNameRefListArg"),
                ("Point Names", WorkerMpValueKind.PointNameList, "SetPointNameRefListArg"),
                ("Group Name to Contain New Points", WorkerMpValueKind.Text, "SetStringArg"),
                ("Point Name Prefix", WorkerMpValueKind.Text, "SetStringArg"),
                ("Point Name Suffix", WorkerMpValueKind.Text, "SetStringArg"),
                ("Axis", WorkerMpValueKind.WcfAxisIdentifier, "SetAxisNameArg")
            ],
            command.InputArguments.Select(static input => (input.Name, input.Kind, input.SdkBinding)));
        Assert.Equal(
            [
                new WorkerCollectionObjectNameValue("Parts", "Skin", WorkerObjectTypeValue.Surface),
                new WorkerCollectionObjectNameValue("Tools", "Plate", WorkerObjectTypeValue.Any)
            ],
            command.InputArguments[0].RequireValue<WorkerCollectionObjectNameListValue>().Values);
        Assert.Equal(
            [new WorkerPointNameValue("Survey", "Nominal", "P1"), new WorkerPointNameValue("Audit", "Measured", "P2")],
            command.InputArguments[1].RequireValue<WorkerPointNameListValue>().Values);
        Assert.Equal(["Projected", "before-", "-after"],
            command.InputArguments.Skip(2).Take(3).Select(static input => input.RequireValue<WorkerTextValue>().Value));
        Assert.Equal(expected, command.InputArguments[5].RequireValue<WorkerChoiceValue<WorkerWcfAxisIdentifierValue>>().Value);
        Assert.Empty(command.OutputArguments);

        Assert.Equal(
            [
                $"SetStep(\"{RadialStep}\")",
                "SetCollectionObjectNameRefListArg(\"Surface List\", [\"Parts::Skin::Surface\", \"Tools::Plate::Any\"])",
                "SetPointNameRefListArg(\"Point Names\", [\"Survey::Nominal::P1\", \"Audit::Measured::P2\"])",
                "SetStringArg(\"Group Name to Contain New Points\", \"Projected\")",
                "SetStringArg(\"Point Name Prefix\", \"before-\")",
                "SetStringArg(\"Point Name Suffix\", \"-after\")",
                $"SetAxisNameArg(\"Axis\", \"{text}\")",
                "ExecuteStep()"
            ],
            ProductionWorkerAdapterRecorder.Record(command));
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("", "", "")]
    [InlineData("Projected", null, null)]
    [InlineData(null, "before-", null)]
    [InlineData(null, null, "-after")]
    public async Task EachOptionalNameDefaultsIndependently(string? group, string? prefix, string? suffix)
    {
        var worker = new RecordingWorker();
        var host = await GrpcTestHost.StartAsync<ConstructionOperationsService>(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);
        var request = Valid();
        if (group is not null) request.GroupNameToContainNewPoints = group;
        if (prefix is not null) request.PointNamePrefix = prefix;
        if (suffix is not null) request.PointNameSuffix = suffix;

        Assert.Equal((group is not null, prefix is not null, suffix is not null),
            (request.HasGroupNameToContainNewPoints, request.HasPointNamePrefix, request.HasPointNameSuffix));
        await Client(host).ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisAsync(request, deadline: Deadline);

        Assert.Equal(
            [
                $"SetStep(\"{RadialStep}\")",
                "SetCollectionObjectNameRefListArg(\"Surface List\", [\"Parts::Skin::Any\"])",
                "SetPointNameRefListArg(\"Point Names\", [\"Survey::Nominal::P1\"])",
                $"SetStringArg(\"Group Name to Contain New Points\", \"{group ?? string.Empty}\")",
                $"SetStringArg(\"Point Name Prefix\", \"{prefix ?? string.Empty}\")",
                $"SetStringArg(\"Point Name Suffix\", \"{suffix ?? string.Empty}\")",
                "SetAxisNameArg(\"Axis\", \"Y Axis\")",
                "ExecuteStep()"
            ],
            ProductionWorkerAdapterRecorder.Record(Assert.Single(worker.Commands)));
    }

    [Fact]
    public async Task ACollectionWithAnEmptyObjectNameRemainsASurfaceSelector()
    {
        var worker = new RecordingWorker();
        var host = await GrpcTestHost.StartAsync<ConstructionOperationsService>(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);
        var request = Valid();
        request.SurfaceList[0].ObjectName = string.Empty;

        await Client(host).ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisAsync(request, deadline: Deadline);

        var command = Assert.Single(worker.Commands);
        Assert.Equal(new WorkerCollectionObjectNameValue("Parts", "", WorkerObjectTypeValue.Any),
            Assert.Single(command.InputArguments[0].RequireValue<WorkerCollectionObjectNameListValue>().Values));
        Assert.Equal("SetCollectionObjectNameRefListArg(\"Surface List\", [\"Parts::::Any\"])",
            Assert.Single(ProductionWorkerAdapterRecorder.Record(command),
                static call => call.StartsWith("SetCollectionObjectNameRefListArg(", StringComparison.Ordinal)));
    }

    // An enum that is sent as zero, or as a number this version does not define, is refused as
    // an omitted one is. None may fall back to an axis: the worker's own X is its zero value.
    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(4)]
    [InlineData(int.MaxValue)]
    public async Task AMissingOrUnknownAxisIsRefusedBeforeDispatch(int? axis)
    {
        var request = Valid();
        request.ClearAxis();
        if (axis is { } number)
        {
            request.Axis = (Api.WcfAxis)number;
        }

        Assert.Equal(axis is not null, request.HasAxis);
        await AssertRefused(request, "axis", Api.RequestFieldConstraint.SupportedChoice).ConfigureAwait(true);
    }

    [Fact]
    public async Task AnEmptySurfaceOrPointListIsRefusedBeforeDispatch()
    {
        var noSurface = Valid();
        noSurface.SurfaceList.Clear();
        await AssertRefused(noSurface, "surface_list", Api.RequestFieldConstraint.NotEmpty).ConfigureAwait(true);

        var noPoint = Valid();
        noPoint.PointNames.Clear();
        await AssertRefused(noPoint, "point_names", Api.RequestFieldConstraint.NotEmpty).ConfigureAwait(true);
    }

    [Theory]
    [InlineData(Api.WcfAxis.X, WorkerAxisIdentifierValue.PositiveX, "+X Axis")]
    [InlineData(Api.WcfAxis.Y, WorkerAxisIdentifierValue.PositiveY, "+Y Axis")]
    [InlineData(Api.WcfAxis.Z, WorkerAxisIdentifierValue.PositiveZ, "+Z Axis")]
    public async Task TheParallelProjectionKeepsItsSignedNames(
        Api.WcfAxis axis, WorkerAxisIdentifierValue expected, string text)
    {
        var worker = new RecordingWorker();
        var host = await GrpcTestHost.StartAsync<ConstructionOperationsService>(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        await Client(host).ConstructPointsAtProjectionOnSurfacesParallelToWcfAxisAsync(new()
        {
            SurfaceList = { Surface() },
            PointNames = { Point() },
            Axis = axis
        }, deadline: Deadline);

        var command = Assert.Single(worker.Commands);
        Assert.Equal("construction_operations.construct_points_at_projection_on_surfaces_parallel_to_wcf_axis", command.OperationId);
        Assert.Equal(ParallelStep, command.StepName);
        Assert.Equal(("Axis", WorkerMpValueKind.AxisIdentifier, "SetAxisNameArg"),
            (command.InputArguments[^1].Name, command.InputArguments[^1].Kind, command.InputArguments[^1].SdkBinding));
        Assert.Equal(expected, command.InputArguments[^1].RequireValue<WorkerChoiceValue<WorkerAxisIdentifierValue>>().Value);
        Assert.Equal($"SetAxisNameArg(\"Axis\", \"{text}\")", Assert.Single(ProductionWorkerAdapterRecorder.Record(command),
            static call => call.StartsWith("SetAxisNameArg(", StringComparison.Ordinal)));
    }

    private static async Task AssertRefused(
        Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest request, string field, Api.RequestFieldConstraint constraint)
    {
        var worker = new RecordingWorker();
        var host = await GrpcTestHost.StartAsync<ConstructionOperationsService>(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        var refusal = await Assert.ThrowsAsync<RpcException>(() =>
            Client(host).ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisAsync(request, deadline: Deadline).ResponseAsync)
            .ConfigureAwait(true);

        Assert.Equal(StatusCode.InvalidArgument, refusal.StatusCode);
        var error = Api.OperationError.Parser.ParseFrom(
            Assert.Single(refusal.Trailers, static entry => entry.Key == "briosa-operation-error-bin").ValueBytes);
        Assert.Equal(new Api.RequestValidationDetails { FieldPath = field, Constraint = constraint }, error.RequestValidation);
        Assert.Equal(Api.ExecutionDisposition.NotStarted, error.ExecutionDisposition);
        Assert.Empty(worker.Commands);
    }

    private static Api.ConstructionOperations.ConstructionOperationsClient Client(GrpcTestHost host) => new(host.Channel);

    private static Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest Valid() =>
        new() { SurfaceList = { Surface() }, PointNames = { Point() }, Axis = Api.WcfAxis.Y };

    private static Api.CollectionObjectName Surface() => new() { CollectionName = "Parts", ObjectName = "Skin" };

    private static Api.PointName Point() => new() { CollectionName = "Survey", GroupName = "Nominal", TargetName = "P1" };

    private sealed class RecordingWorker : IWorkerCommandExecutor
    {
        public List<WorkerMpCommand> Commands { get; } = [];

        public Task<WorkerExecutionOutcome> ExecuteAsync(WorkerMpCommand command, CancellationToken cancellationToken = default)
        {
            Commands.Add(command);
            var result = WorkerMpExecutionResult.FromEvidence(true, true, true, 2, 1, [], "completed");
            return Task.FromResult(new WorkerExecutionOutcome(WorkerExecutionStatus.Completed,
                WorkerExecutionDisposition.Completed, result, null, "completed", 1));
        }
    }
}
