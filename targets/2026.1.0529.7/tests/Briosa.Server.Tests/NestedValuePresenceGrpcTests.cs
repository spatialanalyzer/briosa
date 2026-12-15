using Briosa.Server.Operations;
using Briosa.Server.Operations.ConstructionOperations;
using Briosa.Server.Operations.InstrumentOperations;
using Briosa.Server.Operations.RelationshipOperations;
using Briosa.Server.Operations.RobotOperations;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Api = global::Briosa;

namespace Briosa.Server.Tests;

/// <summary>
/// Through the real gRPC pipeline, an unset member of a nested value fails with
/// InvalidArgument, names the member, reports that nothing started, and reaches no
/// worker (#561). The same requests with the member present, even as 0 or false, are
/// dispatched once with the values as sent.
/// </summary>
public sealed class NestedValuePresenceGrpcTests
{
    public static TheoryData<string> Rejected() => [.. RejectedRequests().Keys];

    [Theory]
    [MemberData(nameof(Rejected))]
    public Task AnUnsetMemberFailsBeforeDispatchAndNamesItsPath(string name) =>
        AssertRejectedAsync(RejectedRequests()[name]);

    [Theory]
    [InlineData("x")]
    [InlineData("y")]
    [InlineData("z")]
    public Task MissingCoordinateNamesTheAxis(string axis)
    {
        var coordinates = new Api.Vector { X = 0, Y = 1.5, Z = 1.5 };
        Api.Vector.Descriptor.FindFieldByName(axis).Accessor.Clear(coordinates);
        return AssertRejectedAsync(new(ConstructPointInWorkingCoordinatesOperation.Descriptor,
            channel => Construction(channel).ConstructPointInWorkingCoordinatesAsync(new()
            {
                PointName = new() { TargetName = "P" },
                WorkingCoordinates = coordinates
            }).ResponseAsync,
            $"working_coordinates.{axis}", Api.RequestFieldConstraint.Required));
    }

    [Theory]
    [InlineData("surface_inclusion_proximity")]
    [InlineData("edge_exclusion_proximity")]
    [InlineData("planar_inclusion_proximity")]
    [InlineData("planar_exclusion_proximity")]
    [InlineData("radial_inclusion_proximity")]
    [InlineData("geometry_extraction_tolerance")]
    [InlineData("surface_proximity_mode")]
    [InlineData("planar_proximity_mode")]
    [InlineData("radial_proximity_mode")]
    [InlineData("project_to_plane")]
    [InlineData("assert_plane_boundaries")]
    public Task MissingProximitySettingNamesTheMember(string member)
    {
        var settings = Proximity(value =>
            Api.FilterProximitySettings.Descriptor.FindFieldByName(member).Accessor.Clear(value));
        return AssertRejectedAsync(new(AutoFilterPointsToNominalGeometry3DOperation.Descriptor,
            channel => Relationship(channel).AutoFilterPointsToNominalGeometry3DAsync(AutoFilter(settings)).ResponseAsync,
            $"filter_proximity_settings_3d.{member}", Api.RequestFieldConstraint.Required));
    }

