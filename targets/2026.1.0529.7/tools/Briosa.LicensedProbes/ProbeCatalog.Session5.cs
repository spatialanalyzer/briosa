using System.Globalization;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.LicensedProbes;

/// <summary>
/// Licensed session 5 (#546): probes 38 to 50. All are opt-in. Each probe creates its own
/// harness objects in probe steps (never in setup steps, so the default plan is unchanged) and
/// records only flags and counts. Probes 45 and 48 use operations only the 2026 target ships;
/// a target that has them adds them through the two partial methods below. Probe 50 is not
/// prepared (see <see cref="NotPreparedProbes"/>).
/// </summary>
internal static partial class ProbeCatalog
{
    // Probes the plan has no steps for, with the reason the harness prints when --probe names one.
    public static IReadOnlyDictionary<string, string> NotPreparedProbes { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["50"] = "no shipped operation creates an event with a name the harness chooses, so no step could prove that Delete Event " +
            "names only an event this session created; the runbook records it as not prepared"
    };

    // Probe 38: the axis choice sent, and the source point projected along it.
    public static Api.FrameAxis LeftHandedAxis => Api.FrameAxis.Y;

    public static (string Name, double X, double Y, double Z) ProjectionSource { get; } = GroupOnePoints[4];

    // Probes 39 and 40: a 51 by 51 grid with 0.02 spacing on z = 0, so both explicit mesh sizes
    // (0.05 and 0.25) are larger than the point spacing.
    public const int MeshGridCount = 51;
    public const double MeshGridSize = 1;
    public const double MeshTriangleSize = 0.05;
    public const double MeshHoleDiameter = 0.25;

    // Probe 41: a known rotation whose first and last angles differ, so a repeated Rz value shows.
    public static IReadOnlyList<double> EulerDegrees { get; } = [20, 50, 75];

    // Probe 46: the documented defaults given explicitly.
    public const string DocumentedSuffixDefault = "";
    public const int DocumentedPictureScaleDefault = 100;

    // Probe 47: the four list setters of Set Relationship Associated Data, in shipped order.
    public static IReadOnlyList<(string Label, string Key)> AssociatedDataLists { get; } =
    [
        ("Individual Points", "individual_points"), ("Point Groups", "point_groups"),
        ("Point Clouds", "point_clouds"), ("Objects", "objects")
    ];

    // Probe 49: the item list of Generate Geometry Relationship Summary.
    public const string SummaryListLabel = "Relationship Ref List";

    // Probe 42 can end its run in a result-mapping failure whose completion is unknown, so its
    // run holds no other probe.
    public const string RunsAloneProbe = "42";

    // Probe 44: each after-checkpoint is the only measurement of highlight state.
    public const string HighlightProbe = "44";

    // A step that later steps rely on: anything but success with MP code 2 stops the run, so
    // nothing after it is sent on a state it did not set.
    private static ProbeStep RequiresMpCodeTwo(ProbeStep step) => step with
    {
        Acceptable = ProbeOutcomes.Succeeded,
        Requirement = new ProbeRequirement("MP code 2", static (_, outcome) => outcome.MpResultCode == 2)
    };

    static partial void AddTargetSessionFivePublicProbes(StepList steps, FixtureManifest manifest);

    static partial void AddTargetSessionFiveWorkerProbes(StepList steps, FixtureManifest manifest);

    private static void AddSessionFivePublicProbes(StepList steps, FixtureManifest manifest)
    {
        // First: probe 43 reads the active collection, which probe 38 changes.
        AddLastInstrumentProbe(steps, manifest);
        AddFrameAxisProbe(steps, manifest);
        AddMeshSizeProbe(steps);
        AddMeshJsonFileProbe(steps);
        AddEulerProbe(steps);
        AddHighlightClearProbe(steps);
        AddTargetSessionFivePublicProbes(steps, manifest);
        AddSkippedSetterProbe(steps, manifest);

        // Last: a link value the shipped parser refuses arrives as a result-mapping failure,
        // whose completion the harness cannot establish, so it ends the run.
        AddRobotLinkProbe(steps, manifest);
    }

    private static void AddSessionFiveWorkerProbes(StepList steps, FixtureManifest manifest)
    {
        AddAssociatedDataProbe(steps);
        AddTypedItemListProbe(steps, manifest);
        AddTargetSessionFiveWorkerProbes(steps, manifest);
    }

