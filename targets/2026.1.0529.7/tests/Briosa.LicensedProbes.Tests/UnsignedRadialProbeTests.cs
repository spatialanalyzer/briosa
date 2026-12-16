using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.LicensedProbes.Tests;

/// <summary>
/// Probe 61 (#614): the unsigned radial check. The landings below are worked by hand and the
/// fake answers from the commands the worker would receive, so neither follows the plan's own
/// description of itself.
/// </summary>
public sealed class UnsignedRadialProbeTests
{
    private const string MpStep = "Construct Points at Projection on Surfaces - Radial from WCF Axis";

    private static readonly string[] Order =
    [
        "g61-before", "s61-collection", "g61-after", "s61-active", "s61-source", "c61-source", "s61-plane", "s61-surface", "c61-surface",
        "p61-z", "c61-z", "p61-y", "c61-y", "p61-x", "c61-x"
    ];

    // The plane x + 2y + 3z = 600 and the source (30, 40, 20), where x + 2y + 3z = 170. A radial
    // from an axis keeps that coordinate and scales the other two by one factor:
    // from Z, 30k + 80k = 540, k = 54/11; from Y, 30k + 60k = 520, k = 52/9; from X, 80k + 60k = 570, k = 57/14.
    private static readonly Dictionary<char, WorkerVectorValue> Radial = new()
    {
        ['z'] = new(1620 / 11d, 2160 / 11d, 20),
        ['y'] = new(520 / 3d, 40, 1040 / 9d),
        ['x'] = new(30, 1140 / 7d, 570 / 7d)
    };

    // The nearest point of the plane that keeps the same coordinate: along (1, 2), (1, 3) or (2, 3).
    private static readonly Dictionary<char, WorkerVectorValue> Nearest = new()
    {
        ['z'] = new(116, 212, 20),
        ['y'] = new(73, 40, 149),
        ['x'] = new(30, 40 + (860 / 13d), 20 + (1290 / 13d))
    };

    // Along the axis itself: 430 more, divided by that axis's coefficient.
    private static readonly Dictionary<char, WorkerVectorValue> Parallel = new()
    {
        ['z'] = new(30, 40, 20 + (430 / 3d)),
        ['y'] = new(30, 255, 20),
        ['x'] = new(460, 40, 20)
    };

    private static readonly WorkerVectorValue Source = new(30, 40, 20);
    private static readonly WorkerVectorValue Foot = new(30 + (215 / 7d), 40 + (430 / 7d), 20 + (645 / 7d));

    private static ProbePlan Select(ProbePhase phase, params int[] probes) =>
        ProbePlan.Create(phase, TestSupport.SentinelManifest(), [], InteractionModeSettings.Placeholder, probes);

    private static ProbePlan Plan() => Select(ProbePhase.Worker, 61);

    private static T Only<T>(ProbePlan plan) => Assert.Single(plan.Steps.Select(static step => step.Request).OfType<T>());

    // Selection

    [Fact]
    public void TheCheckRunsOnlyWhenNamedAloneInTheWorkerPhase()
    {
        var plan = Plan();
        Assert.Equal(["61"], plan.ProbesCovered());
        Assert.Equal(Order, plan.Steps.Select(static step => step.Id));
        foreach (var phase in new[] { ProbePhase.Worker, ProbePhase.PublicApi })
        {
            Assert.DoesNotContain("61", ProbePlan.Create(phase, TestSupport.SentinelManifest()).ProbesCovered());
        }

        Assert.Throws<ProbeUsageException>(() => Select(ProbePhase.PublicApi, 61));
        foreach (var other in new[] { 12, 51, 53, 58, 59, 60 })
        {
            foreach (var phase in new[] { ProbePhase.Worker, ProbePhase.PublicApi })
            {
                Assert.Contains(" alone ", Assert.Throws<ProbeUsageException>(() => Select(phase, 61, other)).Message, StringComparison.Ordinal);
            }
        }
    }

    [Theory]
    [InlineData(0, null, "--phase", "worker", "--dry-run", "--probe", "61")]
    [InlineData(2, "no steps in the public-api phase", "--phase", "public-api", "--dry-run", "--probe", "61")]
    [InlineData(2, "alone", "--phase", "worker", "--dry-run", "--probe", "59", "--probe", "61")]
    [InlineData(2, "opt-in probe", "--phase", "worker", "--dry-run", "--exclude-probe", "61")]
    [InlineData(2, "selected more than once", "--phase", "worker", "--dry-run", "--probe", "61", "--probe", "61")]
    [InlineData(2, "requires --confirm-licensed-sa", "--phase", "worker", "--probe", "61")]
    public async Task TheCommandLineOffersNoOtherFormOfIt(int expected, string? message, params string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await LicensedProbeProgram.RunAsync(arguments, output, error,
            static _ => throw new InvalidOperationException("No transport may be created."), FakeOperator.Factory, new FixedClock(), CancellationToken.None);

        Assert.Equal(expected, exit);
        if (message is not null)
        {
            Assert.Contains(message, error.ToString(), StringComparison.Ordinal);
            Assert.Contains("--phase worker --probe 61", error.ToString(), StringComparison.Ordinal);
            Assert.Empty(output.ToString());
            return;
        }

        var dry = output.ToString();
        Assert.Contains("Steps: 15. Probes: 61.", dry, StringComparison.Ordinal);
        Assert.Contains(@"checkpoints\license-prompt-abort.signal", dry, StringComparison.Ordinal);
        Assert.Contains(@"checkpoints\operator-stop.signal", dry, StringComparison.Ordinal);
        Assert.Contains("Never replay a stopped step", dry, StringComparison.Ordinal);
        Assert.Equal(3, dry.Split("Send only the unsigned name of the axis").Length - 1);
        Assert.DoesNotContain("(shipped: ", dry, StringComparison.Ordinal);
        AssertPrivate(Plan(), dry);
    }

