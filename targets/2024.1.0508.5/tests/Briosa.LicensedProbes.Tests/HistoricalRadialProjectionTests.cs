using Briosa.Worker.Control;
using Grpc.Core;
using Recorder = Briosa.Server.Tests.ProductionWorkerAdapterRecorder;

namespace Briosa.LicensedProbes.Tests;

/// <summary>
/// The radial projection in the licensed probe plans. The server sends the unsigned axis names.
/// Plans 51 and 59 keep the signed and unsigned pairs they were written with and are dry-run
/// only; probe 61 sends the shipped sequence. Nothing else may send a radial projection, so no
/// licensed run can send a signed name.
/// </summary>
public sealed class HistoricalRadialProjectionTests
{
    private const string MpStep = "Construct Points at Projection on Surfaces - Radial from WCF Axis";

    private static readonly string[] Trials = ["signed-x", "unsigned-x", "signed-y", "unsigned-y", "signed-z", "unsigned-z"];

    private static readonly string[] Names = ["+X Axis", "X Axis", "+Y Axis", "Y Axis", "+Z Axis", "Z Axis"];

    private static readonly string[] WorkerLicensed =
    [
        "--phase", "worker", ProbeTarget.ConfirmFlag, "--fixtures", "missing-manifest.json", "--output-directory", "never-created",
        "--worker-path", @"C:\package\Briosa.Worker.exe"
    ];

    private static ProbeOperation Shipped => ProbeOperations.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxis;

    private static ProbeOperation Historical => ProbeOperations.HistoricalSignedRadialProjection;

    private static ProbePlan Select(ProbePhase phase, params int[] probes) =>
        ProbePlan.Create(phase, TestSupport.SentinelManifest(), [], InteractionModeSettings.Placeholder, probes);

    private static List<ProbeStep> RadialSteps(IEnumerable<ProbeStep> steps) =>
        [.. steps.Where(static step => step.Command.StepName == MpStep)];

    private static string AxisCall(WorkerMpCommand command) =>
        Assert.Single(Recorder.Record(command), static call => call.StartsWith("SetAxisNameArg(", StringComparison.Ordinal));

    private static bool SendsSigned(ProbeStep step) =>
        step.Command.StepName == MpStep && step.Command.InputArguments.Any(static argument => argument.Kind == WorkerMpValueKind.AxisIdentifier);