    // Probe 38: SA's reaction to the signed axis choices the shipped mappings send. A harness
    // frame with the identity transform is copied left-handed with the Y choice; both working
    // transforms are read and compared in memory. Then, with the manual surface, G1::P5 is
    // projected along the Y choice and the new point's coordinates are compared with P5's.
    private static void AddFrameAxisProbe(StepList steps, FixtureManifest manifest)
    {
        ProbeHypothesis mp2 = new("MP code 2", ProbeOutcome.FactPrefix + "mp_result_code", "2");
        var frames = new FrameAxisComparison();
        var frame = new Api.ConstructFrameFromTransformInWorldRequest
        {
            NewFrameName = Object(SessionFiveNames.Frame, Api.ObjectType.Frame),
            TransformInWorldCoordinates = new Api.Transform()
        };
        frame.TransformInWorldCoordinates.Values.AddRange(IdentityTransform);
        steps.Add(steps.NewProbe("p38-frame", "38", "Construct the harness frame",
            ProbeOperations.ConstructFrameFromTransformInWorld, frame) with
        {
            Hypotheses = [mp2]
        });
        steps.Add(steps.NewProbe("p38-copy-y", "38", "Copy the harness frame left-handed with the probe's axis choice",
            ProbeOperations.ConstructFrameCopyAndMakeLeftHanded, new Api.ConstructFrameCopyAndMakeLeftHandedRequest
            {
                ReferenceFrame = Object(SessionFiveNames.Frame, Api.ObjectType.Frame),
                FrameName = Object(SessionFiveNames.FrameCopy, Api.ObjectType.Frame),
                AxisToReverse = LeftHandedAxis
            }) with
        {
            Hypotheses = [mp2],
            Prerequisites = ["p38-frame"]
        });
        steps.Add(CountCheck(steps, "c38-frame", "Read the harness frame's working transform (kept in memory)",
            ProbeOperations.WorkingTransformObserved(frames.Capture),
            new Api.GetWorkingTransformOfObjectFixedXyzRequest { ObjectName = Object(SessionFiveNames.Frame, Api.ObjectType.Frame) }) with
        {
            Prerequisites = ["p38-frame"]
        });
        steps.Add(CountCheck(steps, "c38-copy", "Read the copy's working transform and name the axis it reverses relative to the harness frame",
            ProbeOperations.WorkingTransformObserved(frames.Classify),
            new Api.GetWorkingTransformOfObjectFixedXyzRequest { ObjectName = Object(SessionFiveNames.FrameCopy, Api.ObjectType.Frame) }) with
        {
            Hypotheses =
            [
                new ProbeHypothesis("the copy reversed the axis the choice names", "reversed_axis", "y"),
                new ProbeHypothesis("the origin did not move", "origin_unchanged", "true")
            ],
            Prerequisites = ["p38-copy-y", "c38-frame"]
        });

        var surface = manifest.ProjectionSurface ?? FixtureManifest.Placeholder.ProjectionSurface!;
        var projection = new Api.ConstructPointsAtProjectionOnSurfacesParallelToWcfAxisRequest
        {
            GroupNameToContainNewPoints = SessionFiveNames.ProjectionGroup,
            Axis = Api.WcfAxis.Y
        };
        projection.SurfaceList.Add(new Api.CollectionObjectName
        {
            CollectionName = surface.Collection,
            ObjectName = surface.Name,
            ObjectType = Api.ObjectType.Surface
        });
        projection.PointNames.Add(Point(FixtureNames.GroupOne, ProjectionSource.Name));
        void Projection(ProbeStep step, params string[] prerequisites) =>
            steps.Add(step with { RequiredFixture = FixtureKeys.ProjectionSurface, Prerequisites = prerequisites });

        // The new group's collection is not part of the request: SA uses the active collection.
        // The projection is sent only after the harness collection was made active with MP code
        // 2; anything else stops the run, so the new group cannot land in another collection.
        Projection(RequiresMpCodeTwo(steps.NewProbe("p38-active-collection", "38",
            "Make the harness collection the active collection, so the projection's new group is in it",
            ProbeOperations.SetOrConstructDefaultCollection, new Api.SetOrConstructDefaultCollectionRequest
            {
                CollectionName = new Api.CollectionName { Name = FixtureNames.Collection }
            })));
        Projection(steps.NewProbe("p38-project-y", "38", "Project one harness point onto the manifest's surface along the probe's axis choice",
            ProbeOperations.ConstructPointsAtProjectionOnSurfacesParallelToWcfAxis, projection), "p38-active-collection");
        Projection(CountCheck(steps, "c38-project-names", "Count the projected points and whether one kept the source point's name",
            ProbeOperations.PointNameWildcardObserved(ProjectionSource.Name), new Api.MakePointNameRefListWildcardSelectRequest
            {
                CollectionWildcardCriteria = FixtureNames.Collection,
                GroupNameWildcardCriteria = SessionFiveNames.ProjectionGroup,
                PointNameWildcardCriteria = "*"
            }), "p38-project-y");
        Projection(CountCheck(steps, "c38-project-point", "Which coordinates of the projected point differ from the source point's",
            ProbeOperations.PointCoordinateMovedFrom(ProjectionSource.X, ProjectionSource.Y, ProjectionSource.Z),
            new Api.GetPointCoordinateRequest
            {
                PointName = new Api.PointName
                {
                    CollectionName = FixtureNames.Collection,
                    GroupName = SessionFiveNames.ProjectionGroup,
                    TargetName = ProjectionSource.Name
                }
            }) with
        {
            Hypotheses = [new ProbeHypothesis("the point moved along the chosen axis only", "moved_along", "y")]
        }, "p38-project-y");
    }