    // What is sent

    [Fact]
    public void EachTrialSendsTheShippedSequenceWithOnlyTheUnsignedNameOfItsAxis()
    {
        var plan = Plan();
        var collection = Only<Api.ConstructCollectionRequest>(plan).CollectionName.Name;
        var source = Only<Api.ConstructPointInWorkingCoordinatesRequest>(plan).PointName;
        var surface = Only<Api.ConstructSurfaceFromPlaneRequest>(plan).ResultingSurfaceName;
        var trials = plan.Steps.Where(static step => step.Command.StepName == MpStep).ToList();
        Assert.Equal(["p61-z", "p61-y", "p61-x"], trials.Select(static step => step.Id));

        WorkerWcfAxisIdentifierValue[] axes = [WorkerWcfAxisIdentifierValue.Z, WorkerWcfAxisIdentifierValue.Y, WorkerWcfAxisIdentifierValue.X];
        var groups = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { source.GroupName };
        for (var index = 0; index < trials.Count; index++)
        {
            var command = trials[index].Command;
            Assert.Equal("construction_operations.construct_points_at_projection_on_surfaces_radial_from_wcf_axis", command.OperationId);
            Assert.Equal(
            [
                ("Surface List", WorkerMpValueKind.CollectionObjectNameList, "SetCollectionObjectNameRefListArg"),
                ("Point Names", WorkerMpValueKind.PointNameList, "SetPointNameRefListArg"),
                ("Group Name to Contain New Points", WorkerMpValueKind.Text, "SetStringArg"),
                ("Point Name Prefix", WorkerMpValueKind.Text, "SetStringArg"),
                ("Point Name Suffix", WorkerMpValueKind.Text, "SetStringArg"),
                ("Axis", WorkerMpValueKind.WcfAxisIdentifier, "SetAxisNameArg")
            ], command.InputArguments.Select(static argument => (argument.Name, argument.Kind, argument.SdkBinding)));
            Assert.Equal(new WorkerCollectionObjectNameValue(collection, surface.ObjectName, WorkerObjectTypeValue.Surface),
                Assert.Single(Assert.IsType<WorkerCollectionObjectNameListValue>(command.InputArguments[0].Value).Values));
            Assert.Equal(new WorkerPointNameValue(collection, source.GroupName, source.TargetName),
                Assert.Single(Assert.IsType<WorkerPointNameListValue>(command.InputArguments[1].Value).Values));
            var group = Assert.IsType<WorkerTextValue>(command.InputArguments[2].Value).Value;
            Assert.True(groups.Add(group));
            Assert.Equal(new WorkerTextValue(""), command.InputArguments[3].Value);
            Assert.Equal(new WorkerTextValue(""), command.InputArguments[4].Value);
            Assert.Equal(new WorkerChoiceValue<WorkerWcfAxisIdentifierValue>(axes[index]), command.InputArguments[5].Value);
            Assert.Empty(command.OutputArguments);

            // It is the shipped command, not a variation of it, and the next step reads that group.
            Assert.Equal(CommandVariant.Shipped, trials[index].Variant);
            Assert.Same(ProbeOperations.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxis, trials[index].Operation);
            var read = plan.Steps[plan.Steps.ToList().IndexOf(trials[index]) + 1];
            Assert.Equal(new Api.PointName { CollectionName = collection, GroupName = group, TargetName = source.TargetName },
                Assert.IsType<Api.GetPointCoordinateRequest>(read.Request).PointName);
        }

        // No signed name in any command, and only construction, two kinds of read and the trials.
        Assert.DoesNotContain(plan.Steps.SelectMany(static step => step.Command.InputArguments), static argument => argument.Kind == WorkerMpValueKind.AxisIdentifier);
        Assert.Equal(
            [
                "Construct a Point in Working Coordinates", "Construct Collection", "Construct Plane", MpStep,
                "Construct Surface From Plane", "Get Gradient At Projected Point On Surface", "Get Number of Collections",
                "Get Point Coordinate", "Set (or construct) default collection"
            ],
            plan.Steps.Select(static step => step.Command.StepName).Distinct().Order(StringComparer.OrdinalIgnoreCase));
        Assert.All(plan.Steps, static step => Assert.False(step.Operation.IsDestructive));
    }

    [Fact]
    public void CollectionCreationLeavesActivationUntilAfterTheCountCheck()
    {
        var plan = Plan();
        Assert.Equal(["g61-before", "s61-collection", "g61-after", "s61-active"],
            plan.Steps.Take(4).Select(static step => step.Id));
        var create = plan.Steps[1];
        Assert.False(Assert.IsType<Api.ConstructCollectionRequest>(create.Request).MakeDefaultCollection);
        Assert.Equal("SetBoolArg(\"Make Default Collection?\", false)",
            Assert.Single(Server.Tests.ProductionWorkerAdapterRecorder.Record(create.Command),
                static call => call.StartsWith("SetBoolArg(", StringComparison.Ordinal)));
    }

    [Fact]
    public void TheFixtureIsNewAndSharesNoNameWithAnEarlierPlan()
    {
        var plan = Plan();
        var earlier = new[] { ProbePlan.Create(ProbePhase.Worker, TestSupport.SentinelManifest()), Select(ProbePhase.Worker, 51), Select(ProbePhase.Worker, 59) }
            .SelectMany(static other => other.Steps).Select(static step => step.Request.ToString()!).ToList();
        foreach (var name in Names(plan))
        {
            Assert.DoesNotContain(earlier, request => request.Contains($"\"{name}\"", StringComparison.Ordinal));
        }

        Assert.Equal(Only<Api.ConstructCollectionRequest>(plan).CollectionName, Only<Api.SetOrConstructDefaultCollectionRequest>(plan).CollectionName);
        Assert.Equal(Only<Api.ConstructPlaneRequest>(plan).PlaneName, Only<Api.ConstructSurfaceFromPlaneRequest>(plan).PlaneName);
        var gradient = Only<Api.GetGradientAtProjectedPointOnSurfaceRequest>(plan);
        Assert.Equal(Only<Api.ConstructSurfaceFromPlaneRequest>(plan).ResultingSurfaceName, gradient.SurfaceName);
        Assert.Equal(Only<Api.ConstructPointInWorkingCoordinatesRequest>(plan).PointName, gradient.PointToProject);
        Assert.True(gradient is { HasGenerateOutputVectorLines: true, GenerateOutputVectorLines: false });
    }

