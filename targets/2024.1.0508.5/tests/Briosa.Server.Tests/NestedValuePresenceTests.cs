using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using Briosa.Server.Operations;
using Briosa.Server.Operations.ConstructionOperations;
using Briosa.Server.Operations.InstrumentOperations;
using Briosa.Server.Operations.RelationshipOperations;
using Briosa.Server.Operations.RobotOperations;
using Briosa.Server.Operations.Values;
using Briosa.Worker.Control;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Xunit.Abstractions;
using Api = global::Briosa;

namespace Briosa.Server.Tests;

/// <summary>
/// A request that leaves a member of a Vector, CollectionInstrumentId,
/// CollectionMachineId, FilterProximitySettings or WorldTransform unset fails request
/// validation before dispatch and names that member (#561). A member that is present
/// with 0, false or scale factor 1 is sent as given.
/// </summary>
public sealed class NestedValuePresenceTests(ITestOutputHelper output)
{
    // The members each value message requires, by protobuf name.
    private static readonly Dictionary<string, string[]> RequiredMembers = new(StringComparer.Ordinal)
    {
        ["briosa.Vector"] = ["x", "y", "z"],
        ["briosa.CollectionInstrumentId"] = ["collection_name", "instrument_id"],
        ["briosa.CollectionMachineId"] = ["collection_name", "machine_id"],
        ["briosa.FilterProximitySettings"] =
        [
            "surface_inclusion_proximity", "edge_exclusion_proximity", "planar_inclusion_proximity",
            "planar_exclusion_proximity", "radial_inclusion_proximity", "geometry_extraction_tolerance",
            "surface_proximity_mode", "planar_proximity_mode", "radial_proximity_mode",
            "project_to_plane", "assert_plane_boundaries"
        ],
        ["briosa.WorldTransform"] = ["scale_factor"]
    };

    // Every operation that takes a machine ID.
    private static readonly string[] MachineOperations =
    [
        "construction_operations.construct_frame_at_robot_link",
        "robot_calibration_appliance_node_operations.set_calibration_appliance_node_display_robot",
        "robot_operations.create_robot_calibration",
        "robot_operations.delete_robot_calibration",
        "robot_operations.delete_robot_machine",
        "robot_operations.get_robot_machine_model_link_parameters",
        "robot_operations.get_robot_pose_for_a_frame",
        "robot_operations.import_poses_match_to_frames",
        "robot_operations.import_poses_match_to_measurements",
        "robot_operations.move_robot_machine_through_path",
        "robot_operations.move_robot_machine_to_frame",
        "robot_operations.move_robot_machine_to_joint_pose_six_dof",
        "robot_operations.move_robot_machine_to_named_destination",
        "robot_operations.perform_robot_calibration",
        "robot_operations.perform_robot_calibration_alternate",
        "robot_operations.set_active_robot_calibration",
        "robot_operations.set_robot_calibration_measurement_offset_in_tool_frame",
        "robot_operations.set_robot_calibration_tool_frame",
        "robot_operations.set_robot_machine_base_transform",
        "robot_operations.set_robot_machine_model_link_parameters",
        "robot_operations.set_robot_machine_parameter",
        "robot_operations.simulate_robot_machine_path_output_csv_file",
        "robot_operations.start_stop_robot_calibration_trapping"
    ];

    private static readonly string[] ProximityOperations =
    [
        "relationship_operations.auto_filter_clouds_to_nominal_geometry_2d",
        "relationship_operations.auto_filter_clouds_to_nominal_geometry_3d",
        "relationship_operations.auto_filter_points_to_nominal_geometry_3d"
    ];

    private static readonly string[] WorldTransformOperations =
    [
        "analysis_operations.transform_objects_by_delta_world_transform_operator",
        "construction_operations.decompose_world_transform_operator_into_doubles_fixed_xyz_in_world",
        "construction_operations.decompose_world_transform_operator_into_vectors_fixed_xyz_in_world",
        "instrument_operations.transform_instrument_by_delta",
        "instrument_operations.transform_multiple_instruments_by_delta"
    ];