    // Probe 39: Generate General Mesh with both sizes absent (the shipped server then sends 0)
    // and with 0.05 and 0.25, each on the same harness cloud; whether each made its mesh. The
    // count matches the mesh's name with any object type, so it does not depend on the type SA
    // gives a general mesh.
    private static void AddMeshSizeProbe(StepList steps)
    {
        AddMeshCloud(steps, "39", SessionFiveNames.MeshSizeGroup, SessionFiveNames.MeshSizeCloud);
        steps.Add(steps.NewProbe("p39-sizes-absent", "39", "Mesh the harness cloud with both sizes absent",
            ProbeOperations.GenerateGeneralMesh, Mesh(SessionFiveNames.MeshSizeCloud, "M39A", sizes: false, jsonFile: null)) with
        {
            Prerequisites = ["c39-cloud"]
        });
        steps.Add(steps.NewCheck("c39-sizes-absent", "39", "Count the sizes-absent mesh by its name in the harness collection",
            ObjectsNamed(FixtureNames.Collection, "M39A", Api.ObjectType.Any)) with
        {
            Hypotheses = [new ProbeHypothesis("the mesh was created", "match_count", "1")],
            Prerequisites = ["p39-sizes-absent"]
        });
        steps.Add(steps.NewProbe("p39-sizes-given", "39", "Mesh the harness cloud with both sizes given",
            ProbeOperations.GenerateGeneralMesh, Mesh(SessionFiveNames.MeshSizeCloud, "M39S", sizes: true, jsonFile: null)) with
        {
            Prerequisites = ["c39-cloud"]
        });
        steps.Add(steps.NewCheck("c39-sizes-given", "39", "Count the sizes-given mesh by its name in the harness collection",
            ObjectsNamed(FixtureNames.Collection, "M39S", Api.ObjectType.Any)) with
        {
            Hypotheses = [new ProbeHypothesis("the mesh was created", "match_count", "1")],
            Prerequisites = ["p39-sizes-given"]
        });
    }

    // Probe 40: does Generate General Mesh read or write its JSON file? The harness names a file
    // that does not exist, then a file it wrote itself, both in a directory it creates for this
    // run. The session records whether each file exists afterwards and whether it was created or
    // changed; never the path or the content.
    private static void AddMeshJsonFileProbe(StepList steps)
    {
        var area = ProbeFileArea.Create();
        AddMeshCloud(steps, "40", SessionFiveNames.MeshFileGroup, SessionFiveNames.MeshFileCloud);
        var absent = new ProbeJsonFile(area, "p40-absent.json", harnessWritesBefore: false);
        steps.Add(steps.NewProbe("p40-file-absent", "40", "Mesh the harness cloud naming a JSON file that does not exist",
            ProbeOperations.GenerateGeneralMesh, Mesh(SessionFiveNames.MeshFileCloud, "M40A", sizes: true, absent)) with
        {
            JsonFile = absent,
            Hypotheses = [new ProbeHypothesis("SA wrote the file", "json_file_created_or_changed", "true")],
            Prerequisites = ["c40-cloud"]
        });
        var existing = new ProbeJsonFile(area, "p40-existing.json", harnessWritesBefore: true);
        steps.Add(steps.NewProbe("p40-file-existing", "40", "Mesh the harness cloud naming a JSON file the harness wrote",
            ProbeOperations.GenerateGeneralMesh, Mesh(SessionFiveNames.MeshFileCloud, "M40E", sizes: true, existing)) with
        {
            JsonFile = existing,
            Hypotheses = [new ProbeHypothesis("SA changed the file", "json_file_created_or_changed", "true")],
            Prerequisites = ["c40-cloud"]
        });
    }

    private static void AddMeshCloud(StepList steps, string probe, string group, string cloud)
    {
        steps.Add(steps.NewProbe($"p{probe}-grid", probe, "Lay out the harness point grid",
            ProbeOperations.ConstructPointsLayoutOnGrid, Grid(group, "M", MeshGridSize)) with
        {
            Hypotheses = [new ProbeHypothesis("MP code 2", ProbeOutcome.FactPrefix + "mp_result_code", "2")]
        });
        steps.Add(steps.NewProbe($"p{probe}-cloud", probe, "Construct the harness cloud from the grid",
            ProbeOperations.ConstructCloudFromGroup, new Api.ConstructPointCloudsFromExistingPointGroupRequest
            {
                PointGroupName = Object(group, Api.ObjectType.PointGroup),
                CloudName = Object(cloud, Api.ObjectType.Cloud)
            }) with
        {
            Prerequisites = [$"p{probe}-grid"]
        });
        steps.Add(CountCheck(steps, $"c{probe}-cloud", "Count the points in the harness cloud",
            ProbeOperations.GetCloudPointCount, new Api.GetCloudPointCountRequest { CloudName = Object(cloud, Api.ObjectType.Cloud) }) with
        {
            Hypotheses = [new ProbeHypothesis("the cloud holds every grid point", "points_count", Observations.Count(MeshGridCount * MeshGridCount))],
            Prerequisites = [$"p{probe}-cloud"]
        });
    }

