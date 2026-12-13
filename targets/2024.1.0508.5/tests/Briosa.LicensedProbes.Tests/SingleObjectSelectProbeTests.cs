using System.Text.Json;
using Google.Protobuf;
using Grpc.Core;
using Api = global::Briosa;

namespace Briosa.LicensedProbes.Tests;

// Probe 57 (#543, #573): the single-object runtime select, sent with the plane's own type and
// with the any-type filter in a public run of its own. Every reply here is a typed message or
// a typed error given to the step's real operation through a pretend channel, so each outcome
// and flag is made as a licensed run would make it. Nothing in this file is an observation of
// SpatialAnalyzer. This file is identical on both targets.
public sealed class SingleObjectSelectProbeTests
{
    private const int Probe = 57;
    private const string Concrete = "p57-select-concrete";
    private const string Any = "p57-select-any";
    private const string Identity = "selected_identity_matches";
    private const string ReturnedType = "returned_type_matches";
    private const string Rpc = "/briosa.ConstructionOperations/MakeCollectionObjectNameRuntimeSelect";
    private const string ListRpc = "/briosa.ConstructionOperations/MakeCollectionObjectNameRefListRuntimeSelect";
    private const string Profile = "--Briosa:Security:Operations:Profile=standard";
    private const string Override =
        "--Briosa:Security:Operations:Overrides:construction_operations:make_collection_object_name_runtime_select=allow";
    private const string OutputField = "resultant_collection_object_name";

    // Values that must never reach a record: names a reply could carry, and a status detail.
    private const string OtherCollection = "CANARY-COLLECTION";
    private const string OtherObject = "CANARY-OBJECT";
    private const string StatusDetail = "CANARY-DETAIL";

    private static readonly string[] Selections = [Concrete, Any];

    private static ProbePlan Select(ProbePhase phase, params int[] probes) =>
        ProbePlan.Create(phase, TestSupport.SentinelManifest(), [], InteractionModeSettings.Placeholder, probes);

    private static ProbePlan Plan() => Select(ProbePhase.PublicApi, Probe);

    private static ProbeStep Step(string id) => Plan().Steps.Single(step => step.Id == id);

    private static Api.MakeCollectionObjectNameRuntimeSelectRequest Request(ProbeStep step) =>
        Assert.IsType<Api.MakeCollectionObjectNameRuntimeSelectRequest>(step.Request);

    private static Api.CollectionObjectName Name(string? collection, string? name, Api.ObjectType type)
    {
        var returned = new Api.CollectionObjectName { ObjectType = type };
        if (collection is not null)
        {
            returned.CollectionName = collection;
        }

        if (name is not null)
        {
            returned.ObjectName = name;
        }

        return returned;
    }

    private static Api.CollectionObjectName Plane() => Name(FixtureNames.Collection, FixtureNames.PlaneA, Api.ObjectType.Plane);

    private static Api.MakeCollectionObjectNameRuntimeSelectResult Reply(Api.CollectionObjectName? returned, int code = 2)
    {
        var result = new Api.MakeCollectionObjectNameRuntimeSelectResult
        {
            Execution = new Api.MpExecutionDetails
            {
                State = code == 4 ? Api.MpExecutionState.PartialSuccess : Api.MpExecutionState.Succeeded,
                MpResultCode = code
            }
        };
        result.Execution.OutputRetrievals.Add(new Api.OutputRetrievalDetails { FieldName = OutputField, State = Api.OutputRetrievalState.Retrieved });
        if (returned is not null)
        {
            result.ResultantCollectionObjectName = returned;
        }

        return result;
    }

    private static RpcException Failure(
        Api.OperationFailureKind kind, string diagnosticCode, Api.ExecutionDisposition disposition, Api.MpExecutionState state, int? code,
        StatusCode status)
    {
        var error = new Api.OperationError
        {
            Kind = kind,
            DiagnosticCode = diagnosticCode,
            ExecutionDisposition = disposition,
            MpExecution = new Api.MpExecutionDetails { State = state }
        };
        if (code is { } value)
        {
            error.MpExecution.MpResultCode = value;
        }

        if (state == Api.MpExecutionState.Succeeded)
        {
            error.MpExecution.OutputRetrievals.Add(new Api.OutputRetrievalDetails { FieldName = OutputField, State = Api.OutputRetrievalState.Failed });
        }

        return new RpcException(new Status(status, StatusDetail), new Metadata { { PublicOutcomes.ErrorTrailerName, error.ToByteArray() } });
    }

    // What a server without the output correction of #543 reports: the MP succeeded and the
    // name's type could not be read.
    private static RpcException TypeOmitted() => Failure(Api.OperationFailureKind.OutputRetrievalFailure,
        "sdk-output-collection-object-type-omitted", Api.ExecutionDisposition.Completed, Api.MpExecutionState.Succeeded, 2, StatusCode.DataLoss);

    private static RpcException MpFailed() => Failure(Api.OperationFailureKind.MpFailure, "mp-step-failed",
        Api.ExecutionDisposition.Completed, Api.MpExecutionState.Failed, 3, StatusCode.FailedPrecondition);

    private static RpcException WatchdogExpired() => Failure(Api.OperationFailureKind.WorkerWatchdogTimeout, "worker-watchdog-timeout",
        Api.ExecutionDisposition.StartedOutcomeUnknown, Api.MpExecutionState.Unspecified, null, StatusCode.Unavailable);

    private static RpcException DeadlineExceeded() => new(new Status(StatusCode.DeadlineExceeded, StatusDetail));

    private static Task<ProbeSessionRecord> Run(SelectingTransport transport, FakeOperator? console = null) =>
        ProbeSession.RunAsync(Plan(), transport, new FixedClock(), new SessionIdentity(), console ?? new FakeOperator(), CancellationToken.None);

    private static ProbeStepRecord Row(ProbeSessionRecord record, string id) => record.Steps.Single(row => row.Step.Id == id);

    private static JsonElement JsonRow(ProbeSessionRecord record, string id)
    {
        using var document = JsonDocument.Parse(ProbeRecorder.ToJson(record));
        return document.RootElement.GetProperty("steps").EnumerateArray().Single(step => step.GetProperty("id").GetString() == id).Clone();
    }

    private static string MarkdownRow(ProbeSessionRecord record, string id) =>
        Assert.Single(ProbeRecorder.ToMarkdown(record).Split('\n'), line => line.StartsWith($"| `{id}` |", StringComparison.Ordinal));

    private static async Task<(int Exit, string Output, string Error)> Program(params string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await LicensedProbeProgram.RunAsync(arguments, output, error,
            static _ => throw new InvalidOperationException("No transport may be created."), FakeOperator.Factory, new FixedClock(), CancellationToken.None);
        return (exit, output.ToString(), error.ToString());
    }

    // Selection

