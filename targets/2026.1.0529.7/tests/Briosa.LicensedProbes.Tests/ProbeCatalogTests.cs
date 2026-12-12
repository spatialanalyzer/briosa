namespace Briosa.LicensedProbes.Tests;

public sealed class ProbeCatalogTests
{
    private static ProbePlan Plan(ProbePhase phase) => ProbePlan.Create(phase, TestSupport.SentinelManifest());

    [Fact]
    public void BothPhasesTogetherCoverEveryApprovedProbe()
    {
        var covered = Plan(ProbePhase.PublicApi).ProbesCovered()
            .Concat(Plan(ProbePhase.Worker).ProbesCovered())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

        // The default plans leave out the opt-in probes, which run only when --probe names them.
        Assert.Equal(ProbeCatalog.ActiveProbeNumbers.Except(ProbeCatalog.OptInProbeNumbers).Order(StringComparer.Ordinal), covered);
    }

    [Fact]
    public void RetiredProbesHaveNoStepsInEitherPhase()
    {
        Assert.Equal(["7", "8", "9", "10", "11", "14", "15", "16", "22"], ProbeCatalog.RetiredProbeNumbers);
        Assert.All(ProbeCatalog.RetiredProbeNumbers, probe => Assert.Contains(probe, ProbeCatalog.ProbeNumbers));
        foreach (var phase in new[] { ProbePhase.PublicApi, ProbePhase.Worker })
        {
            Assert.DoesNotContain(Plan(phase).Steps, step =>
                ProbePlan.ExpandProbe(step.Probe).Intersect(ProbeCatalog.RetiredProbeNumbers, StringComparer.Ordinal).Any());
        }
    }

    [Fact]
    public void RetiredStepsAreNotSentInEitherPhase()
    {
        Assert.Equal(["p30-vector-list"], ProbeCatalog.RetiredStepIds);
        foreach (var phase in new[] { ProbePhase.PublicApi, ProbePhase.Worker })
        {
            Assert.DoesNotContain(Plan(phase).Steps, static step =>
                ProbeCatalog.RetiredStepIds.Contains(step.Id, StringComparer.Ordinal));
        }
    }

    [Fact]
    public void ThePublicPhaseSendsOnlyShippedSequences()
    {
        Assert.All(Plan(ProbePhase.PublicApi).Steps, step => Assert.Equal(VariantKind.Shipped, step.Variant.Kind));
    }

    [Fact]
    public void TheWorkerPhaseIsUnattendedAndNeverDestructive()
    {
        Assert.All(Plan(ProbePhase.Worker).Steps, step =>
        {
            Assert.False(step.Operation.IsDestructive);
            Assert.Null(step.DestructiveTarget);
            Assert.False(step.RequiresOperator);
        });
    }

    [Theory]
    [InlineData("1")]
    [InlineData("2")]
    [InlineData("3")]
    [InlineData("4")]
    [InlineData("5")]
    [InlineData("6")]
    public void OmitAndBlankProbesHaveAPublicValueAndWorkerControls(string probe)
    {
        var worker = Plan(ProbePhase.Worker).Steps.Where(step => ProbePlan.ExpandProbe(step.Probe).Contains(probe)).ToList();
        var publicSteps = Plan(ProbePhase.PublicApi).Steps.Where(step => ProbePlan.ExpandProbe(step.Probe).Contains(probe)).ToList();

        Assert.Contains(worker, static step => step.Variant.Kind == VariantKind.OmitArgument);
        Assert.Contains(worker, static step => step.Variant.Kind == VariantKind.BlankArgument);
        Assert.Contains(worker, static step => step.Kind == ProbeStepKind.Probe && step.Variant.Kind == VariantKind.Shipped &&
            step.Acceptable == ProbeOutcomes.Succeeded);
        Assert.Contains(publicSteps, static step => step.Kind == ProbeStepKind.Probe);
    }