    // The harness cloud has no scan direction, so every mesh step asks SA not to use one.
    private static Api.GenerateGeneralMeshRequest Mesh(string cloud, string mesh, bool sizes, ProbeJsonFile? jsonFile)
    {
        var request = new Api.GenerateGeneralMeshRequest
        {
            OutputMeshName = Object(mesh, Api.ObjectType.ScanStripeMesh),
            UseScanDirectionForPointNormal = false
        };
        request.CloudsToMesh.Add(Object(cloud, Api.ObjectType.Cloud));
        if (sizes)
        {
            request.MaximumTriangleSize = MeshTriangleSize;
            request.SmallestHoleDiameter = MeshHoleDiameter;
        }

        if (jsonFile is not null)
        {
            request.JsonFile = new Api.FileReference { Path = jsonFile.Path, EmbeddedFile = false };
        }

        return request;
    }

    private static Api.ConstructPointsLayoutOnGridRequest Grid(string group, string prefix, double size) => new()
    {
        GroupName = Object(group, Api.ObjectType.PointGroup),
        PointPrefix = prefix,
        XMin = 0,
        XMax = size,
        XCount = MeshGridCount,
        YMin = 0,
        YMax = size,
        YCount = MeshGridCount,
        ZMin = 0,
        ZMax = 0,
        ZCount = 1
    };

    // Probe 41: the ZXZ and ZYZ decompositions read their first and second Rz through one
    // getter label. Each gets a transform with zero translation and the rotation
    // Rz(20) R(50) Rz(75) about its own middle axis; the angles are compared in memory.
    private static void AddEulerProbe(StepList steps)
    {
        ProbeHypothesis[] distinct =
        [
            new("the two Rz outputs differ", "rz_outputs_equal", "false"),
            new("the angles rebuild the rotation sent", "reconstructs_input", "as-sent")
        ];
        var zxz = new Api.DecomposeTransformIntoDoublesEulerZxzRequest { InputTransform = new Api.Transform() };
        zxz.InputTransform.Values.AddRange(SessionFiveGeometry.EulerTransform('X', EulerDegrees));
        steps.Add(steps.NewProbe("p41-zxz", "41", "Decompose a known rotation into ZXZ Euler angles (compared in memory)",
            ProbeOperations.DecomposeEulerZxz(EulerDegrees), zxz) with
        {
            Hypotheses = distinct
        });
        var zyz = new Api.DecomposeTransformIntoDoublesEulerZyzRequest { InputTransform = new Api.Transform() };
        zyz.InputTransform.Values.AddRange(SessionFiveGeometry.EulerTransform('Y', EulerDegrees));
        steps.Add(steps.NewProbe("p41-zyz", "41", "Decompose a known rotation into ZYZ Euler angles (compared in memory)",
            ProbeOperations.DecomposeEulerZyz(EulerDegrees), zyz) with
        {
            Hypotheses = distinct
        });
    }

    // Probe 42: Get Robot/Machine Model Link Parameters on the manifest's link. Only the getter
    // is prepared: setting back the values just read would need a request built from a result
    // at run time, which the harness does not do. A value the shipped parser refuses arrives as
    // a result-mapping failure and ends the run, so this probe is the last of the session.
    private static void AddRobotLinkProbe(StepList steps, FixtureManifest manifest)
    {
        var link = manifest.RobotLink ?? FixtureManifest.Placeholder.RobotLink!;
        steps.Add(steps.NewProbe("p42-link-get", "42", "Robot machine model link parameters of the manifest's link",
            ProbeOperations.GetRobotMachineModelLinkParameters, new Api.GetRobotMachineModelLinkParametersRequest
            {
                MachineId = new Api.CollectionMachineId { CollectionName = link.Collection, MachineId = link.MachineId },
                LinkName = link.LinkName
            }) with
        {
            Checkpoints = OperatorCheckpoint.After,
            RequiredFixture = FixtureKeys.RobotLink,
            Hypotheses = [new ProbeHypothesis("the result mapped, Active Joint Component included", ProbeOutcome.FactPrefix + "kind", "Succeeded")]
        });
    }

    // Probe 43: Get Last Instrument Index reads two outputs labelled Instrument ID. On the USMN
    // fixture job, the instrument with the higher id is the one added last. The getter reads the
    // active collection, so a check first records whether that is the fixture instruments'
    // collection, and the plan refuses any step before probe 43 that changes the active collection.
    // Unless the check confirmed it, the instrument comparison is inconclusive and its hypotheses
    // are not evaluated.
    private static void AddLastInstrumentProbe(StepList steps, FixtureManifest manifest)
    {
        var ordered = manifest.UsmnInstruments.OrderByDescending(static instrument => instrument.InstrumentId).ToList();
        var check = new ActiveCollectionCheck();
        steps.Add(CountCheck(steps, "c43-active-collection", "Whether the active collection is the fixture instruments' collection (compared in memory)",
            ProbeOperations.ActiveCollectionIs([.. manifest.UsmnInstruments.Select(static instrument => instrument.Collection).Distinct(StringComparer.Ordinal)], check),
            new Api.GetActiveCollectionNameRequest()) with
        {
            Hypotheses = [new ProbeHypothesis("the active collection holds the fixture instruments", "active_collection_matches_fixture", "true")]
        });
        steps.Add(steps.NewProbe("p43-last-index", "43", "Last instrument index: both Instrument ID outputs against the fixture's two instruments",
            ProbeOperations.LastInstrumentIndexObserved(Instrument(ordered[0]), Instrument(ordered[1]), check), new Api.GetLastInstrumentIndexRequest()) with
        {
            Hypotheses =
            [
                new ProbeHypothesis("the index output names the last instrument", "index_is_last", "true"),
                new ProbeHypothesis("the instrument output names the last instrument", "instrument_is_last", "true")
            ]
        });
    }