    private static InvalidOperationException Refusal(ProbePhase phase, IEnumerable<ProbeStep> steps) =>
        Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(phase, [.. steps]));

    // The historical plans

    [Theory]
    [InlineData(51, "p51-radial-")]
    [InlineData(59, "p59-")]
    public void AHistoricalPlanKeepsEachSignedNameFirstAndItsUnsignedNameAsTheVariation(int probe, string prefix)
    {
        var plan = Select(ProbePhase.Worker, probe);
        var radial = RadialSteps(plan.Steps);

        Assert.Equal(Trials.Select(trial => prefix + trial), radial.Select(static step => step.Id));
        Assert.Equal(Names.Select(static name => $"SetAxisNameArg(\"Axis\", \"{name}\")"), radial.Select(static step => AxisCall(step.Command)));
        for (var index = 0; index < radial.Count; index += 2)
        {
            var (signed, unsigned) = (radial[index], radial[index + 1]);
            Assert.Equal((VariantKind.Shipped, VariantKind.UnsignedAxisName), (signed.Variant.Kind, unsigned.Variant.Kind));
            Assert.Contains(signed.Id, unsigned.Prerequisites);
            Assert.All([signed, unsigned], static step => Assert.Same(Historical, step.Operation));
        }

        var dry = plan.RenderDryRun();
        Assert.Contains("Historical dry run only. Never replay the interrupted signed radial trial.", dry, StringComparison.Ordinal);
        Assert.Contains("The server now sends the unsigned name.", dry, StringComparison.Ordinal);
        Assert.DoesNotContain("The server now sends the unsigned name.", Select(ProbePhase.Worker, 61).RenderDryRun(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheHistoricalSequenceDiffersFromTheShippedOneOnlyInItsAxisNameAndHasNoPublicCall()
    {
        foreach (var step in RadialSteps([.. Select(ProbePhase.Worker, 51).Steps, .. Select(ProbePhase.Worker, 59).Steps]))
        {
            var shipped = Recorder.Record(Shipped.Build(step.Request));
            var historical = Recorder.Record(Historical.Build(step.Request));
            var axis = AxisCall(Shipped.Build(step.Request));
            Assert.Equal(shipped.Select(call => call == axis ? axis.Replace(", \"", ", \"+", StringComparison.Ordinal) : call), historical);
        }

        Assert.Equal((Shipped.FullyQualifiedMethod, Shipped.IsDestructive), (Historical.FullyQualifiedMethod, Historical.IsDestructive));
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(static () => Historical.InvokePublicAsync(
            new NoCalls(), RadialSteps(Select(ProbePhase.Worker, 59).Steps)[0].Request, default));
        Assert.Contains("no public call", refusal.Message, StringComparison.Ordinal);
    }

    // What a licensed run can select

    [Theory]
    [InlineData("--probe", "51")]
    [InlineData("--probe", "59")]
    [InlineData("--probe", "53", "--probe", "51")]
    public async Task ALicensedRunOfAHistoricalPlanIsRefusedBeforeAnythingStarts(params string[] selection)
    {
        const string gate = "Worker probes 51 and 59 are dry-run only. Never replay the interrupted signed radial trial.";
        Assert.Equal(gate, await FirstErrorAsync([.. WorkerLicensed, .. selection]));

        // The same command line passes that gate for probe 61 and stops at its missing manifest.
        Assert.Equal("The fixture manifest could not be read.", await FirstErrorAsync([.. WorkerLicensed, "--probe", "61"]));
        Assert.False(Directory.Exists("never-created"));

        static async Task<string?> FirstErrorAsync(string[] arguments)
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.Equal(2, await LicensedProbeProgram.RunAsync(arguments, output, error,
                static _ => throw new InvalidOperationException("No transport may be created."),
                static (_, _) => throw new InvalidOperationException("No console may be created."), new FixedClock(), CancellationToken.None));
            Assert.Empty(output.ToString());
            using var lines = new StringReader(error.ToString());
            return await lines.ReadLineAsync();
        }
    }

    [Fact]
    public void NoWorkerSelectionALicensedRunAcceptsSendsASignedRadialName()
    {
        var sends = new List<int>();
        var signedDryOnly = new List<int>();
        Assert.DoesNotContain(ProbePlan.Create(ProbePhase.Worker, TestSupport.SentinelManifest()).Steps, static step => step.Command.StepName == MpStep);
        foreach (var probe in Enumerable.Range(1, 99))
        {
            if (TryParse(["--phase", "worker", "--dry-run", "--probe", $"{probe}"]) is null || TrySelect(probe) is not { } plan)
            {
                continue;
            }

            var licensed = TryParse([.. WorkerLicensed, "--probe", $"{probe}"]) is not null;
            if (RadialSteps(plan.Steps).Count > 0 && licensed)
            {
                sends.Add(probe);
            }

            if (plan.Steps.Any(SendsSigned))
            {
                Assert.False(licensed, $"Probe {probe} can send a signed radial name.");
                signedDryOnly.Add(probe);
            }
        }

        Assert.Equal([61], sends);
        Assert.Equal([51, 59], signedDryOnly);

        static ProbeOptions? TryParse(string[] arguments)
        {
            try
            {
                return ProbeOptions.Parse(arguments);
            }
            catch (ProbeUsageException)
            {
                return null;
            }
        }

        static ProbePlan? TrySelect(int probe)
        {
            try
            {
                return Select(ProbePhase.Worker, probe);
            }
            catch (ProbeUsageException)
            {
                return null;
            }
        }
    }

    // What a plan may hold. The shipped sequence is now unsigned, so the signed variation applies
    // to it; a plan with a well-formed control and variation is still refused.

    [Fact]
    public void ASignedRadialNameIsRefusedUnderEveryOtherProbeNumberEvenWithItsControl()
    {
        var plan = ProbePlan.Create(ProbePhase.Worker, TestSupport.SentinelManifest()).Steps;
        ProbePlan.Validate(ProbePhase.Worker, plan);
        foreach (var source in RadialSteps(Select(ProbePhase.Worker, 61).Steps))
        {
            foreach (var label in new[] { "12", "53", "setup" })
            {
                var control = Alone(source, "p-control", label);
                var varied = control with { Id = "p-varied", Variant = CommandVariant.SignedAxis("Axis"), Prerequisites = [control.Id] };
                var historical = control with { Operation = Historical };
                Assert.Equal((false, true, true), (SendsSigned(control), SendsSigned(varied), SendsSigned(historical)));
                foreach (var added in new ProbeStep[][] { [control], [control, varied], [historical], [historical, historical with
                    { Id = "p-varied", Variant = CommandVariant.UnsignedAxis("Axis"), Prerequisites = [control.Id] }] })
                {
                    Assert.Contains("outside the reviewed plans of probes 51, 59 and 61", Refusal(ProbePhase.Worker, [.. plan, .. added]).Message, StringComparison.Ordinal);
                }
            }
        }
    }

    [Fact]
    public void AHistoricalRadialStepIsRefusedWithoutItsOtherHalfOrInThePublicPhase()
    {
        var plan = ProbePlan.Create(ProbePhase.Worker, TestSupport.SentinelManifest()).Steps;
        var published = ProbePlan.Create(ProbePhase.PublicApi, TestSupport.SentinelManifest()).Steps;
        foreach (var source in RadialSteps(Select(ProbePhase.Worker, 61).Steps))
        {
            var unsigned = Alone(source, "p-unsigned", "51");
            var signed = unsigned with { Id = "p-signed", Operation = Historical };
            ProbePlan.Validate(ProbePhase.Worker, [.. plan, signed, unsigned]);
            foreach (var added in new ProbeStep[][]
            {
                [signed], [unsigned], [signed, signed with { Id = "p-again" }], [unsigned, unsigned with { Id = "p-again" }],
                [signed, unsigned, signed with { Id = "p-again" }]
            })
            {
                Assert.Contains("is one pair", Refusal(ProbePhase.Worker, [.. plan, .. added]).Message, StringComparison.Ordinal);
            }

            Assert.Contains("outside the reviewed plans", Refusal(ProbePhase.PublicApi,
                [.. published, signed with { Phase = ProbePhase.PublicApi }, unsigned with { Phase = ProbePhase.PublicApi }]).Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ARadialStepWithoutAReviewedAxisNameIsRefused()
    {
        var plan = ProbePlan.Create(ProbePhase.Worker, TestSupport.SentinelManifest()).Steps;
        var source = Alone(RadialSteps(Select(ProbePhase.Worker, 61).Steps)[0], "p-more", "51");
        foreach (var variant in new[] { CommandVariant.Omit("Axis"), CommandVariant.Recase("Axis", "axis") })
        {
            Assert.Contains("without a reviewed axis name", Refusal(ProbePhase.Worker, [.. plan, source with { Variant = variant }]).Message, StringComparison.Ordinal);
        }

        // The shipped parallel projection sends signed names. It may not be sent as the radial step.
        var parallel = Select(ProbePhase.Worker, 51).Steps.Single(static step => step.Id == "p51-parallel-y");
        Assert.Equal("SetAxisNameArg(\"Axis\", \"+Y Axis\")", AxisCall(parallel.Command));
        Assert.Contains("outside the reviewed plans", Refusal(ProbePhase.Worker,
            [.. plan, Alone(parallel, "p-more", "12") with { Variant = CommandVariant.StepText(MpStep), Acceptable = source.Acceptable }]).Message,
            StringComparison.Ordinal);
    }

    private static ProbeStep Alone(ProbeStep step, string id, string probe) => step with
    {
        Id = id,
        Probe = probe,
        Prerequisites = [],
        OnlyAfterSuccessOf = [],
        OnlyAfterObservation = []
    };

    private sealed class NoCalls : CallInvoker
    {
        public override TResponse BlockingUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request) =>
            throw new NotSupportedException();

        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request) =>
            throw new NotSupportedException();

        public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request) =>
            throw new NotSupportedException();

        public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options) =>
            throw new NotSupportedException();

        public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options) =>
            throw new NotSupportedException();
    }
}