    private static async Task AssertRejectedAsync(Case rejected)
    {
        var (operation, call, path, constraint) = rejected;
        var worker = new RecordingWorker();
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        var exception = await Assert.ThrowsAsync<RpcException>(() => call(host.Channel)).ConfigureAwait(true);

        Assert.Empty(worker.Commands);
        Assert.Equal(StatusCode.InvalidArgument, exception.StatusCode);
        Assert.Equal("The request is invalid.", exception.Status.Detail);
        var trailer = Assert.Single(exception.Trailers, entry => entry.Key == GrpcOperationOutcomeMapper.ErrorTrailerName);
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
            RequestValidation = new() { FieldPath = path, Constraint = constraint }
        }, Api.OperationError.Parser.ParseFrom(trailer.ValueBytes));
    }

    [Fact]
    public async Task PresentZeroFalseAndUnitScaleAreDispatchedAsSent()
    {
        var worker = new RecordingWorker();
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        await Construction(host.Channel).ConstructPointInWorkingCoordinatesAsync(new()
        {
            PointName = new() { TargetName = "P" },
            WorkingCoordinates = new() { X = 0, Y = 0, Z = 0 }
        }).ResponseAsync.ConfigureAwait(true);
        Assert.Equal(new WorkerVectorValue(0, 0, 0), Sent<WorkerVectorValue>(worker));

        await Instrument(host.Channel).TransformInstrumentByDeltaAsync(new()
        {
            Instrument = new() { CollectionName = "A", InstrumentId = 0 },
            DeltaTransform = new() { Transform = Identity(), ScaleFactor = 1 }
        }).ResponseAsync.ConfigureAwait(true);
        Assert.Equal(new WorkerCollectionInstrumentIdValue("A", 0), Sent<WorkerCollectionInstrumentIdValue>(worker));
        Assert.Equal(1d, Sent<WorkerWorldTransformValue>(worker).ScaleFactor);

        await Instrument(host.Channel).TransformMultipleInstrumentsByDeltaAsync(new()
        {
            Instruments = { Instrument("A", 0), Instrument("B", 0) },
            DeltaTransform = new() { Transform = Identity(), ScaleFactor = 0 }
        }).ResponseAsync.ConfigureAwait(true);
        Assert.Equal(
            [new WorkerCollectionInstrumentIdValue("A", 0), new WorkerCollectionInstrumentIdValue("B", 0)],
            Sent<WorkerCollectionInstrumentIdListValue>(worker).Values);
        Assert.Equal(0d, Sent<WorkerWorldTransformValue>(worker).ScaleFactor);

        await Robot(host.Channel).DeleteRobotMachineAsync(new()
        {
            MachineId = new() { CollectionName = "Robot", MachineId = 0 }
        }).ResponseAsync.ConfigureAwait(true);
        Assert.Equal(new WorkerCollectionMachineIdValue("Robot", 0), Sent<WorkerCollectionMachineIdValue>(worker));

        await Relationship(host.Channel).AutoFilterPointsToNominalGeometry3DAsync(AutoFilter(new()
        {
            SurfaceInclusionProximity = 0,
            EdgeExclusionProximity = 0,
            PlanarInclusionProximity = 0,
            PlanarExclusionProximity = 0,
            RadialInclusionProximity = 0,
            GeometryExtractionTolerance = 0,
            SurfaceProximityMode = Api.OffsetDirectionType.Both,
            PlanarProximityMode = Api.OffsetDirectionType.Both,
            RadialProximityMode = Api.OffsetDirectionType.Both,
            ProjectToPlane = false,
            AssertPlaneBoundaries = false
        })).ResponseAsync.ConfigureAwait(true);
        Assert.Equal(new WorkerAutoFilterProximitySettingsValue(0, 0, 0, 0, 0, 0, 0, 0, 0, false, false),
            Sent<WorkerAutoFilterProximitySettingsValue>(worker));

        Assert.Equal(5, worker.Commands.Count);
    }

    // The value of that type in the last command the worker received.
    private static T Sent<T>(RecordingWorker worker) where T : WorkerMpValue =>
        worker.Commands[^1].InputArguments.Select(argument => argument.Value).OfType<T>().Single();

    private static Task<GrpcTestHost> StartAsync(RecordingWorker worker) => GrpcTestHost.StartAsync(worker, app =>
    {
        app.MapGrpcService<ConstructionOperationsService>();
        app.MapGrpcService<InstrumentOperationsService>();
        app.MapGrpcService<RelationshipOperationsService>();
        app.MapGrpcService<RobotOperationsService>();
    });

    private static Dictionary<string, Case> RejectedRequests() => new(StringComparer.Ordinal)
    {
        ["robot link vector coordinate"] = new(SetRobotMachineModelLinkParametersOperation.Descriptor,
            channel => Robot(channel).SetRobotMachineModelLinkParametersAsync(
                Accepted<Api.SetRobotMachineModelLinkParametersRequest>(
                    SetRobotMachineModelLinkParametersOperation.Descriptor,
                    request => request.SegmentCgInSegment = new() { X = 1, Y = 2 })).ResponseAsync,
            "segment_cg_in_segment.z", Api.RequestFieldConstraint.Required),
        ["instrument ID"] = new(GetInstrumentTransformOperation.Descriptor,
            channel => Instrument(channel).GetInstrumentTransformAsync(new()
            {
                Instrument = new() { CollectionName = "A" },
                ReferenceFrame = new() { ObjectName = "F" }
            }).ResponseAsync,
            "instrument.instrument_id", Api.RequestFieldConstraint.Required),
        ["instrument ID in a later list element"] = new(TransformMultipleInstrumentsByDeltaOperation.Descriptor,
            channel => Instrument(channel).TransformMultipleInstrumentsByDeltaAsync(new()
            {
                Instruments = { Instrument("A", 0), new Api.CollectionInstrumentId { CollectionName = "B" } },
                DeltaTransform = new() { Transform = Identity(), ScaleFactor = 1 }
            }).ResponseAsync,
            "instruments.instrument_id", Api.RequestFieldConstraint.Required),
        ["missing instrument collection"] = new(GetInstrumentTransformOperation.Descriptor,
            channel => Instrument(channel).GetInstrumentTransformAsync(new()
            {
                Instrument = new() { InstrumentId = 1 },
                ReferenceFrame = new() { ObjectName = "F" }
            }).ResponseAsync,
            "instrument.collection_name", Api.RequestFieldConstraint.Required),
        ["empty instrument collection"] = new(GetInstrumentTransformOperation.Descriptor,
            channel => Instrument(channel).GetInstrumentTransformAsync(new()
            {
                Instrument = Instrument(string.Empty, 1),
                ReferenceFrame = new() { ObjectName = "F" }
            }).ResponseAsync,
            "instrument.collection_name", Api.RequestFieldConstraint.NotBlank),
        ["blank instrument collection"] = new(GetInstrumentTransformOperation.Descriptor,
            channel => Instrument(channel).GetInstrumentTransformAsync(new()
            {
                Instrument = Instrument(" ", 1),
                ReferenceFrame = new() { ObjectName = "F" }
            }).ResponseAsync,
            "instrument.collection_name", Api.RequestFieldConstraint.NotBlank),
        ["missing instrument collection in a later list element"] = new(
            TransformMultipleInstrumentsByDeltaOperation.Descriptor,
            channel => Instrument(channel).TransformMultipleInstrumentsByDeltaAsync(new()
            {
                Instruments = { Instrument("A", 0), new Api.CollectionInstrumentId { InstrumentId = 1 } },
                DeltaTransform = new() { Transform = Identity(), ScaleFactor = 1 }
            }).ResponseAsync,
            "instruments.collection_name", Api.RequestFieldConstraint.Required),
        ["empty instrument collection in a list"] = new(TransformMultipleInstrumentsByDeltaOperation.Descriptor,
            channel => Instrument(channel).TransformMultipleInstrumentsByDeltaAsync(new()
            {
                Instruments = { Instrument("A", 0), Instrument(string.Empty, 1) },
                DeltaTransform = new() { Transform = Identity(), ScaleFactor = 1 }
            }).ResponseAsync,
            "instruments.collection_name", Api.RequestFieldConstraint.NotBlank),
        ["blank instrument collection in a list"] = new(TransformMultipleInstrumentsByDeltaOperation.Descriptor,
            channel => Instrument(channel).TransformMultipleInstrumentsByDeltaAsync(new()
            {
                Instruments = { Instrument("A", 0), Instrument(" ", 1) },
                DeltaTransform = new() { Transform = Identity(), ScaleFactor = 1 }
            }).ResponseAsync,
            "instruments.collection_name", Api.RequestFieldConstraint.NotBlank),
        ["instrument ID where the operation read it directly"] = new(CopyGroupsExcludingObscuredPointsOperation.Descriptor,
            channel => Construction(channel).CopyGroupsExcludingObscuredPointsAsync(new()
            {
                InstrumentId = new() { CollectionName = "A" },
                GroupNames = { new Api.CollectionObjectName { ObjectName = "G" } },
                NewCollectionName = new() { Name = "C" }
            }).ResponseAsync,
            "instrument_id.instrument_id", Api.RequestFieldConstraint.Required),
        ["missing instrument collection where the operation read it directly"] = new(
            StartStopRelationshipTrappingOperation.Descriptor,
            channel => Relationship(channel).StartStopRelationshipTrappingAsync(new()
            {
                RelationshipName = new() { ItemName = "R" },
                InstrumentId = new() { InstrumentId = 1 },
                StartTrapping = true
            }).ResponseAsync,
            "instrument_id.collection_name", Api.RequestFieldConstraint.Required),
        ["empty instrument collection where the operation read it directly"] = new(
            CopyGroupsExcludingObscuredPointsOperation.Descriptor,
            channel => Construction(channel).CopyGroupsExcludingObscuredPointsAsync(new()
            {
                InstrumentId = Instrument(string.Empty, 1),
                GroupNames = { new Api.CollectionObjectName { ObjectName = "G" } },
                NewCollectionName = new() { Name = "C" }
            }).ResponseAsync,
            "instrument_id.collection_name", Api.RequestFieldConstraint.NotBlank),
        ["blank instrument collection where the operation read it directly"] = new(
            StartStopRelationshipTrappingOperation.Descriptor,
            channel => Relationship(channel).StartStopRelationshipTrappingAsync(new()
            {
                RelationshipName = new() { ItemName = "R" },
                InstrumentId = Instrument(" ", 1),
                StartTrapping = true
            }).ResponseAsync,
            "instrument_id.collection_name", Api.RequestFieldConstraint.NotBlank),
        ["machine ID"] = new(DeleteRobotMachineOperation.Descriptor,
            channel => Robot(channel).DeleteRobotMachineAsync(new()
            {
                MachineId = new() { CollectionName = "Robot" }
            }).ResponseAsync,
            "machine_id.machine_id", Api.RequestFieldConstraint.Required),
        ["missing machine collection"] = new(DeleteRobotMachineOperation.Descriptor,
            channel => Robot(channel).DeleteRobotMachineAsync(new()
            {
                MachineId = new() { MachineId = 7 }
            }).ResponseAsync,
            "machine_id.collection_name", Api.RequestFieldConstraint.Required),
        ["empty machine collection"] = new(DeleteRobotMachineOperation.Descriptor,
            channel => Robot(channel).DeleteRobotMachineAsync(new()
            {
                MachineId = new() { CollectionName = string.Empty, MachineId = 7 }
            }).ResponseAsync,
            "machine_id.collection_name", Api.RequestFieldConstraint.NotBlank),
        ["blank machine collection"] = new(DeleteRobotMachineOperation.Descriptor,
            channel => Robot(channel).DeleteRobotMachineAsync(new()
            {
                MachineId = new() { CollectionName = " ", MachineId = 7 }
            }).ResponseAsync,
            "machine_id.collection_name", Api.RequestFieldConstraint.NotBlank),
        ["missing machine collection in a construction operation"] = new(ConstructFrameAtRobotLinkOperation.Descriptor,
            channel => Construction(channel).ConstructFrameAtRobotLinkAsync(
                Accepted<Api.ConstructFrameAtRobotLinkRequest>(ConstructFrameAtRobotLinkOperation.Descriptor,
                    request => request.MachineId.ClearCollectionName())).ResponseAsync,
            "machine_id.collection_name", Api.RequestFieldConstraint.Required),
        ["blank machine collection in a construction operation"] = new(ConstructFrameAtRobotLinkOperation.Descriptor,
            channel => Construction(channel).ConstructFrameAtRobotLinkAsync(
                Accepted<Api.ConstructFrameAtRobotLinkRequest>(ConstructFrameAtRobotLinkOperation.Descriptor,
                    request => request.MachineId.CollectionName = " ")).ResponseAsync,
            "machine_id.collection_name", Api.RequestFieldConstraint.NotBlank),
        ["machine ID in a construction operation"] = new(ConstructFrameAtRobotLinkOperation.Descriptor,
            channel => Construction(channel).ConstructFrameAtRobotLinkAsync(
                Accepted<Api.ConstructFrameAtRobotLinkRequest>(ConstructFrameAtRobotLinkOperation.Descriptor,
                    request => request.MachineId.ClearMachineId())).ResponseAsync,
            "machine_id.machine_id", Api.RequestFieldConstraint.Required),
        ["unspecified proximity mode"] = new(AutoFilterPointsToNominalGeometry3DOperation.Descriptor,
            channel => Relationship(channel).AutoFilterPointsToNominalGeometry3DAsync(AutoFilter(Proximity(
                settings => settings.SurfaceProximityMode = Api.OffsetDirectionType.Unspecified))).ResponseAsync,
            "filter_proximity_settings_3d.surface_proximity_mode", Api.RequestFieldConstraint.SupportedChoice),
        ["world transform scale factor"] = new(TransformInstrumentByDeltaOperation.Descriptor,
            channel => Instrument(channel).TransformInstrumentByDeltaAsync(new()
            {
                Instrument = Instrument("A", 0),
                DeltaTransform = new() { Transform = Identity() }
            }).ResponseAsync,
            "delta_transform.scale_factor", Api.RequestFieldConstraint.Required)
    };

    // A request the operation accepts, taken from the registry sweep's baseline, then changed.
    private static T Accepted<T>(OperationDescriptor descriptor, Action<T> change) where T : class, IMessage
    {
        var operation = RequestValidationDetailTests.ImplementedOperations()
            .Single(candidate => candidate.Descriptor.OperationId == descriptor.OperationId);
        var request = (T)RequestValidationDetailTests.Baseline(operation, out _)!;
        change(request);
        return request;
    }

    private static Api.CollectionInstrumentId Instrument(string collection, int id) =>
        new() { CollectionName = collection, InstrumentId = id };

    private static Api.Transform Identity() => new()
    {
        Values = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 }
    };

    private static Api.FilterProximitySettings Proximity(Action<Api.FilterProximitySettings> change)
    {
        Api.FilterProximitySettings settings = new()
        {
            SurfaceInclusionProximity = 1.5,
            EdgeExclusionProximity = 2.5,
            PlanarInclusionProximity = 3.5,
            PlanarExclusionProximity = 4.5,
            RadialInclusionProximity = 5.5,
            GeometryExtractionTolerance = 6.5,
            SurfaceProximityMode = Api.OffsetDirectionType.Both,
            PlanarProximityMode = Api.OffsetDirectionType.PositiveOnly,
            RadialProximityMode = Api.OffsetDirectionType.NegativeOnly,
            ProjectToPlane = true,
            AssertPlaneBoundaries = true
        };
        change(settings);
        return settings;
    }

    private static Api.AutoFilterPointsToNominalGeometry3DRequest AutoFilter(Api.FilterProximitySettings settings) => new()
    {
        AutoFilterTargetRelationships = { new Api.CollectionItemName { ItemName = "R" } },
        Points = { new Api.PointName { TargetName = "P" } },
        FilterProximitySettings3D = settings
    };

    private static Api.ConstructionOperations.ConstructionOperationsClient Construction(GrpcChannel channel) => new(channel);

    private static Api.InstrumentOperations.InstrumentOperationsClient Instrument(GrpcChannel channel) => new(channel);

    private static Api.RelationshipOperations.RelationshipOperationsClient Relationship(GrpcChannel channel) => new(channel);

    private static Api.RobotOperations.RobotOperationsClient Robot(GrpcChannel channel) => new(channel);

    private sealed record Case(
        OperationDescriptor Operation,
        Func<GrpcChannel, Task> Call,
        string Path,
        Api.RequestFieldConstraint Constraint);
}