    // Probe 44: does an empty list with the highlight flag false clear the highlights? Each list
    // highlight operation first highlights one harness object; the operator answers whether
    // it is highlighted after each step. No getter reads highlight state.
    private static void AddHighlightClearProbe(StepList steps)
    {
        const string Answer = " (operator: add exactly one of highlight-shown or highlight-not-shown)";
        void Watched(ProbeStep step, params string[] prerequisites) =>
            steps.Add(step with { Checkpoints = OperatorCheckpoint.After, Prerequisites = prerequisites });

        var highlight = new Api.HighlightObjectsRequest { HighLightObjects = true };
        highlight.ObjectNames.Add(Object(FixtureNames.PlaneA, Api.ObjectType.Plane));
        Watched(steps.NewProbe("p44-objects-highlight", "44", "Highlight one harness plane" + Answer,
            ProbeOperations.HighlightObjects, highlight));
        Watched(steps.NewProbe("p44-objects-clear", "44", "Highlight Objects with the request that clears all highlights" + Answer,
            ProbeOperations.HighlightObjects, new Api.HighlightObjectsRequest { HighLightObjects = false }), "p44-objects-highlight");

        var relationships = new Api.HighlightRelationshipsRequest { HighLightRelationships = true };
        relationships.Relationships.Add(new Api.CollectionItemName
        {
            CollectionName = FixtureNames.Collection,
            ItemName = FixtureNames.Relationship,
            ItemType = Api.ItemType.Relationship
        });
        Watched(steps.NewProbe("p44-relationships-highlight", "44", "Highlight one harness relationship" + Answer,
            ProbeOperations.HighlightRelationships, relationships));
        Watched(steps.NewProbe("p44-relationships-clear", "44", "Highlight Relationships with the request that clears all highlights" + Answer,
            ProbeOperations.HighlightRelationships, new Api.HighlightRelationshipsRequest { HighLightRelationships = false }),
            "p44-relationships-highlight");
    }

