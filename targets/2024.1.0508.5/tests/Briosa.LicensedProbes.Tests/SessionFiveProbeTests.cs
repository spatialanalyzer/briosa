using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.LicensedProbes.Tests;

// Licensed session 5 (#546): probes 38 to 49 are opt-in, probe 50 is not prepared, and a target
// without an operation refuses the probe that needs it (45 and 48 on 2024). The records carry
// flags and counts only. This file is identical on both targets: what differs comes from
// ProbeTarget.UnavailableProbes.
public sealed class SessionFiveProbeTests
{
    private static readonly FixedClock Clock = new();

    private static readonly int[] SessionFiveProbes = [38, 39, 40, 41, 42, 43, 44, 45, 46, 47, 48, 49, 50];

    private static bool OnThisTarget(int probe) =>
        !ProbeTarget.UnavailableProbes.ContainsKey(probe.ToString(CultureInfo.InvariantCulture));

    // The proposed runs: one public run, probe 42 on its own, and one worker run.
    private static readonly int[] PublicProbes = [38, 39, 40, 41, 43, 44, 45, 46];

    private static readonly int[] WorkerProbes = [47, 48, 49];

    // The public run's order: probe 43 reads the active collection before probe 38 changes it.
    private static readonly int[] PublicOrder = [43, 38, 39, 40, 41, 44, 45, 46];

    // Probes only the 2026 target ships the operations for.
    private static readonly string[] TargetOnlyProbes = ["45", "48"];

    private static int[] PublicRun => [.. PublicProbes.Where(OnThisTarget)];

    private static int[] WorkerRun => [.. WorkerProbes.Where(OnThisTarget)];

    // Every session 5 key, with the projection surface in the form the session 5 runs use: the
    // harness makes it (construct true).
    private static FixtureManifest FullManifest() => TestSupport.SentinelManifest() with
    {
        ProjectionSurface = new ManifestProjectionSurface { Collection = "SENTINEL-JOB", Name = "SENTINEL-SURFACE", Construct = true },
        RobotLink = new ManifestRobotLink { Collection = "SENTINEL-JOB", MachineId = 2, LinkName = "SENTINEL-LINK" },
        PictureCallout = new ManifestPictureCallout
        {
            View = new ManifestObject { Collection = "SENTINEL-JOB", Name = "SENTINEL-VIEW" },
            Picture = new ManifestObject { Collection = "SENTINEL-JOB", Name = "SENTINEL-PICTURE" }
        },
        FeatureCheck = new ManifestObject { Collection = "SENTINEL-JOB", Name = "SENTINEL-CHECK" }
    };

    private static ProbePlan Select(ProbePhase phase, FixtureManifest manifest, params int[] probes) =>
        ProbePlan.Create(phase, manifest, [], InteractionModeSettings.Placeholder, probes);

    private static ProbeStep Step(ProbePlan plan, string id) => plan.CatalogSteps.Single(step => step.Id == id);

    private static WorkerMpInputArgument Input(ProbeStep step, string label) =>
        step.Command.InputArguments.Single(argument => argument.Name == label);

    private static Task<ProbeSessionRecord> Run(ProbePlan plan, Func<ProbeStep, ProbeOutcome> respond, FakeTransport? transport = null) =>
        ProbeSession.RunAsync(plan, transport ?? new FakeTransport(plan.Phase, respond), Clock, new SessionIdentity(), new FakeOperator(),
            CancellationToken.None);

