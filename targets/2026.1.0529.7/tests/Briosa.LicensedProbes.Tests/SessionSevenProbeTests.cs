using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.LicensedProbes.Tests;

public sealed class SessionSevenProbeTests
{
    private static ProbePlan Select(ProbePhase phase, params int[] probes) =>
        ProbePlan.Create(phase, TestSupport.SentinelManifest(), [], InteractionModeSettings.Placeholder, probes);

    [Theory]
    [InlineData("public-api", "58", 52)]
    [InlineData("worker", "59", 51)]
    public void AxisChecksAreSeparateOptIns(string phase, string number, int companion)
    {
        var options = ProbeOptions.Parse(["--phase", phase, "--dry-run", "--probe", number]);
        var probe = Assert.Single(options.SelectedProbes);
        var plan = Select(options.Phase, probe);
        Assert.Equal([number], plan.ProbesCovered());
        var dry = plan.RenderDryRun();
        Assert.Contains(@"checkpoints\license-prompt-abort.signal", dry, StringComparison.Ordinal);
        Assert.Contains(@"checkpoints\operator-stop.signal", dry, StringComparison.Ordinal);
        Assert.Contains("at most 30 s", dry, StringComparison.Ordinal);
        Assert.Contains("nothing more is sent", dry, StringComparison.Ordinal);
        Assert.Contains("never replay", dry, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(number, Select(options.Phase).ProbesCovered());
        Assert.Throws<ProbeUsageException>(() => Select(options.Phase, probe, companion));
        Assert.Throws<ProbeUsageException>(() => Select(options.Phase, 58, 59));
        Assert.Throws<ProbeUsageException>(() => Select(options.Phase == ProbePhase.Worker ? ProbePhase.PublicApi : ProbePhase.Worker, probe));
        Assert.Throws<ProbeUsageException>(() => ProbeOptions.Parse(["--phase", phase, "--dry-run", "--exclude-probe", number]));
        Assert.DoesNotContain(plan.Steps, step => step.DataFile is not null || step.JsonFile is not null ||
            step.RequiredFixture is not null || step.Request is Api.ConstructPointsAtProjectionOnSurfacesParallelToWcfAxisRequest
                or Api.GetWorkingTransformOfObjectFixedXyzRequest);
    }

    [Fact]
    public async Task PublicRunProvesEachReflectionAndRestoresOnlyTheStartingFrame()
    {
        var plan = FramePlan();
        var world = new World();
        var start = world.Active.Clone();
        var record = await Run(plan, world);
        Assert.True(record.Completed, record.StoppedAt);
        Assert.Equal(start, world.Active);
        Assert.Equal("true", Row(record, "c58-restored").Outcome!.Fact("frame_verified"));
        Assert.All(world.Sent, step => Assert.Equal(VariantKind.Shipped, step.Variant.Kind));
        Assert.Equal(3, world.Sent.Count(step => step.Request is Api.ConstructFrameCopyAndMakeLeftHandedRequest));
        Assert.Equal(20, world.Sent.Count(step => step.Request is Api.GetPointCoordinateRequest));
        foreach (var axis in new[] { "x", "y", "z" })
        {
            var last = Row(record, $"c58-{axis}-P5");
            Assert.Equal(axis, last.Outcome!.Fact("frame_effect"));
            Assert.Equal("true", last.Outcome.Fact("origin_unchanged"));
            Assert.True(Assert.Single(last.Hypotheses).Matched);
        }

        AssertPrivate(plan, record);
    }

    [Fact]
    public async Task ARefusedCopySwitchStopsBeforeReadsOrRestoration()
    {
        var world = new World
        {
            Override = step => step.Id == "p58-set-x" ? TestSupport.Outcome(ProbeOutcomeKind.ArgumentRejected) : null
        };
        var record = await Run(FramePlan(), world);
        Assert.Equal(ProbeSession.UnexpectedDispositionStop, record.StopReason);
        Assert.Equal("p58-set-x", record.StoppedAt);
        Assert.Equal(record.StoppedAt, world.Sent[^1].Id);
        Assert.Equal(StepClassification.NotRun, Row(record, "c58-frame-x").Classification);
        Assert.Equal(StepClassification.NotRun, Row(record, "p58-restore").Classification);
    }

    [Fact]
    public async Task WorkerRunUsesDistinctDestinationsAndReadsTheShippedFields()
    {
        var plan = RadialPlan();
        var world = new World();
        var record = await Run(plan, world);
        Assert.True(record.Completed, record.StoppedAt);
        var gradient = world.Sent.Single(step => step.Id == "c59-surface");
        Assert.Equal(["Projected Point", "Normal Vector", "U Direction", "V Direction"],
            gradient.Command.OutputArguments.Select(field => field.Name));
        var destinations = new HashSet<string>(StringComparer.Ordinal);
        var trials = world.Sent.Where(step => step.Request is Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest).ToList();
        Assert.Equal(6, trials.Count);
        for (var i = 0; i < trials.Count; i++)
        {
            var step = trials[i];
            var family = i % 2 == 0 ? AxisNameFamily.Signed : AxisNameFamily.Unsigned;
            Assert.Equal((family, i / 2), CommandVariant.AxisNameOf(step.Command, ProbeCatalog.RadialProjectionAxisLabel));
            var request = (Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest)step.Request;
            Assert.True(destinations.Add(request.GroupNameToContainNewPoints));
            var read = record.Steps[world.Sent.IndexOf(step) + 1];
            var destination = Assert.Single(request.PointNames).Clone();
            destination.GroupName = request.GroupNameToContainNewPoints;
            Assert.Equal(destination, ((Api.GetPointCoordinateRequest)read.Step.Request).PointName);
            Assert.Equal("radial-" + "xyz"[i / 2], read.Outcome!.Fact("projection"));
            Assert.True(Assert.Single(read.Hypotheses).Matched);
        }

        AssertPrivate(plan, record);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    [InlineData(null)]
    [InlineData(0, false)]
    public async Task AnUnusableCountStopsBeforeTheFirstWrite(int? count, bool retrieved = true)
    {
        foreach (var plan in new[] { FramePlan(), RadialPlan() })
        {
            var world = new World { Before = count, CountRetrieved = retrieved };
            var record = await Run(plan, world);
            Assert.Equal("g-collections-before", record.StoppedAt);
            Assert.Equal(record.StoppedAt, world.Sent[^1].Id);
            Assert.DoesNotContain(world.Sent, step => step.Id == "s-collection");
        }
    }

    [Fact]
    public void CollectionGuardMustPrecedeTheFirstWrite()
    {
        foreach (var plan in new[] { FramePlan(), RadialPlan() })
        {
            var steps = plan.Steps.ToList();
            var before = steps.FindIndex(step => step.Id == "g-collections-before");
            (steps[before], steps[before + 1]) = (steps[before + 1], steps[before]);
            Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(plan.Phase, steps));
        }
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(int.MaxValue - 1, int.MaxValue)]
    [InlineData(0, 0)]
    public async Task AVerifiedCountMustIncreaseByOne(int before, int after)
    {
        foreach (var plan in new[] { FramePlan(), RadialPlan() })
        {
            var record = await Run(plan, new World { Before = before, After = after });
            Assert.Equal(after == before + 1, record.Completed);
            Assert.Equal(after == before + 1 ? null : "g-collections-after", record.StoppedAt);
        }
    }

    private static void AssertPrivate(ProbePlan plan, ProbeSessionRecord record)
    {
        var dry = ProbeSession.DryRun(plan, new FixedClock());
        foreach (var text in new[] { plan.RenderDryRun(), ProbeRecorder.ToJson(record), ProbeRecorder.ToMarkdown(record),
            ProbeRecorder.ToJson(dry), ProbeRecorder.ToMarkdown(dry) })
        {
            foreach (var canary in new[] { "CANARY", "F58Base", "F58Turn", "F58Copy", "P59Surface", "P59signed", "112.3456789", TestSupport.Sentinel })
                Assert.DoesNotContain(canary, text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("c58-start", "empty")]
    [InlineData("c58-start", "collection")]
    [InlineData("c58-start", "type")]
    [InlineData("c58-start", "missing")]
    [InlineData("c58-start", "duplicate")]
    [InlineData("c58-start", "blank")]
    [InlineData("c58-start", "failed")]
    [InlineData("c58-frame-identity", "wrong")]
    [InlineData("c58-frame-turned", "wrong")]
    [InlineData("c58-frame-base", "type")]
    [InlineData("c58-frame-x", "wrong")]
    [InlineData("c58-frame-y", "collection")]
    [InlineData("c58-frame-z", "type")]
    [InlineData("c58-restored", "wrong")]
    public async Task UnverifiedFrameStopsImmediately(string at, string problem)
    {
        var world = new World
        {
            ChangeFrame = (step, result) =>
            {
                if (step.Id != at)
                    return;
                switch (problem)
                {
                    case "empty": result.WorkingFrame = null; break;
                    case "collection": result.CollectionName = "CANARY-DIFFERENT"; break;
                    case "type": result.WorkingFrame.ObjectType = Api.ObjectType.Any; break;
                    case "missing": result.Execution.OutputRetrievals.RemoveAt(0); break;
                    case "duplicate": result.Execution.OutputRetrievals[0].FieldName = "working_frame"; break;
                    case "blank": result.WorkingFrame.ObjectName = result.FrameName = " "; break;
                    case "failed": result.Execution.OutputRetrievals[1].State = Api.OutputRetrievalState.Failed; break;
                    case "wrong": result.WorkingFrame.ObjectName = result.FrameName = "CANARY-OTHER"; break;
                    default: Assert.Fail(problem); break;
                }
            }
        };
        var plan = FramePlan();
        var record = await Run(plan, world);
        Assert.Equal(at, record.StoppedAt);
        Assert.Equal(at, world.Sent[^1].Id);
        Assert.False(record.Completed);
        AssertPrivate(plan, record);
    }

    [Theory]
    [InlineData("c58-identity-P1", "missing-zero")]
    [InlineData("c58-identity-P5", "disagree")]
    [InlineData("c58-turned-P2", "unchanged")]
    [InlineData("c58-turned-P3", "missing-getter")]
    [InlineData("c58-turned-P5", "invalid")]
    public async Task TheProperControlMustDiscriminateBeforeAnyCopy(string at, string problem)
    {
        var world = new World
        {
            ChangePoint = (step, result) =>
            {
                if (step.Id != at)
                    return;
                switch (problem)
                {
                    case "missing-zero": result.ClearXValue(); break;
                    case "disagree": result.VectorRepresentation.Z = 0; break;
                    case "unchanged": result.XValue = result.VectorRepresentation.X = 100; break;
                    case "missing-getter": result.Execution.OutputRetrievals.RemoveAt(0); break;
                    case "invalid": result.ZValue = result.VectorRepresentation.Z = double.NaN; break;
                    default: Assert.Fail(problem); break;
                }
            }
        };
        var record = await Run(FramePlan(), world);
        Assert.Equal(at, record.StoppedAt);
        Assert.Equal(at, world.Sent[^1].Id);
        Assert.DoesNotContain(world.Sent, step => step.Request is Api.ConstructFrameCopyAndMakeLeftHandedRequest);
    }

    [Theory]
    [InlineData("identity")]
    [InlineData("turned")]
    [InlineData("y")]
    [InlineData("z")]
    [InlineData("other")]
    public async Task NonmatchingReadingsDoNotChangeTheReportedCopySuccess(string effect)
    {
        var record = await Run(FramePlan(), new World { CopyEffect = effect });
        Assert.True(record.Completed);
        var last = Row(record, "c58-x-P5");
        Assert.Equal("true", Row(record, "p58-copy-x").Outcome!.Fact("trial_succeeded"));
        Assert.Equal(effect, last.Outcome!.Fact("frame_effect"));
        var hypothesis = Assert.Single(last.Hypotheses);
        Assert.Contains("point readings", hypothesis.Label, StringComparison.OrdinalIgnoreCase);
        Assert.False(hypothesis.Matched);
    }

    [Theory]
    [InlineData("P1")]
    [InlineData("P2")]
    [InlineData("P3")]
    [InlineData("P5")]
    public async Task EveryPointMattersEvenWhenTheOtherThreeMatch(string point)
    {
        var record = await Run(FramePlan(), new World
        {
            ChangePoint = (step, result) =>
            {
                if (step.Id == "c58-z-" + point)
                    result.VectorRepresentation.Z = ++result.ZValue;
            }
        });
        var last = Row(record, "c58-z-P5");
        Assert.Equal("other", last.Outcome!.Fact("frame_effect"));
        Assert.Equal(point == "P1" ? "false" : "true", last.Outcome.Fact("origin_unchanged"));
        Assert.False(Assert.Single(last.Hypotheses).Matched);
    }

    [Fact]
    public async Task AFailedReadCannotProveOrDisproveHandedness()
    {
        var record = await Run(FramePlan(), new World
        {
            Override = step => step.Id == "c58-y-P3" ? TestSupport.Outcome(ProbeOutcomeKind.OutputRetrievalFailed) : null
        });
        var last = Row(record, "c58-y-P5");
        Assert.Equal("inconclusive", last.Outcome!.Fact("frame_effect"));
        Assert.Empty(last.Hypotheses);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1, 1, -1)]
    [InlineData(double.NaN, 1, 1)]
    [InlineData(1, double.PositiveInfinity, 1)]
    public async Task AZeroInvalidOrWrongNormalStopsBeforeRadialTrials(double x, double y, double z)
    {
        var world = new World { Normal = new WorkerVectorValue(x, y, z) };
        var record = await Run(RadialPlan(), world);
        Assert.Equal("c59-surface", record.StoppedAt);
        Assert.Equal("c59-surface", world.Sent[^1].Id);
        Assert.Equal("false", Row(record, "c59-surface").Outcome!.Fact("normal_matches"));
    }

    [Theory]
    [InlineData("c59-source", "wrong")]
    [InlineData("c59-source", "mismatch")]
    [InlineData("c59-source", "short")]
    [InlineData("c59-surface", "short")]
    [InlineData("c59-surface", "reordered")]
    [InlineData("c59-surface", "refused")]
    [InlineData("c59-surface", "wrong")]
    public async Task AnUnprovenSourceOrSurfaceStopsBeforeAnyTrial(string at, string problem)
    {
        var world = new World
        {
            // A point on this plane, but not the perpendicular foot.
            Foot = at == "c59-surface" && problem == "wrong" ? new(40, 240, 20) : new(100, 120, 80),
            ChangeOutputs = (step, outputs) =>
            {
                if (step.Id != at)
                    return outputs;
                if (problem == "short")
                    return outputs[..^1];
                if (problem == "refused")
                    outputs[1] = new WorkerUnavailableOutput(outputs[1].Name, outputs[1].Kind, reason: WorkerUnavailableOutputReason.GetterRefused);
                if (problem == "reordered")
                    (outputs[1], outputs[2]) = (outputs[2], outputs[1]);
                if (step.Id == "c59-source")
                {
                    outputs[0] = new WorkerRetrievedOutput(outputs[0].Name, outputs[0].Kind, new WorkerVectorValue(40, 60, 19));
                    if (problem == "wrong")
                        outputs[3] = new WorkerRetrievedOutput(outputs[3].Name, outputs[3].Kind, new WorkerDoubleValue(19));
                }
                return outputs;
            }
        };
        var record = await Run(RadialPlan(), world);
        Assert.Equal(at, record.StoppedAt);
        Assert.Equal(at, world.Sent[^1].Id);
    }

    [Theory]
    [InlineData("x", 0)]
    [InlineData("y", 1)]
    [InlineData("z", 2)]
    public async Task TheNearestPointHoldingOneCoordinateFixedIsNotRadial(string axis, int fixedIndex)
    {
        var plan = RadialPlan();
        var source = Assert.Single(plan.Steps.Select(s => s.Request).OfType<Api.ConstructPointInWorkingCoordinatesRequest>()).WorkingCoordinates;
        var center = Assert.Single(plan.Steps.Select(s => s.Request).OfType<Api.ConstructPlaneRequest>()).PlaneCenter;
        // On x + y + z = 300 the nearest point splits the deficit equally across the two free coordinates.
        double[] p = [source.X, source.Y, source.Z];
        var shift = (center.X + center.Y + center.Z - p.Sum()) / 2;
        for (var i = 0; i < p.Length; i++)
            if (i != fixedIndex)
                p[i] += shift;

        var record = await Run(plan, new World { LandingOverride = new(p[0], p[1], p[2]) });
        Assert.True(record.Completed, record.StoppedAt);
        foreach (var family in new[] { "signed", "unsigned" })
        {
            var read = Row(record, $"c59-{family}-{axis}");
            Assert.Equal("other", read.Outcome!.Fact("projection"));
            Assert.False(Assert.Single(read.Hypotheses).Matched);
        }
    }

    [Theory]
    [InlineData("parallel", "parallel-y")]
    [InlineData("source", "source")]
    [InlineData("z", "radial-z")]
    [InlineData("other", "other")]
    [InlineData("invalid", null)]
    public async Task SignedAcceptanceAloneNeverProvesRadialGeometry(string landing, string? expected)
    {
        var plan = RadialPlan();
        var record = await Run(plan, new World { Landing = landing, Normal = new WorkerVectorValue(1, 1, 1) });
        Assert.True(record.Completed);
        var read = Row(record, "c59-signed-x");
        Assert.Equal(expected, read.Outcome!.Fact("projection"));
        Assert.DoesNotContain(read.Hypotheses, hypothesis => hypothesis.Matched);
        if (expected is null)
        {
            Assert.True(Observations.IsInconclusive(read.Outcome.Observations));
            Assert.Empty(read.Hypotheses);
        }
        AssertPrivate(plan, record);
    }

    [Theory]
    [InlineData("p58-copy-x", "p58-set-x")]
    [InlineData("p59-signed-x", "c59-signed-x")]
    [InlineData("p59-unsigned-z", "c59-unsigned-z")]
    public async Task OnlyCompleteMpTwoTrialsCanTriggerTheirRead(string trial, string read)
    {
        var success = TestSupport.Outcome(ProbeOutcomeKind.Succeeded);
        foreach (var answer in new[]
        {
            TestSupport.Outcome(ProbeOutcomeKind.MpFailed), TestSupport.Outcome(ProbeOutcomeKind.ArgumentRejected),
            success with { MpResultCode = 4 }
        })
        {
            var world = new World { Override = step => step.Id == trial ? answer : null };
            var record = await Run(trial == "p58-copy-x" ? FramePlan() : RadialPlan(), world);
            Assert.True(record.Completed, record.StoppedAt);
            Assert.True(Observations.IsInconclusive(Row(record, trial).Outcome!.Observations));
            Assert.Equal(StepClassification.PrerequisiteNotMet, Row(record, read).Classification);
            Assert.DoesNotContain(world.Sent, step => step.Id == read);
            if (trial == "p58-copy-x")
            {
                Assert.DoesNotContain(world.Sent, step => step.Id == "c58-frame-x" || step.Id.StartsWith("c58-x-", StringComparison.Ordinal));
                Assert.True(Assert.Single(Row(record, "c58-y-P5").Hypotheses).Matched);
            }
            else
            {
                Assert.Equal(6, world.Sent.Count(step => step.Request is Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest));
            }
        }
    }

    [Fact]
    public async Task AFailedRadialReadIsInconclusiveEvenAfterMpTwo()
    {
        var record = await Run(RadialPlan(), new World
        {
            Override = step => step.Id == "c59-unsigned-y"
                ? TestSupport.Outcome(ProbeOutcomeKind.OutputRetrievalFailed, ("projection", "radial-y")) with { MpResultCode = 2 } : null
        });
        var read = Row(record, "c59-unsigned-y");
        Assert.True(Observations.IsInconclusive(read.Outcome!.Observations));
        Assert.Null(read.Outcome.Fact("projection"));
        Assert.Empty(read.Hypotheses);
    }

    [Theory]
    [InlineData("p58-set-turned")]
    [InlineData("p58-restore")]
    [InlineData("s59-surface")]
    [InlineData("p59-active")]
    [InlineData("c59-source")]
    [InlineData("c59-surface")]
    public async Task AControlNeedsExecutionRetrievalAndMpTwo(string at)
    {
        ArgumentNullException.ThrowIfNull(at);
        var success = TestSupport.Outcome(ProbeOutcomeKind.Succeeded,
            ("projection", "source"), ("foot_matches", "true"), ("normal_matches", "true"));
        foreach (var answer in new[]
        {
            TestSupport.Outcome(ProbeOutcomeKind.ArgumentRejected), TestSupport.Outcome(ProbeOutcomeKind.MpFailed),
            success with { MpResultCode = 4 }, success with { MpResultRetrieved = false },
            success with { ExecuteStepReturned = false }, success with { MpResultCode = null }
        })
        {
            var world = new World { Override = step => step.Id == at ? answer : null };
            var record = await Run(at.Contains("58", StringComparison.Ordinal) ? FramePlan() : RadialPlan(), world);
            Assert.Equal(at, record.StoppedAt);
            Assert.Equal(at, world.Sent[^1].Id);
        }
    }

    [Theory]
    [InlineData("p58-copy-y")]
    [InlineData("c58-z-P5")]
    [InlineData("p58-restore")]
    [InlineData("p59-signed-x")]
    [InlineData("c59-unsigned-y")]
    public async Task AStopOrUnknownCompletionEndsDispatchWithoutReplayOrCleanup(string at)
    {
        ArgumentNullException.ThrowIfNull(at);
        foreach (var signal in new[] { "license", "operator", "unknown", "both" })
        {
            var console = new FakeOperator();
            var world = new World
            {
                Override = step =>
                {
                    if (step.Id != at)
                        return null;
                    if (signal is "operator" or "both")
                        console.OperatorStop.Raise();
                    if (signal is "license" or "both")
                        console.LicenseAbort.Raise();
                    if (signal is "unknown" or "both")
                        return ProbeOutcome.Unknown("fake", "pending");
                    return TestSupport.Succeeding(step);
                }
            };
            var record = await Run(at.Contains("58", StringComparison.Ordinal) ? FramePlan() : RadialPlan(), world, console);
            Assert.Equal(signal switch
            {
                "operator" => ProbeSession.OperatorStopSignalStop,
                "license" or "both" => ProbeSession.LicensePromptStop,
                _ => ProbeSession.UnknownOutcomeStop
            }, record.StopReason);
            if (signal == "both")
            {
                Assert.Equal(ProbeSession.OperatorStopSignalStop, record.SupersededStopReason);
                Assert.True(Row(record, at).Outcome!.CompletionUnknown);
            }
            Assert.Equal(at, world.Sent[^1].Id);
            Assert.Single(world.Sent, step => step.Id == at);
        }
    }

    [Fact]
    public async Task ExactTargetRefusalDispatchesNothing()
    {
        foreach (var plan in new[] { FramePlan(), RadialPlan() })
        {
            var manifest = TestSupport.SentinelManifest() with { SpatialAnalyzerTarget = "1.0.0.0" };
            Assert.Throws<InvalidDataException>(() => ProbePlan.Create(plan.Phase, manifest, [],
                InteractionModeSettings.Placeholder, plan.SelectedProbes));
            var transport = new FakeTransport(plan.Phase, TestSupport.Succeeding)
            {
                Refusal = new ProbeRefusedException("server-target-identity-mismatch")
            };
            var record = await ProbeSession.RunAsync(plan, transport, new FixedClock(), SessionIdentity.None, new FakeOperator(), CancellationToken.None);
            Assert.Empty(transport.Executed);
            Assert.False(record.Completed);
        }
    }

    [Fact]
    public void AControlCannotBeRemovedOrMixedIntoAnotherPlan()
    {
        var frame = FramePlan().Steps;
        var radial = RadialPlan().Steps;
        Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.PublicApi, [.. frame.SkipLast(1)]));
        Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker,
            [.. radial, Select(ProbePhase.Worker, 51).Steps.Single(step => step.Id == "p51-frame")]));
        var changed = radial.Select(step => step.Id == "p59-signed-x"
            ? step with { Variant = CommandVariant.Omit(step.ShippedCommand.InputArguments.First(input => input.Name != "Axis").Name) }
            : step).ToList();
        Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker, changed));
        var gradient = Assert.IsType<Api.GetGradientAtProjectedPointOnSurfaceRequest>(radial.Single(step => step.Id == "c59-surface").Request);
        gradient.GenerateOutputVectorLines = true;
        Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker, radial));
    }

    [Fact]
    public async Task DestinationLookupsRequireAllThreeNames()
    {
        var plan = RadialPlan();
        // Simulate misaddressed reads after plan validation, against the in-memory fake only.
        Api.PointName Destination(string axis) =>
            ((Api.GetPointCoordinateRequest)plan.Steps.Single(step => step.Id == "c59-signed-" + axis).Request).PointName;
        Destination("x").TargetName = "wrong";
        Destination("y").GroupName = "wrong";
        Destination("z").CollectionName = "wrong";
        var record = await Run(plan, new World());
        foreach (var axis in new[] { "x", "y", "z" })
        {
            var read = Row(record, "c59-signed-" + axis);
            Assert.Equal(ProbeOutcomeKind.MpFailed, read.Outcome!.Kind);
            Assert.Empty(read.Hypotheses);
        }
    }

    [Fact]
    public void EachRadialTrialNeedsItsOwnImmediateVerifiedRead()
    {
        var steps = RadialPlan().Steps.ToList();
        foreach (var read in steps.Where(step => step.Id.StartsWith("c59-", StringComparison.Ordinal) &&
            step.Id != "c59-source" && step.Request is Api.GetPointCoordinateRequest))
        {
            var index = steps.IndexOf(read);
            void Reject(ProbeStep changed)
            {
                var altered = steps.ToList();
                altered[index] = changed;
                Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker, altered));
            }

            Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker, [.. steps.Except([read])]));
            Reject(read with { Id = "renamed" });
            Reject(read with { OnlyAfterSuccessOf = [] });
            Reject(read with { OnlyAfterObservation = [] });
            Reject(read with { OnlyAfterSuccessOf = [], OnlyAfterObservation = [] });
            Reject(read with { OnlyAfterObservation = [new(steps[index - 1].Id, "trial_succeeded", "false")] });
            var point = ((Api.GetPointCoordinateRequest)read.Request).PointName;
            foreach (var wrong in new[]
            {
                new Api.PointName { CollectionName = "wrong", GroupName = point.GroupName, TargetName = point.TargetName },
                new Api.PointName { CollectionName = point.CollectionName, GroupName = "wrong", TargetName = point.TargetName },
                new Api.PointName { CollectionName = point.CollectionName, GroupName = point.GroupName, TargetName = "wrong" }
            })
                Reject(read with { Request = new Api.GetPointCoordinateRequest { PointName = wrong } });
        }

        var first = steps.FindIndex(step => step.Id == "c59-signed-x");
        (steps[first], steps[first + 1]) = (steps[first + 1], steps[first]);
        Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker, steps));
    }

    [Theory]
    [InlineData("c59-source")]
    [InlineData("c59-surface")]
    public void AControlCannotBeSkippedOrLoseItsVerification(string id)
    {
        var steps = RadialPlan().Steps.ToList();
        var index = steps.FindIndex(step => step.Id == id);
        var check = steps[index];
        foreach (var invalid in new[]
        {
            check with { Acceptable = ProbeOutcomes.AnyDeterminateSdkOutcome },
            check with { Requirement = steps.Single(step => step.Id == "p59-active").Requirement },
            check with { Prerequisites = ["p59-active"], OnlyAfterObservation = [new("p59-active", "missing", "true")] },
            check with { Request = new Api.GetPointCoordinateRequest { PointName = new Api.PointName
                { CollectionName = FixtureNames.Collection, GroupName = FixtureNames.GroupOne, TargetName = "wrong" } } }
        })
        {
            steps[index] = invalid;
            Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker, steps));
        }
    }

    [Fact]
    public async Task AClaimedSuccessWithNoExecutionOrResultStopsWithoutRestore()
    {
        foreach (var trial in new[] { "p58-copy-x", "p59-signed-x" })
        {
            var success = TestSupport.Outcome(ProbeOutcomeKind.Succeeded);
            foreach (var answer in new[]
            {
                success with { ExecuteStepReturned = false }, success with { MpResultRetrieved = false },
                success with { MpResultCode = null }, success with { ExecutionDisposition = ProbeOutcome.StartedOutcomeUnknown }
            })
            {
                var world = new World { Override = step => step.Id == trial ? answer : null };
                var record = await Run(trial == "p58-copy-x" ? FramePlan() : RadialPlan(), world);
                Assert.Equal(trial, record.StoppedAt);
                Assert.Equal(trial, world.Sent[^1].Id);
            }
        }
    }

    [Fact]
    public void TheGradientAndAllRadialTrialsNameTheSameFreshSurfaceAndSource()
    {
        var plan = RadialPlan();
        Assert.Equal(21, plan.Steps.Count);
        var plane = Assert.Single(plan.Steps.Select(step => step.Request).OfType<Api.ConstructPlaneRequest>());
        var surface = Assert.Single(plan.Steps.Select(step => step.Request).OfType<Api.ConstructSurfaceFromPlaneRequest>());
        var source = Assert.Single(plan.Steps.Select(step => step.Request).OfType<Api.ConstructPointInWorkingCoordinatesRequest>());
        Assert.Equal(new Api.Vector { X = 40, Y = 60, Z = 20 }, source.WorkingCoordinates);
        var gradient = Assert.Single(plan.Steps.Select(step => step.Request).OfType<Api.GetGradientAtProjectedPointOnSurfaceRequest>());
        Assert.Equal(plane.PlaneName, surface.PlaneName);
        Assert.Equal(surface.ResultingSurfaceName, gradient.SurfaceName);
        Assert.Equal(source.PointName, gradient.PointToProject);
        Assert.True(gradient.HasGenerateOutputVectorLines);
        Assert.False(gradient.GenerateOutputVectorLines);
        Assert.Equal(source.PointName, ((Api.GetPointCoordinateRequest)plan.Steps.Single(step => step.Id == "c59-source").Request).PointName);
        foreach (var radial in plan.Steps.Select(step => step.Request).OfType<Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest>())
        {
            Assert.Equal(gradient.PointToProject, Assert.Single(radial.PointNames));
            Assert.Equal(gradient.SurfaceName, Assert.Single(radial.SurfaceList));
        }
    }

    [Fact]
    public void OnlyTheRequestedFourSetupPointsAreReadAtEachFrame()
    {
        var plan = FramePlan();
        Assert.Equal(47, plan.Steps.Count);
        var points = plan.Steps.Select(step => step.Request).OfType<Api.ConstructPointInWorkingCoordinatesRequest>()
            .Select(point => point.PointName).ToArray();
        Assert.Equal(["P1", "P2", "P3", "P5"], points.Select(point => point.TargetName));
        foreach (var batch in plan.Steps.Select(step => step.Request).OfType<Api.GetPointCoordinateRequest>().Chunk(4))
            Assert.Equal(points, batch.Select(read => read.PointName));
        Assert.Equal("c58-start", plan.Steps[0].Id);
        Assert.Equal("p58-restore", plan.Steps[^2].Id);
        Assert.Equal("c58-restored", plan.Steps[^1].Id);
        Assert.Equal(7, plan.Steps.Count(step => step.Request is Api.SetWorkingFrameRequest));
        Assert.Equal(8, plan.Steps.Count(step => step.Request is Api.GetWorkingFramePropertiesRequest));
        Assert.Contains("--Briosa:Security:Operations:Profile=standard", plan.ServerAdmissionArguments);
    }

    private static ProbePlan FramePlan() => Select(ProbePhase.PublicApi, 58);
    private static ProbePlan RadialPlan() => Select(ProbePhase.Worker, 59);
    private static ProbeStepRecord Row(ProbeSessionRecord record, string id) => record.Steps.Single(row => row.Step.Id == id);

    private static async Task<ProbeSessionRecord> Run(ProbePlan plan, World world, FakeOperator? console = null)
    {
        await using var transport = new FakeTransport(plan.Phase, world.Respond);
        var record = await ProbeSession.RunAsync(plan, transport, new FixedClock(), SessionIdentity.None,
            console ?? new FakeOperator(), CancellationToken.None);
        if (plan.Phase == ProbePhase.Worker)
            Assert.Equal(!record.Completed, transport.Abandoned);
        Assert.Equal(transport.Executed.Distinct(), transport.Executed);
        Assert.Equal(transport.Executed, world.Sent.Select(step => step.Id));
        return record;
    }

    private static Api.MpExecutionDetails Success(params string[] fields)
    {
        var execution = new Api.MpExecutionDetails { State = Api.MpExecutionState.Succeeded, MpResultCode = 2 };
        foreach (var field in fields)
        {
            execution.OutputRetrievals.Add(new Api.OutputRetrievalDetails
            {
                FieldName = field,
                State = Api.OutputRetrievalState.Retrieved
            });
        }

        return execution;
    }

    private static ProbeOutcome WorkerReply(ProbeStep step, IReadOnlyList<WorkerMpOutputValue> outputs, int code = 2) =>
        WorkerOutcomes.FromStep(new WorkerExecutionResponse(WorkerExecutionResponseStatus.Completed,
            new WorkerMpResultAvailable(code, 1, outputs, null),
            new WorkerConnectionSnapshot(WorkerConnectionState.Connected, WorkerExecutionReadinessState.ExecutionReady,
                0, 1, 1, "connect-ex-connected", DateTimeOffset.UnixEpoch), null), step);

    // The fake derives geometry from the requests and mapped choices. Public replies go
    // through typed observers and worker outputs through the worker response classifier.
    private sealed class World
    {
        private readonly Dictionary<string, (int X, int Y, int Z)> _signs = new(StringComparer.Ordinal);
        private readonly Dictionary<Api.PointName, WorkerVectorValue> _points = [];
        private string _activeCollection = "";
        public List<ProbeStep> Sent { get; } = [];
        public Api.CollectionObjectName Active { get; private set; } = new()
        {
            CollectionName = "CANARY-COLLECTION",
            ObjectName = "CANARY-FRAME",
            ObjectType = Api.ObjectType.Frame
        };

        public Func<ProbeStep, ProbeOutcome?>? Override { get; init; }
        public Action<ProbeStep, Api.GetWorkingFramePropertiesResult>? ChangeFrame { get; init; }
        public Action<ProbeStep, Api.GetPointCoordinateResult>? ChangePoint { get; init; }
        public Func<ProbeStep, WorkerMpOutputValue[], WorkerMpOutputValue[]>? ChangeOutputs { get; init; }
        public int? Before { get; init; } = 3;
        public int After { get; init; } = 4;
        public bool CountRetrieved { get; init; } = true;
        public WorkerVectorValue Foot { get; init; } = new(100, 120, 80);
        public WorkerVectorValue Normal { get; init; } = new(-2, -2, -2);
        public string? CopyEffect { get; init; }
        public string? Landing { get; init; }
        public WorkerVectorValue? LandingOverride { get; init; }

        public ProbeOutcome Respond(ProbeStep step)
        {
            Sent.Add(step);
            if (Override?.Invoke(step) is { } replacement)
                return replacement;

            switch (step.Request)
            {
                case Api.GetNumberOfCollectionsRequest count:
                    var value = step.Id == "g-collections-before" ? Before : After;
                    if (step.Phase == ProbePhase.Worker)
                    {
                        if (!CountRetrieved)
                            return WorkerReply(step, [new WorkerUnavailableOutput("Total Count", WorkerMpValueKind.WholeNumber,
                                reason: WorkerUnavailableOutputReason.GetterRefused)]);
                        return value is int total ? Outputs(step, new WorkerIntegerValue(total)) : WorkerReply(step, []);
                    }

                    var reply = new Api.GetNumberOfCollectionsResult { Execution = Success("total_count") };
                    if (value.HasValue)
                        reply.TotalCount = value.Value;
                    if (!CountRetrieved)
                        reply.Execution.OutputRetrievals.Clear();
                    var counter = Assert.IsType<ProbeOperation<Api.GetNumberOfCollectionsRequest, Api.GetNumberOfCollectionsResult>>(step.Operation);
                    return PublicOutcomes.FromSuccess(reply.Execution, counter.ObservePublic(count, reply),
                        DeclaredFields.Of(Api.GetNumberOfCollectionsResult.Descriptor));
                case Api.ConstructPointInWorkingCoordinatesRequest setup:
                    var xyz = setup.WorkingCoordinates;
                    _points.Add(setup.PointName.Clone(), new(xyz.X, xyz.Y, xyz.Z));
                    break;
                case Api.SetOrConstructDefaultCollectionRequest active:
                    _activeCollection = active.CollectionName.Name;
                    break;
                case Api.ConstructFrameFromTransformInWorldRequest frame:
                    var values = frame.TransformInWorldCoordinates.Values;
                    Assert.Equal(16, values.Count);
                    var a = _signs.Count == 0 ? 1 : -1;
                    Assert.Equal<double>([a, 0, 0, 0, 0, a, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1], values);
                    _signs.Add(frame.NewFrameName.ObjectName, (a, a, 1));
                    break;
                case Api.ConstructFrameCopyAndMakeLeftHandedRequest copy:
                    Assert.Equal((1, 1, 1), _signs[copy.ReferenceFrame.ObjectName]);
                    var choice = CommandVariant.AxisNameOf(step.Command, ProbeCatalog.FrameCopyAxisLabel)!.Value;
                    Assert.Equal(AxisNameFamily.Unsigned, choice.Family);
                    var effect = CopyEffect ?? "xyz"[choice.Axis].ToString();
                    _signs.Add(copy.FrameName.ObjectName, effect switch
                    {
                        "x" => (-1, 1, 1), "y" => (1, -1, 1), "z" => (1, 1, -1),
                        "turned" => (-1, -1, 1), "identity" => (1, 1, 1), _ => (-1, -1, -1)
                    });
                    break;
                case Api.SetWorkingFrameRequest change:
                    Active = change.NewWorkingFrameName;
                    break;
                case Api.GetWorkingFramePropertiesRequest get:
                    var current = new Api.GetWorkingFramePropertiesResult
                    {
                        WorkingFrame = Active.Clone(), FrameName = Active.ObjectName, CollectionName = Active.CollectionName,
                        Execution = Success("frame_name", "collection_name", "working_frame")
                    };
                    ChangeFrame?.Invoke(step, current);
                    var read = Assert.IsType<ProbeOperation<Api.GetWorkingFramePropertiesRequest, Api.GetWorkingFramePropertiesResult>>(step.Operation);
                    return PublicOutcomes.FromSuccess(current.Execution, read.ObservePublic(get, current),
                        DeclaredFields.Of(Api.GetWorkingFramePropertiesResult.Descriptor));
                case Api.GetPointCoordinateRequest get when step.Phase == ProbePhase.PublicApi:
                    var point = _points[get.PointName];
                    var (x, y, z) = _signs[Active.ObjectName];
                    var result = new Api.GetPointCoordinateResult
                    {
                        XValue = x * point.X, YValue = y * point.Y, ZValue = z * point.Z,
                        VectorRepresentation = new Api.Vector { X = x * point.X, Y = y * point.Y, Z = z * point.Z },
                        Execution = Success("vector_representation", "x_value", "y_value", "z_value")
                    };
                    ChangePoint?.Invoke(step, result);
                    var coordinates = Assert.IsType<ProbeOperation<Api.GetPointCoordinateRequest, Api.GetPointCoordinateResult>>(step.Operation);
                    return PublicOutcomes.FromSuccess(result.Execution, coordinates.ObservePublic(get, result),
                        DeclaredFields.Of(Api.GetPointCoordinateResult.Descriptor));
                case Api.GetGradientAtProjectedPointOnSurfaceRequest:
                    return Outputs(step, Foot, Normal, new WorkerVectorValue(1, -1, 0), new WorkerVectorValue(1, 1, -2));
                case Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest radial:
                    var axis = CommandVariant.AxisNameOf(step.Command, ProbeCatalog.RadialProjectionAxisLabel)!.Value.Axis;
                    var source = Assert.Single(radial.PointNames);
                    var destination = new Api.PointName
                    {
                        CollectionName = _activeCollection, GroupName = radial.GroupNameToContainNewPoints, TargetName = source.TargetName
                    };
                    // Fix one coordinate and scale the other two in their original ratio to sum to 300.
                    _points.Add(destination, LandingOverride ?? (Landing ?? "xyz"[axis].ToString()) switch
                    {
                        "x" => new(40, 195, 65), "y" => new(160, 60, 80), "z" => new(112, 168, 20),
                        "parallel" => new(40, 240, 20), "source" => _points[source],
                        "invalid" => new(double.NaN, 0, 0), _ => new(112.3456789, 120, 100)
                    });
                    break;
                case Api.GetPointCoordinateRequest get:
                    if (!_points.TryGetValue(get.PointName, out var p))
                        return WorkerReply(step, [], code: 3);
                    return Outputs(step, p, new WorkerDoubleValue(p.X), new WorkerDoubleValue(p.Y), new WorkerDoubleValue(p.Z));
            }

            return TestSupport.Succeeding(step);
        }

        private ProbeOutcome Outputs(ProbeStep step, params WorkerMpValue[] values)
        {
            var outputs = step.Command.OutputArguments.Zip(values, (field, value) =>
                (WorkerMpOutputValue)new WorkerRetrievedOutput(field.Name, field.Kind, value)).ToArray();
            return WorkerReply(step, ChangeOutputs?.Invoke(step, outputs) ?? outputs);
        }
    }
}