    [Fact]
    public void EveryOperationRejectsAnUnsetMemberOfTheseValuesAtItsOwnPath()
    {
        var problems = new List<string>();
        var sites = new SortedSet<string>(StringComparer.Ordinal);
        var checks = 0;

        foreach (var operation in RequestValidationDetailTests.ImplementedOperations())
        {
            var id = operation.Descriptor.OperationId;
            var baseline = RequestValidationDetailTests.Baseline(operation, out var failure);
            Assert.True(baseline is not null, $"{id}: {failure}");
            // Every field of the request schema that holds one of these values is checked below.
            var reached = new SortedSet<string>(StringComparer.Ordinal);

            foreach (var path in RequestValidationDetailTests.Paths(baseline, ImmutableList<FieldDescriptor>.Empty, 0))
            {
                var field = path[^1];
                var text = string.Join('.', path.Select(segment => segment.Name));
                if (field.FieldType == FieldType.Message && RequiredMembers.ContainsKey(field.MessageType.FullName) &&
                    !field.IsRepeated)
                {
                    // No operation accepts a request that leaves the whole value out.
                    var omitted = RequestValidationDetailTests.Copy(baseline);
                    field.Accessor.Clear(Holder(omitted, path, last: false)!);
                    var outcome = RequestValidationDetailTests.Build(operation, omitted).Exception;
                    if (outcome is not RequestFieldViolation { Constraint: Api.RequestFieldConstraint.Required } missing ||
                        missing.FieldPath != text)
                    {
                        problems.Add($"{id}: {text} omitted: {Describe(outcome)}");
                    }

                    continue;
                }

                if (!RequiredMembers.TryGetValue(field.ContainingType.FullName, out var members) ||
                    !members.Contains(field.Name, StringComparer.Ordinal))
                {
                    continue;
                }

                sites.Add($"{field.ContainingType.Name} {id} {text}");
                reached.Add(text[..text.LastIndexOf('.')]);
                var repeated = path.Any(segment => segment.IsRepeated);
                foreach (var last in repeated ? new[] { false, true } : [false])
                {
                    void Expect(string change, Action<IMessage> apply, params Api.RequestFieldConstraint[] constraints)
                    {
                        var request = RequestValidationDetailTests.Copy(baseline);
                        var holder = Holder(request, path, last);
                        if (last)
                        {
                            // The added element is itself valid, so only the change can fail.
                            var accepted = RequestValidationDetailTests.Build(operation, request).Exception;
                            if (accepted is not null)
                            {
                                problems.Add($"{id}: {text} with a second element: {Describe(accepted)}");
                                return;
                            }
                        }

                        apply(holder!);
                        checks++;
                        var exception = RequestValidationDetailTests.Build(operation, request).Exception;
                        var where = last ? " in the last element" : string.Empty;
                        if (constraints.Length == 0)
                        {
                            if (exception is not null)
                            {
                                problems.Add($"{id}: {text} {change}{where}: {Describe(exception)}");
                            }

                            return;
                        }

                        if (exception is not RequestFieldViolation violation || violation.FieldPath != text ||
                            !constraints.Contains(violation.Constraint) ||
                            !Equals(violation.ToDetails(operation.Request),
                                new Api.RequestValidationDetails { FieldPath = text, Constraint = violation.Constraint }))
                        {
                            problems.Add(
                                $"{id}: {text} {change}{where}: expected {string.Join(" or ", constraints)}, got {Describe(exception)}");
                        }
                    }

                    // An unset member is missing, never blank or zero. That holds for a collection
                    // name too, which no mapper may read as an empty one.
                    Expect("absent", holder => field.Accessor.Clear(holder), Api.RequestFieldConstraint.Required);
                    switch (field.FieldType)
                    {
                        case FieldType.String:
                            Expect("empty", holder => field.Accessor.SetValue(holder, string.Empty),
                                Api.RequestFieldConstraint.NotBlank);
                            Expect("whitespace", holder => field.Accessor.SetValue(holder, "   "),
                                Api.RequestFieldConstraint.NotBlank);
                            break;
                        case FieldType.Enum:
                            Expect("unspecified", holder => field.Accessor.SetValue(holder, Enum.ToObject(field.EnumType.ClrType, 0)),
                                Api.RequestFieldConstraint.SupportedChoice);
                            Expect("undefined", holder => field.Accessor.SetValue(holder, Enum.ToObject(field.EnumType.ClrType, 9999)),
                                Api.RequestFieldConstraint.SupportedChoice);
                            break;
                        case FieldType.Double:
                            Expect("= 0", holder => field.Accessor.SetValue(holder, 0d));
                            Expect("= 1", holder => field.Accessor.SetValue(holder, 1d));
                            break;
                        case FieldType.Bool:
                            Expect("= false", holder => field.Accessor.SetValue(holder, false));
                            break;
                        default:
                            Expect("= 0", holder => field.Accessor.SetValue(holder, 0));
                            break;
                    }
                }
            }

            var schema = ValueFields(operation.Request, string.Empty, 0).Order(StringComparer.Ordinal).ToArray();
            if (!reached.SequenceEqual(schema))
            {
                problems.Add($"{id}: checked [{string.Join(", ", reached)}] of [{string.Join(", ", schema)}]");
            }
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{sites.Count} members, {checks} changed requests."));
        foreach (var line in problems)
        {
            output.WriteLine(line);
        }

        Assert.True(problems.Count == 0,
            string.Create(CultureInfo.InvariantCulture, $"{problems.Count} problems:\n") + string.Join('\n', problems.Take(120)));

        // Every operation that reads one of these values was reached, each with all its members.
        IEnumerable<string> Operations(string message) => sites
            .Select(site => site.Split(' '))
            .Where(parts => parts[0] == message)
            .Select(parts => parts[1])
            .Distinct(StringComparer.Ordinal);
        Assert.Equal(MachineOperations, Operations("CollectionMachineId"));
        Assert.Equal(ProximityOperations, Operations("FilterProximitySettings"));
        Assert.Equal(WorldTransformOperations, Operations("WorldTransform"));
        Assert.Equal(MachineOperations.SelectMany(id => new[]
        {
            $"CollectionMachineId {id} machine_id.collection_name", $"CollectionMachineId {id} machine_id.machine_id"
        }), sites.Where(site => site.StartsWith("CollectionMachineId ", StringComparison.Ordinal)));
        Assert.Equal(ProximityOperations.Length * RequiredMembers["briosa.FilterProximitySettings"].Length,
            sites.Count(site => site.StartsWith("FilterProximitySettings ", StringComparison.Ordinal)));
        Assert.NotEmpty(Operations("Vector"));
        Assert.NotEmpty(Operations("CollectionInstrumentId"));
        Assert.Contains(sites, site => site.StartsWith("CollectionInstrumentId ", StringComparison.Ordinal) &&
            site.EndsWith("instruments.instrument_id", StringComparison.Ordinal));
    }

    [Fact]
    public void AVectorRequiresEachCoordinate()
    {
        foreach (var (missing, path) in new[] { ("x", "working_coordinates.x"), ("y", "working_coordinates.y"), ("z", "working_coordinates.z") })
        {
            var vector = new Api.Vector { X = 1.5, Y = 2.5, Z = 3.5 };
            Api.Vector.Descriptor.FindFieldByName(missing).Accessor.Clear(vector);
            AssertViolation(path, Api.RequestFieldConstraint.Required,
                () => VectorMapper.Required(vector, "working_coordinates"));
        }

        Assert.Equal(new WorkerVectorValue(0, 0, 0), VectorMapper.Required(new() { X = 0, Y = 0, Z = 0 }, "v"));
        Assert.Equal(new WorkerVectorValue(-1.5, 0, 2), VectorMapper.Required(new() { X = -1.5, Y = 0, Z = 2 }, "v"));
        AssertViolation("v", Api.RequestFieldConstraint.Required, () => VectorMapper.Required(null, "v"));
    }

    // The reported request, a point construction with only y and z.
    [Fact]
    public void ConstructPointInWorkingCoordinatesRejectsAMissingCoordinate()
    {
        AssertViolation("working_coordinates.x", Api.RequestFieldConstraint.Required, () =>
            ConstructPointInWorkingCoordinatesOperation.CreateCommand(new()
            {
                PointName = new() { TargetName = "P" },
                WorkingCoordinates = new() { Y = 1.5, Z = 1.5 }
            }));

        var command = ConstructPointInWorkingCoordinatesOperation.CreateCommand(new()
        {
            PointName = new() { TargetName = "P" },
            WorkingCoordinates = new() { X = 0, Y = 1.5, Z = 1.5 }
        });
        Assert.Equal(new WorkerVectorValue(0, 1.5, 1.5),
            command.InputArguments.Single(argument => argument.Kind == WorkerMpValueKind.Vector).RequireValue<WorkerVectorValue>());
    }

    [Fact]
    public void TheRobotLinkCenterOfGravityRequiresEachCoordinate()
    {
        foreach (var missing in new[] { "x", "y", "z" })
        {
            var request = RobotLinkParameters();
            Api.Vector.Descriptor.FindFieldByName(missing).Accessor.Clear(request.SegmentCgInSegment);
            AssertViolation($"segment_cg_in_segment.{missing}", Api.RequestFieldConstraint.Required,
                () => SetRobotMachineModelLinkParametersOperation.CreateCommand(request));
        }

        var zero = RobotLinkParameters();
        zero.SegmentCgInSegment = new() { X = 0, Y = 0, Z = 0 };
        Assert.Equal(new WorkerVectorValue(0, 0, 0), SetRobotMachineModelLinkParametersOperation.CreateCommand(zero)
            .InputArguments.Single(argument => argument.Kind == WorkerMpValueKind.Vector).RequireValue<WorkerVectorValue>());
    }

    [Fact]
    public void AnInstrumentRequiresANonBlankCollectionNameAndAnInstrumentId()
    {
        foreach (var required in new Func<Api.CollectionInstrumentId?, string, WorkerCollectionInstrumentIdValue>[]
                 {
                     InstrumentIdMapper.Required, CollectionInstrumentIdMapper.Required
                 })
        {
            AssertViolation("instrument", Api.RequestFieldConstraint.Required, () => required(null, "instrument"));
            AssertViolation("instrument.instrument_id", Api.RequestFieldConstraint.Required,
                () => required(new() { CollectionName = "A" }, "instrument"));
            // An unset name is missing. Only a name that was sent can be blank.
            AssertViolation("instrument.collection_name", Api.RequestFieldConstraint.Required,
                () => required(new() { InstrumentId = 1 }, "instrument"));
            // The name is checked before the ID.
            AssertViolation("instrument.collection_name", Api.RequestFieldConstraint.Required,
                () => required(new(), "instrument"));
            AssertViolation("instrument.collection_name", Api.RequestFieldConstraint.NotBlank,
                () => required(new() { CollectionName = string.Empty }, "instrument"));
            AssertViolation("instrument.collection_name", Api.RequestFieldConstraint.NotBlank,
                () => required(new() { CollectionName = string.Empty, InstrumentId = 1 }, "instrument"));
            AssertViolation("instrument.collection_name", Api.RequestFieldConstraint.NotBlank,
                () => required(new() { CollectionName = "  ", InstrumentId = 1 }, "instrument"));
            Assert.Equal(new WorkerCollectionInstrumentIdValue("A", 0),
                required(new() { CollectionName = "A", InstrumentId = 0 }, "instrument"));
        }
    }

    [Fact]
    public void AnInstrumentListRequiresBothMembersOfEveryElement()
    {
        foreach (var required in new Func<IReadOnlyList<Api.CollectionInstrumentId>, string, WorkerCollectionInstrumentIdListValue>[]
                 {
                     InstrumentIdMapper.RequiredList, CollectionInstrumentIdMapper.RequiredList
                 })
        {
            Api.CollectionInstrumentId valid = new() { CollectionName = "A", InstrumentId = 0 };
            AssertViolation("instruments", Api.RequestFieldConstraint.NotEmpty, () => required([], "instruments"));
            AssertViolation("instruments.instrument_id", Api.RequestFieldConstraint.Required,
                () => required([valid, new() { CollectionName = "A" }], "instruments"));
            AssertViolation("instruments.collection_name", Api.RequestFieldConstraint.Required,
                () => required([valid, new() { InstrumentId = 2 }], "instruments"));
            AssertViolation("instruments.collection_name", Api.RequestFieldConstraint.NotBlank,
                () => required([valid, new() { CollectionName = string.Empty, InstrumentId = 2 }], "instruments"));
            AssertViolation("instruments.collection_name", Api.RequestFieldConstraint.NotBlank,
                () => required([valid, new() { CollectionName = " ", InstrumentId = 2 }], "instruments"));
            AssertViolation("instruments.collection_name", Api.RequestFieldConstraint.SupportedChoice,
                () => required([new() { CollectionName = "A::B", InstrumentId = 2 }], "instruments"));
            Assert.Equal(
                [new WorkerCollectionInstrumentIdValue("A", 0), new WorkerCollectionInstrumentIdValue("B", 2)],
                required([valid, new() { CollectionName = "B", InstrumentId = 2 }], "instruments").Values);
        }
    }

    // The reported request, an instrument without its ID.
    [Fact]
    public void GetInstrumentTransformRejectsAMissingInstrumentId()
    {
        AssertViolation("instrument.instrument_id", Api.RequestFieldConstraint.Required, () =>
            GetInstrumentTransformOperation.CreateCommand(new()
            {
                Instrument = new() { CollectionName = "A" },
                ReferenceFrame = new() { ObjectName = "F" }
            }));

        var command = GetInstrumentTransformOperation.CreateCommand(new()
        {
            Instrument = new() { CollectionName = "A", InstrumentId = 0 },
            ReferenceFrame = new() { ObjectName = "F" }
        });
        Assert.Equal(new WorkerCollectionInstrumentIdValue("A", 0), command.InputArguments
            .Single(argument => argument.Kind == WorkerMpValueKind.CollectionInstrumentId)
            .RequireValue<WorkerCollectionInstrumentIdValue>());
    }

    // A blank name at a list site and at a site that used to build the worker value itself.
    [Fact]
    public void ABlankInstrumentCollectionNameIsRejectedAtAListSiteAndADirectSite()
    {
        Api.WorldTransform delta = new() { Transform = Identity(), ScaleFactor = 1 };
        AssertViolation("instruments.collection_name", Api.RequestFieldConstraint.NotBlank, () =>
            TransformMultipleInstrumentsByDeltaOperation.CreateCommand(new()
            {
                Instruments = { new Api.CollectionInstrumentId { CollectionName = "A", InstrumentId = 0 },
                    new Api.CollectionInstrumentId { CollectionName = " ", InstrumentId = 1 } },
                DeltaTransform = delta
            }));
        AssertViolation("instruments.instrument_id", Api.RequestFieldConstraint.Required, () =>
            TransformMultipleInstrumentsByDeltaOperation.CreateCommand(new()
            {
                Instruments = { new Api.CollectionInstrumentId { CollectionName = "A" } },
                DeltaTransform = delta
            }));

        Api.CopyGroupsExcludingObscuredPointsRequest Copy(Api.CollectionInstrumentId instrument) => new()
        {
            InstrumentId = instrument,
            GroupNames = { new Api.CollectionObjectName { ObjectName = "G" } },
            NewCollectionName = new() { Name = "C" }
        };
        AssertViolation("instrument_id.collection_name", Api.RequestFieldConstraint.NotBlank,
            () => CopyGroupsExcludingObscuredPointsOperation.CreateCommand(Copy(new() { CollectionName = " ", InstrumentId = 1 })));
        AssertViolation("instrument_id.instrument_id", Api.RequestFieldConstraint.Required,
            () => CopyGroupsExcludingObscuredPointsOperation.CreateCommand(Copy(new() { CollectionName = "A" })));
        Assert.Equal(new WorkerCollectionInstrumentIdValue("A", 0),
            CopyGroupsExcludingObscuredPointsOperation.CreateCommand(Copy(new() { CollectionName = "A", InstrumentId = 0 }))
                .InputArguments[0].RequireValue<WorkerCollectionInstrumentIdValue>());
    }

    [Fact]
    public void AMachineRequiresANonBlankCollectionNameAndAMachineId()
    {
        AssertViolation("machine_id", Api.RequestFieldConstraint.Required,
            () => DeleteRobotMachineOperation.CreateCommand(new()));
        AssertViolation("machine_id.machine_id", Api.RequestFieldConstraint.Required,
            () => DeleteRobotMachineOperation.CreateCommand(new() { MachineId = new() { CollectionName = "Robot" } }));
        // An unset name is missing. Only a name that was sent can be blank.
        AssertViolation("machine_id.collection_name", Api.RequestFieldConstraint.Required,
            () => DeleteRobotMachineOperation.CreateCommand(new() { MachineId = new() { MachineId = 7 } }));
        // The name is checked before the ID.
        AssertViolation("machine_id.collection_name", Api.RequestFieldConstraint.Required,
            () => DeleteRobotMachineOperation.CreateCommand(new() { MachineId = new() }));
        AssertViolation("machine_id.collection_name", Api.RequestFieldConstraint.NotBlank,
            () => DeleteRobotMachineOperation.CreateCommand(new() { MachineId = new() { CollectionName = string.Empty } }));
        AssertViolation("machine_id.collection_name", Api.RequestFieldConstraint.NotBlank,
            () => DeleteRobotMachineOperation.CreateCommand(new() { MachineId = new() { CollectionName = string.Empty, MachineId = 7 } }));
        AssertViolation("machine_id.collection_name", Api.RequestFieldConstraint.NotBlank,
            () => DeleteRobotMachineOperation.CreateCommand(new() { MachineId = new() { CollectionName = " ", MachineId = 7 } }));

        var command = DeleteRobotMachineOperation.CreateCommand(new()
        {
            MachineId = new() { CollectionName = "Robot", MachineId = 0 }
        });
        Assert.Equal(new WorkerCollectionMachineIdValue("Robot", 0),
            Assert.Single(command.InputArguments).RequireValue<WorkerCollectionMachineIdValue>());
    }

    [Fact]
    public void ProximitySettingsRequireEveryMember()
    {
        foreach (var member in RequiredMembers["briosa.FilterProximitySettings"])
        {
            var settings = Proximity();
            Api.FilterProximitySettings.Descriptor.FindFieldByName(member).Accessor.Clear(settings);
            AssertViolation($"filter_proximity_settings_3d.{member}", Api.RequestFieldConstraint.Required,
                () => RelationshipOperationValueMapper.RequiredProximity(settings, "filter_proximity_settings_3d"));
        }

        // A mode that is present but unspecified or undefined is not a supported choice.
        foreach (var mode in new[] { "surface_proximity_mode", "planar_proximity_mode", "radial_proximity_mode" })
        {
            foreach (var value in new[] { Api.OffsetDirectionType.Unspecified, (Api.OffsetDirectionType)9999 })
            {
                var settings = Proximity();
                Api.FilterProximitySettings.Descriptor.FindFieldByName(mode).Accessor.SetValue(settings, value);
                AssertViolation($"settings.{mode}", Api.RequestFieldConstraint.SupportedChoice,
                    () => RelationshipOperationValueMapper.RequiredProximity(settings, "settings"));
            }
        }

        // Zero distances and false flags are values, not omissions.
        var zero = RelationshipOperationValueMapper.RequiredProximity(new()
        {
            SurfaceInclusionProximity = 0, EdgeExclusionProximity = 0, PlanarInclusionProximity = 0,
            PlanarExclusionProximity = 0, RadialInclusionProximity = 0, GeometryExtractionTolerance = 0,
            SurfaceProximityMode = Api.OffsetDirectionType.Both,
            PlanarProximityMode = Api.OffsetDirectionType.PositiveOnly,
            RadialProximityMode = Api.OffsetDirectionType.NegativeOnly,
            ProjectToPlane = false, AssertPlaneBoundaries = false
        }, "settings");
        Assert.Equal(new WorkerAutoFilterProximitySettingsValue(0, 0, 0, 0, 0, 0, 0, 1, 2, false, false), zero);
        Assert.Equal(new WorkerAutoFilterProximitySettingsValue(1.5, 2.5, 3.5, 4.5, 5.5, 6.5, 0, 1, 2, true, true),
            RelationshipOperationValueMapper.RequiredProximity(Proximity(), "settings"));
    }

    // The reported request, an auto-filter without one distance, flag or mode.
    [Fact]
    public void AutoFilterRejectsAMissingProximityMember()
    {
        foreach (var member in new[] { "edge_exclusion_proximity", "project_to_plane", "radial_proximity_mode" })
        {
            var settings = Proximity();
            Api.FilterProximitySettings.Descriptor.FindFieldByName(member).Accessor.Clear(settings);
            AssertViolation($"filter_proximity_settings_3d.{member}", Api.RequestFieldConstraint.Required, () =>
                AutoFilterPointsToNominalGeometry3DOperation.CreateCommand(new()
                {
                    AutoFilterTargetRelationships = { new Api.CollectionItemName { ItemName = "R" } },
                    Points = { new Api.PointName { TargetName = "P" } },
                    FilterProximitySettings3D = settings
                }));
        }
    }

    [Fact]
    public void AWorldTransformRequiresItsScaleFactor()
    {
        AssertViolation("delta_transform.scale_factor", Api.RequestFieldConstraint.Required,
            () => WorldTransformMapper.Required(new() { Transform = Identity() }, "delta_transform"));
        AssertViolation("delta_transform.transform", Api.RequestFieldConstraint.Required,
            () => WorldTransformMapper.Required(new() { ScaleFactor = 1 }, "delta_transform"));
        AssertViolation("delta_transform", Api.RequestFieldConstraint.Required,
            () => WorldTransformMapper.Required(null, "delta_transform"));

        foreach (var scale in new[] { 1d, 0d, 2.5 })
        {
            Assert.Equal(scale,
                WorldTransformMapper.Required(new() { Transform = Identity(), ScaleFactor = scale }, "delta_transform").ScaleFactor);
        }

        AssertViolation("delta_transform.scale_factor", Api.RequestFieldConstraint.Required, () =>
            TransformInstrumentByDeltaOperation.CreateCommand(new()
            {
                Instrument = new() { CollectionName = "A", InstrumentId = 0 },
                DeltaTransform = new() { Transform = Identity() }
            }));
    }

    // Object, item, point, group, vector-group and vector references keep an optional
    // collection name. A blank one is forwarded unchanged.
    [Fact]
    public void OtherReferencesKeepAnOptionalCollectionName()
    {
        Assert.Equal(string.Empty,
            CollectionObjectNameMapper.Required(new() { ObjectName = "F" }, "frame").CollectionName);
        Assert.Equal(string.Empty,
            CollectionItemNameMapper.Required(new() { ItemName = "R" }, "relationship").CollectionName);
        Assert.Equal(string.Empty,
            PointNameMapper.Required(new() { GroupName = "G", TargetName = "P" }, "point").CollectionName);
        Assert.Equal(string.Empty, Assert.Single(
            VectorNameMapper.RequiredList([new() { GroupName = "G", Name = "V" }], "vectors").Values).CollectionName);
    }

    // The paths of the fields that hold one of the value messages, anywhere in the request.
    private static IEnumerable<string> ValueFields(MessageDescriptor message, string prefix, int depth)
    {
        foreach (var field in message.Fields.InDeclarationOrder())
        {
            if (field.FieldType != FieldType.Message || field.IsMap || depth > 6)
            {
                continue;
            }

            if (RequiredMembers.ContainsKey(field.MessageType.FullName))
            {
                yield return prefix + field.Name;
                continue;
            }

            foreach (var nested in ValueFields(field.MessageType, $"{prefix}{field.Name}.", depth + 1))
            {
                yield return nested;
            }
        }
    }

    private static void AssertViolation(string path, Api.RequestFieldConstraint constraint, Action map)
    {
        var violation = Assert.Throws<RequestFieldViolation>(map);
        Assert.Equal(path, violation.FieldPath);
        Assert.Equal(constraint, violation.Constraint);
    }

    private static string Describe(Exception? exception) => exception switch
    {
        null => "accepted",
        RequestFieldViolation violation => $"{violation.Constraint} at '{violation.FieldPath}'",
        _ => exception.GetType().Name
    };

    // The message holding the path's last field, through the first element of each repeated
    // field, or through a valid copy of it added as the last element.
    private static IMessage? Holder(IMessage root, ImmutableList<FieldDescriptor> path, bool last)
    {
        var current = root;
        foreach (var field in path.Take(path.Count - 1))
        {
            var value = field.Accessor.GetValue(current);
            if (field.IsRepeated)
            {
                var list = (IList)value;
                if (last)
                {
                    list.Add(RequestValidationDetailTests.Copy((IMessage)list[0]!));
                }

                value = list[last ? list.Count - 1 : 0]!;
            }

            current = (IMessage)value!;
        }

        return current;
    }

    private static Api.Transform Identity() => new()
    {
        Values = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 }
    };

    private static Api.FilterProximitySettings Proximity() => new()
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

    // A request the operation accepts, taken from the registry sweep's baseline.
    private static Api.SetRobotMachineModelLinkParametersRequest RobotLinkParameters()
    {
        var operation = RequestValidationDetailTests.ImplementedOperations().Single(candidate =>
            candidate.Descriptor.OperationId == SetRobotMachineModelLinkParametersOperation.Descriptor.OperationId);
        var request = (Api.SetRobotMachineModelLinkParametersRequest)RequestValidationDetailTests.Baseline(operation, out _)!;
        request.SegmentCgInSegment = new() { X = 1.5, Y = 2.5, Z = 3.5 };
        return request;
    }
}
