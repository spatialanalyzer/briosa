using Google.Protobuf;
using Grpc.Core;
using Api = global::Briosa;

namespace Briosa.LicensedProbes.Tests;

public sealed class AssociatedDataPartialReadProbeTests
{
    private const string Canary = "CANARY";
    private const string Refused = "sdk-output-getter-refused";
    private const string NotRetrieved = "sdk-output-retrieval-failed";

    private static readonly string[] Outputs = ["relationship_type", "individual_points", "point_groups", "point_clouds", "objects"];

    private static readonly string[] StepIds =
    [
        "g-collections-before", "s-collection", "g-collections-after",
        "s-point-GFIT-P1", "s-point-GFIT-P2", "s-point-GFIT-P3", "s-point-GFIT-P4", "p60-plane", "p60-read"
    ];

    private static ProbePlan Plan(params int[] probes) => Plan(ProbePhase.PublicApi, probes);

    private static ProbePlan Plan(ProbePhase phase, params int[] probes) =>
        ProbePlan.Create(phase, TestSupport.SentinelManifest(), [], InteractionModeSettings.Placeholder, probes);

    [Fact]
    public void TheReadRunsOnlyAloneAndOnlyWhenNamedInThePublicPhase()
    {
        var options = ProbeOptions.Parse(["--phase", "public-api", "--dry-run", "--probe", "60"]);
        Assert.Equal([60], options.SelectedProbes);
        Assert.Equal(["60"], Plan(60).ProbesCovered());
        foreach (var phase in new[] { ProbePhase.PublicApi, ProbePhase.Worker })
        {
            var usual = Plan(phase);
            Assert.DoesNotContain("60", usual.ProbesCovered());
            Assert.DoesNotContain(usual.CatalogSteps, step => step.Request is Api.GetRelationshipAssociatedDataRequest);
        }

        foreach (var companion in new[] { 2, 30, 57, 58 })
            Assert.Throws<ProbeUsageException>(() => Plan(60, companion));
        Assert.Throws<ProbeUsageException>(() => Plan(ProbePhase.Worker, 56, 60));
        Assert.Contains("no steps in the worker phase",
            Assert.Throws<ProbeUsageException>(() => Plan(ProbePhase.Worker, 60)).Message, StringComparison.Ordinal);
        Assert.Contains("names an opt-in probe", Assert.Throws<ProbeUsageException>(() =>
            ProbeOptions.Parse(["--phase", "public-api", "--dry-run", "--exclude-probe", "60"])).Message, StringComparison.Ordinal);
        Assert.Contains("--phase public-api --probe 60", LicensedProbeProgram.Usage, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePlanIsOneGuardedGroupOnePlaneFitAndOneOptedInRead()
    {
        var plan = Plan(60);
        Assert.Equal(StepIds, plan.Steps.Select(step => step.Id));
        Assert.All(plan.Steps, step =>
        {
            Assert.Equal(VariantKind.Shipped, step.Variant.Kind);
            Assert.Equal(ProbeOutcomes.Succeeded, step.Acceptable);
            Assert.NotNull(step.Requirement);
        });
        Assert.Equal(
        [
            "/briosa.AnalysisOperations/GetNumberOfCollections",
            "/briosa.ConstructionOperations/ConstructCollection",
            "/briosa.ConstructionOperations/ConstructPointInWorkingCoordinates",
            "/briosa.RelationshipOperations/GetRelationshipAssociatedData",
            "/briosa.RelationshipOperations/MakeGeometryFitOnlyRelationship"
        ], plan.FullyQualifiedMethods);

        var points = plan.Steps.Select(step => step.Request).OfType<Api.ConstructPointInWorkingCoordinatesRequest>().ToList();
        var at = points.Select(point => point.WorkingCoordinates).ToList();
        Assert.All(at, point => Assert.Equal(0, point.Z));
        Assert.NotEqual(0, ((at[1].X - at[0].X) * (at[2].Y - at[0].Y)) - ((at[1].Y - at[0].Y) * (at[2].X - at[0].X)));

        var fit = Assert.IsType<Api.MakeGeometryFitOnlyRelationshipRequest>(plan.Steps[^2].Request);
        var group = Assert.Single(fit.PointGroupsToFit);
        Assert.All(points, point => Assert.Equal((group.CollectionName, group.ObjectName), (point.PointName.CollectionName, point.PointName.GroupName)));
        Assert.Equal((Api.GeometryType.Plane, Api.ObjectType.PointGroup), (fit.GeometryType, group.ObjectType));
        Assert.Null(fit.ResultingObjectName);
        Assert.Equal(StepIds[..^2], plan.Steps[^2].Prerequisites);

        var read = Assert.IsType<Api.GetRelationshipAssociatedDataRequest>(plan.Steps[^1].Request);
        Assert.Equal(fit.RelationshipName, read.RelationshipName);
        Assert.True(read is { HasAllowPartialResults: true, AllowPartialResults: true });
        Assert.Equal(["p60-plane"], plan.Steps[^1].Prerequisites);

        var dry = plan.RenderDryRun();
        Assert.Equal("--Briosa:Security:Operations:Profile=standard", plan.ServerAdmissionArguments[0]);
        Assert.Contains("allow_partial_results true", dry, StringComparison.Ordinal);
        Assert.Contains(@"checkpoints\license-prompt-abort.signal", dry, StringComparison.Ordinal);
        Assert.Contains(@"checkpoints\operator-stop.signal", dry, StringComparison.Ordinal);
        Assert.Contains("Never replay", dry, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(781233, true)]
    [InlineData(781234, false)]
    public async Task CollectionGuardsRetainTheirDecisionWithoutEitherCount(int after, bool passes)
    {
        var record = await Run(new Server { Counts = [781232, after] });
        Assert.Equal(passes, record.Completed);
        Assert.True(record.Steps[0].RequirementSatisfied);
        Assert.Equal(passes, record.Steps[2].RequirementSatisfied);
        foreach (var index in new[] { 0, 2 })
        {
            var outcome = record.Steps[index].Outcome!;
            Assert.Null(outcome.Fact("collection_count"));
            Assert.Null(outcome.Size);
        }

        foreach (var text in new[] { ProbeRecorder.ToJson(record), ProbeRecorder.ToMarkdown(record) })
            Assert.DoesNotContain("78123", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheReviewedReplyPassesAndLeavesOnlyCategoriesInTheRecord()
    {
        var server = new Server();
        var record = await Run(server);
        Assert.True(record.Completed, record.StoppedAt);
        Assert.Equal(Plan(60).Steps.Select(step => (step.Operation.FullyQualifiedMethod, step.Request)), server.Sent);
        Assert.True(Assert.IsType<Api.GetRelationshipAssociatedDataRequest>(server.Sent[^1].Request).AllowPartialResults);

        Assert.DoesNotContain("destroys points", ProbeRecorder.ToMarkdown(record), StringComparison.Ordinal);
        var read = record.Steps[^1];
        var outcome = read.Outcome!;
        Assert.True(read.RequirementSatisfied);
        Assert.Equal((ProbeOutcomeKind.Succeeded, "grpc:OK", 2, "Succeeded"),
            (outcome.Kind, outcome.Transport, outcome.MpResultCode, outcome.ExecutionState));
        Assert.Equal(Outputs.Select((name, index) => new OutputObservation(name, index < 2)), outcome.Outputs);
        Assert.Equal(Observations.Of(
            ("partial_requested", "true"), ("relationship_type", "retrieved-nonblank"), ("individual_points", "retrieved-named"),
            ("point_groups", "getter-refused-no-data"), ("point_clouds", "getter-refused-no-data"), ("objects", "getter-refused-no-data")),
            outcome.Observations);
        Assert.Null(outcome.Size);
        Assert.Contains("The JSON record identifies each guard and setup step.",
            ProbeRecorder.ToMarkdown(record), StringComparison.Ordinal);
        AssertPrivate(record);
    }

    // Each changes one part of the reviewed reply. The run stops on it, sends nothing more and
    // keeps the code, state and row evidence the reply carried.
    [Theory]
    [InlineData("complete", "point_groups", "retrieved-no-data")]
    [InlineData("complete-with-data", "objects", "retrieved-with-data")]
    [InlineData("one-list-retrieved", "point_clouds", "retrieved-no-data")]
    [InlineData("refused-with-data", "objects", "getter-refused-with-data")]
    [InlineData("other-diagnostic", "point_groups", "inconsistent-no-data")]
    [InlineData("strict-diagnostic", "point_clouds", "retrieval-failed-no-data")]
    [InlineData("no-diagnostic", "objects", "inconsistent-no-data")]
    [InlineData("retrieved-with-diagnostic", "relationship_type", "inconsistent-nonblank")]
    [InlineData("not-attempted", "point_groups", "inconsistent-no-data")]
    [InlineData("type-not-retrieved", "relationship_type", "getter-refused-blank")]
    [InlineData("blank-type", "relationship_type", "retrieved-blank")]
    [InlineData("points-not-retrieved", "individual_points", "getter-refused-no-data")]
    [InlineData("no-points", "individual_points", "retrieved-no-data")]
    [InlineData("blank-target", "individual_points", "retrieved-unnamed")]
    [InlineData("missing-collection", "individual_points", "retrieved-unnamed")]
    [InlineData("missing-group", "individual_points", "retrieved-unnamed")]
    [InlineData("missing-target", "individual_points", "retrieved-unnamed")]
    [InlineData("missing-row", "observation", "unreadable-output-shape")]
    [InlineData("extra-row", "observation", "unreadable-output-shape")]
    [InlineData("reordered", "observation", "unreadable-output-shape")]
    [InlineData("duplicate", "observation", "unreadable-output-shape")]
    [InlineData("renamed", "observation", "unreadable-output-shape")]
    [InlineData("no-data-message", "observation", "unreadable-output-shape")]
    [InlineData("partial-success", "point_groups", "getter-refused-no-data")]
    [InlineData("partial-state", "point_groups", "getter-refused-no-data")]
    [InlineData("code-four", "point_groups", "getter-refused-no-data")]
    [InlineData("no-code", "point_groups", "getter-refused-no-data")]
    public async Task AnyOtherReplyIsRecordedAndDoesNotPass(string change, string key, string category)
    {
        var reply = PartialReply();
        Change(reply, change);
        var server = new Server { Read = _ => reply };
        var record = await Run(server);
        Assert.False(record.Completed);
        Assert.Equal(("p60-read", ProbeSession.RequirementStop), (record.StoppedAt, record.StopReason));
        Assert.Equal(StepIds.Length, server.Sent.Count);
        var outcome = record.Steps[^1].Outcome!;
        Assert.Equal(category, outcome.Fact(key));
        Assert.Equal(change is "no-code" ? null : change is "partial-success" or "code-four" ? 4 : 2, outcome.MpResultCode);
        Assert.Equal(change is "partial-success" or "partial-state" ? "PartialSuccess" : "Succeeded", outcome.ExecutionState);
        Assert.Equal(reply.Execution.OutputRetrievals.Select(row => new OutputObservation(
            row.FieldName == Canary ? "withheld" : row.FieldName, row.State == Api.OutputRetrievalState.Retrieved)), outcome.Outputs);
        AssertPrivate(record);
    }

    private static void Change(Api.GetRelationshipAssociatedDataResult reply, string change)
    {
        var (data, rows) = (reply.AssociatedData, reply.Execution.OutputRetrievals);
        var item = new Api.CollectionObjectName { CollectionName = Canary, ObjectName = Canary };
        switch (change)
        {
            case "complete":
            case "complete-with-data":
                foreach (var row in rows)
                    Retrieved(row);
                if (change == "complete-with-data")
                    data.Objects.Add(item);
                break;
            case "one-list-retrieved": Retrieved(rows[3]); break;
            case "refused-with-data": data.Objects.Add(item); break;
            case "other-diagnostic": rows[2].DiagnosticCode = Canary; break;
            case "strict-diagnostic": rows[3].DiagnosticCode = NotRetrieved; break;
            case "no-diagnostic": rows[4].ClearDiagnosticCode(); break;
            case "retrieved-with-diagnostic": rows[0].DiagnosticCode = Refused; break;
            case "not-attempted": rows[2].State = Api.OutputRetrievalState.NotAttempted; break;
            case "type-not-retrieved": NotDelivered(rows[0]); data.RelationshipType = ""; break;
            case "blank-type": data.RelationshipType = " \t"; break;
            case "points-not-retrieved": NotDelivered(rows[1]); data.IndividualPoints.Clear(); break;
            case "no-points": data.IndividualPoints.Clear(); break;
            case "blank-target": data.IndividualPoints[1].TargetName = " "; break;
            case "missing-collection": data.IndividualPoints[1].ClearCollectionName(); break;
            case "missing-group": data.IndividualPoints[1].ClearGroupName(); break;
            case "missing-target": data.IndividualPoints[0].ClearTargetName(); break;
            case "missing-row": rows.RemoveAt(4); break;
            case "extra-row": rows.Add(rows[4].Clone()); break;
            case "reordered": (rows[2], rows[3]) = (rows[3], rows[2]); break;
            case "duplicate": rows[4].FieldName = "point_groups"; break;
            case "renamed": rows[2].FieldName = Canary; break;
            case "no-data-message": reply.AssociatedData = null; break;
            case "partial-success": (reply.Execution.State, reply.Execution.MpResultCode) = (Api.MpExecutionState.PartialSuccess, 4); break;
            case "partial-state": reply.Execution.State = Api.MpExecutionState.PartialSuccess; break;
            case "code-four": reply.Execution.MpResultCode = 4; break;
            case "no-code": reply.Execution.ClearMpResultCode(); break;
            default: Assert.Fail(change); break;
        }

        static void Retrieved(Api.OutputRetrievalDetails row)
        {
            row.State = Api.OutputRetrievalState.Retrieved;
            row.ClearDiagnosticCode();
        }

        static void NotDelivered(Api.OutputRetrievalDetails row) => (row.State, row.DiagnosticCode) = (Api.OutputRetrievalState.Failed, Refused);
    }

    [Fact]
    public async Task AStrictFailureKeepsItsRowsAndDoesNotPass()
    {
        var rows = PartialReply().Execution;
        foreach (var row in rows.OutputRetrievals.Skip(2))
            row.DiagnosticCode = NotRetrieved;
        var server = new Server
        {
            Read = _ => throw Failure(Api.OperationFailureKind.OutputRetrievalFailure, Api.ExecutionDisposition.Completed, NotRetrieved, rows)
        };
        var record = await Run(server);
        Assert.Equal(("p60-read", ProbeSession.UnexpectedDispositionStop), (record.StoppedAt, record.StopReason));
        var outcome = record.Steps[^1].Outcome!;
        Assert.Equal((ProbeOutcomeKind.OutputRetrievalFailed, 2, "Completed", NotRetrieved),
            (outcome.Kind, outcome.MpResultCode, outcome.ExecutionDisposition, outcome.DiagnosticCode));
        Assert.Equal(Outputs.Select((name, index) => new OutputObservation(name, index < 2)), outcome.Outputs);
        AssertPrivate(record);
    }

    // The validated plan always opts in. A request changed after that is still not a pass, even
    // if a server answers it with the reviewed partial reply.
    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task AnUnrequestedPartialReplyDoesNotPass(bool? optIn)
    {
        var plan = Plan(60);
        var request = (Api.GetRelationshipAssociatedDataRequest)plan.Steps[^1].Request;
        request.ClearAllowPartialResults();
        if (optIn is { } value)
            request.AllowPartialResults = value;
        var record = await Run(new Server { Read = _ => PartialReply() }, plan: plan);
        Assert.Equal(("p60-read", ProbeSession.RequirementStop), (record.StoppedAt, record.StopReason));
        Assert.Equal("false", record.Steps[^1].Outcome!.Fact("partial_requested"));
    }

    public static TheoryData<int> EveryStep => [.. Enumerable.Range(0, StepIds.Length)];

    public static TheoryData<int> EveryControl => [.. Enumerable.Range(0, StepIds.Length - 1)];

    [Fact]
    public async Task PresentEmptyPointQualifiersStillIdentifyThePointByItsTarget()
    {
        var reply = PartialReply();
        reply.AssociatedData.IndividualPoints[1].CollectionName = "";
        reply.AssociatedData.IndividualPoints[1].GroupName = "";
        var record = await Run(new Server { Read = _ => reply });
        Assert.True(record.Completed);
        AssertPrivate(record);
    }

    [Theory]
    [MemberData(nameof(EveryControl))]
    public async Task ControlRowsMustMatchTheOperation(int index)
    {
        var server = new Server
        {
            Change = (call, execution) =>
            {
                if (call != index)
                    return;
                if (execution.OutputRetrievals.Count == 1)
                    execution.OutputRetrievals[0].DiagnosticCode = Refused;
                else
                    execution.OutputRetrievals.Add(Row("total_count", Api.OutputRetrievalState.Retrieved));
            }
        };
        await StopsAt(index, server, ProbeSession.RequirementStop);
    }

    [Theory]
    [MemberData(nameof(EveryControl))]
    public async Task EveryControlNeedsExecutionRetrievalAndMpTwo(int index)
    {
        foreach (var problem in new[] { "failed", "partial", "partial-state", "no-code", "row-failed" })
        {
            var server = new Server
            {
                Change = (call, execution) =>
                {
                    if (call != index)
                        return;
                    switch (problem)
                    {
                        case "failed":
                            throw Failure(Api.OperationFailureKind.MpFailure, Api.ExecutionDisposition.Completed, "mp-command-failed",
                                new Api.MpExecutionDetails { State = Api.MpExecutionState.Failed, MpResultCode = 3 });
                        case "partial": (execution.State, execution.MpResultCode) = (Api.MpExecutionState.PartialSuccess, 4); break;
                        case "partial-state": execution.State = Api.MpExecutionState.PartialSuccess; break;
                        case "no-code": execution.ClearMpResultCode(); break;
                        default:
                            execution.OutputRetrievals.Clear();
                            execution.OutputRetrievals.Add(Row("total_count", Api.OutputRetrievalState.Failed));
                            break;
                    }
                }
            };
            await StopsAt(index, server, problem == "failed" ? ProbeSession.UnexpectedDispositionStop : ProbeSession.RequirementStop);
        }
    }

    [Theory]
    [MemberData(nameof(EveryStep))]
    public async Task AnUnknownCompletionIsNeverFollowedOrRepeated(int index)
    {
        foreach (var problem in new[] { "execute-rejected", "result-unavailable", "untyped", "undefined-disposition", "no-execution", "not-succeeded" })
        {
            var server = new Server
            {
                Change = (call, execution) =>
                {
                    if (call != index)
                        return;
                    switch (problem)
                    {
                        case "execute-rejected":
                            throw Failure(Api.OperationFailureKind.ExecuteStepRejected, Api.ExecutionDisposition.StartedOutcomeUnknown, Canary,
                                new Api.MpExecutionDetails { State = Api.MpExecutionState.ExecuteStepRejected });
                        case "result-unavailable":
                            throw Failure(Api.OperationFailureKind.MpResultRetrievalFailure, Api.ExecutionDisposition.Completed, Canary,
                                new Api.MpExecutionDetails { State = Api.MpExecutionState.ResultUnavailable });
                        case "untyped": throw new RpcException(new Status(StatusCode.Unavailable, Canary));
                        case "undefined-disposition":
                            throw Failure(Api.OperationFailureKind.OutputRetrievalFailure, (Api.ExecutionDisposition)99, Canary, null);
                        case "not-succeeded": execution.State = Api.MpExecutionState.ResultUnavailable; break;
                    }
                },
                OmitExecutionAt = problem == "no-execution" ? index : null
            };
            var console = new FakeOperator();
            var record = await StopsAt(index, server, ProbeSession.UnknownOutcomeStop, console);
            Assert.True(record.Steps[index].Outcome!.CompletionUnknown);
            Assert.Equal($"{StepIds[index]}:before", console.Checkpoints[^1]);
        }
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(int.MaxValue, 0)]
    [InlineData(null, 0)]
    [InlineData(3, 3)]
    [InlineData(3, 5)]
    [InlineData(3, null)]
    public async Task TheNewCollectionNeedsACountThatRisesByExactlyOne(int? before, int? after) =>
        await StopsAt(before == 3 ? 2 : 0, new Server { Counts = [before, after] }, ProbeSession.RequirementStop);

    [Theory]
    [MemberData(nameof(EveryStep))]
    public async Task AStopSignalKeepsTheResultAndSendsNothingMore(int index)
    {
        foreach (var license in new[] { true, false })
        {
            var console = new FakeOperator();
            var server = new Server
            {
                Change = (call, _) =>
                {
                    if (call == index)
                        Raise(console, license);
                }
            };
            var record = await StopsAt(index, server, license ? ProbeSession.LicensePromptStop : ProbeSession.OperatorStopSignalStop, console);
            Assert.Equal(StepClassification.Observed, record.Steps[index].Classification);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStopBeforeTheRunSendsNothing(bool license)
    {
        var console = new FakeOperator();
        Raise(console, license);
        var server = new Server();
        var record = await Run(server, console);
        Assert.False(record.Completed);
        Assert.Empty(server.Sent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReadStillPendingAtEitherStopHasUnknownCompletion(bool license)
    {
        var console = new FakeOperator();
        var server = new Server { PendingRead = () => Raise(console, license) };
        var record = await Run(server, console).WaitAsync(TimeSpan.FromSeconds(5));
        var reason = license ? ProbeSession.LicensePromptStop : ProbeSession.OperatorStopSignalStop;
        Assert.Equal((reason, ProbeSession.UnknownOutcomeStop), (record.StopReason, record.SupersededStopReason));
        Assert.Equal(license ? "license-prompt-while-pending" : ProbeSession.OperatorStopPendingCode, record.Steps[^1].Outcome!.DiagnosticCode);
        Assert.True(record.Steps[^1].Outcome!.CompletionUnknown);
        Assert.Equal(StepIds.Length, server.Sent.Count);
    }

    [Fact]
    public async Task AServerThatIsNotReadyReceivesNoStep()
    {
        var transport = new FakeTransport(ProbePhase.PublicApi, TestSupport.Succeeding) { Refusal = new ProbeRefusedException("server-not-ready-for-mp") };
        var record = await ProbeSession.RunAsync(Plan(60), transport, new FixedClock(), SessionIdentity.None, new FakeOperator(), CancellationToken.None);
        Assert.Equal("server-not-ready-for-mp", record.StopReason);
        Assert.Empty(transport.Executed);
    }

    [Fact]
    public void AnyOtherPlanShapeIsRefused()
    {
        static List<ProbeStep> Steps() => [.. Plan(60).Steps];
        static void Refuse(List<ProbeStep> steps, ProbePhase phase = ProbePhase.PublicApi) =>
            Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(phase, steps));

        ProbePlan.Validate(ProbePhase.PublicApi, Steps());
        for (var i = 0; i < StepIds.Length; i++)
        {
            foreach (var change in new Func<ProbeStep, ProbeStep>[]
            {
                step => step with { Id = "renamed" },
                step => step with { Requirement = null },
                step => step with { Checkpoints = OperatorCheckpoint.Before },
                step => step with { Checkpoints = OperatorCheckpoint.After },
                step => step with { ChecksScratchJob = false },
                step => step with { Acceptable = ProbeOutcomes.AnyDeterminateSdkOutcome },
                step => step with { Prerequisites = [.. step.Prerequisites, "g-collections-before"] },
                step => step with { Kind = ProbeStepKind.Check },
                step => step with { Operation = ProbeOperations.ConstructPlane }
            })
            {
                var steps = Steps();
                steps[i] = change(steps[i]);
                Refuse(steps);
            }

            var shorter = Steps();
            shorter.RemoveAt(i);
            if (shorter.Any(step => step.Probe == "60"))
                Refuse(shorter);
        }

        foreach (var change in new Action<Api.GetRelationshipAssociatedDataRequest>[]
        {
            read => read.ClearAllowPartialResults(), read => read.AllowPartialResults = false, read => read.RelationshipName.ItemName = "R1"
        })
        {
            var steps = Steps();
            change((Api.GetRelationshipAssociatedDataRequest)steps[^1].Request);
            Refuse(steps);
        }

        foreach (var change in new Action<Api.MakeGeometryFitOnlyRelationshipRequest>[]
        {
            fit => fit.PointGroupsToFit.Add(fit.PointGroupsToFit[0].Clone()), fit => fit.PointGroupsToFit[0].ObjectName = FixtureNames.GroupOne,
            fit => fit.GeometryType = Api.GeometryType.Circle
        })
        {
            var steps = Steps();
            change((Api.MakeGeometryFitOnlyRelationshipRequest)steps[^2].Request);
            Refuse(steps);
        }

        var moved = Steps();
        ((Api.ConstructPointInWorkingCoordinatesRequest)moved[3].Request).WorkingCoordinates.Z = 20;
        Refuse(moved);
        Refuse([.. Steps(), Steps()[^1] with { Id = "p60-again" }]);
        Refuse([Steps()[0], .. Plan(57).Steps.Where(step => step.Id == "s-plane-PA"), .. Steps()[1..]]);
        Refuse(Steps(), ProbePhase.Worker);
    }

    private static void Raise(FakeOperator console, bool license)
    {
        if (license)
            console.LicenseAbort.Raise();
        else
            console.OperatorStop.Raise();
    }

    private static async Task<ProbeSessionRecord> StopsAt(int index, Server server, string reason, FakeOperator? console = null)
    {
        var record = await Run(server, console);
        Assert.False(record.Completed);
        Assert.Equal((StepIds[index], reason), (record.StoppedAt, record.StopReason));
        Assert.Equal(index + 1, server.Sent.Count);
        Assert.All(record.Steps.Skip(index + 1), step => Assert.Equal(StepClassification.NotRun, step.Classification));
        AssertPrivate(record);
        return record;
    }

    [Fact]
    public async Task ScratchJobChecksSurroundEveryCallAndArePartOfCompletion()
    {
        var subject = new Server();
        var console = new FakeOperator((step, timing) =>
        {
            Assert.Equal(Array.IndexOf(StepIds, step.Id) + (timing == OperatorCheckpoint.After ? 1 : 0), subject.Sent.Count);
            return "none";
        });
        var record = await Run(subject, console);
        Assert.True(record.Completed);
        Assert.Equal(StepIds.SelectMany(static id => new[] { $"{id}:before", $"{id}:after" }), console.Checkpoints);
        var dry = Plan(60).RenderDryRun();
        Assert.Equal(StepIds.Length, dry.Split("CHECKPOINT before dispatch: confirm the active scratch job", StringSplitOptions.None).Length - 1);
        Assert.Equal(StepIds.Length, dry.Split("CHECKPOINT after the result: confirm the active scratch job", StringSplitOptions.None).Length - 1);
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
        for (var index = 0; index < StepIds.Length; index++)
        {
            var id = StepIds[index];
            foreach (var when in new[] { OperatorCheckpoint.Before, OperatorCheckpoint.After })
            {
                var subject = new Server();
                var console = new FakeOperator((step, timing) => step.Id == id && timing == when ? answer : "none");
                var record = await Run(subject, console);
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

    private static async Task<ProbeSessionRecord> Run(Server server, FakeOperator? console = null, ProbePlan? plan = null)
    {
        await using var transport = new InvokerTransport(server);
        return await ProbeSession.RunAsync(plan ?? Plan(60), transport, new FixedClock(), SessionIdentity.None,
            console ?? new FakeOperator(), CancellationToken.None);
    }

    private static void AssertPrivate(ProbeSessionRecord record)
    {
        foreach (var text in new[] { ProbeRecorder.ToJson(record), ProbeRecorder.ToMarkdown(record) })
        {
            foreach (var value in new[] { Canary, TestSupport.Sentinel, "R60" })
                Assert.DoesNotContain(value, text, StringComparison.Ordinal);
        }
    }

    private static Api.OutputRetrievalDetails Row(string field, Api.OutputRetrievalState state, string? diagnostic = null)
    {
        var row = new Api.OutputRetrievalDetails { FieldName = field, State = state };
        if (diagnostic is not null)
            row.DiagnosticCode = diagnostic;
        return row;
    }

    private static Api.MpExecutionDetails Succeeded(params Api.OutputRetrievalDetails[] rows) =>
        new() { State = Api.MpExecutionState.Succeeded, MpResultCode = 2, OutputRetrievals = { rows } };

    // The server's one reviewed partial reply, in its own row order and with its own codes.
    private static Api.GetRelationshipAssociatedDataResult PartialReply() => new()
    {
        AssociatedData = new Api.RelationshipAssociatedData
        {
            RelationshipType = Canary,
            IndividualPoints =
            {
                new Api.PointName { CollectionName = Canary, GroupName = Canary, TargetName = Canary },
                new Api.PointName { CollectionName = Canary, GroupName = Canary, TargetName = Canary + "2" }
            }
        },
        Execution = Succeeded([.. Outputs.Select((field, index) => index < 2
            ? Row(field, Api.OutputRetrievalState.Retrieved) : Row(field, Api.OutputRetrievalState.Failed, Refused))])
    };

    private static RpcException Failure(
        Api.OperationFailureKind kind, Api.ExecutionDisposition disposition, string diagnostic, Api.MpExecutionDetails? execution) =>
        new(new Status(StatusCode.DataLoss, Canary), new Metadata
        {
            { PublicOutcomes.ErrorTrailerName, new Api.OperationError
                { Kind = kind, ExecutionDisposition = disposition, DiagnosticCode = diagnostic, MpExecution = execution }.ToByteArray() }
        });

    // Sends each step through its generated client. Startup checks belong to the real transport.
    private sealed class InvokerTransport(CallInvoker invoker) : IProbeTransport
    {
        public ProbePhase Phase => ProbePhase.PublicApi;

        public Task<SessionIdentity> StartAsync(ProbePlan plan, ProbeStopSignals signals, CancellationToken cancellationToken) =>
            Task.FromResult(SessionIdentity.None);

        public Task<ProbeOutcome> ExecuteAsync(ProbeStep step, CancellationToken cancellationToken) =>
            step.Operation.InvokePublicAsync(invoker, step.Request, new CallOptions(cancellationToken: cancellationToken));

        public void Abandon()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // Records every generated request and answers it in the server's shape. Both directions pass
    // through protobuf bytes, so an option or row that is not on the wire is not seen.
    private sealed class Server : CallInvoker
    {
        private int _count;

        public List<(string Method, IMessage Request)> Sent { get; } = [];

        public IReadOnlyList<int?> Counts { get; init; } = [3, 4];

        // The call's position and its execution details, before the reply is sent.
        public Action<int, Api.MpExecutionDetails>? Change { get; init; }

        public int? OmitExecutionAt { get; init; }

        public Action? PendingRead { get; init; }

        public Func<Api.GetRelationshipAssociatedDataRequest, Api.GetRelationshipAssociatedDataResult> Read { get; init; } =
            static request => request.AllowPartialResults ? PartialReply()
                : throw Failure(Api.OperationFailureKind.OutputRetrievalFailure, Api.ExecutionDisposition.Completed, NotRetrieved, null);

        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            var sent = Copy((IMessage)request);
            Sent.Add((method.FullName, sent));
            return new(Answer<TResponse>(sent), Task.FromResult(new Metadata()), static () => Status.DefaultSuccess, static () => [], static () => { });
        }

        private async Task<TResponse> Answer<TResponse>(IMessage request)
        {
            if (request is Api.GetRelationshipAssociatedDataRequest && PendingRead is { } pending)
            {
                pending();
                await Task.Delay(Timeout.Infinite);
            }

            IMessage reply = request switch
            {
                Api.GetNumberOfCollectionsRequest => Count(),
                Api.ConstructCollectionRequest => new Api.ConstructCollectionResult { Execution = Succeeded() },
                Api.ConstructPointInWorkingCoordinatesRequest => new Api.ConstructPointInWorkingCoordinatesResult { Execution = Succeeded() },
                Api.MakeGeometryFitOnlyRelationshipRequest => new Api.MakeGeometryFitOnlyRelationshipResult { Execution = Succeeded() },
                Api.GetRelationshipAssociatedDataRequest read => Read(read),
                _ => throw new InvalidOperationException("The plan sent an unexpected request.")
            };
            var execution = reply.Descriptor.FindFieldByName("execution").Accessor;
            Change?.Invoke(Sent.Count - 1, (Api.MpExecutionDetails)execution.GetValue(reply));
            if (OmitExecutionAt == Sent.Count - 1)
                execution.Clear(reply);
            return (TResponse)Copy(reply);
        }

        private Api.GetNumberOfCollectionsResult Count()
        {
            var reply = new Api.GetNumberOfCollectionsResult { Execution = Succeeded(Row("total_count", Api.OutputRetrievalState.Retrieved)) };
            if (Counts[_count++] is { } total)
                reply.TotalCount = total;
            return reply;
        }

        private static IMessage Copy(IMessage message) => message.Descriptor.Parser.ParseFrom(message.ToByteArray());

        public override TResponse BlockingUnaryCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request) => throw new NotSupportedException();

        public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request) => throw new NotSupportedException();

        public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string? host, CallOptions options) => throw new NotSupportedException();

        public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string? host, CallOptions options) => throw new NotSupportedException();
    }
}