    // Probe 46: three optional inputs that the shipped server omits when absent. Each runs once
    // with the field absent and once with its documented default given; the two results are
    // compared in memory where a shipped getter can read them. The picture callout's scale has no
    // getter, so only its MP codes and the callout count are recorded.
    private static void AddSkippedSetterProbe(StepList steps, FixtureManifest manifest)
    {
        // The point group name suffix of Construct Point Groups from Vector Groups, on two
        // vector groups built from R1, so the two results do not collide.
        var groups = new SkippedSetterComparison();
        const string skippedGroups = "p46-vg46a";
        const string defaultGroups = "p46-vg46b";
        foreach (var (id, vectorGroup, which) in new[]
        {
            (skippedGroups, SessionFiveNames.SuffixVectorGroupSkipped, "first"), (defaultGroups, SessionFiveNames.SuffixVectorGroupDefault, "second")
        })
        {
            steps.Add(steps.NewProbe(id, "46", $"Construct the {which} harness vector group from the harness relationship",
                ProbeOperations.ConstructVectorGroupFromRelationship, new Api.ConstructVectorGroupFromRelationshipRequest
                {
                    RelationshipName = Object(FixtureNames.Relationship, Api.ObjectType.Any),
                    VectorGroupName = new Api.CollectionVectorGroupName { CollectionName = FixtureNames.Collection, VectorGroupName = vectorGroup }
                }));
        }

        Api.ConstructPointGroupsFromVectorGroupsRequest PointGroups(string vectorGroup, string? suffix)
        {
            var request = new Api.ConstructPointGroupsFromVectorGroupsRequest { MakeVectorBeginPoints = true, MakeVectorEndPoints = false };
            request.VectorGroups.Add(Object(vectorGroup, Api.ObjectType.VectorGroup));
            if (suffix is not null)
            {
                request.OptionalGroupNameSuffix = suffix;
            }

            return request;
        }

        steps.Add(steps.NewProbe("p46-suffix-absent", "46", "Point groups from the first vector group with the group name suffix absent",
            ProbeOperations.PointGroupsFromVectorGroupsObserved(groups.CaptureGroups),
            PointGroups(SessionFiveNames.SuffixVectorGroupSkipped, null)) with
        {
            Prerequisites = [skippedGroups]
        });
        steps.Add(steps.NewProbe("p46-suffix-default", "46", "Point groups from the second vector group with the documented default suffix given",
            ProbeOperations.PointGroupsFromVectorGroupsObserved(groups.CompareGroups),
            PointGroups(SessionFiveNames.SuffixVectorGroupDefault, DocumentedSuffixDefault)) with
        {
            Hypotheses = [new ProbeHypothesis("the same result as with the setter skipped", "equals_skipped_setter_result", "true")],
            Prerequisites = [defaultGroups, "p46-suffix-absent"]
        });

        // The point suffix of Construct Points at Intersection of Principal Object Axes and
        // Surfaces: the axis of line P1-P3 against the manual surface, into two groups.
        var surface = manifest.ProjectionSurface ?? FixtureManifest.Placeholder.ProjectionSurface!;
        var points = new SkippedSetterComparison();
        steps.Add(steps.NewProbe("p46-line", "46", "Construct the harness line through two harness points",
            ProbeOperations.ConstructLineTwoPoints, new Api.ConstructLineTwoPointsRequest
            {
                LineName = Object(SessionFiveNames.AxisLine, Api.ObjectType.Line),
                FirstPoint = Point(FixtureNames.GroupOne, "P1"),
                SecondPoint = Point(FixtureNames.GroupOne, "P3")
            }));
        Api.ConstructPointsAtIntersectionOfPrincipalObjectAxesAndSurfacesRequest Intersection(string group, string? suffix)
        {
            var request = new Api.ConstructPointsAtIntersectionOfPrincipalObjectAxesAndSurfacesRequest
            {
                ResultantGroupName = Object(group, Api.ObjectType.PointGroup)
            };
            request.AxisObjectList.Add(Object(SessionFiveNames.AxisLine, Api.ObjectType.Line));
            request.SurfaceList.Add(new Api.CollectionObjectName
            {
                CollectionName = surface.Collection,
                ObjectName = surface.Name,
                ObjectType = Api.ObjectType.Surface
            });
            if (suffix is not null)
            {
                request.PointSuffix = suffix;
            }

            return request;
        }

        void Surface(ProbeStep step, params string[] prerequisites) =>
            steps.Add(step with { RequiredFixture = FixtureKeys.ProjectionSurface, Prerequisites = prerequisites });
        Surface(steps.NewProbe("p46-point-suffix-absent", "46", "Intersection points of the harness line's axis and the manifest's surface, point suffix absent",
            ProbeOperations.ConstructPointsAtIntersectionOfPrincipalObjectAxesAndSurfaces,
            Intersection(SessionFiveNames.IntersectionGroupSkipped, null)), "p46-line");
        Surface(CountCheck(steps, "c46-point-suffix-absent", "Point names in the suffix-absent group (kept in memory)",
            ProbeOperations.PointNamesInGroupObserved(points.CapturePoints),
            new Api.MakePointNameRefListFromGroupRequest { GroupName = Object(SessionFiveNames.IntersectionGroupSkipped, Api.ObjectType.PointGroup) }),
            "p46-point-suffix-absent");
        Surface(steps.NewProbe("p46-point-suffix-default", "46", "Intersection points of the harness line's axis and the manifest's surface, documented default suffix",
            ProbeOperations.ConstructPointsAtIntersectionOfPrincipalObjectAxesAndSurfaces,
            Intersection(SessionFiveNames.IntersectionGroupDefault, DocumentedSuffixDefault)), "p46-line");
        Surface(CountCheck(steps, "c46-point-suffix-default", "Point names in the default-suffix group against the suffix-absent group's",
            ProbeOperations.PointNamesInGroupObserved(points.ComparePoints),
            new Api.MakePointNameRefListFromGroupRequest { GroupName = Object(SessionFiveNames.IntersectionGroupDefault, Api.ObjectType.PointGroup) }) with
        {
            Hypotheses = [new ProbeHypothesis("the same point names as with the setter skipped", "equals_skipped_setter_result", "true")]
        }, "p46-point-suffix-default", "c46-point-suffix-absent");

        // The picture scale of Create Picture Callout, on the manifest's view and picture.
        var callout = manifest.PictureCallout ?? FixtureManifest.Placeholder.PictureCallout!;
        var view = new Api.CollectionItemName { CollectionName = callout.View!.Collection, ItemName = callout.View.Name, ItemType = Api.ItemType.CalloutView };
        Api.CreatePictureCalloutRequest Picture(int? scale)
        {
            var request = new Api.CreatePictureCalloutRequest
            {
                DestinationCalloutView = view,
                PictureName = new Api.CollectionItemName
                {
                    CollectionName = callout.Picture!.Collection,
                    ItemName = callout.Picture.Name,
                    ItemType = Api.ItemType.Picture
                }
            };
            if (scale is { } percent)
            {
                request.ScaleImagePercent = percent;
            }

            return request;
        }

        void Callout(ProbeStep step, params string[] prerequisites) =>
            steps.Add(step with { RequiredFixture = FixtureKeys.PictureCallout, Checkpoints = OperatorCheckpoint.After, Prerequisites = prerequisites });
        Callout(CountCheck(steps, "c46-callouts-before", "Count the callouts in the manifest's picture callout view",
            ProbeOperations.GetNumberOfCalloutsInCalloutView, new Api.GetNumberOfCalloutsInCalloutViewRequest { CalloutView = view }));
        Callout(steps.NewProbe("p46-scale-absent", "46", "Picture callout with the scale absent",
            ProbeOperations.CreatePictureCallout, Picture(null)), "c46-callouts-before");
        Callout(steps.NewProbe("p46-scale-default", "46", "Picture callout with the documented default scale given",
            ProbeOperations.CreatePictureCallout, Picture(DocumentedPictureScaleDefault)), "c46-callouts-before");
        Callout(CountCheck(steps, "c46-callouts-after", "Count the callouts in the manifest's picture callout view again",
            ProbeOperations.GetNumberOfCalloutsInCalloutView, new Api.GetNumberOfCalloutsInCalloutViewRequest { CalloutView = view }),
            "p46-scale-absent", "p46-scale-default");
    }