    [Fact]
    public void TheGeometryTellsEveryLandingApart()
    {
        var plan = Plan();
        Assert.Equal(new Api.Vector { X = 30, Y = 40, Z = 20 }, Only<Api.ConstructPointInWorkingCoordinatesRequest>(plan).WorkingCoordinates);
        var plane = Only<Api.ConstructPlaneRequest>(plan);
        Assert.Equal(new Api.Vector { X = 100, Y = 100, Z = 100 }, plane.PlaneCenter);
        Assert.Equal(1000, plane.PlaneEdgeDimension);
        Assert.Equal(1, Math.Sqrt(Dot(Of(plane.PlaneNormal), Of(plane.PlaneNormal))), 12);
        Assert.Equal(2, plane.PlaneNormal.Y / plane.PlaneNormal.X, 12);
        Assert.Equal(3, plane.PlaneNormal.Z / plane.PlaneNormal.X, 12);

        double[] normal = [1, 2, 3];
        double[] source = [30, 40, 20];
        for (var axis = 0; axis < 3; axis++)
        {
            var landing = Of(Radial["xyz"[axis]]);
            var (first, second) = ((axis + 1) % 3, (axis + 2) % 3);
            Assert.Equal(600, Dot(landing, normal), 9);
            Assert.Equal(source[axis], landing[axis]);
            Assert.Equal(0, (landing[first] * source[second]) - (landing[second] * source[first]), 9);
            Assert.True(landing[first] > source[first] && landing[second] > source[second]);
            Assert.All(landing, static coordinate => Assert.InRange(coordinate, -300, 500));
            Assert.Equal(600, Dot(Of(Nearest["xyz"[axis]]), normal), 9);
            Assert.Equal(600, Dot(Of(Parallel["xyz"[axis]]), normal), 9);
        }

        Assert.Equal(600, Dot(Of(Foot), normal), 9);
        var landings = new[] { Source, Foot }.Concat(Radial.Values).Concat(Nearest.Values).Concat(Parallel.Values).Select(Of).ToList();
        for (var left = 0; left < landings.Count; left++)
        {
            for (var right = left + 1; right < landings.Count; right++)
            {
                Assert.True(landings[left].Zip(landings[right]).Max(static pair => Math.Abs(pair.First - pair.Second)) > 10);
            }
        }
    }