    // Probe 40's directories are created only when a step is about to be sent; remove any a test made.
    private static void RemoveFileAreas(ProbePlan plan)
    {
        foreach (var directory in plan.CatalogSteps.Select(static step => step.JsonFile?.Area.DirectoryPath).OfType<string>().Distinct())
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    // Catalog and selection

    [Fact]
    public void SessionFiveProbesAreOptInAndOutsideEveryDefaultPlan()
    {
        var numbers = SessionFiveProbes.Select(static probe => probe.ToString(CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(numbers, ProbeCatalog.OptInProbeNumbers.Intersect(numbers));
        Assert.Equal(numbers, ProbeCatalog.ProbeNumbers.Intersect(numbers));
        foreach (var phase in new[] { ProbePhase.PublicApi, ProbePhase.Worker })
        {
            var plan = ProbePlan.Create(phase, TestSupport.SentinelManifest());
            Assert.Empty(plan.ProbesCovered().Intersect(numbers));
            Assert.DoesNotContain(plan.Steps, static step => step.JsonFile is not null);
        }

        var exception = Assert.Throws<ProbeUsageException>(() =>
            ProbeOptions.Parse(["--phase", "public-api", "--dry-run", "--exclude-probe", "38"]));
        Assert.Contains("names an opt-in probe", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public-api")]
    [InlineData("worker")]
    public void ProbeFiftyIsRefusedWithItsReasonOnEveryTarget(string phase)
    {
        var exception = Assert.Throws<ProbeUsageException>(() => ProbeOptions.Parse(["--phase", phase, "--dry-run", "--probe", "50"]));

        Assert.Contains("named probe 50, which is not prepared", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Delete Event", exception.Message, StringComparison.Ordinal);
        Assert.False(ProbeTarget.UnavailableProbes.ContainsKey("50"));
        foreach (var probePhase in new[] { ProbePhase.PublicApi, ProbePhase.Worker })
        {
            Assert.DoesNotContain(ProbeCatalog.Create(probePhase, FullManifest(), InteractionModeSettings.Placeholder), static step => step.Probe == "50");
        }
    }

    [Theory]
    [InlineData(45, "public-api")]
    [InlineData(48, "worker")]
    public void ATargetOnlyProbeIsPlannedWhereItsOperationShipsAndRefusedElsewhere(int probe, string phase)
    {
        var number = probe.ToString(CultureInfo.InvariantCulture);
        var probePhase = phase == "worker" ? ProbePhase.Worker : ProbePhase.PublicApi;
        Assert.All(ProbeTarget.UnavailableProbes.Keys, static key => Assert.Contains(key, TargetOnlyProbes));
        if (OnThisTarget(probe))
        {
            Assert.Equal(probePhase, ProbeOptions.Parse(["--phase", phase, "--dry-run", "--probe", number]).Phase);
            Assert.Equal([number], Select(probePhase, FullManifest(), probe).ProbesCovered());
            return;
        }

        var exception = Assert.Throws<ProbeUsageException>(() => ProbeOptions.Parse(["--phase", phase, "--dry-run", "--probe", number]));
        Assert.Contains($"named probe {number}, which this target refuses", exception.Message, StringComparison.Ordinal);
        Assert.Contains("2026 target only", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(ProbeCatalog.Create(probePhase, FullManifest(), InteractionModeSettings.Placeholder), step => step.Probe == number);
    }

    [Fact]
    public void ThePublicProbesRunInTheirOrderAndProbeFortyTwoRunsAlone()
    {
        var plan = Select(ProbePhase.PublicApi, FullManifest(), PublicRun);
        var order = plan.Steps.Where(static step => step.Kind is ProbeStepKind.Probe or ProbeStepKind.Check)
            .Select(static step => step.Probe).Distinct().ToList();

        Assert.Equal(PublicOrder.Where(OnThisTarget).Select(static probe => probe.ToString(CultureInfo.InvariantCulture)), order);
        Assert.Empty(plan.MissingFixtures);
        Assert.Contains("--Briosa:Security:Operations:Profile=device", plan.ServerAdmissionArguments);

        var alone = Select(ProbePhase.PublicApi, FullManifest(), 42);
        var link = alone.Steps[^1];
        Assert.Equal(("p42-link-get", FixtureKeys.RobotLink), (link.Id, link.RequiredFixture));
        Assert.True(link.Checkpoints.HasFlag(OperatorCheckpoint.After));
        Assert.Equal(["42"], alone.ProbesCovered());
        Assert.DoesNotContain(alone.Steps, static step => step.Probe == "42" && step.Id != "p42-link-get");
    }

    [Theory]
    [InlineData(30)]
    [InlineData(41)]
    [InlineData(46)]
    public async Task ProbeFortyTwoWithAnyOtherProbeIsRefusedBeforeAnyTransport(int other)
    {
        var exception = Assert.Throws<ProbeUsageException>(() => Select(ProbePhase.PublicApi, FullManifest(), other, 42));
        Assert.Contains("run it alone (--probe 42)", exception.Message, StringComparison.Ordinal);

        var root = Directory.CreateTempSubdirectory("briosa-probe-42-");
        try
        {
            var profile = Path.Combine(root.FullName, "profile.xml");
            await File.WriteAllTextAsync(profile, "<profile />");
            var manifest = Path.Combine(root.FullName, "manifest.json");
            await File.WriteAllTextAsync(manifest, JsonSerializer.Serialize(new
            {
                schema_version = 1,
                spatial_analyzer_target = ProbeTarget.SpatialAnalyzerTarget,
                usmn_instruments = new[] { new { collection = "SENTINEL-M", instrument_id = 0 }, new { collection = "SENTINEL-M", instrument_id = 1 } },
                usmn_nominals_group = new { collection = "SENTINEL-M", name = "SENTINEL-NOMINALS" },
                template_chart_name = "SENTINEL-CHART",
                ui_profile_file = profile
            }));
            var selection = new[] { "--probe", other.ToString(CultureInfo.InvariantCulture), "--probe", "42" };
            foreach (var arguments in new[]
            {
                new[] { "--phase", "public-api", "--dry-run" },
                ["--phase", "public-api", ProbeTarget.ConfirmFlag, "--fixtures", manifest, "--output-directory", Path.Combine(root.FullName, "run")]
            })
            {
                using var output = new StringWriter();
                using var error = new StringWriter();
                var exit = await LicensedProbeProgram.RunAsync([.. arguments, .. selection], output, error,
                    static _ => throw new InvalidOperationException("No transport may be created."), FakeOperator.Factory, Clock, CancellationToken.None);

                Assert.Equal(2, exit);
                Assert.Contains("run it alone (--probe 42)", error.ToString(), StringComparison.Ordinal);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    // A step later steps rely on: anything but success with MP code 2 stops the run before the
    // step that relies on it is sent.
    [Theory]
    [InlineData(38, "p38-active-collection", "p38-project-y")]
    [InlineData(45, "p45-relationship", "c45-auto-vectors")]
    [InlineData(47, "p47-cloud", "p47-shipped")]
    [InlineData(47, "p47-relationship", "c47-initial")]
    [InlineData(49, "p49-geometry", "p49-shipped")]
    public async Task AStepLaterStepsRelyOnStopsTheRunUnlessItReturnsMpCodeTwo(int probe, string id, string next)
    {
        if (!OnThisTarget(probe))
        {
            return;
        }

        var phase = probe is 47 or 49 ? ProbePhase.Worker : ProbePhase.PublicApi;
        var plan = Select(phase, FullManifest(), probe);
        var step = Step(plan, id);
        Assert.Equal(ProbeOutcomes.Succeeded, step.Acceptable);
        Assert.Equal("MP code 2", step.Requirement?.Description);
        Assert.Contains(id, Step(plan, next).Prerequisites);
        try
        {
            foreach (var (reply, reason) in new[]
            {
                (TestSupport.Outcome(ProbeOutcomeKind.Succeeded) with { MpResultCode = 4 }, ProbeSession.RequirementStop),
                (TestSupport.Outcome(ProbeOutcomeKind.MpFailed), ProbeSession.UnexpectedDispositionStop)
            })
            {
                var transport = new FakeTransport(phase, current => current.Id == id ? reply : TestSupport.Succeeding(current));
                var record = await Run(plan, TestSupport.Succeeding, transport);

                Assert.Equal((reason, id), (record.StopReason, record.StoppedAt));
                Assert.DoesNotContain(next, transport.Executed);
            }
        }
        finally
        {
            RemoveFileAreas(plan);
        }
    }

    [Fact]
    public void ProbeFortyThreeReadsTheActiveCollectionBeforeProbeThirtyEightChangesIt()
    {
        var plan = Select(ProbePhase.PublicApi, FullManifest(), 38, 43);
        var ids = plan.Steps.Select(static step => step.Id).ToList();
        Assert.True(ids.IndexOf("c43-active-collection") < ids.IndexOf("p43-last-index"));
        Assert.True(ids.IndexOf("p43-last-index") < ids.IndexOf("p38-active-collection"));

        // The plan refuses probe 43 after a step that changes the active collection.
        var change = Step(plan, "p38-active-collection") with { Prerequisites = [] };
        var read = Step(plan, "p43-last-index");
        ProbePlan.Validate(ProbePhase.PublicApi, [read, change]);
        var exception = Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.PublicApi, [change, read]));
        Assert.Contains("reads the active collection after a step that changes it", exception.Message, StringComparison.Ordinal);

        // The active collection's name is compared in memory with the fixture instruments' collection.
        var check = Step(plan, "c43-active-collection");
        var operation = (ProbeOperation<Api.GetActiveCollectionNameRequest, Api.GetActiveCollectionNameResult>)check.Operation;
        KeyValuePair<string, string> Matches(Api.GetActiveCollectionNameResult result) =>
            Assert.Single(operation.ObservePublic((Api.GetActiveCollectionNameRequest)check.Request, result));
        Assert.Equal(new("active_collection_matches_fixture", "true"),
            Matches(new Api.GetActiveCollectionNameResult { CurrentlyActiveCollectionName = FullManifest().UsmnInstruments[0].Collection }));
        Assert.Equal("false", Matches(new Api.GetActiveCollectionNameResult { CurrentlyActiveCollectionName = FixtureNames.Collection }).Value);
        Assert.Equal("false", Matches(new Api.GetActiveCollectionNameResult()).Value);
    }

    [Theory]
    [InlineData(38)]
    [InlineData(39)]
    [InlineData(40)]
    [InlineData(41)]
    [InlineData(42)]
    [InlineData(43)]
    [InlineData(44)]
    [InlineData(46)]
    public void APublicProbeHasNoWorkerSteps(int probe)
    {
        Assert.Contains(Select(ProbePhase.PublicApi, FullManifest(), probe).Steps, step => step.Probe == $"{probe}");
        var exception = Assert.Throws<ProbeUsageException>(() => Select(ProbePhase.Worker, FullManifest(), probe));
        Assert.Contains("no steps in the worker phase", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(47)]
    [InlineData(49)]
    public void AWorkerProbeHasNoPublicSteps(int probe)
    {
        var exception = Assert.Throws<ProbeUsageException>(() => Select(ProbePhase.PublicApi, FullManifest(), probe));
        Assert.Contains("no steps in the public-api phase", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePublicProbesSendWhatTheShippedMappingsBuild()
    {
        var plan = Select(ProbePhase.PublicApi, FullManifest(), PublicRun);

        // Every public step is the shipped sequence.
        Assert.All(plan.Steps, static step => Assert.Equal(VariantKind.Shipped, step.Variant.Kind));
        Assert.All(plan.Steps, static step => Assert.Equal(step.ShippedCommand.StepName, step.Command.StepName));

        // Probe 38: the Y choice of each operation.
        Assert.Equal(Api.FrameAxis.Y, ((Api.ConstructFrameCopyAndMakeLeftHandedRequest)Step(plan, "p38-copy-y").Request).AxisToReverse);
        Assert.Equal(Api.WcfAxis.Y, ((Api.ConstructPointsAtProjectionOnSurfacesParallelToWcfAxisRequest)Step(plan, "p38-project-y").Request).Axis);

        // Probe 39: the absent sizes are not set on the request; the given ones are.
        var absent = (Api.GenerateGeneralMeshRequest)Step(plan, "p39-sizes-absent").Request;
        var given = (Api.GenerateGeneralMeshRequest)Step(plan, "p39-sizes-given").Request;
        Assert.False(absent.HasMaximumTriangleSize || absent.HasSmallestHoleDiameter);
        Assert.Equal((0.05, 0.25), (given.MaximumTriangleSize, given.SmallestHoleDiameter));

        // Probe 46: each skipped setter is absent in one step and the documented default in the other.
        Assert.False(((Api.ConstructPointGroupsFromVectorGroupsRequest)Step(plan, "p46-suffix-absent").Request).HasOptionalGroupNameSuffix);
        Assert.Equal(string.Empty, ((Api.ConstructPointGroupsFromVectorGroupsRequest)Step(plan, "p46-suffix-default").Request).OptionalGroupNameSuffix);
        Assert.False(((Api.ConstructPointsAtIntersectionOfPrincipalObjectAxesAndSurfacesRequest)Step(plan, "p46-point-suffix-absent").Request).HasPointSuffix);
        Assert.False(((Api.CreatePictureCalloutRequest)Step(plan, "p46-scale-absent").Request).HasScaleImagePercent);
        Assert.Equal(100, ((Api.CreatePictureCalloutRequest)Step(plan, "p46-scale-default").Request).ScaleImagePercent);

        // Probe 44: an empty list with the flag false, after one highlighted harness object.
        // The shipped sequence of that request sends the flag alone (#555).
        Assert.Empty(((Api.HighlightObjectsRequest)Step(plan, "p44-objects-clear").Request).ObjectNames);
        Assert.Empty(((Api.HighlightRelationshipsRequest)Step(plan, "p44-relationships-clear").Request).Relationships);
        var clears = plan.Steps.Where(static step => step.Id is "p44-objects-clear" or "p44-relationships-clear").ToList();
        Assert.Equal(2, clears.Count);
        Assert.All(clears, static clear =>
        {
            var flag = Assert.Single(clear.Command.InputArguments);
            Assert.Equal((WorkerMpValueKind.Logical, "SetBoolArg", false), (flag.Kind, flag.SdkBinding, flag.RequireValue<WorkerBooleanValue>().Value));
        });
        Assert.All(plan.Steps.Where(static step => step.Probe == "44"), static step =>
        {
            Assert.True(step.Checkpoints.HasFlag(OperatorCheckpoint.After));
            Assert.Contains(OperatorObservationText.HighlightShown, step.Purpose, StringComparison.Ordinal);
        });

        // Probes 41 and 43 read only.
        Assert.Equal(16, ((Api.DecomposeTransformIntoDoublesEulerZxzRequest)Step(plan, "p41-zxz").Request).InputTransform.Values.Count);
        Assert.Contains("Instrument ID", Step(plan, "p43-last-index").Command.OutputArguments.Select(static output => output.Name));
    }

    [Fact]
    public void NoStepAnywhereSetsTheAutoVectorsPrefix()
    {
        foreach (var phase in new[] { ProbePhase.PublicApi, ProbePhase.Worker })
        {
            Assert.DoesNotContain(ProbeCatalog.Create(phase, FullManifest(), InteractionModeSettings.Placeholder),
                static step => step.Command.OperationId == ProbePlan.AutoVectorsPrefixOperation);
        }
    }

    // Probe 47: a geometry relationship, and its cases in order

    // Every case of probe 47, in run order. The shipped sequence first; then the cases that vary
    // one setter (Individual Points, then Point Groups, each skipped and empty, with the
    // ignore-empty flag true and then false); then the cases that send only some lists.
    private static readonly string[] AssociatedDataCases =
    [
        "shipped",
        "omit-individual-points-ignore", "empty-individual-points-ignore", "omit-individual-points-keep", "empty-individual-points-keep",
        "omit-point-groups-ignore", "empty-point-groups-ignore", "omit-point-groups-keep", "empty-point-groups-keep",
        "only-point-groups", "only-individual-points", "only-point-clouds", "only-objects", "only-point-groups-objects",
        "only-point-groups-again"
    ];

    private static readonly string[] AssociatedDataLabels = [.. ProbeCatalog.AssociatedDataLists.Select(static list => list.Label)];

    private const string IgnoreEmptyLabel = "Ignore Empty Arguments?";

    [Fact]
    public void ProbeFortySevenSetsTheAssociationsOfAHarnessGeometryRelationship()
    {
        var plan = Select(ProbePhase.Worker, FullManifest(), 47);
        var relationship = Step(plan, "p47-relationship");
        var request = Assert.IsType<Api.MakeGeometryFitOnlyRelationshipRequest>(relationship.Request);

        Assert.Same(ProbeOperations.MakeGeometryFitOnlyRelationship, relationship.Operation);
        Assert.Equal((FixtureNames.Collection, SessionFiveNames.AssociatedRelationship, Api.ItemType.Relationship),
            (request.RelationshipName.CollectionName, request.RelationshipName.ItemName, request.RelationshipName.ItemType));
        Assert.Equal(Api.GeometryType.Plane, request.GeometryType);
        var fitted = Assert.Single(request.PointGroupsToFit);
        Assert.Equal((FixtureNames.Collection, FixtureNames.GroupOne, Api.ObjectType.PointGroup), (fitted.CollectionName, fitted.ObjectName, fitted.ObjectType));
        Assert.Equal("Make Geometry Fit Only Relationship", relationship.Command.StepName);
        Assert.Equal(VariantKind.Shipped, relationship.Variant.Kind);

        // The cases name the cloud and the relationship, so both must succeed with MP code 2.
        Assert.All(new[] { Step(plan, "p47-cloud"), relationship }, static step =>
            Assert.Equal((ProbeOutcomes.Succeeded, "MP code 2"), (step.Acceptable, step.Requirement?.Description)));

        // The cloud and the relationship come first, then the read-back before anything is set.
        var ids = plan.Steps.Where(static step => step.Probe == "47").Select(static step => step.Id).ToList();
        Assert.Equal(["p47-cloud", "p47-relationship", "c47-initial"], ids.Take(3));
        Assert.Equal(["p47-relationship"], Step(plan, "c47-initial").Prerequisites);

        // Every Set and read-back names the harness geometry relationship.
        Assert.All(plan.Steps.Where(static step => step.Probe == "47" && step.Id != "p47-cloud" && step.Id != "p47-relationship"), static step =>
            Assert.Equal(SessionFiveNames.AssociatedRelationship, step.Request switch
            {
                Api.SetRelationshipAssociatedDataRequest set => set.RelationshipName.ItemName,
                Api.GetRelationshipAssociatedDataRequest get => get.RelationshipName.ItemName,
                _ => null
            }));
    }

    [Fact]
    public void ProbeFortySevenRunsEveryCaseInOrderEachReadBackWithoutAControl()
    {
        var plan = Select(ProbePhase.Worker, FullManifest(), 47);
        var ids = plan.Steps.Where(static step => step.Probe == "47").Select(static step => step.Id).ToList();
        string[] expected = ["p47-cloud", "p47-relationship", "c47-initial", .. AssociatedDataCases.SelectMany(static name => new[] { $"p47-{name}", $"c47-{name}" })];

        Assert.Equal(expected, ids);
        Assert.Equal(33, ids.Count);

        // Only the cloud and the relationship must succeed; no case is a control.
        Assert.Equal(["p47-cloud", "p47-relationship"],
            plan.Steps.Where(static step => step.Probe == "47" && step.Requirement is not null).Select(static step => step.Id));
        const ProbeOutcomes readBack = ProbeOutcomes.Succeeded | ProbeOutcomes.MpFailed | ProbeOutcomes.OutputRetrievalFailed;
        foreach (var name in AssociatedDataCases)
        {
            var set = Step(plan, $"p47-{name}");
            var check = Step(plan, $"c47-{name}");
            Assert.Equal(["p47-cloud", "p47-relationship"], set.Prerequisites);
            Assert.Equal(ProbeOutcomes.AnyDeterminateSdkOutcome, set.Acceptable);
            Assert.Equal("Set Relationship Associated Data", set.Command.StepName);
            Assert.Equal([set.Id], check.Prerequisites);
            Assert.Equal(readBack, check.Acceptable);
            Assert.Empty(check.Hypotheses);
            Assert.Equal("Get Relationship Associated Data", check.Command.StepName);
        }

        Assert.Equal(readBack, Step(plan, "c47-initial").Acceptable);
    }

    [Fact]
    public void EachProbeFortySevenCaseSendsWhatItsNameSays()
    {
        var plan = Select(ProbePhase.Worker, FullManifest(), 47);
        var shipped = Step(plan, "p47-shipped");
        Assert.Equal(VariantKind.Shipped, shipped.Variant.Kind);
        Assert.Equal(Described(shipped.ShippedCommand.InputArguments), Described(shipped.Command.InputArguments));
        Assert.Equal(new WorkerBooleanValue(true), Input(shipped, IgnoreEmptyLabel).Value);

        // One setter varied per step, with the flag the case names.
        foreach (var (label, list) in new[] { ("Individual Points", "individual-points"), ("Point Groups", "point-groups") })
        {
            foreach (var (flag, ignore) in new[] { ("ignore", true), ("keep", false) })
            {
                var omitted = Step(plan, $"p47-omit-{list}-{flag}");
                Assert.Equal((VariantKind.OmitArgument, label), (omitted.Variant.Kind, omitted.Variant.ArgumentLabel));
                Assert.Empty(omitted.Variant.AlsoOmitted);
                Assert.Equal(AssociatedDataLabels.Where(other => other != label), Sent(omitted));
                Assert.Equal(new WorkerBooleanValue(ignore), Input(omitted, IgnoreEmptyLabel).Value);

                var empty = Step(plan, $"p47-empty-{list}-{flag}");
                Assert.Equal((VariantKind.EmptyListArgument, label), (empty.Variant.Kind, empty.Variant.ArgumentLabel));
                Assert.Equal(AssociatedDataLabels, Sent(empty));
                var emptied = Input(empty, label);
                var shippedList = Input(shipped, label);
                Assert.Equal((shippedList.Kind, shippedList.SdkBinding), (emptied.Kind, emptied.SdkBinding));
                Assert.Empty(emptied.Value switch
                {
                    WorkerPointNameListValue points => points.Values.Cast<object>(),
                    WorkerCollectionObjectNameListValue objects => objects.Values.Cast<object>(),
                    _ => throw new InvalidOperationException("Unexpected list kind.")
                });
                Assert.Equal(new WorkerBooleanValue(ignore), Input(empty, IgnoreEmptyLabel).Value);

                // Everything but the varied list is the shipped sequence for that flag.
                Assert.Equal(Described(empty.ShippedCommand.InputArguments.Where(argument => argument.Name != label)),
                    Described(empty.Command.InputArguments.Where(argument => argument.Name != label)));
                Assert.Equal(Described(omitted.ShippedCommand.InputArguments.Where(argument => argument.Name != label)),
                    Described(omitted.Command.InputArguments));
            }
        }

        // Only some lists sent: every other list setter skipped in the one step, the flag true.
        foreach (var (name, sent) in new (string, string[])[]
        {
            ("point-groups", ["Point Groups"]), ("individual-points", ["Individual Points"]), ("point-clouds", ["Point Clouds"]),
            ("objects", ["Objects"]), ("point-groups-objects", ["Point Groups", "Objects"]), ("point-groups-again", ["Point Groups"])
        })
        {
            var step = Step(plan, $"p47-only-{name}");
            Assert.Equal(VariantKind.OmitArgument, step.Variant.Kind);
            Assert.Equal(AssociatedDataLabels.Except(sent), step.Variant.OmittedLabels);
            Assert.Equal(sent.Order(StringComparer.Ordinal), Sent(step).Order(StringComparer.Ordinal));
            Assert.Equal(["Relationship Name", .. AssociatedDataLabels.Where(sent.Contains), IgnoreEmptyLabel],
                step.Command.InputArguments.Select(static argument => argument.Name));
            Assert.Equal(new WorkerBooleanValue(true), Input(step, IgnoreEmptyLabel).Value);
            Assert.Equal(Described(step.ShippedCommand.InputArguments.Where(argument => !step.Variant.OmittedLabels.Contains(argument.Name))),
                Described(step.Command.InputArguments));
        }
    }

    private static IEnumerable<string> Sent(ProbeStep step) =>
        step.Command.InputArguments.Select(static argument => argument.Name).Where(AssociatedDataLabels.Contains);

    // Each argument as text, value included, so arguments built by two calls compare by content.
    private static List<string> Described(IEnumerable<WorkerMpInputArgument> arguments) =>
        [.. arguments.Select(static argument =>
            $"{argument.Name}|{argument.Kind}|{argument.SdkBinding}|{JsonSerializer.Serialize(argument.Value, argument.Value.GetType())}")];

    // OmitAll: several setters skipped in one step (probe 47 only)

    private static WorkerMpCommand AssociatedDataCommand(string operationId = ProbePlan.AssociatedDataOperation) => new(
        operationId,
        "Set Relationship Associated Data",
        [
            new WorkerMpInputArgument("Relationship Name", WorkerMpValueKind.CollectionObjectName,
                new WorkerCollectionObjectNameValue("B277", "R47", WorkerObjectTypeValue.Any), "SetCollectionObjectNameArg2"),
            new WorkerMpInputArgument("Individual Points", WorkerMpValueKind.PointNameList,
                new WorkerPointNameListValue([new WorkerPointNameValue("B277", "G1", "P1")]), "SetPointNameRefListArg"),
            new WorkerMpInputArgument("Point Groups", WorkerMpValueKind.CollectionObjectNameList,
                new WorkerCollectionObjectNameListValue([new WorkerCollectionObjectNameValue("B277", "G2", WorkerObjectTypeValue.PointGroup)]),
                "SetCollectionObjectNameRefListArg"),
            new WorkerMpInputArgument("Point Clouds", WorkerMpValueKind.CollectionObjectNameList,
                new WorkerCollectionObjectNameListValue([new WorkerCollectionObjectNameValue("B277", "C47", WorkerObjectTypeValue.Cloud)]),
                "SetCollectionObjectNameRefListArg"),
            new WorkerMpInputArgument("Objects", WorkerMpValueKind.CollectionObjectNameList,
                new WorkerCollectionObjectNameListValue([new WorkerCollectionObjectNameValue("B277", "PA", WorkerObjectTypeValue.Plane)]),
                "SetCollectionObjectNameRefListArg"),
            new WorkerMpInputArgument(IgnoreEmptyLabel, WorkerMpValueKind.Logical, new WorkerBooleanValue(true), "SetBoolArg")
        ],
        []);

    [Fact]
    public void OmitAllSkipsEveryNamedSetterAndNothingElse()
    {
        var shipped = AssociatedDataCommand();
        var variant = CommandVariant.OmitAll("Point Clouds", "Individual Points", "Objects");
        var varied = variant.Apply(shipped);

        Assert.Equal(["Relationship Name", "Point Groups", IgnoreEmptyLabel], varied.InputArguments.Select(static argument => argument.Name));
        Assert.Equal((shipped.OperationId, shipped.StepName), (varied.OperationId, varied.StepName));
        Assert.Same(shipped.InputArguments[2], varied.InputArguments[1]);
        Assert.Equal(shipped.OutputArguments, varied.OutputArguments);
        Assert.Equal(["Point Clouds", "Individual Points", "Objects"], variant.OmittedLabels);
        Assert.Equal((VariantKind.OmitArgument, "Point Clouds"), (variant.Kind, variant.ArgumentLabel));

        // Each skipped label is reported as omitted; every other label as sent.
        Assert.All(variant.OmittedLabels, label => Assert.Equal("omitted", variant.TreatmentOf(label)));
        Assert.All(varied.InputArguments, argument => Assert.Equal("value", variant.TreatmentOf(argument.Name)));
        Assert.Empty(CommandVariant.Omit("Objects").AlsoOmitted);
        Assert.Equal(["Objects"], CommandVariant.Omit("Objects").OmittedLabels);
        Assert.Empty(CommandVariant.EmptyList("Objects").OmittedLabels);
    }

    [Fact]
    public void OmitAllRefusesAnUnknownRepeatedOrMissingLabel()
    {
        var shipped = AssociatedDataCommand();

        // Every label must name exactly one shipped input, the first one and each further one.
        Assert.Throws<InvalidOperationException>(() => CommandVariant.OmitAll("Individual Points", "Missing").Apply(shipped));
        Assert.Throws<InvalidOperationException>(() => CommandVariant.OmitAll("Missing", "Individual Points").Apply(shipped));
        Assert.Throws<InvalidOperationException>(() => CommandVariant.OmitAll("Individual Points", "point groups").Apply(shipped));
        Assert.Throws<ArgumentException>(() => CommandVariant.OmitAll("Objects", "Objects"));
        Assert.Throws<ArgumentException>(() => CommandVariant.OmitAll("Objects", "Point Clouds", "Objects"));
        Assert.Throws<ArgumentException>(() => CommandVariant.OmitAll("Objects"));
        Assert.Throws<ArgumentException>(() => CommandVariant.OmitAll("Objects", " "));
        Assert.Throws<ArgumentException>(() => CommandVariant.OmitAll(" ", "Objects"));
    }

    [Fact]
    public void ThePlanAcceptsSeveralSkippedSettersOnlyAmongTheAssociatedDataLists()
    {
        var plan = Select(ProbePhase.Worker, FullManifest(), 47, 49);
        var only = Step(plan, "p47-only-point-groups") with { Prerequisites = [] };
        ProbePlan.Validate(ProbePhase.Worker, [only]);

        // Another of its labels, a non-list label, or another operation: refused before anything is sent.
        Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker,
            [only with { Variant = CommandVariant.OmitAll("Individual Points", "Relationship Name") }]));
        Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker,
            [only with { Variant = CommandVariant.OmitAll("Objects", IgnoreEmptyLabel) }]));
        var summary = Step(plan, "p49-shipped") with { Prerequisites = [], Variant = CommandVariant.OmitAll(ProbeCatalog.SummaryListLabel, "Summary Table Name") };
        var exception = Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker, [summary]));
        Assert.Contains("skips several setters outside the list setters of Set Relationship Associated Data", exception.Message, StringComparison.Ordinal);

        // An unknown label fails when the plan builds the command.
        Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker,
            [only with { Variant = CommandVariant.OmitAll("Objects", "Missing") }]));

        // One skipped setter stays allowed on any operation, as before.
        ProbePlan.Validate(ProbePhase.Worker, [Step(plan, "p49-shipped") with { Prerequisites = [], Variant = CommandVariant.Omit("Summary Table Name") }]);
    }

    [Fact]
    public void TheDryRunAndTheRecordNameEverySkippedSetter()
    {
        var plan = Select(ProbePhase.Worker, FullManifest(), 47);
        var step = Step(plan, "p47-only-point-groups");
        var lines = ProbePlan.DescribeSequence(step);

        Assert.Equal(
        [
            "SetStep \"Set Relationship Associated Data\"",
            "SetCollectionObjectNameArg2 \"Relationship Name\" = value",
            "SetPointNameRefListArg \"Individual Points\" OMITTED (setter not called)",
            "SetCollectionObjectNameRefListArg \"Point Groups\" = value",
            "SetCollectionObjectNameRefListArg \"Point Clouds\" OMITTED (setter not called)",
            "SetCollectionObjectNameRefListArg \"Objects\" OMITTED (setter not called)",
            "SetBoolArg \"Ignore Empty Arguments?\" = value",
            "ExecuteStep; GetMPStepResult (MP code 2 is success)"
        ], lines);
        var dryRun = plan.RenderDryRun();
        Assert.Contains(string.Join('\n', lines.Select(static line => "      " + line)), dryRun, StringComparison.Ordinal);
        Assert.Equal("setters `Individual Points`, `Point Clouds`, `Objects` skipped", ProbeRecorder.VariantText(step));
        Assert.Equal("setter `Point Groups` skipped", ProbeRecorder.VariantText(Step(plan, "p47-omit-point-groups-keep")));
        Assert.Equal("`Individual Points` empty list", ProbeRecorder.VariantText(Step(plan, "p47-empty-individual-points-ignore")));
        Assert.Contains("SetPointNameRefListArg \"Individual Points\" = EMPTY LIST", dryRun, StringComparison.Ordinal);

        // The records as written: the step's Markdown row names all three skipped setters, its
        // JSON sequence skips all three, and its JSON variant keeps the first as its argument.
        string[] skipped = ["Individual Points", "Point Clouds", "Objects"];
        var record = ProbeSession.DryRun(plan, Clock);
        var row = Assert.Single(ProbeRecorder.ToMarkdown(record).Split('\n'),
            static line => line.StartsWith("| `p47-only-point-groups` |", StringComparison.Ordinal));
        Assert.All(skipped, label => Assert.Contains($"`{label}`", row, StringComparison.Ordinal));
        Assert.DoesNotContain("`Point Groups`", row, StringComparison.Ordinal);

        using var document = JsonDocument.Parse(ProbeRecorder.ToJson(record));
        var json = Assert.Single(document.RootElement.GetProperty("steps").EnumerateArray(),
            static entry => entry.GetProperty("id").GetString() == "p47-only-point-groups");
        var sequence = json.GetProperty("sequence").EnumerateArray().Select(static line => line.GetString()!).ToList();
        Assert.Equal(lines, sequence);
        Assert.All(skipped, label => Assert.Single(sequence, line => line.Contains($"\"{label}\" OMITTED (setter not called)", StringComparison.Ordinal)));
        var variant = json.GetProperty("variant");
        Assert.Equal(("omit-argument", skipped[0]), (variant.GetProperty("kind").GetString(), variant.GetProperty("argument").GetString()));
    }

    // The empty point name list (probe 47 only)

    [Fact]
    public void ThePlanAcceptsAnEmptyPointNameListOnlyAsTheAssociatedIndividualPoints()
    {
        var worker = Select(ProbePhase.Worker, FullManifest(), 47);
        var empty = Step(worker, "p47-empty-individual-points-ignore") with { Prerequisites = [] };
        ProbePlan.Validate(ProbePhase.Worker, [empty]);
        Assert.Empty(Assert.IsType<WorkerPointNameListValue>(Input(empty, "Individual Points").Value).Values);

        // The empty point name list exists as a value, but another operation's point name list
        // is refused, here probe 38's projection sources sent from the worker phase.
        var projection = Step(Select(ProbePhase.PublicApi, FullManifest(), 38), "p38-project-y");
        var label = projection.ShippedCommand.InputArguments.Single(static argument => argument.Kind == WorkerMpValueKind.PointNameList).Name;
        var elsewhere = projection with
        {
            Phase = ProbePhase.Worker,
            Variant = CommandVariant.EmptyList(label),
            Prerequisites = [],
            RequiredFixture = null
        };
        Assert.Empty(Assert.IsType<WorkerPointNameListValue>(elsewhere.Command.InputArguments.Single(argument => argument.Name == label).Value).Values);
        var exception = Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker, [elsewhere]));
        Assert.Contains("empties a point name list other than the Individual Points of Set Relationship Associated Data", exception.Message, StringComparison.Ordinal);

        // A collection object name list may still be emptied, as probes 33 and 47 do.
        ProbePlan.Validate(ProbePhase.Worker, [Step(worker, "p47-empty-point-groups-keep") with { Prerequisites = [] }]);
    }

    [Fact]
    public void TheExtractGeometryStepsEachSkipOneSetterAfterAShippedControl()
    {
        if (!OnThisTarget(48))
        {
            Assert.Throws<ProbeUsageException>(() => Select(ProbePhase.Worker, FullManifest(), 48));
            return;
        }

        var plan = Select(ProbePhase.Worker, FullManifest(), 48);
        var ids = plan.Steps.Where(static step => step.Probe == "48").Select(static step => step.Id).ToList();
        Assert.True(ids.IndexOf("p48-shipped") < ids.IndexOf("p48-omit-bounding"));
        Assert.Equal(VariantKind.Shipped, Step(plan, "p48-shipped").Variant.Kind);
        foreach (var (id, label) in new[] { ("p48-omit-bounding", "Bounding Points"), ("p48-omit-seed", "Seed Points"), ("p48-omit-type", "Geometry Type") })
        {
            var step = Step(plan, id);
            Assert.Equal((VariantKind.OmitArgument, label), (step.Variant.Kind, step.Variant.ArgumentLabel));
            Assert.Equal(step.ShippedCommand.InputArguments.Count - 1, step.Command.InputArguments.Count);
            Assert.Equal(["p48-shipped"], step.Prerequisites);
        }
    }

    // Probe 49: a geometry relationship, and the one new variation

    [Fact]
    public void ProbeFortyNineSummarizesAHarnessGeometryRelationshipMadeFirst()
    {
        var plan = Select(ProbePhase.Worker, FullManifest(), 49);
        var geometry = Step(plan, "p49-geometry");
        var request = Assert.IsType<Api.MakeGeometryFitOnlyRelationshipRequest>(geometry.Request);

        Assert.Same(ProbeOperations.MakeGeometryFitOnlyRelationship, geometry.Operation);
        Assert.Equal((FixtureNames.Collection, SessionFiveNames.SummaryRelationship, Api.ItemType.Relationship),
            (request.RelationshipName.CollectionName, request.RelationshipName.ItemName, request.RelationshipName.ItemType));
        Assert.Equal(Api.GeometryType.Plane, request.GeometryType);
        Assert.Equal(FixtureNames.GroupOne, Assert.Single(request.PointGroupsToFit).ObjectName);
        Assert.Equal((ProbeOutcomes.Succeeded, "MP code 2"), (geometry.Acceptable, geometry.Requirement?.Description));
        Assert.Empty(geometry.Prerequisites);

        // The relationship steps name it; the feature check steps do not depend on it.
        Assert.Equal(["p49-geometry", "p49-shipped", "p49-relationship", "p49-feature-shipped", "p49-feature-typed"],
            plan.Steps.Where(static step => step.Probe == "49").Select(static step => step.Id));
        Assert.Equal(["p49-geometry"], Step(plan, "p49-shipped").Prerequisites);
        Assert.Equal(["p49-shipped"], Step(plan, "p49-relationship").Prerequisites);
        foreach (var id in new[] { "p49-shipped", "p49-relationship" })
        {
            var named = Assert.Single(((Api.GenerateGeometryRelationshipSummaryRequest)Step(plan, id).Request).RelationshipRefList);
            Assert.Equal((FixtureNames.Collection, SessionFiveNames.SummaryRelationship), (named.CollectionName, named.ItemName));
        }

        Assert.DoesNotContain("p49-geometry", Step(plan, "p49-feature-typed").Prerequisites);
        Assert.Empty(Step(plan, "p49-feature-shipped").Prerequisites);
    }

    [Fact]
    public void TheRetypedEntryIsTheStepsOneVariation()
    {
        var plan = Select(ProbePhase.Worker, FullManifest(), 49);
        var shipped = Input(Step(plan, "p49-shipped"), ProbeCatalog.SummaryListLabel);
        var relationship = Input(Step(plan, "p49-relationship"), ProbeCatalog.SummaryListLabel);
        var feature = Input(Step(plan, "p49-feature-typed"), ProbeCatalog.SummaryListLabel);

        Assert.Equal(WorkerMpValueKind.CollectionItemNameList, shipped.Kind);
        Assert.Equal(WorkerItemTypeValue.Any, Assert.Single(Assert.IsType<WorkerCollectionItemNameListValue>(shipped.Value).Values).ItemType);
        Assert.Equal((WorkerMpValueKind.CollectionItemNameList, shipped.SdkBinding), (relationship.Kind, relationship.SdkBinding));
        var entry = Assert.Single(Assert.IsType<WorkerCollectionItemNameListValue>(relationship.Value).Values);
        Assert.Equal((FixtureNames.Collection, SessionFiveNames.SummaryRelationship, WorkerItemTypeValue.Relationship), (entry.CollectionName, entry.ItemName, entry.ItemType));
        Assert.Equal(WorkerItemTypeValue.FeatureCheck, Assert.Single(Assert.IsType<WorkerCollectionItemNameListValue>(feature.Value).Values).ItemType);
        Assert.Equal(FixtureKeys.FeatureCheck, Step(plan, "p49-feature-typed").RequiredFixture);

        // Everything else in the step is the shipped sequence.
        var step = Step(plan, "p49-relationship");
        Assert.Equal(step.ShippedCommand.StepName, step.Command.StepName);
        Assert.Equal(step.ShippedCommand.InputArguments.Where(static argument => argument.Name != ProbeCatalog.SummaryListLabel),
            step.Command.InputArguments.Where(static argument => argument.Name != ProbeCatalog.SummaryListLabel));
        Assert.Equal(ProbeOutcomes.AnyDeterminateSdkOutcome, step.Acceptable);

        var dryRun = plan.RenderDryRun();
        Assert.Contains("\"Relationship Ref List\" = value, entry 1 typed Relationship (shipped: Any)", dryRun, StringComparison.Ordinal);
        Assert.Contains("\"Relationship Ref List\" = value, entry 1 typed FeatureCheck (shipped: Any)", dryRun, StringComparison.Ordinal);
        Assert.DoesNotContain(TestSupport.Sentinel, dryRun, StringComparison.Ordinal);
    }

    private static WorkerMpCommand SummaryCommand(params WorkerItemTypeValue[] types) => new(
        ProbePlan.RetypeOperation,
        "Shipped Step",
        [
            new WorkerMpInputArgument(ProbeCatalog.SummaryListLabel, WorkerMpValueKind.CollectionItemNameList,
                new WorkerCollectionItemNameListValue([.. types.Select(static (type, index) =>
                    new WorkerCollectionItemNameValue("B277", $"R{index + 1}", type))]),
                "SetCollectionObjectNameRefListArg"),
            new WorkerMpInputArgument("Summary Table Name", WorkerMpValueKind.Text, new WorkerTextValue("T"), "SetStringArg")
        ],
        []);

    [Fact]
    public void ARetypeChangesOneEntryAndRefusesASecondVariation()
    {
        var retype = CommandVariant.RetypeListEntry(ProbeCatalog.SummaryListLabel, 1, WorkerItemTypeValue.Relationship);
        var once = retype.Apply(SummaryCommand(WorkerItemTypeValue.Any, WorkerItemTypeValue.Any));
        var entries = Assert.IsType<WorkerCollectionItemNameListValue>(once.InputArguments[0].Value).Values;

        Assert.Equal([WorkerItemTypeValue.Any, WorkerItemTypeValue.Relationship], entries.Select(static entry => entry.ItemType));
        Assert.Equal(["R1", "R2"], entries.Select(static entry => entry.ItemName));
        Assert.Equal("SetCollectionObjectNameRefListArg", once.InputArguments[0].SdkBinding);
        Assert.Equal(SummaryCommand().InputArguments[1], once.InputArguments[1]);

        // A list that a variation already changed, or that is not all Any, or too short: refused.
        Assert.Throws<InvalidOperationException>(() => retype.Apply(once));
        Assert.Throws<InvalidOperationException>(() => CommandVariant.RetypeListEntry(ProbeCatalog.SummaryListLabel, 0, WorkerItemTypeValue.FeatureCheck).Apply(once));
        Assert.Throws<InvalidOperationException>(() => retype.Apply(SummaryCommand(WorkerItemTypeValue.Any, WorkerItemTypeValue.Alignment)));
        Assert.Throws<InvalidOperationException>(() => retype.Apply(SummaryCommand(WorkerItemTypeValue.Any)));
        Assert.Throws<InvalidOperationException>(() => CommandVariant.RetypeListEntry("Summary Table Name", 0, WorkerItemTypeValue.Relationship)
            .Apply(SummaryCommand(WorkerItemTypeValue.Any)));
        Assert.Throws<ArgumentException>(() => CommandVariant.RetypeListEntry(ProbeCatalog.SummaryListLabel, 0, WorkerItemTypeValue.Any));
        Assert.Throws<ArgumentException>(() => CommandVariant.RetypeListEntry(ProbeCatalog.SummaryListLabel, 0, WorkerItemTypeValue.Unspecified));
        Assert.Throws<ArgumentOutOfRangeException>(() => CommandVariant.RetypeListEntry(ProbeCatalog.SummaryListLabel, -1, WorkerItemTypeValue.Relationship));
        Assert.Equal("retyped", retype.TreatmentOf(ProbeCatalog.SummaryListLabel));
    }

    [Fact]
    public void ThePlanAcceptsARetypeOnlyOnTheReviewedListAndTypes()
    {
        var plan = Select(ProbePhase.Worker, FullManifest(), WorkerRun);
        var approved = Step(plan, "p49-relationship") with { Prerequisites = [] };
        var points = Step(plan, "p47-omit-point-groups-ignore") with { Prerequisites = [] };

        ProbePlan.Validate(ProbePhase.Worker, [approved]);
        Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker,
            [approved with { Variant = CommandVariant.RetypeListEntry(ProbeCatalog.SummaryListLabel, 0, WorkerItemTypeValue.Alignment) }]));
        Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker,
            [points with { Variant = CommandVariant.RetypeListEntry("Point Groups", 0, WorkerItemTypeValue.Relationship) }]));
        Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker,
            [approved with { Acceptable = ProbeOutcomes.Succeeded }]));
    }

    [Fact]
    public async Task TheRecordNamesTheRetypedEntryAndItsType()
    {
        var plan = Select(ProbePhase.Worker, FullManifest(), 49);
        var record = await Run(plan, TestSupport.Succeeding);
        using var document = JsonDocument.Parse(ProbeRecorder.ToJson(record));
        var steps = document.RootElement.GetProperty("steps").EnumerateArray().ToDictionary(static step => step.GetProperty("id").GetString()!);
        var variant = steps["p49-relationship"].GetProperty("variant");

        Assert.True(record.Completed);
        Assert.Equal(8, ProbeRecorder.SchemaVersion);
        Assert.Equal(("replace-list-entry-item-type", ProbeCatalog.SummaryListLabel, 0, "Relationship"),
            (variant.GetProperty("kind").GetString(), variant.GetProperty("argument").GetString(),
                variant.GetProperty("entry_index").GetInt32(), variant.GetProperty("item_type").GetString()));
        Assert.Equal(JsonValueKind.Null, steps["p49-shipped"].GetProperty("variant").GetProperty("entry_index").ValueKind);
        Assert.Equal(JsonValueKind.Null, steps["p49-shipped"].GetProperty("json_file").ValueKind);
        Assert.Contains("entry 1 typed Relationship", ProbeRecorder.ToMarkdown(record), StringComparison.Ordinal);
        Assert.DoesNotContain(TestSupport.Sentinel, ProbeRecorder.ToJson(record) + ProbeRecorder.ToMarkdown(record), StringComparison.Ordinal);
    }

    // Probe 40: the JSON files

    [Fact]
    public void AJsonFileIsPreparedInTheHarnessDirectoryAndObservedByFlagsOnly()
    {
        var root = Directory.CreateTempSubdirectory("briosa-json-");
        try
        {
            var area = ProbeFileArea.At(Path.Combine(root.FullName, "area"));
            var absent = new ProbeJsonFile(area, "absent.json", harnessWritesBefore: false);
            var existing = new ProbeJsonFile(area, "existing.json", harnessWritesBefore: true);
            (string, string) Flags(ProbeJsonFile file)
            {
                var observed = file.Observe();
                return (observed["json_file_exists_after"], observed["json_file_created_or_changed"]);
            }

            Assert.False(Directory.Exists(area.DirectoryPath));
            Assert.True(absent.TryPrepare());
            Assert.True(Directory.Exists(area.DirectoryPath));
            Assert.Equal(("false", "false"), Flags(absent));
            File.WriteAllText(absent.Path, "{\"written\":true}");
            Assert.Equal(("true", "true"), Flags(absent));

            Assert.True(existing.TryPrepare());
            Assert.Equal(ProbeJsonFile.HarnessContent, File.ReadAllText(existing.Path));
            Assert.Equal(("true", "false"), Flags(existing));
            File.WriteAllText(existing.Path, "{\"changed\":true}");
            Assert.Equal(("true", "true"), Flags(existing));
            File.Delete(existing.Path);
            Assert.Equal(("false", "true"), Flags(existing));

            // A file that should be absent but exists is never overwritten, and the step is not sent.
            Assert.False(absent.TryPrepare());

            // A directory the harness did not create is not its own.
            Assert.False(new ProbeJsonFile(ProbeFileArea.At(root.FullName), "other.json", harnessWritesBefore: true).TryPrepare());
            Assert.False(File.Exists(Path.Combine(root.FullName, "other.json")));

            Assert.Throws<ArgumentException>(() => area.FilePath(Path.Combine("sub", "file.json")));
            Assert.Throws<ArgumentException>(() => area.FilePath(".." + Path.DirectorySeparatorChar + "file.json"));
            Assert.StartsWith(Path.Combine(Path.GetTempPath(), ProbeFileArea.DirectoryPrefix), ProbeFileArea.Create().DirectoryPath, StringComparison.Ordinal);
            Assert.NotEqual(ProbeFileArea.Create().DirectoryPath, ProbeFileArea.Create().DirectoryPath);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task TheSessionRecordsTheFileFlagsButNeverThePath()
    {
        var plan = Select(ProbePhase.PublicApi, FullManifest(), 40);
        var area = Step(plan, "p40-file-absent").JsonFile!.Area;
        try
        {
            Assert.Same(area, Step(plan, "p40-file-existing").JsonFile!.Area);
            _ = plan.RenderDryRun();
            Assert.False(Directory.Exists(area.DirectoryPath));

            // The fake writes the absent file, as SpatialAnalyzer would if it writes, and leaves the other.
            var record = await Run(plan, step =>
            {
                if (step.Id == "p40-file-absent")
                {
                    File.WriteAllText(step.JsonFile!.Path, "{}");
                }

                return TestSupport.Succeeding(step);
            });
            ProbeStepRecord Of(string id) => record.Steps.Single(step => step.Step.Id == id);
            var json = ProbeRecorder.ToJson(record);
            var markdown = ProbeRecorder.ToMarkdown(record);

            Assert.True(record.Completed);
            Assert.Equal(("true", "true"), (Of("p40-file-absent").Outcome!.Observations["json_file_exists_after"],
                Of("p40-file-absent").Outcome!.Observations["json_file_created_or_changed"]));
            Assert.True(Assert.Single(Of("p40-file-absent").Hypotheses).Matched);
            Assert.Equal(("true", "false"), (Of("p40-file-existing").Outcome!.Observations["json_file_exists_after"],
                Of("p40-file-existing").Outcome!.Observations["json_file_created_or_changed"]));
            Assert.False(Assert.Single(Of("p40-file-existing").Hypotheses).Matched);
            using var document = JsonDocument.Parse(json);
            var steps = document.RootElement.GetProperty("steps").EnumerateArray().ToDictionary(static step => step.GetProperty("id").GetString()!);
            Assert.False(steps["p40-file-absent"].GetProperty("json_file").GetProperty("harness_writes_before").GetBoolean());
            Assert.True(steps["p40-file-existing"].GetProperty("json_file").GetProperty("harness_writes_before").GetBoolean());
            foreach (var text in new[] { json, markdown, plan.RenderDryRun() })
            {
                Assert.DoesNotContain(ProbeFileArea.DirectoryPrefix, text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(Path.GetFileName(area.DirectoryPath), text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("p40-absent.json", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("p40-existing.json", text, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            RemoveFileAreas(plan);
        }
    }

    [Fact]
    public async Task AJsonFileTheHarnessCannotPrepareStopsTheRunBeforeTheStepIsSent()
    {
        var plan = Select(ProbePhase.PublicApi, FullManifest(), 40);
        var area = Step(plan, "p40-file-absent").JsonFile!.Area;
        try
        {
            // The directory exists before the run, so it is not the harness's own.
            Directory.CreateDirectory(area.DirectoryPath);
            var transport = new FakeTransport(plan.Phase, TestSupport.Succeeding);
            var record = await Run(plan, TestSupport.Succeeding, transport);

            Assert.Equal((ProbeSession.JsonFileStop, "p40-file-absent"), (record.StopReason, record.StoppedAt));
            Assert.DoesNotContain("p40-file-absent", transport.Executed);
            Assert.DoesNotContain("p40-file-existing", transport.Executed);
            Assert.Equal(StepClassification.Refused, record.Steps.Single(static step => step.Step.Id == "p40-file-absent").Classification);
            Assert.Empty(Directory.EnumerateFileSystemEntries(area.DirectoryPath));
        }
        finally
        {
            RemoveFileAreas(plan);
        }
    }

    [Fact]
    public void ThePlanRefusesAJsonFileItsRequestDoesNotNameOrThatTwoStepsShare()
    {
        var plan = Select(ProbePhase.PublicApi, FullManifest(), 40);
        var step = Step(plan, "p40-file-absent") with { Prerequisites = [] };
        var elsewhere = new ProbeJsonFile(ProbeFileArea.Create(), "p40-absent.json", harnessWritesBefore: false);

        ProbePlan.Validate(ProbePhase.PublicApi, [step]);
        Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.PublicApi, [step with { JsonFile = elsewhere }]));
        Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.PublicApi, [step, step with { Id = "p40-file-again" }]));
        Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.PublicApi,
            [Step(plan, "p40-grid") with { JsonFile = step.JsonFile }]));
    }

    // Probes 38 and 46: the projection surface the harness makes

    private static readonly string[] SurfaceSetupSteps = ["s-plane-PS38", "s-surface-S38"];

    [Fact]
    public void TheHarnessMakesTheManifestsSurfaceInTwoSetupStepsBeforeItIsUsed()
    {
        var manifest = FullManifest();
        var plan = Select(ProbePhase.PublicApi, manifest, PublicRun);
        var ids = plan.Steps.Select(static step => step.Id).ToList();
        var surface = manifest.ProjectionSurface!;

        var plane = Step(plan, "s-plane-PS38");
        var made = Step(plan, "s-surface-S38");
        Assert.All(new[] { plane, made }, static step =>
        {
            Assert.Equal((ProbeStepKind.Setup, "setup", ProbeOutcomes.Succeeded), (step.Kind, step.Probe, step.Acceptable));
            Assert.Equal(ProbeCatalog.SurfaceProbes, step.PreparesProbes);
            Assert.Null(step.RequiredFixture);
            Assert.Null(step.CreatesFixture);
        });
        Assert.Same(ProbeOperations.ConstructPlane, plane.Operation);
        Assert.Same(ProbeOperations.ConstructSurfaceFromPlane, made.Operation);

        // A plane in y = 200, normal +Y, 400 on a side, named after the manifest's surface in its
        // collection, then that plane converted to the surface the manifest names.
        var planeRequest = Assert.IsType<Api.ConstructPlaneRequest>(plane.Request);
        Assert.Equal((surface.Collection, surface.Name + " plane", Api.ObjectType.Plane),
            (planeRequest.PlaneName.CollectionName, planeRequest.PlaneName.ObjectName, planeRequest.PlaneName.ObjectType));
        Assert.Equal((50.0, 200.0, 0.0), (planeRequest.PlaneCenter.X, planeRequest.PlaneCenter.Y, planeRequest.PlaneCenter.Z));
        Assert.Equal((0.0, 1.0, 0.0), (planeRequest.PlaneNormal.X, planeRequest.PlaneNormal.Y, planeRequest.PlaneNormal.Z));
        Assert.Equal(400, planeRequest.PlaneEdgeDimension);
        var surfaceRequest = Assert.IsType<Api.ConstructSurfaceFromPlaneRequest>(made.Request);
        Assert.Equal((surface.Collection, surface.Name, Api.ObjectType.Surface),
            (surfaceRequest.ResultingSurfaceName.CollectionName, surfaceRequest.ResultingSurfaceName.ObjectName, surfaceRequest.ResultingSurfaceName.ObjectType));
        Assert.Equal(planeRequest.PlaneName, surfaceRequest.PlaneName);

        // Both run after probe 38's frame steps and before any step that names the surface.
        Assert.Equal(ids.IndexOf("s-plane-PS38") + 1, ids.IndexOf("s-surface-S38"));
        Assert.True(ids.IndexOf("c38-copy") < ids.IndexOf("s-plane-PS38"));
        Assert.True(ids.IndexOf("s-surface-S38") < ids.IndexOf("p38-active-collection"));
        var projection = (Api.ConstructPointsAtProjectionOnSurfacesParallelToWcfAxisRequest)Step(plan, "p38-project-y").Request;
        Assert.Equal(surfaceRequest.ResultingSurfaceName, Assert.Single(projection.SurfaceList));
        var intersection = (Api.ConstructPointsAtIntersectionOfPrincipalObjectAxesAndSurfacesRequest)Step(plan, "p46-point-suffix-absent").Request;
        Assert.Equal(surfaceRequest.ResultingSurfaceName, Assert.Single(intersection.SurfaceList));
    }

    [Fact]
    public void TheSurfaceSetupStepsArePlannedOnlyWithTheManifestsSurfaceAndAProbeThatUsesIt()
    {
        bool HasSurfaceSteps(ProbePlan plan) => SurfaceSetupSteps.All(id => plan.CatalogSteps.Any(step => step.Id == id));
        bool HasNone(ProbePlan plan) => !plan.CatalogSteps.Any(step => SurfaceSetupSteps.Contains(step.Id));

        // With the manifest's surface: in a plan that holds probe 38 or 46.
        Assert.True(HasSurfaceSteps(Select(ProbePhase.PublicApi, FullManifest(), 38)));
        Assert.True(HasSurfaceSteps(Select(ProbePhase.PublicApi, FullManifest(), 46)));
        Assert.True(HasSurfaceSteps(Select(ProbePhase.PublicApi, FullManifest(), 38, 46)));

        // Not with probe 42 alone, nor with another public probe, nor in the default plan.
        Assert.True(HasNone(Select(ProbePhase.PublicApi, FullManifest(), 42)));
        Assert.True(HasNone(Select(ProbePhase.PublicApi, FullManifest(), 41, 44)));
        Assert.True(HasNone(ProbePlan.Create(ProbePhase.PublicApi, FullManifest())));
        Assert.True(HasNone(ProbePlan.Create(ProbePhase.PublicApi, FixtureManifest.Placeholder)));
        Assert.True(HasNone(ProbePlan.Create(ProbePhase.PublicApi, FullManifest(), [12])));

        // Without the manifest's surface: never, and its steps are recorded as missing.
        var without = Select(ProbePhase.PublicApi, TestSupport.SentinelManifest(), 38, 46);
        Assert.True(HasNone(without));
        Assert.Contains(FixtureKeys.ProjectionSurface, without.MissingFixtures);

        // The worker phase never makes it.
        Assert.True(HasNone(Select(ProbePhase.Worker, FullManifest(), WorkerRun)));
    }

    // A manifest with every session 5 key, its projection_surface entry given as JSON.
    private static FixtureManifest ManifestWithSurface(string projectionSurface) => FixtureManifest.Parse($$"""
        {
          "schema_version": 1,
          "spatial_analyzer_target": "{{ProbeTarget.SpatialAnalyzerTarget}}",
          "usmn_instruments": [ { "collection": "M", "instrument_id": 0 }, { "collection": "M", "instrument_id": 1 } ],
          "usmn_nominals_group": { "collection": "M", "name": "Nominals" },
          "template_chart_name": "T",
          "ui_profile_file": "C:\\p\\profile.xml",
          "projection_surface": {{projectionSurface}},
          "robot_link": { "collection": "M", "machine_id": 2, "link_name": "Link" },
          "picture_callout": { "view": { "collection": "M", "name": "View" }, "picture": { "collection": "M", "name": "Picture" } },
          "feature_check": { "collection": "M", "name": "Check" }
        }
        """);

    private static IEnumerable<(string Id, string Sequence)> Sequences(ProbePlan plan, Func<ProbeStep, bool> include) =>
        plan.Steps.Where(include).Select(static step => (step.Id, string.Join('\n', ProbePlan.DescribeSequence(step))));

    // Without construct, or with it false, projection_surface names an existing surface, as before
    // the harness could make it: no setup step makes it, and probes 38 and 46 name it. With
    // construct true, the two setup steps make it. The dry run shows which: the two steps are
    // printed, or not. No other step changes.
    [Theory]
    [InlineData("", false)]
    [InlineData(", \"construct\": false", false)]
    [InlineData(", \"construct\": true", true)]
    public void TheHarnessMakesTheSurfaceOnlyWhenTheManifestAsksForIt(string construct, bool made)
    {
        var manifest = ManifestWithSurface($$"""{ "collection": "M", "name": "Surface"{{construct}} }""");
        var constructing = Select(ProbePhase.PublicApi, ManifestWithSurface("""{ "collection": "M", "name": "Surface", "construct": true }"""), PublicRun);
        var plan = Select(ProbePhase.PublicApi, manifest, PublicRun);
        var dryRun = plan.RenderDryRun();

        Assert.Equal(made, manifest.ProjectionSurface!.Construct);
        Assert.Empty(plan.MissingFixtures);
        Assert.All(SurfaceSetupSteps, id =>
        {
            Assert.Equal(made, plan.Steps.Any(step => step.Id == id));
            Assert.Equal(made, dryRun.Contains(id, StringComparison.Ordinal));
        });
        Assert.Equal(constructing.Steps.Count - (made ? 0 : SurfaceSetupSteps.Length), plan.Steps.Count);

        // Either way every projection and intersection step is planned and names the manifest's surface.
        foreach (var id in new[] { "p38-project-y", "p46-point-suffix-absent", "p46-point-suffix-default" })
        {
            var surfaces = Step(plan, id).Request switch
            {
                Api.ConstructPointsAtProjectionOnSurfacesParallelToWcfAxisRequest projection => projection.SurfaceList,
                Api.ConstructPointsAtIntersectionOfPrincipalObjectAxesAndSurfacesRequest intersection => intersection.SurfaceList,
                _ => throw new InvalidOperationException(id)
            };
            Assert.Contains(plan.Steps, step => step.Id == id);
            Assert.Equal(("M", "Surface", Api.ObjectType.Surface), (surfaces.Single().CollectionName, surfaces.Single().ObjectName, surfaces.Single().ObjectType));
        }

        // Every other step sends the same sequence in the same order as in the constructing form.
        Assert.Equal(Sequences(constructing, static step => !SurfaceSetupSteps.Contains(step.Id)), Sequences(plan, static _ => true)
            .Where(static step => !SurfaceSetupSteps.Contains(step.Id)));

        // A plan without probe 38 or 46 never makes it, whatever the form.
        Assert.DoesNotContain(Select(ProbePhase.PublicApi, manifest, 42).Steps, static step => SurfaceSetupSteps.Contains(step.Id));
        Assert.Equal(made, Select(ProbePhase.PublicApi, manifest, 46).Steps.Any(static step => SurfaceSetupSteps.Contains(step.Id)));
    }

    // construct is read as true or false only; anything else is refused when the manifest is
    // read, with the harness's own message. No other key takes construct.
    [Theory]
    [InlineData("\"yes\"")]
    [InlineData("\"true\"")]
    [InlineData("1")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void TheManifestRefusesAConstructValueThatIsNotTrueOrFalse(string value)
    {
        var exception = Assert.Throws<InvalidDataException>(() =>
            ManifestWithSurface($$"""{ "collection": "M", "name": "Surface", "construct": {{value}} }"""));

        Assert.Equal("projection_surface construct must be true or false when given.", exception.Message);
        Assert.ThrowsAny<JsonException>(() => FixtureManifest.Parse(
            """{ "feature_check": { "collection": "M", "name": "Check", "construct": true } }"""));
    }

    // A repeated key is refused when the manifest is read, so a second construct cannot hide a
    // first one that is not true or false, or turn a false into a true.
    [Theory]
    [InlineData("\"yes\", \"construct\": true")]
    [InlineData("false, \"construct\": true")]
    public void TheManifestRefusesARepeatedConstructKey(string values)
    {
        Assert.ThrowsAny<JsonException>(() =>
            ManifestWithSurface($$"""{ "collection": "M", "name": "Surface", "construct": {{values}} }"""));
    }

    [Fact]
    public void OnlyASetupStepMayNameTheProbesItPrepares()
    {
        var plan = Select(ProbePhase.PublicApi, FullManifest(), 38);
        ProbePlan.Validate(ProbePhase.PublicApi, [Step(plan, "s-plane-PS38")]);

        var probe = Step(plan, "p38-frame") with { PreparesProbes = ["38"] };
        var exception = Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.PublicApi, [probe]));
        Assert.Contains("only a setup step may do", exception.Message, StringComparison.Ordinal);

        // A setup step for named probes is dropped when none of them is selected.
        var catalog = new[] { Step(plan, "g-collections-before"), Step(plan, "s-plane-PS38"), Step(plan, "p38-frame") };
        Assert.Equal(["g-collections-before", "s-plane-PS38", "p38-frame"],
            ProbePlan.SelectSteps(ProbePhase.PublicApi, catalog, [38]).Select(static step => step.Id));
        var other = catalog.Append(Step(Select(ProbePhase.PublicApi, FullManifest(), 41), "p41-zxz")).ToList();
        Assert.Equal(["g-collections-before", "p41-zxz"], ProbePlan.SelectSteps(ProbePhase.PublicApi, other, [41]).Select(static step => step.Id));
        Assert.Equal(["g-collections-before"], ProbePlan.SelectSteps(ProbePhase.PublicApi, catalog, []).Select(static step => step.Id));
    }

    // Fixtures and records

    [Fact]
    public async Task MissingSessionFiveFixturesAreNotRunAndNeverSent()
    {
        var plan = Select(ProbePhase.PublicApi, TestSupport.SentinelManifest(), PublicRun);
        try
        {
            var transport = new FakeTransport(plan.Phase, TestSupport.Succeeding);
            var record = await Run(plan, TestSupport.Succeeding, transport);
            var unsent = record.Steps.Where(static step => step.Classification == StepClassification.FixtureMissing).Select(static step => step.Step.Id).ToList();

            Assert.Equal([FixtureKeys.PictureCallout, FixtureKeys.ProjectionSurface], plan.MissingFixtures.Order(StringComparer.Ordinal));
            Assert.Equal(["p38-active-collection", "p38-project-y", "c38-project-names", "c38-project-point", "p46-point-suffix-absent",
                "c46-point-suffix-absent", "p46-point-suffix-default", "c46-point-suffix-default", "c46-callouts-before", "p46-scale-absent",
                "p46-scale-default", "c46-callouts-after"], unsent);
            Assert.Empty(transport.Executed.Intersect(unsent));
            Assert.Contains("p38-copy-y", transport.Executed);
            Assert.True(record.Completed);

            Assert.Equal([FixtureKeys.RobotLink], Select(ProbePhase.PublicApi, TestSupport.SentinelManifest(), 42).MissingFixtures);
            Assert.Equal([FixtureKeys.FeatureCheck], Select(ProbePhase.Worker, TestSupport.SentinelManifest(), WorkerRun).MissingFixtures);
        }
        finally
        {
            RemoveFileAreas(plan);
        }
    }

    [Fact]
    public async Task NoManifestValueReachesADryRunOrARecord()
    {
        foreach (var plan in new[]
        {
            Select(ProbePhase.PublicApi, FullManifest(), PublicRun), Select(ProbePhase.PublicApi, FullManifest(), 42),
            Select(ProbePhase.Worker, FullManifest(), WorkerRun)
        })
        {
            try
            {
                var record = await Run(plan, TestSupport.Succeeding);

                Assert.Empty(plan.MissingFixtures);
                Assert.True(record.Completed);
                Assert.DoesNotContain(TestSupport.Sentinel, plan.RenderDryRun(), StringComparison.Ordinal);
                Assert.DoesNotContain(TestSupport.Sentinel, ProbeRecorder.ToJson(record), StringComparison.Ordinal);
                Assert.DoesNotContain(TestSupport.Sentinel, ProbeRecorder.ToMarkdown(record), StringComparison.Ordinal);
            }
            finally
            {
                RemoveFileAreas(plan);
            }
        }
    }

    // What the dry run, the console and the record print for probes 38 to 49 names no harness
    // object and no request value; the runbook holds those.
    [Fact]
    public void NoSessionFiveTextNamesAHarnessObjectOrARequestValue()
    {
        var names = typeof(FixtureNames).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Concat(typeof(SessionFiveNames).GetFields(BindingFlags.Public | BindingFlags.Static))
            .Where(static field => field.IsLiteral).Select(static field => (string)field.GetRawConstantValue()!).ToList();
        var steps = new[] { ProbePhase.PublicApi, ProbePhase.Worker }
            .SelectMany(static phase => ProbeCatalog.Create(phase, FullManifest(), InteractionModeSettings.Placeholder))
            .Where(static step => int.TryParse(step.Probe, CultureInfo.InvariantCulture, out var probe) && probe is >= 38 and <= 49).ToList();

        Assert.Contains("B277", names);
        Assert.Contains("F38", names);
        Assert.NotEmpty(steps);
        foreach (var step in steps)
        {
            Assert.DoesNotMatch("[0-9]", step.Purpose);
            foreach (var text in step.Hypotheses.Select(static hypothesis => hypothesis.Label).Append(step.Purpose))
            {
                Assert.DoesNotContain("+Y", text, StringComparison.Ordinal);
                Assert.DoesNotContain("Y Axis", text, StringComparison.Ordinal);
                Assert.All(names, name => Assert.DoesNotContain(name, text, StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    public void TheManifestAcceptsTheSessionFiveKeysAndRefusesInvalidOnes()
    {
        const string valid = """
            {
              "schema_version": 1,
              "spatial_analyzer_target": "TARGET",
              "usmn_instruments": [ { "collection": "M", "instrument_id": 0 }, { "collection": "M", "instrument_id": 1 } ],
              "usmn_nominals_group": { "collection": "M", "name": "Nominals" },
              "template_chart_name": "T",
              "ui_profile_file": "C:\\p\\profile.xml",
              "projection_surface": { "collection": "M", "name": "Surface" },
              "robot_link": { "collection": "M", "machine_id": 2, "link_name": "Link" },
              "picture_callout": { "view": { "collection": "M", "name": "View" }, "picture": { "collection": "M", "name": "Picture" } },
              "feature_check": { "collection": "M", "name": "Check" }
            }
            """;
        var json = valid.Replace("TARGET", ProbeTarget.SpatialAnalyzerTarget, StringComparison.Ordinal);
        var manifest = FixtureManifest.Parse(json);

        Assert.All(new[] { FixtureKeys.ProjectionSurface, FixtureKeys.RobotLink, FixtureKeys.PictureCallout, FixtureKeys.FeatureCheck },
            key => Assert.True(manifest.Supplies(key)));
        Assert.Equal((2, "Link"), (manifest.RobotLink!.MachineId, manifest.RobotLink.LinkName));
        Assert.False(manifest.ProjectionSurface!.Construct);
        Assert.True(FixtureManifest.Placeholder.ProjectionSurface!.Construct);
        Assert.False(TestSupport.SentinelManifest().Supplies(FixtureKeys.ProjectionSurface));
        Assert.All(new[] { FixtureKeys.ProjectionSurface, FixtureKeys.RobotLink, FixtureKeys.PictureCallout, FixtureKeys.FeatureCheck },
            key => Assert.True(FixtureManifest.Placeholder.Supplies(key)));

        Assert.Throws<InvalidDataException>(() => FixtureManifest.Parse(json.Replace("\"machine_id\": 2", "\"machine_id\": -1", StringComparison.Ordinal)));
        Assert.Throws<InvalidDataException>(() => FixtureManifest.Parse(json.Replace("\"link_name\": \"Link\"", "\"link_name\": \" \"", StringComparison.Ordinal)));
        Assert.Throws<InvalidDataException>(() => FixtureManifest.Parse(json.Replace(
            ", \"picture\": { \"collection\": \"M\", \"name\": \"Picture\" }", string.Empty, StringComparison.Ordinal)));
        Assert.Throws<InvalidDataException>(() => FixtureManifest.Parse(json.Replace("\"name\": \"Surface\"", "\"name\": \"\"", StringComparison.Ordinal)));
        foreach (var key in new[] { "\"feature_check\": { \"collection\": \"M\"", "\"projection_surface\": { \"collection\": \"M\"",
            "\"robot_link\": { \"collection\": \"M\"", "\"view\": { \"collection\": \"M\"" })
        {
            var harnessOwned = key.Replace("\"M\"", $"\"{FixtureNames.Collection}\"", StringComparison.Ordinal);
            Assert.Throws<InvalidDataException>(() => FixtureManifest.Parse(json.Replace(key, harnessOwned, StringComparison.Ordinal)));
        }
    }

    [Theory]
    [InlineData("none highlight-shown", "none highlight-shown")]
    [InlineData("dialog-seen HIGHLIGHT-NOT-SHOWN", "dialog-seen highlight-not-shown")]
    [InlineData("none highlight-shown lines-shown", "none highlight-shown lines-shown")]
    [InlineData("none highlight-shown highlight-shown", null)]
    [InlineData("highlight-shown", null)]
    [InlineData("none highlight-maybe", null)]
    [InlineData("license-prompt-abort highlight-shown", null)]
    public void TheHighlightAnswersAreClosedDetailWords(string raw, string? expected)
    {
        Assert.Equal(expected is not null, OperatorObservationText.TryNormalize(raw, out var observation));
        Assert.Equal(expected ?? string.Empty, observation);
        Assert.Contains("highlight-shown, highlight-not-shown", OperatorObservationText.Rule, StringComparison.Ordinal);
    }

    // A probe 44 after-checkpoint is the only measurement of highlight state: the answer names
    // exactly one highlight word, unless it is license-prompt-abort.
    [Theory]
    [InlineData("none highlight-shown", true)]
    [InlineData("dialog-seen highlight-not-shown", true)]
    [InlineData("license-prompt-abort", true)]
    [InlineData("none", false)]
    [InlineData("none lines-shown", false)]
    [InlineData("none highlight-shown highlight-not-shown", false)]
    public void AHighlightCheckpointAnswerNamesExactlyOneHighlightWord(string raw, bool accepted)
    {
        var step = Step(Select(ProbePhase.PublicApi, FullManifest(), 44), "p44-objects-clear");

        Assert.Equal(accepted, OperatorObservationText.TryNormalize(raw, step, OperatorCheckpoint.After, out var observation));
        Assert.Equal(accepted ? raw : string.Empty, observation);

        // Before the step, and at any other probe's checkpoint, the general rule alone applies.
        var general = OperatorObservationText.TryNormalize(raw, out _);
        Assert.Equal(general, OperatorObservationText.TryNormalize(raw, step, OperatorCheckpoint.Before, out _));
        Assert.Equal(general, OperatorObservationText.TryNormalize(raw, Step(Select(ProbePhase.PublicApi, FullManifest(), 42), "p42-link-get"),
            OperatorCheckpoint.After, out _));
    }

    // The in-memory comparisons

    private static readonly double[][] Identity = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];

    private static double[] RowMajor(double[][] rotation, double x = 0, double y = 0, double z = 0) =>
    [
        rotation[0][0], rotation[0][1], rotation[0][2], x,
        rotation[1][0], rotation[1][1], rotation[1][2], y,
        rotation[2][0], rotation[2][1], rotation[2][2], z,
        0, 0, 0, 1
    ];

    private static double[] ColumnMajor(double[][] rotation, double x = 0, double y = 0, double z = 0)
    {
        var rows = RowMajor(rotation, x, y, z);
        return [.. Enumerable.Range(0, 16).Select(index => rows[(index % 4 * 4) + (index / 4)])];
    }

    private static double[][] Reverse(double[][] rotation, int axis) =>
        [.. rotation.Select(row => row.Select((value, column) => column == axis ? -value : value).ToArray())];

    private static double[][] AboutZ(double degrees)
    {
        var (s, c) = Math.SinCos(degrees * Math.PI / 180);
        return [[c, -s, 0], [s, c, 0], [0, 0, 1]];
    }

    [Fact]
    public void TheReversedAxisIsFoundInEitherLayout()
    {
        var turned = AboutZ(30);

        Assert.Equal("y", SessionFiveGeometry.ReversedAxis(RowMajor(Identity), RowMajor(Reverse(Identity, 1))));
        Assert.Equal("x", SessionFiveGeometry.ReversedAxis(RowMajor(Identity), RowMajor(Reverse(Identity, 0))));
        Assert.Equal("z", SessionFiveGeometry.ReversedAxis(RowMajor(turned), RowMajor(Reverse(turned, 2))));
        Assert.Equal("y", SessionFiveGeometry.ReversedAxis(RowMajor(turned, 5, 6, 7), RowMajor(Reverse(turned, 1), 5, 6, 7)));
        Assert.Equal("y", SessionFiveGeometry.ReversedAxis(ColumnMajor(turned, 5, 6, 7), ColumnMajor(Reverse(turned, 1), 5, 6, 7)));
        Assert.Equal("none", SessionFiveGeometry.ReversedAxis(RowMajor(turned), RowMajor(turned)));
        Assert.Equal("other", SessionFiveGeometry.ReversedAxis(RowMajor(Identity), RowMajor(AboutZ(90))));

        // A quarter turn about Z: the copy's own Y reversed is world X reversed, so the two
        // readings name different axes and the answer is ambiguous, in either layout.
        var quarter = AboutZ(90);
        Assert.Equal("ambiguous", SessionFiveGeometry.ReversedAxis(RowMajor(quarter), RowMajor(Reverse(quarter, 1))));
        Assert.Equal("ambiguous", SessionFiveGeometry.ReversedAxis(ColumnMajor(quarter), ColumnMajor(Reverse(quarter, 1))));
        Assert.True(SessionFiveGeometry.SameOrigin(ColumnMajor(turned, 5, 6, 7), ColumnMajor(Reverse(turned, 1), 5, 6, 7)));
        Assert.False(SessionFiveGeometry.SameOrigin(RowMajor(Identity, 5), RowMajor(Identity, 5.1)));

        var frames = new FrameAxisComparison();
        Assert.Equal("no-control", frames.Classify(RowMajor(Identity))["reversed_axis"]);
        Assert.Equal("true", frames.Capture(RowMajor(Identity))["transform_captured"]);
        Assert.Equal(("y", "true"), (frames.Classify(RowMajor(Reverse(Identity, 1)))["reversed_axis"], frames.Classify(RowMajor(Reverse(Identity, 1)))["origin_unchanged"]));
        Assert.Equal("unreadable", frames.Classify([1, 0, 0])["reversed_axis"]);
        Assert.Equal("false", frames.Capture([double.NaN, .. RowMajor(Identity)[1..]])["transform_captured"]);
    }

    [Theory]
    [InlineData('X')]
    [InlineData('Y')]
    public void TheEulerFlagsSeparateTheTwoRzOutputs(char middle)
    {
        double[] expected = [20, 50, 75];
        var input = SessionFiveGeometry.EulerTransform(middle, expected);
        IReadOnlyDictionary<string, string> Observe(double[] angles, double[]? translation = null) =>
            SessionFiveGeometry.EulerObservations(middle, expected, input, translation ?? [0, 0, 0], angles);

        Assert.Equal(16, input.Count);
        Assert.Equal([0.0, 0, 0, 1], input.Skip(12));
        var exact = Observe([20, 50, 75]);
        Assert.Equal(("true", "true", "true", "false", "as-sent", "true"),
            (exact["first_rz_matches"], exact["middle_matches"], exact["second_rz_matches"], exact["rz_outputs_equal"], exact["reconstructs_input"], exact["translation_zero"]));

        // The second Rz read through the first's getter label: both outputs carry the same angle.
        var repeated = Observe([20, 50, 20]);
        Assert.Equal(("true", "false", "no"), (repeated["rz_outputs_equal"], repeated["second_rz_matches"], repeated["reconstructs_input"]));

        Assert.Equal("as-sent-radians", Observe([.. expected.Select(static degrees => degrees * Math.PI / 180)])["reconstructs_input"]);
        Assert.Equal("transposed", Observe([-75, -50, -20])["reconstructs_input"]);
        Assert.Equal("true", Observe([380, 50, -285])["first_rz_matches"]);
        Assert.Equal("false", Observe([20, 50, 75], [0, 0, 1])["translation_zero"]);
        Assert.Equal("false", Assert.Single(Observe([20, double.NaN, 75])).Value);
    }

    [Fact]
    public void TheMovedAxisAndThePrefixFlagsAreComputedInMemory()
    {
        Assert.Equal("y", SessionFiveGeometry.MovedAlong([0, 150, 0]));
        Assert.Equal("none", SessionFiveGeometry.MovedAlong([0, 1e-9, 0]));
        Assert.Equal("several", SessionFiveGeometry.MovedAlong([1, 1, 0]));
        Assert.Equal("unreadable", SessionFiveGeometry.MovedAlong([double.NaN, 0, 0]));
        Assert.Equal("unreadable", SessionFiveGeometry.MovedAlong([0, 1]));

        const string Prefix = "Auto Vectors:";
        IReadOnlyDictionary<string, string> Prefixed(params string[] names) => SessionFiveGeometry.PrefixObservations(Prefix, names);
        Assert.Equal(("1", "true", "false"), (Prefixed("Auto Vectors: R45")["match_count"], Prefixed("Auto Vectors: R45")["prefix_then_space"],
            Prefixed("Auto Vectors: R45")["prefix_then_name"]));
        Assert.Equal(("false", "true"), (Prefixed("Auto Vectors:R45")["prefix_then_space"], Prefixed("Auto Vectors:R45")["prefix_then_name"]));
        Assert.Equal(("false", "false"), (Prefixed("Auto Vectors:  R45")["prefix_then_space"], Prefixed("Auto Vectors:  R45")["prefix_then_name"]));
        Assert.Equal(("0", "false", "false"), (Prefixed()["match_count"], Prefixed()["prefix_then_space"], Prefixed()["prefix_then_name"]));
        Assert.Equal(("false", "false"), (Prefixed("R45 vectors")["prefix_then_space"], Prefixed("R45 vectors")["prefix_then_name"]));
    }

    private static Api.CollectionObjectName Named(string name) => new() { CollectionName = "B277", ObjectName = name, ObjectType = Api.ObjectType.PointGroup };

    private static Api.PointName PointNamed(string name) => new() { CollectionName = "B277", GroupName = "G46A", TargetName = name };

    [Fact]
    public void ASkippedSetterResultIsComparedWithTheExplicitDefaultInMemory()
    {
        var groups = new SkippedSetterComparison();
        Assert.Equal("no-control", groups.CompareGroups("VG46B", [Named("VG46B Begin")])["equals_skipped_setter_result"]);
        var captured = groups.CaptureGroups("VG46A", [Named("VG46A Begin")]);
        Assert.Equal(("1", "true"), (captured["group_count"], captured["names_start_with_source"]));
        Assert.Equal("true", groups.CompareGroups("VG46B", [Named("VG46B Begin")])["equals_skipped_setter_result"]);
        Assert.Equal("false", groups.CompareGroups("VG46B", [Named("VG46B Begin-suffix")])["equals_skipped_setter_result"]);
        Assert.Equal("false", groups.CompareGroups("VG46B", [Named("Other Begin")])["names_start_with_source"]);

        var points = new SkippedSetterComparison();
        Assert.Equal("2", points.CapturePoints([PointNamed("P1"), PointNamed("P2")])["element_count"]);
        Assert.Equal("true", points.ComparePoints([PointNamed("P2"), PointNamed("P1")])["equals_skipped_setter_result"]);
        Assert.Equal("false", points.ComparePoints([PointNamed("P1x"), PointNamed("P2x")])["equals_skipped_setter_result"]);
    }

    [Fact]
    public void TheAssociationsReadBackAreComparedWithTheShippedRequestPerList()
    {
        var plan = Select(ProbePhase.Worker, FullManifest(), 47);
        var control = (Api.SetRelationshipAssociatedDataRequest)Step(plan, "p47-shipped").Request;
        var check = Step(plan, "c47-omit-point-groups-ignore");
        WorkerRetrievedOutput Objects(string name, params WorkerCollectionObjectNameValue[] values) =>
            new(name, WorkerMpValueKind.CollectionObjectNameList, new WorkerCollectionObjectNameListValue(values));
        IReadOnlyList<WorkerMpOutputValue> Outputs(params WorkerCollectionObjectNameValue[] objects) =>
        [
            new WorkerRetrievedOutput("Relationship Type", WorkerMpValueKind.Text, new WorkerTextValue("Geometry")),
            new WorkerRetrievedOutput("Individual Points", WorkerMpValueKind.PointNameList, new WorkerPointNameListValue(
                [.. control.IndividualPoints.Values.Select(static point => new WorkerPointNameValue(point.CollectionName, point.GroupName, point.TargetName))])),
            Objects("Point Groups", [.. control.PointGroups.Values.Select(static item => new WorkerCollectionObjectNameValue(item.CollectionName, item.ObjectName, WorkerObjectTypeValue.PointGroup))]),
            Objects("Point Clouds", [.. control.PointClouds.Values.Select(static item => new WorkerCollectionObjectNameValue(item.CollectionName, item.ObjectName, WorkerObjectTypeValue.Cloud))]),
            Objects("Objects", objects)
        ];

        var same = check.Operation.ObserveWorker(check.Request, Outputs([.. control.Objects.Values.Select(static item =>
            new WorkerCollectionObjectNameValue(item.CollectionName, item.ObjectName, WorkerObjectTypeValue.Plane))]));
        var cleared = check.Operation.ObserveWorker(check.Request, Outputs());

        Assert.All(ProbeCatalog.AssociatedDataLists, list => Assert.Equal("true", same[list.Key + "_match_control"]));
        Assert.Equal(("0", "false", "true"), (cleared["objects_count"], cleared["objects_match_control"], cleared["point_groups_match_control"]));
        Assert.Equal("1", same["individual_points_count"]);

        // The Set step's observer runs only when the worker reports success, which marks its
        // case: a read-back after a Set step that did not succeed records that it did not.
        void Vary(string id, WorkerMpExecutionResult execution)
        {
            var variation = Step(plan, id);
            _ = WorkerOutcomes.FromResponse(Completed(execution), outputs => variation.Operation.ObserveWorker(variation.Request, outputs),
                variation.Command.OperationId);
        }

        string ReadBack(string id) => Step(plan, id).Operation.ObserveWorker(check.Request, Outputs())["variation_succeeded"];
        Assert.Equal("false", same["variation_succeeded"]);
        Vary("p47-omit-point-groups-ignore", new WorkerMpResultAvailable(0, 1, [], "mp-command-failed"));
        Assert.Equal("false", ReadBack("c47-omit-point-groups-ignore"));
        Vary("p47-omit-point-groups-ignore", new WorkerMpResultAvailable(2, 1, [], null));
        Assert.Equal("true", ReadBack("c47-omit-point-groups-ignore"));
        Assert.Equal("false", ReadBack("c47-omit-point-groups-keep"));

        // The read-back before anything is set has no case of its own, so it never records success.
        Assert.Equal("false", ReadBack("c47-initial"));
    }

    private static WorkerExecutionResponse Completed(WorkerMpExecutionResult execution) => new(
        WorkerExecutionResponseStatus.Completed, execution,
        new WorkerConnectionSnapshot(WorkerConnectionState.Connected, WorkerExecutionReadinessState.ExecutionReady, 0, 1, 1,
            "connect-ex-connected", DateTimeOffset.UnixEpoch),
        null);

    // The read-back's five outputs in the shipped order. Each is retrieved with the shipped
    // request's own entries unless a reason makes it unavailable.
    private static IReadOnlyList<WorkerMpOutputValue> ReadBackOutputs(
        Api.SetRelationshipAssociatedDataRequest control, params (string Label, WorkerUnavailableOutputReason Reason)[] unavailable)
    {
        static WorkerRetrievedOutput Objects(string name, Api.CollectionObjectNameList list, WorkerObjectTypeValue type) =>
            new(name, WorkerMpValueKind.CollectionObjectNameList, new WorkerCollectionObjectNameListValue(
                [.. list.Values.Select(item => new WorkerCollectionObjectNameValue(item.CollectionName, item.ObjectName, type))]));
        WorkerMpOutputValue[] retrieved =
        [
            new WorkerRetrievedOutput("Relationship Type", WorkerMpValueKind.Text, new WorkerTextValue(TestSupport.Sentinel)),
            new WorkerRetrievedOutput("Individual Points", WorkerMpValueKind.PointNameList, new WorkerPointNameListValue(
                [.. control.IndividualPoints.Values.Select(static point => new WorkerPointNameValue(point.CollectionName, point.GroupName, point.TargetName))])),
            Objects("Point Groups", control.PointGroups, WorkerObjectTypeValue.PointGroup),
            Objects("Point Clouds", control.PointClouds, WorkerObjectTypeValue.Cloud),
            Objects("Objects", control.Objects, WorkerObjectTypeValue.Plane)
        ];
        return [.. retrieved.Select(output => unavailable.Any(state => state.Label == output.Name)
            ? new WorkerUnavailableOutput(output.Name, output.Kind, reason: unavailable.Single(state => state.Label == output.Name).Reason)
            : output)];
    }

    // What probe 47 is for: a read-back whose MP succeeded but whose lists were not all
    // retrieved records, per list, a count and comparison or the reason it is unavailable.
    [Fact]
    public async Task AReadBackWithUnretrievedListsRecordsWhyEachListIsUnavailable()
    {
        var plan = Select(ProbePhase.Worker, FullManifest(), 47);
        var control = (Api.SetRelationshipAssociatedDataRequest)Step(plan, "p47-shipped").Request;
        var check = Step(plan, "c47-only-point-groups");
        var execution = new WorkerMpResultAvailable(2, 1, ReadBackOutputs(control,
            ("Individual Points", WorkerUnavailableOutputReason.GetterRefused),
            ("Point Clouds", WorkerUnavailableOutputReason.ValueMalformed),
            ("Objects", WorkerUnavailableOutputReason.None)), "sdk-output-retrieval-failed");

        var outcome = WorkerOutcomes.FromStep(Completed(execution), check);

        Assert.Equal((ProbeOutcomeKind.OutputRetrievalFailed, 2, "sdk-output-retrieval-failed"),
            (outcome.Kind, outcome.MpResultCode, outcome.DiagnosticCode));
        Assert.Equal(
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["individual_points_unavailable_reason"] = "getter-refused",
                ["objects_unavailable_reason"] = "unspecified",
                ["point_clouds_unavailable_reason"] = "value-malformed",
                ["point_groups_count"] = control.PointGroups.Values.Count.ToString(CultureInfo.InvariantCulture),
                ["point_groups_match_control"] = "true",
                ["variation_succeeded"] = "false"
            },
            outcome.Observations);
        Assert.Equal([true, false, true, false, false], outcome.Outputs.Select(static output => output.Retrieved));

        // The step stays an accepted answer, the run goes on, and the record carries the reasons
        // and no value.
        Assert.True(check.Acceptable.Accepts(outcome));
        var record = await Run(plan, step => step.Id == check.Id ? outcome : TestSupport.Succeeding(step));
        using var document = JsonDocument.Parse(ProbeRecorder.ToJson(record));
        var recorded = document.RootElement.GetProperty("steps").EnumerateArray()
            .Single(step => step.GetProperty("id").GetString() == check.Id).GetProperty("outcome").GetProperty("observations");

        Assert.True(record.Completed);
        Assert.Equal(outcome.Observations.Keys, recorded.EnumerateObject().Select(static entry => entry.Name));
        Assert.Equal("value-malformed", recorded.GetProperty("point_clouds_unavailable_reason").GetString());
        Assert.Contains("`individual_points_unavailable_reason` = `getter-refused`", ProbeRecorder.ToMarkdown(record), StringComparison.Ordinal);
        Assert.DoesNotContain(TestSupport.Sentinel, ProbeRecorder.ToJson(record) + ProbeRecorder.ToMarkdown(record), StringComparison.Ordinal);
    }

    // Three refused getters and three undecodable lists are the same public failure; only these
    // observations tell them apart.
    [Theory]
    [InlineData(2, WorkerUnavailableOutputReason.GetterRefused, "getter-refused")]
    [InlineData(4, WorkerUnavailableOutputReason.GetterRefused, "getter-refused")]
    [InlineData(2, WorkerUnavailableOutputReason.ValueMalformed, "value-malformed")]
    [InlineData(4, WorkerUnavailableOutputReason.ValueMalformed, "value-malformed")]
    public void ThreeRefusedGettersAndThreeUndecodableListsAreToldApart(
        int mpCode, WorkerUnavailableOutputReason reason, string word)
    {
        var plan = Select(ProbePhase.Worker, FullManifest(), 47);
        var control = (Api.SetRelationshipAssociatedDataRequest)Step(plan, "p47-shipped").Request;
        var check = Step(plan, "c47-initial");
        var execution = new WorkerMpResultAvailable(mpCode, 1, ReadBackOutputs(control,
            ("Point Groups", reason), ("Point Clouds", reason), ("Objects", reason)), "sdk-output-retrieval-failed");

        var outcome = WorkerOutcomes.FromStep(Completed(execution), check);
        Assert.Equal(ProbeOutcomeKind.OutputRetrievalFailed, outcome.Kind);
        Assert.Equal(mpCode, outcome.MpResultCode);
        var observations = outcome.Observations;

        Assert.Equal((word, word, word),
            (observations["point_groups_unavailable_reason"], observations["point_clouds_unavailable_reason"], observations["objects_unavailable_reason"]));
        Assert.Equal(("1", "true"), (observations["individual_points_count"], observations["individual_points_match_control"]));
        Assert.DoesNotContain("relationship_type_unavailable_reason", observations.Keys);
    }

    // A list retrieved without entries is a count of zero, never an unavailable list; a faulted
    // getter and an unavailable Relationship Type are recorded with their own words.
    [Fact]
    public void AnEmptyListAFaultedGetterAndAMissingTypeAreEachRecordedAsWhatTheyAre()
    {
        var plan = Select(ProbePhase.Worker, FullManifest(), 47);
        var control = (Api.SetRelationshipAssociatedDataRequest)Step(plan, "p47-shipped").Request;
        var check = Step(plan, "c47-only-objects");
        var outputs = ReadBackOutputs(control,
            ("Relationship Type", WorkerUnavailableOutputReason.None),
            ("Individual Points", WorkerUnavailableOutputReason.SdkCallFaulted),
            ("Point Groups", WorkerUnavailableOutputReason.EncodingRejected)).ToArray();
        outputs[4] = new WorkerRetrievedOutput("Objects", WorkerMpValueKind.CollectionObjectNameList, new WorkerCollectionObjectNameListValue([]));
        var fault = new WorkerSdkCallFaulted(WorkerSdkCallPhase.OutputGetter, 1, outputs, WorkerSdkFaultDiagnosticCodes.OutputGetter, 2);

        var outcome = WorkerOutcomes.FromStep(Completed(fault), check);

        Assert.Equal(ProbeOutcomeKind.OutputRetrievalFailed, outcome.Kind);
        Assert.Equal(
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["individual_points_unavailable_reason"] = "sdk-call-faulted",
                ["objects_count"] = "0",
                ["objects_match_control"] = "false",
                ["point_clouds_count"] = control.PointClouds.Values.Count.ToString(CultureInfo.InvariantCulture),
                ["point_clouds_match_control"] = "true",
                ["point_groups_unavailable_reason"] = "encoding-rejected",
                ["relationship_type_unavailable_reason"] = "unspecified",
                ["variation_succeeded"] = "false"
            },
            outcome.Observations);
    }

    // Outputs the worker withheld, or in a shape the read-back does not have, are never guessed.
    [Fact]
    public void AReadBackWithoutItsFiveOutputStatesRecordsNoReason()
    {
        var plan = Select(ProbePhase.Worker, FullManifest(), 47);
        var control = (Api.SetRelationshipAssociatedDataRequest)Step(plan, "p47-shipped").Request;
        var check = Step(plan, "c47-shipped");

        var withheld = WorkerOutcomes.FromStep(Completed(new WorkerMpOutputsUnavailable(2, 1, "worker-output-encoding-rejected")), check);
        var short4 = WorkerOutcomes.FromStep(Completed(new WorkerMpResultAvailable(2, 1,
            [.. ReadBackOutputs(control, ("Objects", WorkerUnavailableOutputReason.GetterRefused)).Skip(1)], "sdk-output-retrieval-failed")), check);
        var failed = WorkerOutcomes.FromStep(Completed(new WorkerMpResultAvailable(3, 1, [], "mp-command-failed")), check);

        Assert.Equal(ProbeOutcomeKind.OutputRetrievalFailed, withheld.Kind);
        Assert.Empty(withheld.Observations);
        Assert.Equal("unreadable-output-shape", Assert.Single(short4.Observations).Value);
        Assert.Equal(ProbeOutcomeKind.MpFailed, failed.Kind);
        Assert.Empty(failed.Observations);
    }

    // Only the probe 47 read-backs ask for these observations: every other session 5 worker
    // step, the probe 47 Set steps included, records nothing for an unretrieved output.
    [Fact]
    public void OnlyTheAssociatedDataReadBacksObserveUnretrievedOutputs()
    {
        var plan = Select(ProbePhase.Worker, FullManifest(), WorkerRun);
        var control = (Api.SetRelationshipAssociatedDataRequest)Step(plan, "p47-shipped").Request;
        var outputs = ReadBackOutputs(control, ("Objects", WorkerUnavailableOutputReason.GetterRefused));

        var observing = plan.CatalogSteps
            .Where(step => step.Operation.ObserveUnretrievedWorker(step.Request, outputs).Count > 0)
            .Select(static step => step.Id)
            .ToList();

        Assert.NotEmpty(observing);
        Assert.All(observing, static id => Assert.StartsWith("c47-", id, StringComparison.Ordinal));
        Assert.Equal(
            plan.CatalogSteps.Where(static step => step.Id.StartsWith("c47-", StringComparison.Ordinal)).Select(static step => step.Id),
            observing);
    }

    [Fact]
    public void TheLastInstrumentOutputsAreComparedWithTheFixturesTwoInstruments()
    {
        var plan = Select(ProbePhase.PublicApi, FullManifest(), 43);
        var step = Step(plan, "p43-last-index");
        var operation = (ProbeOperation<Api.GetLastInstrumentIndexRequest, Api.GetLastInstrumentIndexResult>)step.Operation;
        var instruments = TestSupport.SentinelManifest().UsmnInstruments;
        var result = new Api.GetLastInstrumentIndexResult
        {
            InstrumentIndex = instruments[1].InstrumentId,
            Instrument = new Api.CollectionInstrumentId { CollectionName = instruments[0].Collection, InstrumentId = instruments[0].InstrumentId }
        };

        var request = (Api.GetLastInstrumentIndexRequest)step.Request;

        // Until the run's check confirms the active collection, the comparison is inconclusive.
        var unconfirmed = operation.ObservePublic(request, result);
        Assert.Equal([Observations.FixtureComparison, "outputs_equal"], unconfirmed.Keys);
        Assert.Equal(Observations.Inconclusive, unconfirmed[Observations.FixtureComparison]);
        var check = Step(plan, "c43-active-collection");
        _ = ((ProbeOperation<Api.GetActiveCollectionNameRequest, Api.GetActiveCollectionNameResult>)check.Operation).ObservePublic(
            (Api.GetActiveCollectionNameRequest)check.Request, new Api.GetActiveCollectionNameResult { CurrentlyActiveCollectionName = instruments[0].Collection });
        var observed = operation.ObservePublic(request, result);

        // The higher id is the instrument added last.
        Assert.True(instruments[1].InstrumentId > instruments[0].InstrumentId);
        Assert.Equal(("true", "false", "false", "true", "false"),
            (observed["index_is_last"], observed["index_is_other"], observed["instrument_is_last"], observed["instrument_is_other"], observed["outputs_equal"]));
        Assert.False(observed.ContainsKey(Observations.FixtureComparison));
        Assert.DoesNotContain(observed.Values, static value => value.Contains(TestSupport.Sentinel, StringComparison.Ordinal));
    }

    // Probe 43's instrument comparison counts only after the run's check confirmed the active
    // collection. Otherwise it is inconclusive, none of its hypotheses is evaluated, and the run
    // goes on to probe 38.
    [Theory]
    [InlineData("other-collection", false)]
    [InlineData("mp-failed", false)]
    [InlineData("fixture-collection", true)]
    public async Task ProbeFortyThreeComparesTheInstrumentsOnlyInAConfirmedActiveCollection(string check, bool conclusive)
    {
        var plan = Select(ProbePhase.PublicApi, FullManifest(), 43, 38);
        var collection = Step(plan, "c43-active-collection");
        var last = Step(plan, "p43-last-index");
        var instruments = FullManifest().UsmnInstruments;

        // Outputs that name the fixture's last instrument, as they would in the fixture collection.
        var outputs = new Api.GetLastInstrumentIndexResult
        {
            InstrumentIndex = instruments[1].InstrumentId,
            Instrument = new Api.CollectionInstrumentId { CollectionName = instruments[1].Collection, InstrumentId = instruments[1].InstrumentId }
        };
        ProbeOutcome Respond(ProbeStep step)
        {
            if (step.Id == collection.Id)
            {
                if (check == "mp-failed")
                {
                    return TestSupport.Outcome(ProbeOutcomeKind.MpFailed);
                }

                var active = new Api.GetActiveCollectionNameResult
                {
                    CurrentlyActiveCollectionName = check == "fixture-collection" ? instruments[0].Collection : "SENTINEL-OTHER"
                };
                return TestSupport.Outcome(ProbeOutcomeKind.Succeeded) with
                {
                    Observations = ((ProbeOperation<Api.GetActiveCollectionNameRequest, Api.GetActiveCollectionNameResult>)collection.Operation)
                        .ObservePublic((Api.GetActiveCollectionNameRequest)collection.Request, active)
                };
            }

            return step.Id == last.Id
                ? TestSupport.Outcome(ProbeOutcomeKind.Succeeded) with
                {
                    Observations = ((ProbeOperation<Api.GetLastInstrumentIndexRequest, Api.GetLastInstrumentIndexResult>)last.Operation)
                        .ObservePublic((Api.GetLastInstrumentIndexRequest)last.Request, outputs)
                }
                : TestSupport.Succeeding(step);
        }

        var transport = new FakeTransport(plan.Phase, Respond);
        var record = await Run(plan, Respond, transport);
        var recorded = record.Steps.Single(static step => step.Step.Id == "p43-last-index");

        Assert.True(record.Completed);
        Assert.Contains("p38-frame", transport.Executed);
        if (conclusive)
        {
            Assert.Equal([true, true], recorded.Hypotheses.Select(static hypothesis => hypothesis.Matched));
            Assert.False(recorded.Outcome!.Observations.ContainsKey(Observations.FixtureComparison));
        }
        else
        {
            Assert.Empty(recorded.Hypotheses);
            Assert.Equal(Observations.Inconclusive, recorded.Outcome!.Observations[Observations.FixtureComparison]);
            Assert.DoesNotContain("index_is_last", recorded.Outcome.Observations.Keys);
            Assert.DoesNotContain("instrument_is_last", recorded.Outcome.Observations.Keys);
        }

        Assert.DoesNotContain(TestSupport.Sentinel, ProbeRecorder.ToJson(record) + ProbeRecorder.ToMarkdown(record), StringComparison.Ordinal);
    }

    // Runbook

    [Fact]
    public void TheRunbooksSessionFiveCommandsAreAcceptedWithExactlyTheirProbes()
    {
        var runbook = File.ReadAllText(Path.Combine(TestSupport.TargetRoot(), "docs", "testing", "licensed-probe-session.md"));
        var section = runbook[runbook.IndexOf("## Licensed session 5 (#546)", StringComparison.Ordinal)..runbook.IndexOf("## Licensed session 6 (#573)", StringComparison.Ordinal)];
        ProbeOptions Command(string after)
        {
            var start = section.IndexOf("```powershell\n", section.IndexOf(after, StringComparison.Ordinal), StringComparison.Ordinal) + "```powershell\n".Length;
            var text = section[start..section.IndexOf("```", start, StringComparison.Ordinal)].Replace(" `\n", " ", StringComparison.Ordinal);
            return ParseRunbookCommand(text);
        }

        string Selection(int[] probes) => string.Join(' ', probes);
        string Row(string run) => section.Split('\n').Single(line => line.StartsWith("| " + run + " |", StringComparison.Ordinal));
        var dryRuns = section.Split('\n').Where(static line => line.TrimStart().StartsWith("& $probe", StringComparison.Ordinal) && line.Contains("--dry-run", StringComparison.Ordinal))
            .Select(ParseRunbookCommand).ToList();
        var runs = new (string Name, ProbeOptions Options, ProbePhase Phase, int[] Probes)[]
        {
            ("P1", Command("P1's harness command"), ProbePhase.PublicApi, PublicRun),
            ("W1", Command("W1's harness command"), ProbePhase.Worker, WorkerRun),
            ("P2", Command("P2's harness command"), ProbePhase.PublicApi, [42])
        };

        (ProbePhase, bool, string)[] expectedDryRuns =
            [(ProbePhase.PublicApi, true, Selection(PublicRun)), (ProbePhase.Worker, true, Selection(WorkerRun)), (ProbePhase.PublicApi, true, "42")];
        Assert.Equal(expectedDryRuns, dryRuns.Select(static options => (options.Phase, options.DryRun, string.Join(' ', options.SelectedProbes))));
        foreach (var (name, options, phase, probes) in runs)
        {
            Assert.Equal((phase, false, Selection(probes)), (options.Phase, options.DryRun, string.Join(' ', options.SelectedProbes)));
            var plan = ProbePlan.Create(options.Phase, FullManifest(), [], options.InteractionMode, options.SelectedProbes);
            var row = Row(name);
            Assert.Contains(" | " + plan.Steps.Count.ToString(CultureInfo.InvariantCulture) + " | ", row, StringComparison.Ordinal);
            Assert.Contains("`--phase " + (phase == ProbePhase.PublicApi ? "public-api" : "worker") + " --probe " + string.Join(" --probe ", probes) + "`", row, StringComparison.Ordinal);
            if (phase == ProbePhase.PublicApi)
            {
                Assert.Equal(TimeSpan.FromSeconds(150), options.StepTimeout);
                Assert.Null(options.RestoreSaInteractionMode);
            }
        }

        // The server arguments in the table are the ones the public dry runs print.
        var publicPlan = ProbePlan.Create(ProbePhase.PublicApi, FullManifest(), [], InteractionModeSettings.Placeholder, PublicRun);
        var probeFortyTwo = ProbePlan.Create(ProbePhase.PublicApi, FullManifest(), [], InteractionModeSettings.Placeholder, [42]);
        Assert.Equal(publicPlan.ServerAdmissionArguments.Concat(publicPlan.ServerSettingArguments),
            probeFortyTwo.ServerAdmissionArguments.Concat(probeFortyTwo.ServerSettingArguments));
        Assert.All(publicPlan.ServerAdmissionArguments.Concat(publicPlan.ServerSettingArguments),
            argument => Assert.Contains("`" + argument + "`", Row("P1"), StringComparison.Ordinal));
        Assert.Contains("| as P1 |", Row("P2"), StringComparison.Ordinal);
        Assert.Contains("**Status: ran on 2026-12-11 with partial coverage.**", section, StringComparison.Ordinal);
    }

    private static ProbeOptions ParseRunbookCommand(string text)
    {
        foreach (var (placeholder, value) in RunbookPlaceholders)
        {
            text = text.Replace(placeholder, value, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("<", text, StringComparison.Ordinal);
        var arguments = text.Split(CommandSeparators, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(("&", "$probe"), (arguments[0], arguments[1]));
        return ProbeOptions.Parse(arguments[2..]);
    }

    private static readonly char[] CommandSeparators = [' ', '\n'];

    private static readonly (string Placeholder, string Value)[] RunbookPlaceholders =
    [
        ("<manifest>", @"C:\briosa-546\fixtures.json"),
        ("<new folder for P1>", @"C:\briosa-546\p1"),
        ("<new folder for W1>", @"C:\briosa-546\w1"),
        ("<new folder for P2>", @"C:\briosa-546\p2"),
        (@"<extracted package>\Briosa.Worker.exe", @"C:\briosa-546\package\Briosa.Worker.exe"),
        ("<sha>", new string('a', 40))
    ];
}