    // Probe 47 (worker): does Set Relationship Associated Data accept a skipped list setter? A
    // harness relationship gets all four lists (the control); then, for each list in turn, one
    // step skips that setter while the others are sent as shipped, with the ignore-empty flag
    // true and again false, and the associations are read back. Each skip step is preceded by
    // the control again, which must succeed with MP code 2 or the run stops, so every read-back
    // compares with lists that were set. The read-back also records whether its round's
    // variation succeeded. Then one step sends Point Groups with no items. Several setters
    // skipped in one step are not covered: a step varies one setter only.
    private static void AddAssociatedDataProbe(StepList steps)
    {
        steps.Add(steps.NewProbe("p47-cloud", "47", "Construct the harness cloud for the associations",
            ProbeOperations.ConstructCloudFromGroup, new Api.ConstructPointCloudsFromExistingPointGroupRequest
            {
                PointGroupName = Object(FixtureNames.GroupRotated, Api.ObjectType.PointGroup),
                CloudName = Object(SessionFiveNames.AssociatedCloud, Api.ObjectType.Cloud)
            }));
        var relationship = new Api.MakePointsToPointsRelationshipRequest
        {
            RelationshipName = Relationship(SessionFiveNames.AssociatedRelationship),
            AutoUpdateAVectorGroup = false,
            Tolerance = MagnitudeTolerance(),
            Constraint = new Api.ToleranceVectorOptions()
        };
        relationship.NominalPoints.AddRange(MeasuredPoints.Select(static point => Point(FixtureNames.GroupOne, point.Name)));
        relationship.MeasuredPoints.AddRange(MeasuredPoints.Select(static point => Point(FixtureNames.GroupMeasured, point.Name)));
        steps.Add(steps.NewProbe("p47-relationship", "47", "Construct the harness relationship whose associations are set",
            ProbeOperations.MakePointsToPointsRelationship, relationship));

        var control = AssociatedData(ignoreEmpty: true);
        var read = new Api.GetRelationshipAssociatedDataRequest { RelationshipName = Relationship(SessionFiveNames.AssociatedRelationship) };
        void Round(string suffix, string purpose, Api.SetRelationshipAssociatedDataRequest request, CommandVariant variant, ProbeHypothesis unchanged)
        {
            var applied = new VariationApplied();
            steps.Add(RequiresMpCodeTwo(steps.NewProbe($"p47-control-{suffix}", "47",
                "Set all four association lists on the harness relationship (shipped sequence, the control)",
                ProbeOperations.SetRelationshipAssociatedData, control)) with
            {
                Prerequisites = ["p47-cloud", "p47-relationship"]
            });
            steps.Add(steps.NewVariant($"p47-{suffix}", "47", purpose, ProbeOperations.SetRelationshipAssociatedDataMarking(applied), request, variant) with
            {
                Prerequisites = [$"p47-control-{suffix}"]
            });
            steps.Add(CountCheck(steps, $"c47-{suffix}", "Read the harness relationship's associations back and compare each list with the control's",
                ProbeOperations.RelationshipAssociatedDataComparedWith(control, applied), read) with
            {
                Hypotheses = [unchanged],
                Prerequisites = [$"p47-{suffix}"]
            });
        }

        foreach (var (label, key) in AssociatedDataLists)
        {
            foreach (var ignoreEmpty in new[] { true, false })
            {
                var flag = ignoreEmpty ? "ignore" : "keep";
                Round($"omit-{key.Replace('_', '-')}-{flag}",
                    $"Set the harness relationship's associations with the {label} setter skipped",
                    AssociatedData(ignoreEmpty), CommandVariant.Omit(label),
                    new ProbeHypothesis($"{label} left unchanged", $"{key}_match_control", "true"));
            }
        }

        Round("empty-point-groups", "Set the harness relationship's associations with Point Groups sent as a list of no items",
            control, CommandVariant.EmptyList("Point Groups"),
            new ProbeHypothesis("Point Groups left unchanged", "point_groups_match_control", "true"));
    }