    [Theory]
    [InlineData("p61-z", "Z Axis")]
    [InlineData("p61-y", "Y Axis")]
    [InlineData("p61-x", "X Axis")]
    public void TheWorkerAdapterSendsTheUnsignedNameToTheRadialSetter(string id, string name)
    {
        var step = Assert.Single(Plan().Steps, step => step.Id == id);
        var calls = Server.Tests.ProductionWorkerAdapterRecorder.Record(step.Command);

        Assert.Equal(MpStep, step.Command.StepName);
        Assert.Equal($"SetAxisNameArg(\"Axis\", \"{name}\")",
            Assert.Single(calls, call => call.StartsWith("SetAxisNameArg(", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task EveryStepMustHaveBeenObservedForTheRadialRecordToPass()
    {
        var record = await Run(Plan(), new World());
        Assert.True(record.Completed);
        foreach (var row in record.Steps)
        {
            Assert.False((record with { Steps = [.. record.Steps.Where(item => item != row)] }).Completed);
            Assert.False((record with
            {
                Steps = [.. record.Steps.Select(item => item == row
                    ? item with { Classification = StepClassification.PrerequisiteNotMet, Outcome = null }
                    : item)]
            }).Completed);
        }
    }

    // What a run does

    [Fact]
    public async Task AVerifiedRunSendsFifteenStepsOnceAndKeepsItsEvidenceApart()
    {
        var plan = Plan();
        var world = new World();
        var record = await Run(plan, world);

        Assert.True(record.Completed, record.StoppedAt);
        Assert.Equal(Order, world.Sent.Select(static step => step.Id));
        Assert.Equal("true", Row(record, "g61-before").Outcome!.Fact("collection_can_be_added"));
        Assert.Equal("true", Row(record, "g61-after").Outcome!.Fact("collection_added"));
        Assert.Equal("source", Row(record, "c61-source").Outcome!.Fact("projection"));
        foreach (var axis in "zyx")
        {
            // The trial states its call; only the read states where the point is.
            var trial = Row(record, "p61-" + axis).Outcome!;
            Assert.True(trial is { ExecuteStepReturned: true, MpResultRetrieved: true, MpResultCode: 2, ExecutionDisposition: "Completed" });
            Assert.Equal(["trial_succeeded"], trial.Observations.Keys);
            Assert.Empty(Row(record, "p61-" + axis).Hypotheses);
            var read = Row(record, "c61-" + axis);
            Assert.Equal(["projection"], read.Outcome!.Observations.Keys);
            Assert.Equal("radial-" + axis, read.Outcome.Fact("projection"));
            Assert.True(Assert.Single(read.Hypotheses).Matched);
        }

        AssertPrivate(plan, record);
    }

    public static TheoryData<char, string> WrongLandings
    {
        get
        {
            var data = new TheoryData<char, string>();
            foreach (var axis in "zyx")
            {
                foreach (var landing in new[] { "next-axis", "last-axis", "parallel", "nearest", "foot", "source", "opposite", "off", "invalid" })
                {
                    data.Add(axis, landing);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(WrongLandings))]
    public async Task AWrongEffectAfterMpTwoStopsBeforeTheNextTrial(char axis, string landing)
    {
        var index = "xyz".IndexOf(axis, StringComparison.Ordinal);
        var wrong = landing switch
        {
            "next-axis" => Radial["xyz"[(index + 1) % 3]],
            "last-axis" => Radial["xyz"[(index + 2) % 3]],
            "parallel" => Parallel[axis],
            "nearest" => Nearest[axis],
            "foot" => Foot,
            "source" => Source,
            "opposite" => new(60 - Radial[axis].X, 80 - Radial[axis].Y, 40 - Radial[axis].Z),
            "off" => Radial[axis] with { Y = Radial[axis].Y + 0.01 },
            _ => Radial[axis] with { Z = double.NaN }
        };
        var plan = Plan();
        var world = new World { Landing = (sent, right) => sent == axis ? wrong : right };
        var record = await Run(plan, world);

        AssertStopped(record, world, "c61-" + axis, ProbeSession.RequirementStop);
        Assert.Equal("true", Row(record, "p61-" + axis).Outcome!.Fact("trial_succeeded"));
        Assert.NotEqual("radial-" + axis, Row(record, "c61-" + axis).Outcome!.Fact("projection"));
        Assert.DoesNotContain(Row(record, "c61-" + axis).Hypotheses, static hypothesis => hypothesis.Matched);
        AssertPrivate(plan, record);
    }

    [Theory]
    [InlineData("z")]
    [InlineData("y")]
    [InlineData("x")]
    public async Task AMissingPointStopsAtItsRead(string axis)
    {
        var world = new World { Landing = (sent, right) => sent == axis[0] ? null : right };
        var record = await Run(Plan(), world);

        AssertStopped(record, world, "c61-" + axis, ProbeSession.UnexpectedDispositionStop);
        Assert.Equal((ProbeOutcomeKind.MpFailed, 3), (Row(record, "c61-" + axis).Outcome!.Kind, Row(record, "c61-" + axis).Outcome!.MpResultCode));
    }

    [Theory]
    [InlineData("c61-y", "c61-z")]
    [InlineData("c61-x", "c61-y")]
    [InlineData("c61-z", "c61-source")]
    public async Task AReadThatRepeatsAnEarlierAnswerIsStaleAndStops(string at, string earlier)
    {
        var answers = new Dictionary<string, WorkerMpOutputValue[]>(StringComparer.Ordinal);
        var world = new World
        {
            ChangeOutputs = (step, outputs) =>
            {
                answers[step.Id] = outputs;
                return step.Id == at ? answers[earlier] : outputs;
            }
        };

        AssertStopped(await Run(Plan(), world), world, at, ProbeSession.RequirementStop);
    }

    [Theory]
    [InlineData("g61-before", "short")]
    [InlineData("g61-after", "renamed")]
    [InlineData("c61-source", "short")]
    [InlineData("c61-source", "renamed")]
    [InlineData("c61-source", "disagree")]
    [InlineData("c61-surface", "short")]
    [InlineData("c61-surface", "renamed")]
    [InlineData("c61-surface", "reordered")]
    [InlineData("c61-surface", "refused")]
    [InlineData("c61-z", "reordered")]
    [InlineData("c61-z", "refused")]
    [InlineData("c61-y", "renamed")]
    [InlineData("c61-x", "disagree")]
    public async Task AReplyWithOtherOutputsThanTheStepDeclaresStops(string at, string problem)
    {
        var world = new World
        {
            ChangeOutputs = (step, outputs) =>
            {
                if (step.Id != at)
                    return outputs;
                switch (problem)
                {
                    case "short": return outputs[..^1];
                    case "renamed": outputs[0] = new WorkerRetrievedOutput("Other", outputs[0].Kind, ((WorkerRetrievedOutput)outputs[0]).Value); break;
                    case "reordered": (outputs[1], outputs[2]) = (outputs[2], outputs[1]); break;
                    case "refused": outputs[1] = new WorkerUnavailableOutput(outputs[1].Name, outputs[1].Kind, reason: WorkerUnavailableOutputReason.GetterRefused); break;
                    default: outputs[0] = new WorkerRetrievedOutput(outputs[0].Name, outputs[0].Kind, new WorkerVectorValue(1, 2, 3)); break;
                }

                return outputs;
            }
        };
        var record = await Run(Plan(), world);

        Assert.Equal(at, record.StoppedAt);
        Assert.Equal(at, world.Sent[^1].Id);
    }

    [Fact]
    public async Task AnInvalidControlStopsBeforeAnyTrial()
    {
        World[] surfaces =
        [
            new() { Foot = Nearest['z'] }, new() { Foot = Source }, new() { Foot = new(double.NaN, 0, 0) },
            new() { Normal = new(0, 0, 0) }, new() { Normal = new(1, 1, 1) }, new() { Normal = new(3, 2, 1) }, new() { Normal = new(1, 2, -3) },
            new() { Normal = new(1, double.PositiveInfinity, 3) }
        ];
        foreach (var world in surfaces)
        {
            AssertStopped(await Run(Plan(), world), world, "c61-surface", ProbeSession.RequirementStop);
        }

        foreach (var place in new[] { Radial['z'], Foot, new WorkerVectorValue(40, 30, 20), new WorkerVectorValue(double.NaN, 40, 20) })
        {
            var world = new World { SourceRead = place };
            AssertStopped(await Run(Plan(), world), world, "c61-source", ProbeSession.RequirementStop);
        }
    }

    [Theory]
    [InlineData(-1, 0, "g61-before")]
    [InlineData(null, 1, "g61-before")]
    [InlineData(int.MaxValue, int.MaxValue, "g61-before")]
    [InlineData(48151, 48151, "g61-after")]
    [InlineData(48151, 48153, "g61-after")]
    [InlineData(48151, 48150, "g61-after")]
    [InlineData(48151, null, "g61-after")]
    [InlineData(0, 1, null)]
    public async Task OnlyACollectionCountThatGrowsByOneProvesANewCollection(int? before, int? after, string? stoppedAt)
    {
        var plan = Plan();
        var world = new World { Before = before, After = after };
        var record = await Run(plan, world);

        Assert.Equal(stoppedAt, record.StoppedAt);
        Assert.Equal(stoppedAt ?? "c61-x", world.Sent[^1].Id);
        AssertPrivate(plan, record);
    }

    // Every way a step can end without a confirmed MP code 2.
    private static readonly Func<ProbeOutcome, ProbeOutcome>[] Unconfirmed =
    [
        static answer => answer with { MpResultCode = 4 },
        static answer => answer with { MpResultCode = null },
        static answer => answer with { MpResultRetrieved = false },
        static answer => answer with { ExecuteStepReturned = false },
        static answer => answer with { ExecutionDisposition = ProbeOutcome.StartedOutcomeUnknown },
        static answer => answer with { Kind = ProbeOutcomeKind.OutputRetrievalFailed },
        static answer => answer with { Kind = ProbeOutcomeKind.MpFailed, MpResultCode = 3 },
        static _ => TestSupport.Outcome(ProbeOutcomeKind.ArgumentRejected),
        static _ => TestSupport.Outcome(ProbeOutcomeKind.NotStarted),
        static _ => TestSupport.Outcome(ProbeOutcomeKind.ExecuteStepRejected),
        static _ => TestSupport.Outcome(ProbeOutcomeKind.MpResultUnavailable),
        static _ => ProbeOutcome.Unknown(WorkerTransport.TimeoutTransport, StallExpectation.ModalDialogDiagnosticCode)
    ];

    public static TheoryData<string> Steps => [.. Order];

    [Theory]
    [MemberData(nameof(Steps))]
    public async Task AnyStepWithoutConfirmedMpTwoEndsTheRunWithoutARetry(string at)
    {
        foreach (var change in Unconfirmed)
        {
            var plan = Plan();
            var world = new World { Change = (step, answer) => step.Id == at ? change(answer) : answer };
            var console = new FakeOperator();
            var record = await Run(plan, world, console);

            Assert.Equal($"{at}:before", console.Checkpoints[^1]);
            AssertStopped(record, world, at, Row(record, at).Outcome!.CompletionUnknown ? ProbeSession.UnknownOutcomeStop : record.StopReason!);
            AssertPrivate(plan, record);
        }
    }

    [Theory]
    [MemberData(nameof(Steps))]
    public async Task AStopSignalDuringAnyStepEndsTheRunWithoutARetry(string at)
    {
        foreach (var (license, pending) in new[] { (false, false), (false, true), (true, false), (true, true) })
        {
            var console = new FakeOperator();
            var world = new World
            {
                Change = (step, answer) =>
                {
                    if (step.Id != at)
                        return answer;
                    if (license)
                        console.LicenseAbort.Raise();
                    else
                        console.OperatorStop.Raise();
                    return pending ? ProbeOutcome.Unknown("harness", ProbeSession.OperatorStopPendingCode) : answer;
                }
            };
            var record = await Run(Plan(), world, console);

            AssertStopped(record, world, at, license ? ProbeSession.LicensePromptStop : ProbeSession.OperatorStopSignalStop);
            Assert.Equal(pending ? ProbeSession.UnknownOutcomeStop : null, record.SupersededStopReason);
        }
    }

    // What a plan may hold

    private static void Refuses(IReadOnlyList<ProbeStep> steps) =>
        Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker, steps));

    [Fact]
    public void NoSignedRadialStepCanEnterThePlanUnderAnyLabelOrPlace()
    {
        var steps = Plan().Steps;
        ProbePlan.Validate(ProbePhase.Worker, steps);
        foreach (var trial in steps.Where(static step => step.Command.StepName == MpStep))
        {
            Assert.Equal(WorkerMpValueKind.WcfAxisIdentifier, trial.ShippedCommand.InputArguments[^1].Kind);

            // The two ways to name the axis with a sign: vary the shipped sequence, or use the historical one.
            foreach (var signed in new[]
            {
                trial with { Variant = CommandVariant.SignedAxis("Axis") },
                trial with { Operation = ProbeOperations.HistoricalSignedRadialProjection }
            })
            {
                Assert.Equal(WorkerMpValueKind.AxisIdentifier, signed.Command.InputArguments[^1].Kind);

                // In place of the trial, and as the control that earlier plans needed before an unsigned name.
                Refuses(Replace(steps, trial, signed));
                foreach (var label in new[] { "61", "59", "51", "setup" })
                {
                    for (var place = 0; place <= steps.Count; place++)
                    {
                        foreach (var acceptable in new[] { ProbeOutcomes.Succeeded, ProbeOutcomes.AnyDeterminateSdkOutcome })
                        {
                            Refuses([.. steps.Take(place), signed with { Id = "p61-more", Probe = label, Acceptable = acceptable,
                                Prerequisites = [], OnlyAfterSuccessOf = [], OnlyAfterObservation = [] }, .. steps.Skip(place)]);
                        }
                    }
                }
            }

            // The same unsigned name reached through the historical sequence is not the shipped command.
            Refuses(Replace(steps, trial, trial with
            {
                Operation = ProbeOperations.HistoricalSignedRadialProjection,
                Variant = CommandVariant.UnsignedAxis("Axis")
            }));
        }
    }

    [Fact]
    public void NoOtherStepCanEnterLeaveOrMove()
    {
        var steps = Plan().Steps;
        var others = new[] { Select(ProbePhase.Worker, 51), Select(ProbePhase.Worker, 59), ProbePlan.Create(ProbePhase.Worker, TestSupport.SentinelManifest()) }
            .SelectMany(static plan => plan.Steps)
            .Concat(steps.Select(static step => step with { Id = step.Id + "-again" })).ToList();
        foreach (var other in others)
        {
            Refuses([.. steps, other]);
            Refuses([other, .. steps]);
            Refuses([.. steps, other with { Probe = "61" }]);
        }

        for (var index = 0; index < steps.Count; index++)
        {
            Refuses([.. steps.Where((_, position) => position != index)]);
            if (index > 0)
            {
                var moved = steps.ToList();
                (moved[index - 1], moved[index]) = (moved[index], moved[index - 1]);
                Refuses(moved);
            }
        }

        Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.PublicApi, steps));
    }

    [Fact]
    public void NoStepCanLoseItsIdentityGateOrRequirement()
    {
        var steps = Plan().Steps;
        foreach (var step in steps)
        {
            foreach (var changed in new[]
            {
                step with { Id = "renamed" }, step with { Probe = "59" }, step with { Probe = "51" }, step with { Probe = "setup" },
                step with { Phase = ProbePhase.PublicApi }, step with { Kind = step.Kind == ProbeStepKind.Check ? ProbeStepKind.Probe : ProbeStepKind.Check },
                step with { Purpose = "other" },
                step with { Acceptable = step.Acceptable == ProbeOutcomes.Succeeded ? ProbeOutcomes.AnyDeterminateSdkOutcome : ProbeOutcomes.Succeeded },
                step with { Requirement = null }, step with { Requirement = step.Requirement! with { IsSatisfied = static (_, _) => true } },
                step with { Variant = CommandVariant.StepText(step.ShippedCommand.StepName + " ") },
                step with { ClientTimeout = TimeSpan.FromMinutes(30) }, step with { Checkpoints = OperatorCheckpoint.After },
                step with { Checkpoints = OperatorCheckpoint.Before }, step with { ChecksScratchJob = false },
                step with { RequiredFixture = FixtureKeys.ProjectionSurface }, step with { PreparesProbes = ["59"] },
                step with { Derives = static (_, _) => Observations.Of(("projection", "radial-z")) },
                step with { Hypotheses = [new("other", "projection", "source")] }
            })
            {
                Refuses(Replace(steps, step, changed));
            }

            if (step != steps[0])
            {
                Assert.Equal([steps[steps.ToList().IndexOf(step) - 1].Id], step.Prerequisites);
                Refuses(Replace(steps, step, step with { Prerequisites = [] }));
                Refuses(Replace(steps, step, step with { Prerequisites = [steps[0].Id, .. step.Prerequisites] }));
            }

            if (step.Id.StartsWith("p61-", StringComparison.Ordinal) || step.Command.StepName == "Get Point Coordinate" && step.Id != "c61-source")
            {
                Assert.Equal(step.Prerequisites, step.OnlyAfterSuccessOf);
                Assert.NotEmpty(step.OnlyAfterObservation);
                Refuses(Replace(steps, step, step with { OnlyAfterSuccessOf = [] }));
                Refuses(Replace(steps, step, step with { OnlyAfterObservation = [] }));
                Refuses(Replace(steps, step, step with { OnlyAfterObservation = [step.OnlyAfterObservation[0] with { Value = "false" }] }));
            }
        }
    }

    [Fact]
    public void NoTrialCanNameAnotherAxisPointSurfaceOrDestination()
    {
        foreach (var id in new[] { "p61-z", "p61-y", "p61-x" })
        {
            foreach (var change in new Action<Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest>[]
            {
                static request => request.Axis = request.Axis == Api.WcfAxis.Z ? Api.WcfAxis.X : Api.WcfAxis.Z,
                static request => request.Axis = request.Axis == Api.WcfAxis.Y ? Api.WcfAxis.X : Api.WcfAxis.Y,
                static request => request.GroupNameToContainNewPoints += "2",
                static request => request.GroupNameToContainNewPoints = request.PointNames[0].GroupName,
                static request => request.PointNamePrefix = "A",
                static request => request.PointNameSuffix = "A",
                static request => request.PointNames[0].TargetName = "other",
                static request => request.PointNames.Add(request.PointNames[0].Clone()),
                static request => request.SurfaceList[0].ObjectName = "other",
                static request => request.SurfaceList.Add(request.SurfaceList[0].Clone())
            })
            {
                var steps = Plan().Steps;
                change((Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest)steps.Single(step => step.Id == id).Request);
                Refuses(steps);
            }
        }

        // The controls and the reads name their own objects too.
        foreach (var change in new Action<ProbePlan>[]
        {
            static plan => Only<Api.ConstructPlaneRequest>(plan).PlaneNormal.Z = 0,
            static plan => Only<Api.ConstructPlaneRequest>(plan).PlaneCenter.X = 0,
            static plan => Only<Api.ConstructPointInWorkingCoordinatesRequest>(plan).WorkingCoordinates.X = 40,
            static plan => Only<Api.SetOrConstructDefaultCollectionRequest>(plan).CollectionName.Name = "other",
            static plan => Only<Api.ConstructCollectionRequest>(plan).CollectionName.Name = "other",
            static plan => Only<Api.GetGradientAtProjectedPointOnSurfaceRequest>(plan).GenerateOutputVectorLines = true,
            static plan => ((Api.GetPointCoordinateRequest)plan.Steps[^1].Request).PointName = ((Api.GetPointCoordinateRequest)plan.Steps[^3].Request).PointName.Clone()
        })
        {
            var plan = Plan();
            change(plan);
            Refuses(plan.Steps);
        }
    }

    [Fact]
    public void TheEarlierPlansKeepTheirOwnRules()
    {
        // Relabelled as an earlier plan's, these steps lack the signed half of each historical
        // pair, and no other probe may send a radial projection.
        foreach (var label in new[] { "51", "59", "12" })
        {
            Refuses([.. Plan().Steps.Select(step => step with { Probe = label })]);
        }

        var earlier = Select(ProbePhase.Worker, 59).Steps;
        ProbePlan.Validate(ProbePhase.Worker, earlier);
        Assert.Equal(21, earlier.Count);
        Assert.Equal(3, earlier.Count(static step => step.Command.StepName == MpStep && step.Variant.Kind == VariantKind.Shipped));
        Refuses([.. earlier.Where(static step => step.Command.StepName != MpStep || step.Variant.Kind != VariantKind.Shipped)]);
    }

    private static List<ProbeStep> Replace(IReadOnlyList<ProbeStep> steps, ProbeStep step, ProbeStep other) =>
        [.. steps.Select(current => ReferenceEquals(current, step) ? other : current)];

    private static ProbeStepRecord Row(ProbeSessionRecord record, string id) => record.Steps.Single(row => row.Step.Id == id);

    private static double[] Of(WorkerVectorValue value) => [value.X, value.Y, value.Z];

    private static double[] Of(Api.Vector value) => [value.X, value.Y, value.Z];

    private static double Dot(double[] left, double[] right) => left.Zip(right).Sum(static pair => pair.First * pair.Second);

    private static void AssertStopped(ProbeSessionRecord record, World world, string at, string reason)
    {
        Assert.False(record.Completed);
        Assert.Equal((at, reason), (record.StoppedAt, record.StopReason));
        Assert.Equal(Order.TakeWhile(id => id != at).Append(at), world.Sent.Select(static step => step.Id));
        Assert.All(record.Steps.SkipWhile(row => row.Step.Id != at).Skip(1), static row =>
            Assert.Equal((StepClassification.NotRun, null), (row.Classification, row.Outcome)));
    }

    [Fact]
    public async Task ScratchJobChecksSurroundEveryCallAndArePartOfCompletion()
    {
        var subject = new World();
        var console = new FakeOperator((step, timing) =>
        {
            Assert.Equal(Array.IndexOf(Order, step.Id) + (timing == OperatorCheckpoint.After ? 1 : 0), subject.Sent.Count);
            return "none";
        });
        var record = await Run(Plan(), subject, console);
        Assert.True(record.Completed);
        Assert.Equal(Order.SelectMany(static id => new[] { $"{id}:before", $"{id}:after" }), console.Checkpoints);
        var dry = Plan().RenderDryRun();
        Assert.Equal(Order.Length, dry.Split("CHECKPOINT before dispatch: confirm the active scratch job", StringSplitOptions.None).Length - 1);
        Assert.Equal(Order.Length, dry.Split("CHECKPOINT after the result: confirm the active scratch job", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("dismisses any dialog", dry, StringComparison.Ordinal);
        foreach (var row in record.Steps)
        {
            Assert.Equal(OperatorCheckpoint.Before | OperatorCheckpoint.After, row.Step.Checkpoints);
            Assert.Equal([new OperatorObservation(OperatorCheckpoint.Before, "none"), new OperatorObservation(OperatorCheckpoint.After, "none")],
                row.OperatorObservations);
            Assert.False((record with
            {
                Steps = [.. record.Steps.Select(item => item == row ? item with { OperatorObservations = [row.OperatorObservations[0]] } : item)]
            }).Completed);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("dialog-dismissed")]
    [InlineData("license-prompt-abort")]
    public async Task ScratchJobCheckCanStopBeforeOrAfterAnyCall(string? answer)
    {
        for (var index = 0; index < Order.Length; index++)
        {
            var id = Order[index];
            foreach (var when in new[] { OperatorCheckpoint.Before, OperatorCheckpoint.After })
            {
                var subject = new World();
                var console = new FakeOperator((step, timing) => step.Id == id && timing == when ? answer : "none");
                var record = await Run(Plan(), subject, console);
                Assert.False(record.Completed);
                Assert.Equal(answer == "license-prompt-abort" ? ProbeSession.LicensePromptStop : ProbeSession.CheckpointStop, record.StopReason);
                Assert.Equal(id, record.StoppedAt);
                Assert.Equal(2 * index + (when == OperatorCheckpoint.Before ? 1 : 2), console.Checkpoints.Count);
                Assert.Equal(index + (when == OperatorCheckpoint.Before ? 0 : 1), subject.Sent.Count);
                var row = record.Steps[index];
                Assert.Equal(when == OperatorCheckpoint.Before ? StepClassification.Refused : StepClassification.Observed, row.Classification);
                if (when == OperatorCheckpoint.After)
                {
                    Assert.NotNull(row.Outcome);
                    Assert.True(row.RequirementSatisfied);
                }

                Assert.All(record.Steps.Skip(index + 1), step => Assert.Equal(StepClassification.NotRun, step.Classification));
                Assert.DoesNotContain("dialog-dismissed", ProbeRecorder.ToJson(record), StringComparison.Ordinal);
            }
        }
    }

    private static async Task<ProbeSessionRecord> Run(ProbePlan plan, World world, FakeOperator? console = null)
    {
        await using var transport = new FakeTransport(plan.Phase, world.Respond);
        var record = await ProbeSession.RunAsync(plan, transport, new FixedClock(), SessionIdentity.None, console ?? new FakeOperator(), CancellationToken.None);

        // A stopped run leaves the worker alone: disposal may not send it a graceful stop.
        Assert.Equal(!record.Completed, transport.Abandoned);
        return record;
    }

    // Every name the plan gives an object.
    private static HashSet<string> Names(ProbePlan plan)
    {
        var source = Only<Api.ConstructPointInWorkingCoordinatesRequest>(plan).PointName;
        return
        [
            Only<Api.ConstructCollectionRequest>(plan).CollectionName.Name, source.GroupName, source.TargetName,
            Only<Api.ConstructPlaneRequest>(plan).PlaneName.ObjectName, Only<Api.ConstructSurfaceFromPlaneRequest>(plan).ResultingSurfaceName.ObjectName,
            .. plan.Steps.Select(static step => step.Request).OfType<Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest>()
                .Select(static request => request.GroupNameToContainNewPoints)
        ];
    }

    private static void AssertPrivate(ProbePlan plan, ProbeSessionRecord record)
    {
        var dry = ProbeSession.DryRun(plan, new FixedClock());
        AssertPrivate(plan, plan.RenderDryRun(), ProbeRecorder.ToJson(record), ProbeRecorder.ToMarkdown(record), ProbeRecorder.ToJson(dry), ProbeRecorder.ToMarkdown(dry));
    }

    private static void AssertPrivate(ProbePlan plan, params string[] texts)
    {
        Assert.Equal(8, Names(plan).Count);
        foreach (var text in texts)
        {
            foreach (var canary in Names(plan).Concat(["B277", "collection_count", "4815", "147.2", "196.3", "173.3", "115.5", "162.8", "81.4", "0.267", TestSupport.Sentinel]))
            {
                Assert.DoesNotContain(canary, text, StringComparison.Ordinal);
            }
        }
    }

    // Answers from the worker command of each trial, through the worker response classifier.
    private sealed class World
    {
        private readonly Dictionary<WorkerPointNameValue, WorkerVectorValue> _points = [];
        private string _active = "";

        public List<ProbeStep> Sent { get; } = [];

        public int? Before { get; init; } = 48151;

        public int? After { get; init; } = 48152;

        public WorkerVectorValue? SourceRead { get; init; }

        public WorkerVectorValue Foot { get; init; } = UnsignedRadialProbeTests.Foot;

        public WorkerVectorValue Normal { get; init; } = new(-2, -4, -6);

        // Where the trial for an axis puts its point; null for no point at all.
        public Func<char, WorkerVectorValue, WorkerVectorValue?> Landing { get; init; } = static (_, right) => right;

        public Func<ProbeStep, WorkerMpOutputValue[], WorkerMpOutputValue[]>? ChangeOutputs { get; init; }

        public Func<ProbeStep, ProbeOutcome, ProbeOutcome>? Change { get; init; }

        public ProbeOutcome Respond(ProbeStep step)
        {
            Sent.Add(step);
            var answer = Answer(step);
            return Change?.Invoke(step, answer) ?? answer;
        }

        private ProbeOutcome Answer(ProbeStep step)
        {
            switch (step.Request)
            {
                case Api.GetNumberOfCollectionsRequest:
                    return (Sent.Count == 1 ? Before : After) is { } count ? Reply(step, new WorkerIntegerValue(count)) : Reply(step);
                case Api.SetOrConstructDefaultCollectionRequest active:
                    _active = active.CollectionName.Name;
                    break;
                case Api.ConstructPointInWorkingCoordinatesRequest point:
                    var at = point.WorkingCoordinates;
                    _points.Add(new(point.PointName.CollectionName, point.PointName.GroupName, point.PointName.TargetName), SourceRead ?? new(at.X, at.Y, at.Z));
                    break;
                case Api.GetGradientAtProjectedPointOnSurfaceRequest:
                    return Reply(step, Foot, Normal, new WorkerVectorValue(2, -1, 0), new WorkerVectorValue(3, 6, -5));
                case Api.GetPointCoordinateRequest read:
                    return _points.TryGetValue(new(read.PointName.CollectionName, read.PointName.GroupName, read.PointName.TargetName), out var found)
                        ? Reply(step, found, new WorkerDoubleValue(found.X), new WorkerDoubleValue(found.Y), new WorkerDoubleValue(found.Z))
                        : Reply(step, 3, []);
                case Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest:
                    var inputs = step.Command.InputArguments.ToDictionary(static input => input.Name, static input => input.Value, StringComparer.Ordinal);
                    var unsigned = Assert.IsType<WorkerChoiceValue<WorkerWcfAxisIdentifierValue>>(inputs["Axis"]);
                    var axis = "xyz"[(int)unsigned.Value];
                    var source = Assert.Single(((WorkerPointNameListValue)inputs["Point Names"]).Values);
                    if (Landing(axis, Radial[axis]) is { } landing)
                    {
                        _points.Add(new(_active, ((WorkerTextValue)inputs["Group Name to Contain New Points"]).Value, source.TargetName), landing);
                    }

                    break;
            }

            return Reply(step);
        }

        private ProbeOutcome Reply(ProbeStep step, params WorkerMpValue[] values)
        {
            var outputs = step.Command.OutputArguments.Zip(values, static (field, value) =>
                (WorkerMpOutputValue)new WorkerRetrievedOutput(field.Name, field.Kind, value)).ToArray();
            return Reply(step, 2, ChangeOutputs?.Invoke(step, outputs) ?? outputs);
        }

        private static ProbeOutcome Reply(ProbeStep step, int code, WorkerMpOutputValue[] outputs) =>
            WorkerOutcomes.FromStep(new WorkerExecutionResponse(WorkerExecutionResponseStatus.Completed,
                new WorkerMpResultAvailable(code, 1, outputs, null),
                new WorkerConnectionSnapshot(WorkerConnectionState.Connected, WorkerExecutionReadinessState.ExecutionReady,
                    0, 1, 1, "connect-ex-connected", DateTimeOffset.UnixEpoch), null), step);
    }
}