    [Fact]
    public void TheCheckIsOptInAndInNoDefaultPlanOfEitherPhase()
    {
        Assert.Contains("57", ProbeCatalog.ProbeNumbers);
        Assert.Contains("57", ProbeCatalog.OptInProbeNumbers);
        Assert.DoesNotContain("58", ProbeCatalog.ProbeNumbers);
        foreach (var phase in new[] { ProbePhase.PublicApi, ProbePhase.Worker })
        {
            var plan = ProbePlan.Create(phase, TestSupport.SentinelManifest());
            Assert.DoesNotContain("57", plan.ProbesCovered());
            Assert.DoesNotContain(plan.CatalogSteps, static step => step.Id.StartsWith("p57-", StringComparison.Ordinal));
            Assert.DoesNotContain(Rpc, plan.FullyQualifiedMethods);
            Assert.DoesNotContain(Override, plan.RenderDryRun(), StringComparison.Ordinal);
        }

        // An opt-in probe cannot be named by an exclusion, so no default plan can be made to hold it.
        var exclusion = Assert.Throws<ProbeUsageException>(() => ProbeOptions.Parse(["--phase", "public-api", "--dry-run", "--exclude-probe", "57"]));
        Assert.Contains("names an opt-in probe", exclusion.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheCheckHasNoWorkerSteps()
    {
        var exception = Assert.Throws<ProbeUsageException>(() => Select(ProbePhase.Worker, Probe));

        Assert.Contains("Probe #57 has no steps in the worker phase", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(ProbeCatalog.Create(ProbePhase.Worker, TestSupport.SentinelManifest(), InteractionModeSettings.Placeholder),
            static step => step.Probe == "57" || step.Operation.FullyQualifiedMethod == Rpc);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(13)]
    [InlineData(30)]
    [InlineData(31)]
    [InlineData(34)]
    [InlineData(42)]
    [InlineData(52)]
    [InlineData(54)]
    [InlineData(55)]
    public void TheCheckIsRefusedTogetherWithAnyOtherProbe(int other)
    {
        foreach (var selection in new[] { new[] { other, Probe }, [Probe, other] })
        {
            var exception = Assert.Throws<ProbeUsageException>(() => Select(ProbePhase.PublicApi, selection));
            Assert.Contains("--probe 57", exception.Message, StringComparison.Ordinal);
            Assert.Contains("alone", exception.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task TheDryRunOfTheCheckAloneExitsZeroWithItsThirtyNineSteps()
    {
        var (exit, output, error) = await Program("--phase", "public-api", "--dry-run", "--probe", "57");
        var lines = output.Split('\n');

        Assert.Equal(0, exit);
        Assert.Empty(error);
        Assert.Contains("Steps: 39. Probes: 57.", lines);
        Assert.Contains("Selected by operator (--probe): #57; no other probe is part of this plan.", lines);
        Assert.Equal(39, lines.Count(static line => line.StartsWith('[')));
        Assert.Equal(2, lines.Count(static line => line.Contains("(probe, probe 57)", StringComparison.Ordinal)));
        Assert.Equal(37, lines.Count(static line => line.Contains("probe setup)", StringComparison.Ordinal)));
        Assert.Equal(2, lines.Count(static line => line == "      RPC " + Rpc));
        Assert.DoesNotContain(lines, static line => line.Contains(ListRpc, StringComparison.Ordinal));
        Assert.Equal(2, lines.Count(static line => line.Contains("OPERATOR: SpatialAnalyzer prompts the operator during this step", StringComparison.Ordinal)));
        Assert.Equal(2, lines.Count(static line => line.Contains("CHECKPOINT before dispatch: confirm the plane in the correct scratch job", StringComparison.Ordinal)));
        Assert.Equal(2, lines.Count(static line => line.Contains("CHECKPOINT after the result: the operator answers; a dialog or prompt is never dismissed",
            StringComparison.Ordinal)));
        var stop = Assert.Single(lines, static line => line.StartsWith("Operator stop (session 6):", StringComparison.Ordinal));
        Assert.Contains("For a license prompt, create checkpoints\\" + FileOperatorConsole.LicenseAbortFileName, stop, StringComparison.Ordinal);
        Assert.Contains("For other unexpected prompts, dialogs or hangs, create checkpoints\\" + FileOperatorConsole.OperatorStopFileName, stop, StringComparison.Ordinal);

        // The prompt is a request value: the plan prints that one is sent, never what it says.
        Assert.DoesNotContain("Briosa probe 57", output, StringComparison.Ordinal);
        Assert.DoesNotContain(TestSupport.Sentinel, output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("no steps in the worker phase", "--phase", "worker", "--dry-run", "--probe", "57")]
    [InlineData("alone (--probe 57)", "--phase", "public-api", "--dry-run", "--probe", "57", "--probe", "30")]
    [InlineData("alone (--probe 57)", "--phase", "public-api", "--dry-run", "--probe", "52", "--probe", "54", "--probe", "57")]
    [InlineData("alone (--probe 57)", "--phase", "public-api", "--dry-run", "--probe", "55", "--probe", "57")]
    [InlineData("no steps in the public-api phase", "--phase", "public-api", "--dry-run", "--probe", "56", "--probe", "57")]
    [InlineData("no steps in the worker phase", "--phase", "worker", "--dry-run", "--probe", "56", "--probe", "57")]
    [InlineData("cannot be combined", "--phase", "public-api", "--dry-run", "--probe", "57", "--exclude-probe", "2")]
    [InlineData("names an opt-in probe", "--phase", "public-api", "--dry-run", "--exclude-probe", "57")]
    [InlineData("selected more than once", "--phase", "public-api", "--dry-run", "--probe", "57", "--probe", "57")]
    [InlineData("a probe that is not in the approved list (1 to 57)", "--phase", "public-api", "--dry-run", "--probe", "58")]
    public async Task EveryOtherFormOfTheSelectionIsAUsageErrorBeforeAnyTransport(string message, params string[] arguments)
    {
        var (exit, output, error) = await Program(arguments);

        Assert.Equal(2, exit);
        Assert.Empty(output);
        Assert.Contains(message, error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALicensedCommandWithACombinedSelectionOrInTheWorkerPhaseStartsNothing()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "briosa-probe-57-" + Guid.NewGuid().ToString("N")));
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
            var output = Path.Combine(root.FullName, "run");

            var combined = await Program("--phase", "public-api", ProbeTarget.ConfirmFlag, "--fixtures", manifest, "--output-directory", output,
                "--probe", "57", "--probe", "30");
            var worker = await Program("--phase", "worker", ProbeTarget.ConfirmFlag, "--fixtures", manifest, "--output-directory", output,
                "--worker-path", Path.Combine(root.FullName, "Briosa.Worker.exe"), "--probe", "57");

            Assert.Equal(2, combined.Exit);
            Assert.Contains("alone (--probe 57)", combined.Error, StringComparison.Ordinal);
            Assert.Equal(2, worker.Exit);
            Assert.Contains("no steps in the worker phase", worker.Error, StringComparison.Ordinal);
            Assert.False(Directory.Exists(output));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    // The plan

    [Fact]
    public void ThePlanSendsTheShippedSelectTwiceForTheHarnessPlaneWithACheckpointBeforeAndAfterEach()
    {
        var plan = Plan();
        var selections = plan.Steps.Where(static step => step.Kind is ProbeStepKind.Probe or ProbeStepKind.Check).ToList();

        Assert.Equal(39, plan.Steps.Count);
        Assert.Equal(plan.CatalogSteps.Count, plan.Steps.Count);
        Assert.Equal(["57"], plan.ProbesCovered());
        Assert.Empty(plan.MissingFixtures);
        Assert.False(plan.SetsInteractionMode);
        Assert.Equal(Selections, selections.Select(static step => step.Id));
        Assert.Equal(selections, plan.Steps.TakeLast(2));
        Assert.All(selections, static step =>
        {
            Assert.Equal("57", step.Probe);
            Assert.Equal(ProbePhase.PublicApi, step.Phase);
            Assert.Equal(Rpc, step.Operation.FullyQualifiedMethod);
            Assert.Equal(VariantKind.Shipped, step.Variant.Kind);
            Assert.Equal("Make a Collection Object Name - Runtime Select", step.Command.StepName);
            Assert.True(step.RequiresOperator);
            Assert.Equal(OperatorCheckpoint.Before | OperatorCheckpoint.After, step.Checkpoints);
            Assert.True(ProbeCatalog.IsSessionSix(step));
            Assert.Equal(ProbeOutcomes.AnyDeterminateSdkOutcome, step.Acceptable);
            Assert.Null(step.Requirement);
            Assert.Null(step.ClientTimeout);
            Assert.Null(step.RequiredFixture);
            Assert.Null(step.DestructiveTarget);
            Assert.Null(step.ExpectedStall);
            Assert.Null(step.ServerInteractionMode);
            Assert.Null(step.RequiredOperatorDetail);
            Assert.False(step.MeasuresResponseSize);
            Assert.False(step.Operation.IsDestructive);
            Assert.Empty(step.Prerequisites);
            Assert.Empty(step.OnlyAfterSuccessOf);
            Assert.Equal(
                [("outcome.mp_result_code", "2"), (Identity, "true"), (ReturnedType, "true")],
                step.Hypotheses.Select(static hypothesis => (hypothesis.ObservationKey, hypothesis.ExpectedValue)));

            // The prompt names the harness plane, which the operator needs and no record keeps.
            var prompt = Request(step).UserPrompt;
            Assert.StartsWith("Briosa probe 57 (", prompt, StringComparison.Ordinal);
            Assert.Contains($"select only plane {FixtureNames.Collection}::{FixtureNames.PlaneA}.", prompt, StringComparison.Ordinal);
            Assert.DoesNotContain(TestSupport.Sentinel, prompt, StringComparison.Ordinal);
        });

        // One concrete filter and the any-type filter, in that order, and nothing else differs.
        Assert.Equal([Api.ObjectType.Plane, Api.ObjectType.Any], selections.Select(static step => Request(step).ObjectType));
        Assert.NotEqual(Request(selections[0]).UserPrompt, Request(selections[1]).UserPrompt);
        Assert.NotEqual(selections[0].Purpose, selections[1].Purpose);

        // The plane is the one the shared setup of this same plan makes, as a plane, in the
        // harness collection. No step selects a list, and no step reads or changes anything else.
        var made = Assert.IsType<Api.ConstructPlaneRequest>(plan.Steps.Single(static step => step.Id == "s-plane-PA").Request).PlaneName;
        Assert.Equal((FixtureNames.Collection, FixtureNames.PlaneA, Api.ObjectType.Plane), (made.CollectionName, made.ObjectName, made.ObjectType));
        Assert.DoesNotContain(ListRpc, plan.FullyQualifiedMethods);
        Assert.All(plan.Steps.Take(37), static step => Assert.True(step.Kind is ProbeStepKind.Guard or ProbeStepKind.Setup));
        Assert.Equal(
            ProbeCatalog.Create(ProbePhase.PublicApi, TestSupport.SentinelManifest(), InteractionModeSettings.Placeholder)
                .Where(static step => step.Kind is ProbeStepKind.Guard or ProbeStepKind.Setup && step.PreparesProbes.Count == 0)
                .Select(static step => step.Id),
            plan.Steps.Take(37).Select(static step => step.Id));
    }

    [Fact]
    public void TheStandardProfileAndOneOverrideAdmitEveryRequestOfTheSelectionRun()
    {
        var plan = Plan();
        var listRequest = new Api.MakeCollectionObjectNameRefListRuntimeSelectRequest { UserPrompt = "x", ObjectType = Api.ObjectType.Plane };

        // The plan evaluates all setup and selection requests against the actual server policy
        // before returning the arguments. Only the single selector needs an override.
        Assert.Equal(39, plan.Steps.Count);
        Assert.Equal([Profile, Override], plan.ServerAdmissionArguments);
        Assert.Equal(["--Briosa:SpatialAnalyzer:InteractionMode=Unchanged"], plan.ServerSettingArguments);

        // The list selector needs an override of its own, which this plan's arguments do not hold.
        var list = ProbePlan.CreateServerAdmissionArguments([(ListRpc, listRequest)]);
        Assert.Equal(2, list.Count);
        Assert.DoesNotContain(list[1], plan.ServerAdmissionArguments);
        Assert.DoesNotContain("ref_list", string.Join(' ', plan.ServerAdmissionArguments), StringComparison.Ordinal);

        var text = plan.RenderDryRun();
        Assert.All(plan.ServerAdmissionArguments.Concat(plan.ServerSettingArguments), argument => Assert.Contains("  " + argument + "\n", text, StringComparison.Ordinal));
        Assert.Equal(1, text.Split('\n').Count(static line => line.Contains(":Overrides:", StringComparison.Ordinal)));
    }

    [Fact]
    public void TheSelectionDryRunDescribesBothOutcomesThatReadTheGetter()
    {
        foreach (var id in Selections)
        {
            var step = Step(id);
            var getter = Assert.Single(step.Command.OutputArguments);
            Assert.Contains($"{getter.SdkBinding} \"{getter.Name}\" (after MP code 2 or 4)", ProbePlan.DescribeSequence(step));
        }
    }

    // The observer

    public static TheoryData<string, string?, string?, Api.ObjectType, bool, bool> Replies()
    {
        var data = new TheoryData<string, string?, string?, Api.ObjectType, bool, bool>();
        foreach (var step in Selections)
        {
            data.Add(step, FixtureNames.Collection, FixtureNames.PlaneA, Api.ObjectType.Plane, true, true);

            // Another object or collection, whatever its type.
            data.Add(step, OtherCollection, FixtureNames.PlaneA, Api.ObjectType.Plane, false, true);
            data.Add(step, FixtureNames.Collection, FixtureNames.PlaneB, Api.ObjectType.Plane, false, true);
            data.Add(step, FixtureNames.Collection, OtherObject, Api.ObjectType.Plane, false, true);
            data.Add(step, OtherCollection, OtherObject, Api.ObjectType.Plane, false, true);
            data.Add(step, FixtureNames.Collection, "pa", Api.ObjectType.Plane, false, true);
            data.Add(step, "b277", FixtureNames.PlaneA, Api.ObjectType.Plane, false, true);
            data.Add(step, FixtureNames.Collection, FixtureNames.PlaneA + " ", Api.ObjectType.Plane, false, true);
            data.Add(step, FixtureNames.PlaneA, FixtureNames.Collection, Api.ObjectType.Plane, false, true);

            // A missing part of the name is not the harness plane.
            data.Add(step, null, FixtureNames.PlaneA, Api.ObjectType.Plane, false, true);
            data.Add(step, FixtureNames.Collection, null, Api.ObjectType.Plane, false, true);
            data.Add(step, string.Empty, FixtureNames.PlaneA, Api.ObjectType.Plane, false, true);
            data.Add(step, FixtureNames.Collection, string.Empty, Api.ObjectType.Plane, false, true);

            // The right name without the plane's own type: the any-type value, no type at all
            // (the wire form of an unspecified type), and other concrete types.
            data.Add(step, FixtureNames.Collection, FixtureNames.PlaneA, Api.ObjectType.Any, true, false);
            data.Add(step, FixtureNames.Collection, FixtureNames.PlaneA, Api.ObjectType.Unspecified, true, false);
            data.Add(step, FixtureNames.Collection, FixtureNames.PlaneA, Api.ObjectType.PointGroup, true, false);
            data.Add(step, FixtureNames.Collection, FixtureNames.PlaneA, Api.ObjectType.Circle, true, false);
            data.Add(step, OtherCollection, OtherObject, Api.ObjectType.Any, false, false);
            data.Add(step, null, null, Api.ObjectType.Unspecified, false, false);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Replies))]
    public async Task TheFlagsComeFromTheReturnedNameAndTypeWhateverTheFilter(
        string id, string? collection, string? name, Api.ObjectType type, bool identity, bool returnedType)
    {
        var step = Step(id);
        var invoker = new ReplyingInvoker(Reply(Name(collection, name, type)));

        var outcome = await step.Operation.InvokePublicAsync(invoker, step.Request, new CallOptions());

        // The generated client sent the step's own request to the single-object operation, once.
        Assert.Equal([Rpc], invoker.Methods);
        Assert.Same(step.Request, Assert.Single(invoker.Requests));
        Assert.Equal(ProbeOutcomeKind.Succeeded, outcome.Kind);
        Assert.Equal(("grpc:OK", 2, true, true), (outcome.Transport, outcome.MpResultCode, outcome.ExecuteStepReturned, outcome.MpResultRetrieved));
        Assert.Equal([new OutputObservation(OutputField, true)], outcome.Outputs);
        Assert.Equal([ReturnedType, Identity], outcome.Observations.Keys);
        Assert.Equal((identity ? "true" : "false", returnedType ? "true" : "false"), (outcome.Observations[Identity], outcome.Observations[ReturnedType]));
    }

    [Fact]
    public async Task ASuccessWithoutANameMatchesNothingAndTheFilterIsNeverTheAnswer()
    {
        foreach (var id in Selections)
        {
            var step = Step(id);
            var operation = (ProbeOperation<Api.MakeCollectionObjectNameRuntimeSelectRequest, Api.MakeCollectionObjectNameRuntimeSelectResult>)step.Operation;

            var absent = await step.Operation.InvokePublicAsync(new ReplyingInvoker(Reply(returned: null)), step.Request, new CallOptions());
            Assert.Equal(ProbeOutcomeKind.Succeeded, absent.Kind);
            Assert.Equal(("false", "false"), (absent.Observations[Identity], absent.Observations[ReturnedType]));

            // The same reply gives the same flags under every filter a request could carry, so
            // no flag is ever read from the request.
            foreach (var returned in new[] { Plane(), Name(FixtureNames.Collection, FixtureNames.PlaneA, Api.ObjectType.Any), Name(OtherCollection, OtherObject, Api.ObjectType.Plane) })
            {
                var flags = Enum.GetValues<Api.ObjectType>().Select(filter => operation.ObservePublic(
                    new Api.MakeCollectionObjectNameRuntimeSelectRequest { UserPrompt = "x", ObjectType = filter }, Reply(returned))).ToList();
                Assert.All(flags, observed => Assert.Equal(flags[0], observed));
                Assert.Equal(2, flags[0].Count);
            }
        }
    }

    [Fact]
    public async Task AFailedOrIndeterminateReplyHasNoFlagAtAll()
    {
        var step = Step(Concrete);
        var noExecution = new Api.MakeCollectionObjectNameRuntimeSelectResult { ResultantCollectionObjectName = Plane() };
        var failedOnOk = Reply(Plane());
        failedOnOk.Execution.State = Api.MpExecutionState.Failed;

        foreach (var (reply, kind) in new (object Reply, ProbeOutcomeKind Kind)[]
        {
            (TypeOmitted(), ProbeOutcomeKind.OutputRetrievalFailed), (MpFailed(), ProbeOutcomeKind.MpFailed),
            (WatchdogExpired(), ProbeOutcomeKind.Indeterminate), (DeadlineExceeded(), ProbeOutcomeKind.Indeterminate),
            (noExecution, ProbeOutcomeKind.Indeterminate), (failedOnOk, ProbeOutcomeKind.Indeterminate)
        })
        {
            var outcome = await step.Operation.InvokePublicAsync(ReplyingInvoker.For(reply), step.Request, new CallOptions());

            Assert.Equal(kind, outcome.Kind);
            Assert.Empty(outcome.Observations);
            Assert.Equal(kind == ProbeOutcomeKind.Indeterminate, outcome.CompletionUnknown);
        }
    }

    // The run and its record

    [Fact]
    public async Task ARunKeepsEachFiltersOwnFlagsAndNothingElseOfTheReply()
    {
        // The concrete filter returns the plane as a plane; the any-type filter returns the same
        // name with the any-type value. The two records differ exactly there.
        var transport = new SelectingTransport(static step =>
            Reply(step.Id == Concrete ? Plane() : Name(FixtureNames.Collection, FixtureNames.PlaneA, Api.ObjectType.Any)));
        var console = new FakeOperator();

        var record = await Run(transport, console);

        Assert.True(record.Completed);
        Assert.Null(record.StopReason);
        Assert.Equal(39, record.Steps.Count);
        Assert.All(record.Steps, static row => Assert.Equal(StepClassification.Observed, row.Classification));
        Assert.Equal(Selections, transport.Executed.TakeLast(2));
        Assert.Equal([Concrete + ":before", Concrete + ":after", Any + ":before", Any + ":after"], console.Checkpoints);
        Assert.Equal([Api.ObjectType.Plane, Api.ObjectType.Any], transport.Filters);

        var concrete = Row(record, Concrete);
        var any = Row(record, Any);
        Assert.Equal([true, true, true], concrete.Hypotheses.Select(static hypothesis => hypothesis.Matched));
        Assert.Equal([true, true, false], any.Hypotheses.Select(static hypothesis => hypothesis.Matched));
        Assert.All(new[] { concrete, any }, static row =>
        {
            Assert.Equal((ProbeOutcomeKind.Succeeded, 2), (row.Outcome!.Kind, row.Outcome.MpResultCode));
            Assert.Null(row.Outcome.ExecutionDisposition);
            Assert.Null(row.Outcome.Size);
            Assert.Equal(2, row.Outcome.Observations.Count);
            Assert.Equal([new OperatorObservation(OperatorCheckpoint.Before, "none"), new OperatorObservation(OperatorCheckpoint.After, "none")],
                row.OperatorObservations);
        });

        foreach (var (id, typed) in new[] { (Concrete, "true"), (Any, "false") })
        {
            var json = JsonRow(record, id);
            var outcome = json.GetProperty("outcome");
            Assert.Equal(
                [(ReturnedType, typed), (Identity, "true")],
                outcome.GetProperty("observations").EnumerateObject().Select(static flag => (flag.Name, flag.Value.GetString()!)));
            Assert.Equal(JsonValueKind.Null, outcome.GetProperty("response_size").ValueKind);
            Assert.Equal(("Succeeded", 2, "grpc:OK"),
                (outcome.GetProperty("kind").GetString(), outcome.GetProperty("mp_result_code").GetInt32(), outcome.GetProperty("transport").GetString()));
            Assert.True(json.GetProperty("requires_operator").GetBoolean());
            Assert.False(json.GetProperty("measures_response_size").GetBoolean());
            Assert.Equal(["before", "after"], json.GetProperty("operator_checkpoints").EnumerateArray().Select(static timing => timing.GetString()));
            Assert.Equal(["none", "none"], json.GetProperty("operator_observations").EnumerateArray().Select(static answer => answer.GetProperty("text").GetString()));

            // The step's whole record: no name, no filter value, no prompt, no size and no count of the reply.
            foreach (var text in new[] { json.GetRawText(), MarkdownRow(record, id) })
            {
                Assert.DoesNotContain(FixtureNames.Collection, text, StringComparison.Ordinal);
                Assert.DoesNotContain(FixtureNames.PlaneA, text, StringComparison.Ordinal);
                Assert.DoesNotContain("Briosa probe", text, StringComparison.Ordinal);
                Assert.DoesNotContain("_count", text, StringComparison.Ordinal);
                Assert.DoesNotContain("bytes", text, StringComparison.Ordinal);
            }

            Assert.Contains($"`{ReturnedType}` = `{typed}`. `{Identity}` = `true`.", MarkdownRow(record, id), StringComparison.Ordinal);
            Assert.Contains("Operator before dispatch: `none`. Operator after the result: `none`.", MarkdownRow(record, id), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task NoReturnedNameSizeOrStatusTextReachesARecord()
    {
        // The largest name a reply may carry, in another collection: nothing of it is kept.
        var transport = new SelectingTransport(static step => step.Id == Concrete
            ? Reply(Name(OtherCollection, OtherObject + new string('x', 4000), Api.ObjectType.Plane))
            : TypeOmitted());

        var record = await Run(transport);
        var size = Reply(Name(OtherCollection, OtherObject + new string('x', 4000), Api.ObjectType.Plane)).CalculateSize();

        Assert.True(record.Completed);
        Assert.True(size > 4000);
        foreach (var report in new[] { ProbeRecorder.ToJson(record), ProbeRecorder.ToMarkdown(record) })
        {
            Assert.DoesNotContain("CANARY", report, StringComparison.Ordinal);
            Assert.DoesNotContain("xxxx", report, StringComparison.Ordinal);
            Assert.DoesNotContain(size.ToString(System.Globalization.CultureInfo.InvariantCulture), report, StringComparison.Ordinal);
            Assert.DoesNotContain("Briosa probe 57", report, StringComparison.Ordinal);
            Assert.DoesNotContain(TestSupport.Sentinel, report, StringComparison.Ordinal);
        }

        Assert.Equal(("false", "true"), (Row(record, Concrete).Outcome!.Observations[Identity], Row(record, Concrete).Outcome!.Observations[ReturnedType]));
        Assert.Null(Row(record, Concrete).Outcome!.Size);
        Assert.Null(Row(record, Any).Outcome!.Size);
    }

    [Theory]
    [InlineData(Concrete, "type-omitted")]
    [InlineData(Any, "type-omitted")]
    [InlineData(Concrete, "mp-failed")]
    [InlineData(Any, "mp-failed")]
    [InlineData(Concrete, "partial")]
    [InlineData(Concrete, "partial-match")]
    [InlineData(Any, "partial-match")]
    public async Task ADeterminateFailureUnderOneFilterIsItsOwnRecordAndNeverAPass(string failing, string failure)
    {
        var other = failing == Concrete ? Any : Concrete;
        var transport = new SelectingTransport(step => step.Id != failing ? Reply(Plane()) : failure switch
        {
            "type-omitted" => TypeOmitted(),
            "mp-failed" => MpFailed(),
            "partial-match" => Reply(Plane(), code: 4),
            _ => Reply(Name(OtherCollection, OtherObject, Api.ObjectType.Any), code: 4)
        });

        var record = await Run(transport);

        // Each selection was sent once, and the other filter's record is untouched.
        Assert.True(record.Completed);
        Assert.Equal(Selections, transport.Executed.Where(static id => id.StartsWith("p57-", StringComparison.Ordinal)));
        Assert.Equal([true, true, true], Row(record, other).Hypotheses.Select(static hypothesis => hypothesis.Matched));

        var failed = Row(record, failing);
        Assert.Equal(StepClassification.Observed, failed.Classification);
        Assert.Contains(failed.Hypotheses, static hypothesis => !hypothesis.Matched);
        Assert.Null(failed.Outcome!.Size);
        switch (failure)
        {
            case "type-omitted":
                Assert.Equal((ProbeOutcomeKind.OutputRetrievalFailed, 2, "Completed"), (failed.Outcome.Kind, failed.Outcome.MpResultCode, failed.Outcome.ExecutionDisposition));
                Assert.Equal("sdk-output-collection-object-type-omitted", failed.Outcome.DiagnosticCode);
                Assert.Equal([new OutputObservation(OutputField, false)], failed.Outcome.Outputs);
                Assert.Empty(failed.Outcome.Observations);
                Assert.Equal([true, false, false], failed.Hypotheses.Select(static hypothesis => hypothesis.Matched));
                Assert.Contains("MP code `2`, but at least one getter failed. Outputs retrieved: 0 of 1.", MarkdownRow(record, failing), StringComparison.Ordinal);
                break;
            case "mp-failed":
                Assert.Equal((ProbeOutcomeKind.MpFailed, 3, "Completed"), (failed.Outcome.Kind, failed.Outcome.MpResultCode, failed.Outcome.ExecutionDisposition));
                Assert.Empty(failed.Outcome.Observations);
                Assert.Equal([false, false, false], failed.Hypotheses.Select(static hypothesis => hypothesis.Matched));
                break;
            default:
                Assert.Equal((ProbeOutcomeKind.Succeeded, 4, "PartialSuccess"), (failed.Outcome.Kind, failed.Outcome.MpResultCode, failed.Outcome.ExecutionState));
                var matches = failure == "partial-match";
                Assert.Equal([false, matches, matches], failed.Hypotheses.Select(static hypothesis => hypothesis.Matched));
                break;
        }

        Assert.DoesNotContain("CANARY", ProbeRecorder.ToJson(record) + ProbeRecorder.ToMarkdown(record), StringComparison.Ordinal);
    }

    // Stops

    [Theory]
    [InlineData(Concrete, "deadline")]
    [InlineData(Concrete, "watchdog")]
    [InlineData(Concrete, "no-execution")]
    [InlineData(Any, "deadline")]
    [InlineData(Any, "watchdog")]
    public async Task AnUnknownCompletionStopsTheRunAndNothingIsSentAgain(string unknown, string how)
    {
        var transport = new SelectingTransport(step => step.Id != unknown ? Reply(Plane()) : how switch
        {
            "deadline" => DeadlineExceeded(),
            "watchdog" => WatchdogExpired(),
            _ => new Api.MakeCollectionObjectNameRuntimeSelectResult { ResultantCollectionObjectName = Plane() }
        });
        var console = new FakeOperator();

        var record = await Run(transport, console);

        Assert.False(record.Completed);
        Assert.Equal((unknown, ProbeSession.UnknownOutcomeStop), (record.StoppedAt, record.StopReason));
        var stopped = Row(record, unknown);
        Assert.Equal(StepClassification.Unexpected, stopped.Classification);
        Assert.True(stopped.Outcome!.CompletionUnknown);
        Assert.Empty(stopped.Outcome.Observations);
        Assert.DoesNotContain(stopped.Hypotheses, static hypothesis => hypothesis.Matched);

        // The step was sent exactly once. When it was the first selection, the second was never sent.
        Assert.Single(transport.Executed, id => id == unknown);
        if (unknown == Concrete)
        {
            Assert.DoesNotContain(Any, transport.Executed);
            Assert.Equal(StepClassification.NotRun, Row(record, Any).Classification);
            Assert.Null(Row(record, Any).Outcome);
            Assert.DoesNotContain(Any + ":before", console.Checkpoints);
        }
        else
        {
            Assert.Equal([true, true, true], Row(record, Concrete).Hypotheses.Select(static hypothesis => hypothesis.Matched));
        }

        Assert.Contains("**Completion unknown; the session stopped here (do not replay).**", MarkdownRow(record, unknown), StringComparison.Ordinal);
        Assert.DoesNotContain("CANARY", ProbeRecorder.ToJson(record) + ProbeRecorder.ToMarkdown(record), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Concrete)]
    [InlineData(Any)]
    public async Task AStopSignalAtTheCheckpointBeforeASelectionMeansItIsNeverSent(string at)
    {
        // The operator cannot see the plane, or sees a prompt: they answer nothing and create the stop file.
        FakeOperator? console = null;
        console = new FakeOperator((step, timing) =>
        {
            if (step.Id == at && timing == OperatorCheckpoint.Before)
            {
                console!.OperatorStop.Raise();
                return null;
            }

            return "none";
        });
        var transport = new SelectingTransport(static _ => Reply(Plane()));

        var record = await Run(transport, console);

        Assert.False(record.Completed);
        Assert.Equal((at, ProbeSession.OperatorStopSignalStop), (record.StoppedAt, record.StopReason));
        Assert.True(transport.Abandoned);
        Assert.DoesNotContain(at, transport.Executed);
        Assert.Equal(ProbeOutcomeKind.RefusedByHarness, Row(record, at).Outcome!.Kind);
        Assert.Equal(StepClassification.Refused, Row(record, at).Classification);
        Assert.Empty(Row(record, at).OperatorObservations);
        Assert.Equal(at + ":before", console.Checkpoints[^1]);
        if (at == Concrete)
        {
            Assert.DoesNotContain(Any, transport.Executed);
            Assert.Equal(StepClassification.NotRun, Row(record, Any).Classification);
        }
        else
        {
            Assert.Single(transport.Executed, static id => id == Concrete);
            Assert.Equal([true, true, true], Row(record, Concrete).Hypotheses.Select(static hypothesis => hypothesis.Matched));
        }
    }

    [Fact]
    public async Task AWorkerRefusalBeforeDispatchStopsBeforeTheOtherFilter()
    {
        var error = new Api.OperationError
        {
            Kind = Api.OperationFailureKind.WorkerUnavailable,
            DiagnosticCode = "worker-not-ready",
            ExecutionDisposition = Api.ExecutionDisposition.NotStarted
        };
        var refused = new RpcException(new Status(StatusCode.Unavailable, StatusDetail),
            new Metadata { { PublicOutcomes.ErrorTrailerName, error.ToByteArray() } });
        var transport = new SelectingTransport(step => step.Id == Concrete ? refused : Reply(Plane()));

        var record = await Run(transport);

        Assert.False(record.Completed);
        Assert.Equal((Concrete, ProbeSession.UnexpectedDispositionStop), (record.StoppedAt, record.StopReason));
        var outcome = Row(record, Concrete).Outcome!;
        Assert.Equal((ProbeOutcomeKind.NotStarted, "NotStarted"), (outcome.Kind, outcome.ExecutionDisposition));
        Assert.Empty(outcome.Observations);
        Assert.DoesNotContain(Any, transport.Executed);
        Assert.Equal(StepClassification.NotRun, Row(record, Any).Classification);
    }

    [Theory]
    [InlineData(Concrete)]
    [InlineData(Any)]
    public async Task AStopSignalDuringASelectionLeavesItsCompletionUnknownAndSendsNothingMore(string id)
    {
        // The selection never returns: the operator created the stop file instead of selecting.
        var console = new FakeOperator();
        var transport = new SelectingTransport(static _ => Reply(Plane()))
        {
            Pending = id,
            OnPending = () => console.OperatorStop.Raise()
        };

        var record = await Run(transport, console);

        Assert.False(record.Completed);
        Assert.Equal((id, ProbeSession.OperatorStopSignalStop), (record.StoppedAt, record.StopReason));
        Assert.Equal(ProbeSession.UnknownOutcomeStop, record.SupersededStopReason);
        Assert.True(transport.Abandoned);
        var pending = Row(record, id);
        Assert.Equal(ProbeOutcomeKind.Indeterminate, pending.Outcome!.Kind);
        Assert.Equal(ProbeSession.OperatorStopPendingCode, pending.Outcome.DiagnosticCode);
        Assert.Empty(pending.Outcome.Observations);
        Assert.Equal(id == Concrete ? [Concrete] : Selections,
            transport.Executed.Where(static step => step.StartsWith("p57-", StringComparison.Ordinal)));
        string[] checkpoints = id == Concrete
            ? [Concrete + ":before"]
            : [Concrete + ":before", Concrete + ":after", Any + ":before"];
        Assert.Equal(checkpoints, console.Checkpoints);

        var markdown = ProbeRecorder.ToMarkdown(record);
        Assert.Contains("The operator signalled a stop", markdown, StringComparison.Ordinal);
        Assert.Contains("Completion of that step is unknown. It was not replayed.", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("A license prompt was signalled", markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Concrete, false, "license-prompt-abort", "license-prompt-operator-abort")]
    [InlineData(Concrete, false, null, "operator-checkpoint-not-confirmed")]
    [InlineData(Concrete, true, "license-prompt-abort", "license-prompt-operator-abort")]
    [InlineData(Concrete, true, null, "operator-checkpoint-not-confirmed")]
    [InlineData(Any, false, "license-prompt-abort", "license-prompt-operator-abort")]
    [InlineData(Any, false, null, "operator-checkpoint-not-confirmed")]
    [InlineData(Any, true, "license-prompt-abort", "license-prompt-operator-abort")]
    [InlineData(Any, true, null, "operator-checkpoint-not-confirmed")]
    public async Task ALicensePromptOrAnUnansweredCheckpointStopsTheRunThere(string at, bool sent, string? answer, string reason)
    {
        // The checkpoint after a selection is reached only once the selection was sent.
        var timing = sent ? OperatorCheckpoint.After : OperatorCheckpoint.Before;
        var console = new FakeOperator((step, asked) => step.Id == at && asked == timing ? answer : "none");
        var transport = new SelectingTransport(static _ => Reply(Plane()));

        var record = await Run(transport, console);

        Assert.False(record.Completed);
        Assert.Equal((at, reason), (record.StoppedAt, record.StopReason));
        Assert.Equal(sent ? 1 : 0, transport.Executed.Count(id => id == at));
        if (sent)
        {
            // The selection's own result stands; nothing later is sent without the operator.
            Assert.Equal(StepClassification.Observed, Row(record, at).Classification);
            Assert.Equal(("true", "true"), (Row(record, at).Outcome!.Observations[Identity], Row(record, at).Outcome!.Observations[ReturnedType]));
        }

        if (at == Concrete)
        {
            Assert.DoesNotContain(Any, transport.Executed);
            Assert.DoesNotContain(Any + ":before", console.Checkpoints);
        }
    }

    [Fact]
    public void BothCheckpointsOfBothSelectionsAcceptOnlyTheSessionSixWords()
    {
        // No word is added for this check: the vocabulary is the one every checkpoint already has.
        Assert.Equal(["none", "dialog-seen", "dialog-dismissed", "license-prompt-abort"], OperatorObservationText.Answers);
        foreach (var step in Selections.Select(Step))
        {
            Assert.Equal(OperatorObservationText.SessionSixRule, OperatorObservationText.RuleFor(step));
            foreach (var timing in new[] { OperatorCheckpoint.Before, OperatorCheckpoint.After })
            {
                Assert.True(OperatorObservationText.TryNormalize("none", step, timing, out var none));
                Assert.Equal("none", none);
                Assert.True(OperatorObservationText.TryNormalize("license-prompt-abort", step, timing, out _));
                foreach (var refused in new[]
                {
                    "dialog-seen", "dialog-dismissed", "none highlights-2", "none highlight-shown", "none lines-shown", "none registry-1",
                    "selected", "none selected", "not-visible", "none " + FixtureNames.PlaneA, string.Empty
                })
                {
                    Assert.False(OperatorObservationText.TryNormalize(refused, step, timing, out var kept));
                    Assert.Empty(kept);
                }
            }
        }
    }

    [Fact]
    public void TheUsageTextNamesTheCheckAndItsOwnRun()
    {
        Assert.Contains("opt-in probes 26 to 29 and 34 to 57 need it; ", LicensedProbeProgram.Usage, StringComparison.Ordinal);
        Assert.Contains("--phase public-api --probe 57", LicensedProbeProgram.Usage, StringComparison.Ordinal);
        Assert.Contains("In session 6 (probes 51 to 57) no dialog is dismissed", LicensedProbeProgram.Usage, StringComparison.Ordinal);
    }

    [Fact]
    public void TheRunbookLinksTheObservedSelectionAndStatesItsStepsFlagsAndStops()
    {
        static string Flat(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var docs = Path.Combine(TestSupport.TargetRoot(), "docs", "testing");
        var runbook = File.ReadAllText(Path.Combine(docs, "licensed-probe-session.md"));
        var start = runbook.IndexOf("### Single-object runtime select (probe 57)\n", StringComparison.Ordinal);
        var end = runbook.IndexOf("### Not answered by session 6\n", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "The runbook has no probe 57 section inside licensed session 6.");
        var section = Flat(runbook[start..end]);
        var plan = Plan();

        // The dated record covers one plane. Keep the dry-plan gate for future sessions.
        var record = $"probe-session-6-{ProbeTarget.SpatialAnalyzerTarget}-2026-12-13.md";
        Assert.Contains($"(evidence/{record}#single-object-selection-57)", section, StringComparison.Ordinal);
        Assert.Contains("Use a build whose dry run prints `GetObjectNameArg`", section, StringComparison.Ordinal);
        Assert.Contains("so S6-P3 is not run on it.", section, StringComparison.Ordinal);

        // The operator's steps, the two flags and the pass rule are the plan's own.
        Assert.All(Selections, id => Assert.Contains("`" + id + "`", section, StringComparison.Ordinal));
        Assert.All(new[] { Identity, ReturnedType }, key => Assert.Contains("`" + key + "`", section, StringComparison.Ordinal));
        Assert.Contains("`" + plan.Steps.Single(static step => step.Id == Concrete).Command.StepName + "` sequence, never the list operation", section,
            StringComparison.Ordinal);
        Assert.Contains("The authorized operator makes exactly two selections, one per step", section, StringComparison.Ordinal);
        Assert.Contains("1. Checkpoint before:", section, StringComparison.Ordinal);
        Assert.Contains("3. Checkpoint after:", section, StringComparison.Ordinal);
        Assert.Contains("At either checkpoint, stop for any open prompt or dialog.", section, StringComparison.Ordinal);
        Assert.Contains("For a license prompt, use `license-prompt-abort.signal` or answer `license-prompt-abort` at a checkpoint.", section, StringComparison.Ordinal);
        var stopRule = Flat(runbook[runbook.IndexOf("### Stopping a run without touching SpatialAnalyzer", StringComparison.Ordinal)..]);
        Assert.Contains("Only the two requested plane selections in S6-P3 are allowed, each while its own call is pending.", stopRule, StringComparison.Ordinal);
        var decision = runbook.Split('\n').Single(static line => line.StartsWith("| G9 |", StringComparison.Ordinal));
        Assert.Contains("except the requested S6-P3 plane selection while its call is pending", decision, StringComparison.Ordinal);
        Assert.Contains("[License prompt first](#license-prompt-first)", decision, StringComparison.Ordinal);
        Assert.Contains("The harness checks the generic stop file before reading a checkpoint answer.", stopRule, StringComparison.Ordinal);
        Assert.Contains("`--operator-timeout-seconds` (default 300)", section, StringComparison.Ordinal);
        Assert.Contains("[stop file](#stopping-a-run-without-touching-spatialanalyzer)", section, StringComparison.Ordinal);
        Assert.Contains("Nothing is dismissed, nothing is selected for the operator, and no step is sent again.", section, StringComparison.Ordinal);
        Assert.Contains("The filter is never used as the answer.", section, StringComparison.Ordinal);
        Assert.Contains("the server returns `DataLoss` and the step has no flags", section, StringComparison.Ordinal);
        Assert.Contains("A worker refusal before dispatch stops the run", section, StringComparison.Ordinal);
        Assert.DoesNotContain("A determinate failure of one step", section, StringComparison.Ordinal);
        Assert.Contains("The check passes only when the run completed, all four checkpoints recorded `none` and both steps recorded MP code 2 and both flags `true`.", section, StringComparison.Ordinal);
        Assert.Contains("gRPC OK supplies no disposition", section, StringComparison.Ordinal);
        Assert.Contains("default interactive watchdog is 30 minutes", section, StringComparison.Ordinal);
        Assert.Contains("Exit code `0` shows that the run completed, not that the check passed.", section, StringComparison.Ordinal);
        Assert.Contains($"`{FixtureNames.Collection}::{FixtureNames.PlaneA}`", section, StringComparison.Ordinal);

        // The run table has the plan's own step count and every admission argument of its dry run.
        var row = Assert.Single(runbook.Split('\n'), static line => line.StartsWith("| S6-P3 |", StringComparison.Ordinal));
        Assert.Contains($" | {plan.Steps.Count} | ", row, StringComparison.Ordinal);
        Assert.Contains("`--phase public-api --probe 57`", row, StringComparison.Ordinal);
        Assert.All(plan.ServerAdmissionArguments.Concat(plan.ServerSettingArguments), argument => Assert.Contains("`" + argument + "`", row, StringComparison.Ordinal));

        // The evidence template asks for the two flags per step and nothing of the reply.
        var template = File.ReadAllText(Path.Combine(docs, "evidence", "probe-session-6-template.md"));
        var results = Flat(template[template.IndexOf("### Probe 57 on the harness plane\n", StringComparison.Ordinal)..template.IndexOf("## Answers\n", StringComparison.Ordinal)]);
        Assert.Contains($"| Step | Before | Outcome, MP code and disposition | After | `{Identity}` | `{ReturnedType}` |", results, StringComparison.Ordinal);
        Assert.All(Selections, id => Assert.Contains($"| `{id}` | | | | | |", results, StringComparison.Ordinal));
        Assert.Contains("gRPC OK supplies no disposition", results, StringComparison.Ordinal);
        Assert.Contains("only when the run completed, all four checkpoints recorded `none`", template, StringComparison.Ordinal);
        Assert.Contains("Do not include the selected name, the prompt or anything else of the reply.", results, StringComparison.Ordinal);
        Assert.Contains("| S6-P3 public 57 | | | `probe-277-public-api` |", template, StringComparison.Ordinal);
        Assert.Contains("- Probe 57 (", template, StringComparison.Ordinal);
        Assert.Contains("- #543:", template, StringComparison.Ordinal);
    }

    // Answers each selection with a typed reply or error through the step's own operation, as
    // the public transport does over a channel; every other step succeeds as the fixture design says.
    private sealed class SelectingTransport(Func<ProbeStep, object> reply) : IProbeTransport
    {
        public List<string> Executed { get; } = [];

        public List<Api.ObjectType> Filters { get; } = [];

        public bool Abandoned { get; private set; }

        // A selection that never returns, and what happens while it is pending.
        public string? Pending { get; init; }

        public Action? OnPending { get; init; }

        public ProbePhase Phase => ProbePhase.PublicApi;

        public Task<SessionIdentity> StartAsync(ProbePlan plan, ProbeStopSignals signals, CancellationToken cancellationToken) =>
            Task.FromResult(new SessionIdentity { ActivatedSdkVersion = ProbeTarget.SpatialAnalyzerTarget, ActivatedSdkEvidence = "runtime-verified" });

        public Task<ProbeOutcome> ExecuteAsync(ProbeStep step, CancellationToken cancellationToken)
        {
            Assert.False(Abandoned, "Nothing may be sent after the transport was abandoned.");
            Executed.Add(step.Id);
            if (step.Probe != "57")
            {
                return Task.FromResult(TestSupport.Succeeding(step));
            }

            if (step.Id == Pending)
            {
                OnPending?.Invoke();
                return new TaskCompletionSource<ProbeOutcome>().Task;
            }

            var invoker = ReplyingInvoker.For(reply(step));
            var outcome = step.Operation.InvokePublicAsync(invoker, step.Request, new CallOptions());
            Filters.AddRange(invoker.Requests.Cast<Api.MakeCollectionObjectNameRuntimeSelectRequest>().Select(static request => request.ObjectType));
            return outcome;
        }

        public void Abandon() => Abandoned = true;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // Answers one unary call with a fixed message or error, as a server would over HTTP/2, and
    // keeps what the generated client sent.
    private sealed class ReplyingInvoker : CallInvoker
    {
        private readonly IMessage? _response;
        private readonly RpcException? _error;

        public ReplyingInvoker(IMessage response) => _response = response;

        public ReplyingInvoker(RpcException error) => _error = error;

        public static ReplyingInvoker For(object reply) => reply is RpcException error ? new ReplyingInvoker(error) : new ReplyingInvoker((IMessage)reply);

        public List<string> Methods { get; } = [];

        public List<object> Requests { get; } = [];

        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            Methods.Add(method.FullName);
            Requests.Add(request);
            return new(_error is null ? Task.FromResult((TResponse)_response!) : Task.FromException<TResponse>(_error),
                Task.FromResult(new Metadata()), static () => Status.DefaultSuccess, static () => [], static () => { });
        }

        public override TResponse BlockingUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request) =>
            throw new NotSupportedException();

        public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request) => throw new NotSupportedException();

        public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string? host, CallOptions options) => throw new NotSupportedException();

        public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string? host, CallOptions options) => throw new NotSupportedException();
    }
}