    private static Api.SetRelationshipAssociatedDataRequest AssociatedData(bool ignoreEmpty)
    {
        var request = new Api.SetRelationshipAssociatedDataRequest
        {
            RelationshipName = Relationship(SessionFiveNames.AssociatedRelationship),
            IndividualPoints = new Api.PointNameList(),
            PointGroups = new Api.CollectionObjectNameList(),
            PointClouds = new Api.CollectionObjectNameList(),
            Objects = new Api.CollectionObjectNameList(),
            IgnoreEmptyArguments = ignoreEmpty
        };
        request.IndividualPoints.Values.Add(Point(FixtureNames.GroupOne, "P1"));
        request.PointGroups.Values.Add(Object(FixtureNames.GroupRotated, Api.ObjectType.PointGroup));
        request.PointClouds.Values.Add(Object(SessionFiveNames.AssociatedCloud, Api.ObjectType.Cloud));
        request.Objects.Values.Add(Object(FixtureNames.PlaneA, Api.ObjectType.Plane));
        return request;
    }

    // Probe 49 (worker): six item-list operations send Any for every entry. Generate Geometry
    // Relationship Summary (it reads and only adds a table) runs with R1 as shipped, then with
    // that one entry typed Relationship; with the manifest's feature check, as shipped and typed
    // Feature Check.
    private static void AddTypedItemListProbe(StepList steps, FixtureManifest manifest)
    {
        Api.GenerateGeometryRelationshipSummaryRequest Summary(string collection, string item, Api.ItemType type, string table)
        {
            var request = new Api.GenerateGeometryRelationshipSummaryRequest { SummaryTableName = table };
            request.RelationshipRefList.Add(new Api.CollectionItemName { CollectionName = collection, ItemName = item, ItemType = type });
            return request;
        }

        steps.Add(steps.NewProbe("p49-shipped", "49", "Geometry relationship summary of the harness relationship (shipped sequence)",
            ProbeOperations.GenerateGeometryRelationshipSummary,
            Summary(FixtureNames.Collection, FixtureNames.Relationship, Api.ItemType.Relationship, "B277 P49 shipped")));
        steps.Add(steps.NewVariant("p49-relationship", "49", "Geometry relationship summary of the harness relationship with its entry retyped",
            ProbeOperations.GenerateGeometryRelationshipSummary,
            Summary(FixtureNames.Collection, FixtureNames.Relationship, Api.ItemType.Relationship, "B277 P49 relationship"),
            CommandVariant.RetypeListEntry(SummaryListLabel, 0, WorkerItemTypeValue.Relationship)) with
        {
            Prerequisites = ["p49-shipped"]
        });

        var check = manifest.FeatureCheck ?? FixtureManifest.Placeholder.FeatureCheck!;
        steps.Add(steps.NewProbe("p49-feature-shipped", "49", "Geometry relationship summary of the manifest's feature check (shipped sequence)",
            ProbeOperations.GenerateGeometryRelationshipSummary,
            Summary(check.Collection, check.Name, Api.ItemType.FeatureCheck, "B277 P49 feature check shipped")) with
        {
            RequiredFixture = FixtureKeys.FeatureCheck
        });
        steps.Add(steps.NewVariant("p49-feature-typed", "49", "Geometry relationship summary of the manifest's feature check with its entry retyped",
            ProbeOperations.GenerateGeometryRelationshipSummary,
            Summary(check.Collection, check.Name, Api.ItemType.FeatureCheck, "B277 P49 feature check typed"),
            CommandVariant.RetypeListEntry(SummaryListLabel, 0, WorkerItemTypeValue.FeatureCheck)) with
        {
            RequiredFixture = FixtureKeys.FeatureCheck,
            Prerequisites = ["p49-feature-shipped"]
        });
    }

    // R1's tolerance: +/-1 in magnitude.
    internal static Api.ToleranceVectorOptions MagnitudeTolerance() => new()
    {
        HighMagnitude = new Api.ToleranceLimit { Enabled = true, Value = 1 },
        LowMagnitude = new Api.ToleranceLimit { Enabled = true, Value = -1 }
    };

    private static Api.CollectionItemName Relationship(string name) =>
        new() { CollectionName = FixtureNames.Collection, ItemName = name, ItemType = Api.ItemType.Relationship };
}

/// <summary>The harness objects session 5 creates, all in the harness-owned collection.</summary>
internal static class SessionFiveNames
{
    public const string Frame = "F38";
    public const string FrameCopy = "F38Y";
    public const string ProjectionGroup = "P38PROJ";
    public const string MeshSizeGroup = "G39";
    public const string MeshSizeCloud = "C39";
    public const string MeshFileGroup = "G40";
    public const string MeshFileCloud = "C40";
    public const string AutoVectorsRelationship = "R45";
    public const string SuffixVectorGroupSkipped = "VG46A";
    public const string SuffixVectorGroupDefault = "VG46B";
    public const string AxisLine = "L46";
    public const string IntersectionGroupSkipped = "G46A";
    public const string IntersectionGroupDefault = "G46B";
    public const string AssociatedCloud = "C47";
    public const string AssociatedRelationship = "R47";
    public const string ExtractGroup = "G48";
    public const string ExtractCloud = "C48";
    public const string ExtractSeedGroup = "G48S";
}
