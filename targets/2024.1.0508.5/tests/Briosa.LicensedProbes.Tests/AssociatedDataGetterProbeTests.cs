using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.LicensedProbes.Tests;

public sealed class AssociatedDataGetterProbeTests
{
    private static ProbePlan Plan(params int[] selected) => ProbePlan.Create(ProbePhase.Worker,
        TestSupport.SentinelManifest(), [], InteractionModeSettings.Placeholder, selected);

    [Fact]
    public void OnlyAnExplicitStandaloneWorkerPlanFitsAndReadsThePlane()
    {
        Assert.Contains("56", ProbeCatalog.OptInProbeNumbers);
        Assert.DoesNotContain("56", Plan().ProbesCovered());
        Assert.Throws<ProbeUsageException>(() =>
            ProbePlan.Create(ProbePhase.PublicApi, TestSupport.SentinelManifest(), [], InteractionModeSettings.Placeholder, [56]));
        Assert.Throws<ProbeUsageException>(() => Plan(47, 56));

        var plan = Plan(56);
        Assert.DoesNotContain(plan.Steps, step => step.Request is Api.SetRelationshipAssociatedDataRequest);
        Assert.DoesNotContain(plan.Steps, step => step.Variant.Kind != VariantKind.Shipped);
        var steps = plan.Steps.Where(step => step.Probe == "56").ToList();
        Assert.Equal(2, steps.Count);
        Assert.All(steps, step => Assert.True(ProbeCatalog.IsSessionSix(step)));
        var fit = Assert.IsType<Api.MakeGeometryFitOnlyRelationshipRequest>(steps[0].Request);
        Assert.Equal(Api.GeometryType.Plane, fit.GeometryType);
        Assert.Equal(FixtureNames.GroupOne, Assert.Single(fit.PointGroupsToFit).ObjectName);
        var get = Assert.IsType<Api.GetRelationshipAssociatedDataRequest>(steps[1].Request);
        Assert.Equal(fit.RelationshipName, get.RelationshipName);
        Assert.Equal(steps[0].Id, Assert.Single(steps[1].Prerequisites));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public async Task FailedOrPartialPlaneSetupPreventsTheGetter(int code)
    {
        var transport = new FakeTransport(ProbePhase.Worker, step => step.Id == "p56-plane"
            ? TestSupport.Outcome(code == 3 ? ProbeOutcomeKind.MpFailed : ProbeOutcomeKind.Succeeded) with { MpResultCode = code }
            : TestSupport.Succeeding(step));
        var record = await ProbeSession.RunAsync(Plan(56), transport, new FixedClock(), new SessionIdentity(),
            new FakeOperator(), CancellationToken.None);
        Assert.False(record.Completed);
        Assert.Equal("p56-plane", record.StoppedAt);
        Assert.DoesNotContain("p56-read", transport.Executed);
    }

    private static WorkerMpOutputValue[] Retrieved() =>
    [
        new WorkerRetrievedOutput("Relationship Type", WorkerMpValueKind.Text, new WorkerTextValue(TestSupport.Sentinel)),
        new WorkerRetrievedOutput("Individual Points", WorkerMpValueKind.PointNameList,
            new WorkerPointNameListValue([new WorkerPointNameValue(TestSupport.Sentinel, TestSupport.Sentinel, TestSupport.Sentinel)])),
        new WorkerRetrievedOutput("Point Groups", WorkerMpValueKind.CollectionObjectNameList, new WorkerCollectionObjectNameListValue([])),
        new WorkerRetrievedOutput("Point Clouds", WorkerMpValueKind.CollectionObjectNameList, new WorkerCollectionObjectNameListValue([])),
        new WorkerRetrievedOutput("Objects", WorkerMpValueKind.CollectionObjectNameList, new WorkerCollectionObjectNameListValue([]))
    ];

    private static ProbeOutcome Read(ProbeStep step, IReadOnlyList<WorkerMpOutputValue> outputs, int code = 2) =>
        WorkerOutcomes.FromStep(new WorkerExecutionResponse(WorkerExecutionResponseStatus.Completed,
            new WorkerMpResultAvailable(code, 1, outputs, outputs.Any(o => !o.Retrieved) ? "sdk-output-retrieval-failed" : null),
            new WorkerConnectionSnapshot(WorkerConnectionState.Connected, WorkerExecutionReadinessState.ExecutionReady, 0, 1, 1,
                "connect-ex-connected", DateTimeOffset.UnixEpoch), null), step);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadBackRecordsOnlyCategoriesAndKeepsTheActualWorkerDisposition(bool unavailable)
    {
        var outputs = Retrieved();
        if (unavailable)
        {
            outputs[2] = new WorkerUnavailableOutput(outputs[2].Name, outputs[2].Kind, reason: WorkerUnavailableOutputReason.GetterRefused);
            outputs[3] = new WorkerUnavailableOutput(outputs[3].Name, outputs[3].Kind, reason: WorkerUnavailableOutputReason.ValueMalformed);
            outputs[4] = new WorkerUnavailableOutput(outputs[4].Name, outputs[4].Kind, reason: WorkerUnavailableOutputReason.None);
        }

        var transport = new FakeTransport(ProbePhase.Worker, step =>
            step.Id == "p56-read" ? Read(step, outputs) with { Size = new ResponseSize(71251, null, false) } : TestSupport.Succeeding(step));
        var record = await ProbeSession.RunAsync(Plan(56), transport, new FixedClock(), new SessionIdentity(), new FakeOperator(),
            CancellationToken.None);
        Assert.True(record.Completed);
        Assert.Single(transport.Executed, id => id == "p56-read");
        var actual = record.Steps.Single(row => row.Step.Id == "p56-read").Outcome!;
        Assert.Equal(unavailable ? ProbeOutcomeKind.OutputRetrievalFailed : ProbeOutcomeKind.Succeeded, actual.Kind);
        Assert.Equal(2, actual.MpResultCode);
        Assert.Equal(5, actual.Observations.Count);
        Assert.Equal("retrieved", actual.Observations["relationship_type"]);
        Assert.Equal("retrieved-nonempty", actual.Observations["individual_points"]);
        Assert.Equal(unavailable ? "getter-refused" : "retrieved-empty", actual.Observations["point_groups"]);
        Assert.Equal(unavailable ? "value-malformed" : "retrieved-empty", actual.Observations["point_clouds"]);
        Assert.Equal(unavailable ? "unspecified" : "retrieved-empty", actual.Observations["objects"]);
        foreach (string report in new[] { ProbeRecorder.ToJson(record), ProbeRecorder.ToMarkdown(record) })
        {
            Assert.DoesNotContain(TestSupport.Sentinel, report, StringComparison.Ordinal);
            Assert.DoesNotContain("match_control", report, StringComparison.Ordinal);
            Assert.DoesNotContain("individual_points_count", report, StringComparison.Ordinal);
            Assert.DoesNotContain("71251", report, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(WorkerUnavailableOutputReason.GetterRefused, "getter-refused")]
    [InlineData(WorkerUnavailableOutputReason.ValueMalformed, "value-malformed")]
    [InlineData(WorkerUnavailableOutputReason.SdkCallFaulted, "sdk-call-faulted")]
    [InlineData(WorkerUnavailableOutputReason.EncodingRejected, "encoding-rejected")]
    public void WorkerReasonsStayDistinctForEveryList(WorkerUnavailableOutputReason reason, string expected)
    {
        var read = Plan(56).Steps.Single(step => step.Id == "p56-read");
        string[] fields = ["individual_points", "point_groups", "point_clouds", "objects"];
        for (var i = 0; i < fields.Length; i++)
        {
            var outputs = Retrieved();
            var field = outputs[i + 1];
            outputs[i + 1] = new WorkerUnavailableOutput(field.Name, field.Kind, TestSupport.Sentinel, reason);
            var outcome = Read(read, outputs);
            Assert.Equal(expected, outcome.Observations[fields[i]]);
            Assert.Single(outcome.Observations, value => value.Value == expected);
            Assert.Equal(ProbeOutcomeKind.OutputRetrievalFailed, outcome.Kind);
        }
    }

    [Theory]
    [InlineData("partial")]
    [InlineData("missing")]
    [InlineData("reordered")]
    [InlineData("no-type")]
    public async Task IncompleteOrInconsistentReadBackDoesNotPassTheCheck(string problem)
    {
        var outputs = Retrieved();
        switch (problem)
        {
            case "missing": outputs = outputs[..4]; break;
            case "reordered": (outputs[2], outputs[3]) = (outputs[3], outputs[2]); break;
            case "no-type":
                outputs[0] = new WorkerUnavailableOutput(outputs[0].Name, outputs[0].Kind, reason: WorkerUnavailableOutputReason.GetterRefused);
                break;
        }

        var transport = new FakeTransport(ProbePhase.Worker, step =>
            step.Id == "p56-read" ? Read(step, outputs, problem == "partial" ? 4 : 2) : TestSupport.Succeeding(step));
        var record = await ProbeSession.RunAsync(Plan(56), transport, new FixedClock(), new SessionIdentity(), new FakeOperator(),
            CancellationToken.None);
        Assert.False(record.Completed);
        Assert.Equal("p56-read", record.StoppedAt);
        Assert.Single(transport.Executed, id => id == "p56-read");
    }
}