    [Fact]
    public void OnlyReviewedLabelsAreOmittedBlankedOrEmptied()
    {
        var labels = Plan(ProbePhase.Worker).Steps
            .Where(static step => step.Variant.Kind is VariantKind.OmitArgument or VariantKind.BlankArgument or VariantKind.EmptyListArgument)
            .Select(static step => step.Variant.ArgumentLabel!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

        // The shipped optional labels, and probe 33's Groups to be Excluded, which every
        // client offers as optional although the server required a group until #363.
        Assert.Equal(
            new[]
            {
                ProbeCatalog.NominalsLabel, ProbeCatalog.SeedGeometryLabel, ProbeCatalog.TemplateChartLabel,
                ProbeCatalog.ProfileFileLabel, ProbeCatalog.HighPlaneLabel, ProbeCatalog.LowPlaneLabel,
                ProbeCatalog.ExcludedGroupsLabel
            }.Order(StringComparer.Ordinal),
            labels);
    }

    [Theory]
    [InlineData("19")]
    [InlineData("20")]
    [InlineData("21")]
    public void ExactlyOneStepTextOfEachPairIsShippedByThisTarget(string probe)
    {
        var pair = Plan(ProbePhase.Worker).Steps.Where(step => step.Probe == probe).ToList();

        Assert.Equal(2, pair.Count);
        Assert.All(pair, static step => Assert.Equal(VariantKind.ReplaceStepText, step.Variant.Kind));
        Assert.Single(pair, static step => string.Equals(step.Command.StepName, step.ShippedCommand.StepName, StringComparison.Ordinal));
        Assert.Equal(
            pair[0].ShippedCommand.InputArguments.Select(static argument => (argument.Name, argument.SdkBinding)),
            pair[1].Command.InputArguments.Select(static argument => (argument.Name, argument.SdkBinding)));
    }

    [Fact]
    public void StepTextPairsDifferOnlyByTheReviewedSdkAndDocumentationForms()
    {
        Assert.Equal(ProbeCatalog.OrientationDocumentationStep, ProbeCatalog.OrientationSdkStep.Replace(",", ", ", StringComparison.Ordinal));
        Assert.Equal(ProbeCatalog.AngleDocumentationStep, ProbeCatalog.AngleSdkStep.Replace('\'', '\u2019'));
        Assert.Equal(ProbeCatalog.ShowHideDocumentationStep, ProbeCatalog.ShowHideSdkStep.Replace(" / ", "/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("17", ProbeCatalog.GroupToFitLabel, ProbeCatalog.GroupToFitRecased)]
    [InlineData("18", ProbeCatalog.NumberSuffixLabel, ProbeCatalog.NumberSuffixRecased)]
    public void CaseProbesRecaseAnExactShippedLabel(string probe, string exact, string recased)
    {
        var step = Assert.Single(Plan(ProbePhase.Worker).Steps, step => step.Probe == probe && step.Variant.Kind == VariantKind.RecaseArgumentLabel);

        Assert.Contains(step.ShippedCommand.InputArguments, argument => argument.Name == exact);
        Assert.Contains(step.Command.InputArguments, argument => argument.Name == recased);
        Assert.DoesNotContain(step.Command.InputArguments, argument => argument.Name == exact);
    }

    [Fact]
    public void OnlyTheTwoR0DeletesAreDestructive()
    {
        // Probes 15 and 16 were retired with their operation (#307). The only destructive
        // steps are the #307 re-probe controls R0 and R0a, each on its own disposable cloud.
        var destructive = Plan(ProbePhase.PublicApi).Steps.Where(static step => step.Operation.IsDestructive).ToList();

        Assert.Equal(["p24-r0", "p24-r0a"], destructive.Select(static step => step.Id));
        Assert.Equal(
            [FixtureNames.CloudKey(FixtureNames.DeleteCloudR0), FixtureNames.CloudKey(FixtureNames.DeleteCloudR0a)],
            destructive.Select(static step => step.DestructiveTarget));
        Assert.DoesNotContain(Plan(ProbePhase.Worker).Steps, static step => step.Operation.IsDestructive || step.DestructiveTarget is not null);
    }

    [Fact]
    public void TheRelationshipFixtureYieldsAFractionalInTolerancePercentage()
    {
        var deviations = ProbeCatalog.MeasuredPoints.Zip(ProbeCatalog.GroupOnePoints)
            .Select(static pair => Math.Sqrt(Math.Pow(pair.First.X - pair.Second.X, 2) + Math.Pow(pair.First.Y - pair.Second.Y, 2) +
                Math.Pow(pair.First.Z - pair.Second.Z, 2)))
            .ToList();
        var inTolerance = deviations.Count(static deviation => deviation <= 1);

        Assert.Equal(1, inTolerance);
        Assert.True(ProbeOperations.IsFractional(100.0 * inTolerance / deviations.Count));
        Assert.False(ProbeOperations.IsFractional(100));
    }

    [Fact]
    public void RotatedGroupIsARigidOneDegreeRotation()
    {
        foreach (var (original, rotated) in ProbeCatalog.GroupOnePoints.Zip(ProbeCatalog.RotatedPoints))
        {
            Assert.Equal(original.Name, rotated.Name);
            Assert.Equal(Math.Sqrt((original.X * original.X) + (original.Y * original.Y)),
                Math.Sqrt((rotated.X * rotated.X) + (rotated.Y * rotated.Y)), 9);
            Assert.Equal(original.Z, rotated.Z);
        }
    }

    [Fact]
    public void ManualFixturesNeverUseTheHarnessCollection()
    {
        var manifest = TestSupport.SentinelManifest() with
        {
            UsmnNominalsGroup = new ManifestObject { Collection = "b277", Name = "Nominals" }
        };

        Assert.Throws<InvalidDataException>(manifest.Validate);
    }

    [Fact]
    public void ManifestParsingIsStrictAboutShapeAndTarget()
    {
        const string valid = """
            {
              "schema_version": 1,
              "spatial_analyzer_target": "2026.1.0529.7",
              "usmn_instruments": [ { "collection": "M", "instrument_id": 0 }, { "collection": "M", "instrument_id": 1 } ],
              "usmn_nominals_group": { "collection": "M", "name": "Nominals" },
              "template_chart_name": "Template",
              "ui_profile_file": "C:\\fixtures\\profile.xml"
            }
            """;

        var manifest = FixtureManifest.Parse(valid);

        Assert.Equal(2, manifest.UsmnInstruments.Count);
        Assert.Equal("Default", manifest.UiProfileName);
        Assert.False(manifest.IsPlaceholder);
        Assert.Throws<InvalidDataException>(() => FixtureManifest.Parse(valid.Replace("2026.1.0529.7", "1.0.0.0", StringComparison.Ordinal)));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => FixtureManifest.Parse(valid.Replace("\"template_chart_name\"", "\"unknown\": 1, \"template_chart_name\"", StringComparison.Ordinal)));
        Assert.Throws<InvalidDataException>(() => FixtureManifest.Parse(valid.Replace("C:\\\\fixtures\\\\profile.xml", "profile.xml", StringComparison.Ordinal)));
    }

    // Probe 45 (2026 only) reads SpatialAnalyzer's own auto-vectors prefix, so the plan refuses any
    // step that sets the prefix before it; after it, the rule does not apply.
    [Fact]
    public void NoStepMaySetTheAutoVectorsPrefixBeforeProbeFortyFive()
    {
        var plan = ProbePlan.Create(ProbePhase.PublicApi, TestSupport.SentinelManifest(), [], InteractionModeSettings.Placeholder, [45]);
        // A stand-in with the operation's id; the server's own builder is internal to the server.
        var setter = new ProbeOperation<global::Briosa.SetRelationshipAutoVectorsGroupDefaultPrefixRequest, global::Briosa.SetRelationshipAutoVectorsGroupDefaultPrefixResult>(
            "/briosa.RelationshipOperations/SetRelationshipAutoVectorsGroupDefaultPrefix",
            isDestructive: false,
            static _ => new Briosa.Worker.Control.WorkerMpCommand(ProbePlan.AutoVectorsPrefixOperation, "Set Relationship Auto Vectors Group Default Prefix", [], []),
            static (invoker, request, options) => new global::Briosa.RelationshipOperations.RelationshipOperationsClient(invoker)
                .SetRelationshipAutoVectorsGroupDefaultPrefixAsync(request, options),
            static result => result.Execution);
        var prefix = new ProbeStep("p46-set-prefix", "46", ProbeStepKind.Probe, ProbePhase.PublicApi, "Set the prefix", setter,
            new global::Briosa.SetRelationshipAutoVectorsGroupDefaultPrefixRequest(), CommandVariant.Shipped, ProbeOutcomes.AnyDeterminateSdkOutcome);
        var steps = plan.Steps.ToList();
        var first = steps.FindIndex(static step => step.Probe == "45");

        Assert.Equal(ProbePlan.AutoVectorsPrefixOperation, prefix.Command.OperationId);
        Assert.Equal("Auto Vectors:", ProbeCatalog.AutoVectorsPrefix);
        ProbePlan.Validate(ProbePhase.PublicApi, [.. steps, prefix]);
        var exception = Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.PublicApi, [.. steps[..first], prefix, .. steps[first..]]));
        Assert.Contains("auto-vectors prefix", exception.Message, StringComparison.Ordinal);
    }

    // Probe 45 classifies the prefix only after its relationship was created with MP code 2, and
    // reads only vector groups in the harness collection, which the session proved new.
    [Fact]
    public void TheAutoVectorsGroupIsReadOnlyInTheHarnessCollectionAfterItsCreationSucceeded()
    {
        var plan = ProbePlan.Create(ProbePhase.PublicApi, TestSupport.SentinelManifest(), [], InteractionModeSettings.Placeholder, [45]);
        var creation = plan.Steps.Single(static step => step.Id == "p45-relationship");
        var read = plan.Steps.Single(static step => step.Id == "c45-auto-vectors");
        var request = (global::Briosa.MakeCollectionObjectNameRefListWildcardSelectionRequest)read.Request;

        Assert.Equal((ProbeOutcomes.Succeeded, "MP code 2"), (creation.Acceptable, creation.Requirement?.Description));
        Assert.Equal(["p45-relationship"], read.Prerequisites);
        Assert.Equal(FixtureNames.Collection, request.CollectionWildcardCriteria);
        Assert.DoesNotContain("*", request.CollectionWildcardCriteria, StringComparison.Ordinal);
    }
}
