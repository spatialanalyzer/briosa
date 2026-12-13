using System.Text.Json;

namespace Briosa.LicensedProbes.Tests;

public sealed class LicensedProbeProgramTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "briosa-probe-program-" + Guid.NewGuid().ToString("N"));

    public LicensedProbeProgramTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static IProbeTransport Forbidden(ProbeOptions options) =>
        throw new InvalidOperationException("No transport may be created.");

    private string Manifest()
    {
        var profile = Path.Combine(_root, "profile.xml");
        File.WriteAllText(profile, "<profile />");
        var manifest = Path.Combine(_root, "manifest.json");
        File.WriteAllText(manifest, JsonSerializer.Serialize(new
        {
            schema_version = 1,
            spatial_analyzer_target = ProbeTarget.SpatialAnalyzerTarget,
            usmn_instruments = new[] { new { collection = "SENTINEL-M", instrument_id = 0 }, new { collection = "SENTINEL-M", instrument_id = 1 } },
            usmn_nominals_group = new { collection = "SENTINEL-M", name = "SENTINEL-NOMINALS" },
            template_chart_name = "SENTINEL-CHART",
            ui_profile_file = profile
        }));
        return manifest;
    }

    private static async Task<(int Exit, string Output, string Error)> Run(Func<ProbeOptions, IProbeTransport> factory, params string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await LicensedProbeProgram.RunAsync(arguments, output, error, factory, FakeOperator.Factory, new FixedClock(), CancellationToken.None);
        return (exit, output.ToString(), error.ToString());
    }

    [Theory]
    [InlineData("public-api")]
    [InlineData("worker")]
    public async Task ADryRunPrintsThePlanAndNeverCreatesATransport(string phase)
    {
        var (exit, output, _) = await Run(Forbidden, "--phase", phase, "--dry-run", "--fixtures", Manifest());

        Assert.Equal(0, exit);
        Assert.Contains("DRY RUN: nothing was started or connected.", output, StringComparison.Ordinal);
        Assert.DoesNotContain(TestSupport.Sentinel, output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADryRunCanWritePlanRecords()
    {
        var output = Path.Combine(_root, "plan");

        var (exit, _, _) = await Run(Forbidden, "--phase", "worker", "--dry-run", "--output-directory", output);

        Assert.Equal(0, exit);
        Assert.Equal(2, Directory.GetFiles(output, "probe-277-worker-*-dry-run.*").Length);
    }

    [Fact]
    public async Task UsageErrorsExitBeforeAnyTransport()
    {
        var (exit, _, error) = await Run(Forbidden, "--phase", "public-api", "--fixtures", Manifest(), "--output-directory", Path.Combine(_root, "o"));

        Assert.Equal(2, exit);
        Assert.Contains(ProbeTarget.ConfirmFlag, error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANonEmptyOutputDirectoryIsRefusedBeforeAnyTransport()
    {
        var output = Path.Combine(_root, "existing");
        Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(output, "keep.txt"), "x");

        var (exit, _, _) = await Run(Forbidden, "--phase", "public-api", ProbeTarget.ConfirmFlag, "--fixtures", Manifest(), "--output-directory", output,
            ProbeOptions.RestoreModeOption, "manual");

        Assert.Equal(2, exit);
    }

    [Fact]
    public async Task AMissingProfileFileIsRefusedBeforeAnyTransport()
    {
        var manifest = Manifest();
        File.Delete(Path.Combine(_root, "profile.xml"));

        var (exit, _, error) = await Run(Forbidden, "--phase", "public-api", ProbeTarget.ConfirmFlag, "--fixtures", manifest,
            "--output-directory", Path.Combine(_root, "o"));

        Assert.Equal(2, exit);
        Assert.DoesNotContain(_root, error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ALicensedSessionWritesRecordsAndReportsCompletion()
    {
        var output = Path.Combine(_root, "records");
        FakeTransport? transport = null;

        var (exit, console, _) = await Run(options =>
            {
                Assert.Equal(ProbePhase.PublicApi, options.Phase);
                transport = new FakeTransport(options.Phase, TestSupport.Succeeding);
                return transport;
            },
            "--phase", "public-api", ProbeTarget.ConfirmFlag, "--fixtures", Manifest(), "--output-directory", output,
            ProbeOptions.RestoreModeOption, "manual");

        Assert.Equal(0, exit);
        Assert.NotNull(transport);
        Assert.True(transport.Disposed);
        Assert.Contains("completed=True", console, StringComparison.Ordinal);
        var files = Directory.GetFiles(output);
        Assert.Equal(2, files.Length);
        Assert.All(files, file => Assert.DoesNotContain(TestSupport.Sentinel, File.ReadAllText(file), StringComparison.Ordinal));
    }

    [Fact]
    public async Task OperatorStopDuringTransportDisposalIsRecordedAndNeverReportedAsCompletion()
    {
        var folder = Path.Combine(_root, "operator-stop");
        var signal = Path.Combine(folder, FileOperatorConsole.DirectoryName, FileOperatorConsole.OperatorStopFileName);
        using var output = new StringWriter();
        var exit = await LicensedProbeProgram.RunAsync(
            ["--phase", "public-api", "--probe", "52", ProbeTarget.ConfirmFlag, "--fixtures", Manifest(),
                "--output-directory", folder, ProbeOptions.RestoreModeOption, "manual"],
            output, new StringWriter(),
            options => new FakeTransport(options.Phase, TestSupport.Succeeding) { OnDispose = () => File.WriteAllText(signal, "") },
            LicensedProbeProgram.CreateOperatorConsole, new FixedClock(), CancellationToken.None);

        using var record = JsonDocument.Parse(await File.ReadAllTextAsync(Directory.EnumerateFiles(folder, "*.json").Single()));
        Assert.Equal(ProbeSession.OperatorStopSignalStop, record.RootElement.GetProperty("stop_reason").GetString());
        Assert.False(record.RootElement.GetProperty("completed").GetBoolean());
        Assert.Equal(1, exit);
        Assert.Contains("stop_reason=" + ProbeSession.OperatorStopSignalStop, output.ToString(), StringComparison.Ordinal);
        var draft = await File.ReadAllTextAsync(Directory.EnumerateFiles(folder, "*.md").Single());
        Assert.Contains("during shutdown", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("Later steps were not run", draft, StringComparison.Ordinal);
        Assert.Contains("Nothing was replayed", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("A license prompt was signalled", draft, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALicensePromptRaisedWhileTheTransportIsDisposedTakesPrecedenceInTheRecord()
    {
        // The session stops with an unknown outcome; while its transport is being disposed the
        // operator signals a license prompt. The record names the license prompt and keeps the
        // reason it took precedence over.
        var console = new FakeOperator();
        var folder = Path.Combine(_root, "license");
        using var output = new StringWriter();
        var exit = await LicensedProbeProgram.RunAsync(
            ["--phase", "public-api", ProbeTarget.ConfirmFlag, "--fixtures", Manifest(), "--output-directory", folder, ProbeOptions.RestoreModeOption, "manual"],
            output, new StringWriter(),
            options => new FakeTransport(options.Phase, static step => step.Id == "p02-value"
                ? ProbeOutcome.Unknown("grpc:DeadlineExceeded", "untyped-rpc-failure")
                : TestSupport.Succeeding(step)) { OnDispose = () => console.LicenseAbortRaised = true },
            (_, _) => console, new FixedClock(), CancellationToken.None);

        Assert.Equal(1, exit);
        using var record = JsonDocument.Parse(await File.ReadAllTextAsync(Directory.EnumerateFiles(folder, "*.json").Single()));
        Assert.Equal(ProbeSession.LicensePromptStop, record.RootElement.GetProperty("stop_reason").GetString());
        Assert.Equal(ProbeSession.UnknownOutcomeStop, record.RootElement.GetProperty("superseded_stop_reason").GetString());
        Assert.Contains("stop_reason=" + ProbeSession.LicensePromptStop, output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnOutputDirectoryThatIsAFileIsRefusedWithoutItsPath()
    {
        var file = Path.Combine(_root, "a-file");
        await File.WriteAllTextAsync(file, "x");

        var (exit, _, error) = await Run(Forbidden, "--phase", "public-api", ProbeTarget.ConfirmFlag, "--fixtures", Manifest(),
            "--output-directory", file, ProbeOptions.RestoreModeOption, "manual");
        var (dryExit, _, dryError) = await Run(Forbidden, "--phase", "worker", "--dry-run", "--output-directory", Path.Combine(file, "plan"));

        Assert.Equal((2, 2), (exit, dryExit));
        Assert.DoesNotContain(_root, error + dryError, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(RecordFiles.WriteFailure, dryError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStoppedSessionExitsNonZero()
    {
        var (exit, console, _) = await Run(options => new FakeTransport(options.Phase, step => step.Id == "p02-value"
                ? ProbeOutcome.Unknown("grpc:DeadlineExceeded", "untyped-rpc-failure")
                : TestSupport.Succeeding(step)),
            "--phase", "public-api", ProbeTarget.ConfirmFlag, "--fixtures", Manifest(), "--output-directory", Path.Combine(_root, "stopped"),
            ProbeOptions.RestoreModeOption, "manual");

        Assert.Equal(1, exit);
        Assert.Contains("stopped_at=p02-value", console, StringComparison.Ordinal);
        Assert.Contains(ProbeOptions.RestoreOnlyFlag, console, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public-api")]
    [InlineData("worker")]
    public async Task ALicensedRunThatChangesTheInteractionModeNeedsTheOperatorsRestoreMode(string phase)
    {
        string[] worker = phase == "worker"
            ?
            [
                "--worker-path", Path.Combine(_root, "Briosa.Worker.exe"), "--connected-sa-attested-version", ProbeTarget.SpatialAnalyzerTarget,
                "--connected-sa-attestation-reference", "sa-title-bar"
            ]
            : [];

        var (exit, _, error) = await Run(Forbidden, ["--phase", phase, ProbeTarget.ConfirmFlag, "--fixtures", Manifest(),
            "--output-directory", Path.Combine(_root, "no-restore"), .. worker]);

        Assert.Equal(2, exit);
        Assert.Contains(ProbeOptions.RestoreModeOption, error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_root, "no-restore")));
    }

    [Fact]
    public async Task ExcludingProbe25RunsWithoutARestoreMode()
    {
        FakeTransport? transport = null;

        var (exit, _, _) = await Run(options => transport = new FakeTransport(options.Phase, TestSupport.Succeeding),
            "--phase", "public-api", ProbeTarget.ConfirmFlag, "--fixtures", Manifest(), "--output-directory", Path.Combine(_root, "x25"),
            "--exclude-probe", "25");

        Assert.Equal(0, exit);
        Assert.DoesNotContain(transport!.Executed, static id => id.Contains("25", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheRestoreOnlyRunSendsOnlyTheRestoreStep()
    {
        FakeTransport? transport = null;

        var (exit, console, _) = await Run(options => transport = new FakeTransport(options.Phase, TestSupport.Succeeding),
            "--phase", "public-api", ProbeTarget.ConfirmFlag, "--fixtures", Manifest(), "--output-directory", Path.Combine(_root, "restore"),
            ProbeOptions.RestoreOnlyFlag, ProbeOptions.RestoreModeOption, "automatic");

        Assert.Equal(0, exit);
        Assert.Equal(["p25-restore"], transport!.Executed);
        Assert.Contains("completed=True", console, StringComparison.Ordinal);
    }
}
