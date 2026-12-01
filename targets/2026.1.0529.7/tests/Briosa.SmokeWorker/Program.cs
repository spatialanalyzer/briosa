using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Briosa.Worker.Control;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

var executableName = Path.GetFileName(Environment.ProcessPath);
if (args.Contains("--hold", StringComparer.Ordinal) ||
    string.Equals(
        executableName,
        "Spatial Analyzer64.exe",
        StringComparison.OrdinalIgnoreCase))
{
    FakeSpatialAnalyzerApplication.Run();
    return 0;
}

return SmokeWorkerProgram.Run(args);

internal static class FakeSpatialAnalyzerApplication
{
    private const uint WindowStyle = 0x00CF0000;
    private const int ShowNormal = 1;
    private const uint DestroyMessage = 0x0002;
    private const uint CloseMessage = 0x0010;
    private static readonly WindowProcedure Procedure = ProcessMessage;

    public static void Run()
    {
        var instance = GetModuleHandle(null);
        var className = $"BriosaFakeSpatialAnalyzer{Environment.ProcessId}";
        var windowClass = new WindowClass
        {
            Size = (uint)Marshal.SizeOf<WindowClass>(),
            Instance = instance,
            Procedure = Procedure,
            ClassName = className
        };
        if (RegisterClassEx(ref windowClass) == 0)
        {
            throw new InvalidOperationException("Could not register the fake application window.");
        }

        var window = CreateWindowEx(
            0,
            className,
            "SpatialAnalyzer Portable Conformance Host",
            WindowStyle,
            100,
            100,
            640,
            480,
            IntPtr.Zero,
            IntPtr.Zero,
            instance,
            IntPtr.Zero);
        if (window == IntPtr.Zero)
        {
            throw new InvalidOperationException("Could not create the fake application window.");
        }

        ShowWindow(window, ShowNormal);
        while (GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref message);
            DispatchMessage(ref message);
        }
    }

    private static IntPtr ProcessMessage(
        IntPtr window,
        uint message,
        IntPtr wordParameter,
        IntPtr longParameter)
    {
        switch (message)
        {
            case CloseMessage:
                DestroyWindow(window);
                return IntPtr.Zero;
            case DestroyMessage:
                PostQuitMessage(0);
                return IntPtr.Zero;
            default:
                return DefWindowProc(window, message, wordParameter, longParameter);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Size;
        public uint Style;
        public WindowProcedure? Procedure;
        public int ClassExtra;
        public int WindowExtra;
        public IntPtr Instance;
        public IntPtr Icon;
        public IntPtr Cursor;
        public IntPtr Background;
        public string? MenuName;
        public string? ClassName;
        public IntPtr SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public IntPtr Window;
        public uint Value;
        public IntPtr WordParameter;
        public IntPtr LongParameter;
        public uint Time;
        public int PointX;
        public int PointY;
        public uint Private;
    }

    private delegate IntPtr WindowProcedure(
        IntPtr window,
        uint message,
        IntPtr wordParameter,
        IntPtr longParameter);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("user32.dll", EntryPoint = "RegisterClassExW", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx(ref WindowClass windowClass);

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(
        uint extendedStyle,
        string className,
        string windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        IntPtr parent,
        IntPtr menu,
        IntPtr instance,
        IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll", EntryPoint = "GetMessageW")]
    private static extern int GetMessage(
        out Message message,
        IntPtr window,
        uint minimumMessage,
        uint maximumMessage);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref Message message);

    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static extern IntPtr DispatchMessage(ref Message message);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProc(
        IntPtr window,
        uint message,
        IntPtr wordParameter,
        IntPtr longParameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int exitCode);
}

internal static class SmokeWorkerProgram
{
    // delay-first-connect holds the first ConnectEx reply this long after the server
    // accepted the Connect (#305). Within the hold, a 1 s caller deadline expires and
    // a second Connect arrives, with headroom for a slow runner (#302). The hold stays
    // well inside the server's 10 s StartupTimeout, which bounds an accepted ConnectEx,
    // and its 5 s heartbeat timeout.
    private static readonly TimeSpan FirstConnectHold = TimeSpan.FromSeconds(3);

    public static int Run(string[] arguments)
    {
        var options = SmokeWorkerOptions.Parse(arguments);
        var completion = new TaskCompletionSource<int>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => completion.SetResult(RunOnSta(options)))
        {
            IsBackground = false,
            Name = "Briosa smoke worker STA"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.GetAwaiter().GetResult();
    }

    private static int RunOnSta(SmokeWorkerOptions options)
    {
        try
        {
            StartExitSignalWatcher(options.ExitSignalPath);
            using var pipe = new NamedPipeClientStream(
                ".",
                options.PipeName,
                PipeDirection.InOut,
                PipeOptions.None);
            pipe.Connect(15_000);
            using var channel = new WorkerControlChannel(pipe, leaveOpen: true);
            if (Environment.GetEnvironmentVariable("BRIOSA_TEST_WORKER_PROOF_PATH") is { Length: > 0 } proof)
            {
                var image = Path.GetFullPath(Environment.ProcessPath!).ToUpperInvariant();
                File.WriteAllText(proof, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(image))));
            }
            var connection = DisconnectedSnapshot(options.Scenario);
            channel.Send(WorkerControlMessage.Ready(
                Environment.ProcessId,
                connection));
            var executionCount = 0;
            var connectCount = 0;
            var connectedSpatialAnalyzer = UnavailableEvidence;
            // As the production worker does, the decision is made once per attachment and
            // a later verification request reports it unchanged.
            var verified = false;

            while (true)
            {
                var message = channel.Receive();
                switch (message.Kind)
                {
                    case WorkerControlMessageKind.VerifyExecution when verified:
                        channel.Send(WorkerControlMessage.ExecutionVerificationResult(
                            message.CorrelationId,
                            connection));
                        break;
                    case WorkerControlMessageKind.VerifyExecution when connection.State != WorkerConnectionState.Connected:
                        // Nothing is attached, so there is nothing to verify or arm. The
                        // production worker answers with its unattached snapshot, which the
                        // channel refuses to encode for a verification result, and stops
                        // with exit code 3; so does this fake, without a reply.
                        return 3;
                    case WorkerControlMessageKind.VerifyExecution:
                        verified = true;
                        // The production worker's rule. By default the probe's text is not
                        // recognized, so the connected SA version stays unavailable and the
                        // worker arms only when the host reports a matching connected-SA
                        // attestation: every existing scenario exercises that fallback. The
                        // runtime-verified scenarios report a recognized version instead,
                        // which arms only on an exact match, whatever the attestation says.
                        var request = message.Verification!;
                        connectedSpatialAnalyzer = RecognizedVersion(options.Scenario) is { } recognized
                            ? new WorkerRuntimeIdentityEvidence(recognized, WorkerRuntimeIdentityEvidenceSource.RuntimeVerified)
                            : UnavailableEvidence;
                        var armed = options.Scenario != SmokeWorkerScenario.Disconnected &&
                            (connectedSpatialAnalyzer.Version is { } version
                                ? version == request.ExpectedSpatialAnalyzerVersion
                                : request.MatchingConnectedSpatialAnalyzerAttestation);
                        connection = ConnectionSnapshot(
                            options.Scenario,
                            armed
                                ? WorkerExecutionReadinessState.ExecutionReady
                                : WorkerExecutionReadinessState.Unverified,
                            connectedSpatialAnalyzer);
                        channel.Send(WorkerControlMessage.ExecutionVerificationResult(
                            message.CorrelationId,
                            connection));
                        break;
                    case WorkerControlMessageKind.Ping:
                        channel.Send(WorkerControlMessage.Pong(
                            message.CorrelationId,
                            connection));
                        break;
                    case WorkerControlMessageKind.Connect:
                        connectCount++;
                        if (options.Scenario == SmokeWorkerScenario.DelayFirstConnect &&
                            connectCount == 1)
                        {
                            Thread.Sleep(FirstConnectHold);
                        }

                        // A new attachment starts without connected-SA evidence or a decision.
                        connectedSpatialAnalyzer = UnavailableEvidence;
                        verified = false;
                        connection = ConnectionSnapshot(
                            options.Scenario,
                            WorkerExecutionReadinessState.Unverified,
                            connectedSpatialAnalyzer);
                        channel.Send(WorkerControlMessage.ConnectionResult(
                            message.CorrelationId,
                            connection));
                        break;
                    case WorkerControlMessageKind.Execute when connection is not
                    {
                        State: WorkerConnectionState.Connected,
                        ExecutionReadinessState: WorkerExecutionReadinessState.ExecutionReady
                    }:
                        // As the production worker does, only an armed attachment runs
                        // work: a disconnected, faulted or held-back one refuses it unrun.
                        channel.Send(WorkerControlMessage.ExecutionResult(
                            message.CorrelationId,
                            new WorkerExecutionResponse(
                                WorkerExecutionResponseStatus.Unavailable,
                                Execution: null,
                                connection,
                                "sdk-connection-not-ready")));
                        break;
                    case WorkerControlMessageKind.Execute:
                        executionCount++;
                        Execute(
                            channel,
                            message,
                            options,
                            executionCount,
                            connection);
                        break;
                    case WorkerControlMessageKind.Stop:
                        channel.Send(WorkerControlMessage.Stopped(message.CorrelationId));
                        return 0;
                    default:
                        return 4;
                }
            }
        }
        catch (IOException)
        {
            return 3;
        }
    }

    private static void StartExitSignalWatcher(string? exitSignalPath)
    {
        if (string.IsNullOrWhiteSpace(exitSignalPath))
        {
            return;
        }

        var watcher = new Thread(() =>
        {
            while (!File.Exists(exitSignalPath))
            {
                Thread.Sleep(25);
            }

            Environment.Exit(37);
        })
        {
            IsBackground = true,
            Name = "Briosa smoke worker exit-signal watcher"
        };
        watcher.Start();
    }

    private static void Execute(
        WorkerControlChannel channel,
        WorkerControlMessage message,
        SmokeWorkerOptions options,
        int executionCount,
        WorkerConnectionSnapshot connection)
    {
        if (options.Scenario == SmokeWorkerScenario.HangFirstExecute &&
            ClaimFirstExecution(options.StatePath))
        {
            Thread.Sleep(Timeout.Infinite);
        }

        if (options.Scenario == SmokeWorkerScenario.DelayFirstExecute &&
            executionCount == 1)
        {
            Thread.Sleep(300);
        }

        if (options.Scenario == SmokeWorkerScenario.SdkCallFaulted &&
            executionCount == 1)
        {
            // A per-call SDK fault in ExecuteStep: the outcome is unknown, but the
            // worker generation stays in service for later executions.
            channel.Send(WorkerControlMessage.ExecutionResult(
                message.CorrelationId,
                new WorkerExecutionResponse(
                    WorkerExecutionResponseStatus.Completed,
                    new WorkerSdkCallFaulted(
                        WorkerSdkCallPhase.ExecuteStep,
                        durationMilliseconds: 5,
                        [],
                        WorkerSdkFaultDiagnosticCodes.ExecuteStep),
                    connection,
                    DiagnosticCode: null)));
            return;
        }

        var mpSucceeded = options.Scenario != SmokeWorkerScenario.MpFailure;
        // mp-partial-success: the first execution returns MP code 4 (PARTIAL SUCCESS)
        // with its outputs and the second code 2, so the reported state is per call.
        // The third returns code 4 without its outputs, so the code arrives inside a
        // typed output failure. Later executions return code 2.
        var partialSuccess = options.Scenario == SmokeWorkerScenario.MpPartialSuccess &&
            executionCount is 1 or 3;
        var outputFailure = options.Scenario == SmokeWorkerScenario.OutputFailure ||
            (options.Scenario == SmokeWorkerScenario.MpPartialSuccess && executionCount == 3);
        var diagnosticCode = !mpSucceeded
            ? "scripted-mp-failure"
            : outputFailure
                ? "sdk-output-retrieval-failed"
                : null;
        var outputs = !mpSucceeded
            ? []
            : message.Command!.OutputArguments.Select(output =>
                CreateOutput(output, outputFailure, options.Scenario))
                .ToArray();
        channel.Send(WorkerControlMessage.ExecutionResult(
            message.CorrelationId,
            new WorkerExecutionResponse(
                WorkerExecutionResponseStatus.Completed,
                WorkerMpExecutionResult.FromEvidence(
                    executeStepReturned: true,
                    mpResultRetrieved: true,
                    mpSucceeded,
                    mpResultCode: !mpSucceeded ? 3 : partialSuccess ? 4 : 2,
                    durationMilliseconds: 5,
                    outputs,
                    diagnosticCode),
                connection,
                DiagnosticCode: null)));
    }

    private static WorkerMpOutputValue CreateOutput(
        WorkerMpOutputArgument output,
        bool outputFailure,
        SmokeWorkerScenario scenario)
    {
        if (outputFailure)
        {
            return new WorkerUnavailableOutput(output.Name, output.Kind);
        }

        var cliSmoke = scenario is SmokeWorkerScenario.CliSmokeInline or SmokeWorkerScenario.CliSmokeSpill;
        return output.Kind switch
        {
            WorkerMpValueKind.WholeNumber when scenario == SmokeWorkerScenario.CliSmokeSpill =>
                new WorkerRetrievedOutput(output.Name, output.Kind, new WorkerIntegerValue(1)),
            WorkerMpValueKind.WholeNumber => new WorkerRetrievedOutput(output.Name, output.Kind, new WorkerIntegerValue(3)),
            WorkerMpValueKind.StringList when cliSmoke => new WorkerRetrievedOutput(output.Name, output.Kind,
                new WorkerStringListValue(scenario == SmokeWorkerScenario.CliSmokeSpill ? CliSmokeSpillTags : CliSmokeTags)),
            WorkerMpValueKind.StringList => new WorkerRetrievedOutput(output.Name, output.Kind,
                new WorkerStringListValue(["scripted-tag-one", "scripted-tag-two"])),
            WorkerMpValueKind.CollectionObjectName => new WorkerRetrievedOutput(output.Name, output.Kind, new WorkerCollectionObjectNameValue(
                    "Collection",
                    "Object",
                    cliSmoke ? WorkerObjectTypeValue.Frame : WorkerObjectTypeValue.PointGroup)),
            WorkerMpValueKind.Text when scenario == SmokeWorkerScenario.LargeResult => new WorkerRetrievedOutput(output.Name, output.Kind,
                new WorkerTextValue(LargeResultText.Value)),
            _ => new WorkerRetrievedOutput(output.Name, output.Kind, new WorkerTextValue("scripted-output"))
        };
    }

    private static readonly string[] CliSmokeTags = ["2024-05-04T00:00:00Z", "scripted-tag-two"];
    private static readonly string[] CliSmokeSpillTags =
        [.. CliSmokeTags, .. Enumerable.Range(0, 512).Select(index => $"scripted-report-tag-for-file-delivery-{index:D4}")];

    // large-result: every Text output is LargeResultLength characters of a fixed
    // ASCII pattern, so its frame is just under the 1 MiB response budget. The
    // optional conformance scenario publishes the length and SHA-256 of this text,
    // and the packaged client scenario checks them.
    internal const int LargeResultLength = 1_046_528;
    private const string LargeResultPattern = "abcdefghijklmnopqrstuvwxyz0123456789";
    private static readonly Lazy<string> LargeResultText = new(() => string.Create(
        LargeResultLength, 0, static (characters, _) =>
        {
            for (var index = 0; index < characters.Length; index++)
            {
                characters[index] = LargeResultPattern[index % LargeResultPattern.Length];
            }
        }));

    private static readonly WorkerRuntimeIdentityEvidence UnavailableEvidence =
        new(Version: null, WorkerRuntimeIdentityEvidenceSource.Unavailable);

    // runtime-verified-match and runtime-verified-mismatch: the readiness probe
    // recognizes this connected SA version. Every other scenario leaves it unavailable.
    private static string? RecognizedVersion(SmokeWorkerScenario scenario) => scenario switch
    {
        SmokeWorkerScenario.RuntimeVerifiedMatch => "2026.1.0529.7",
        SmokeWorkerScenario.RuntimeVerifiedMismatch => "2024.1.0508.5",
        _ => null
    };

    private static WorkerConnectionSnapshot ConnectionSnapshot(
        SmokeWorkerScenario scenario,
        WorkerExecutionReadinessState readinessState,
        WorkerRuntimeIdentityEvidence connectedSpatialAnalyzer)
    {
        var connected = scenario != SmokeWorkerScenario.Disconnected;
        return new WorkerConnectionSnapshot(
            connected ? WorkerConnectionState.Connected : WorkerConnectionState.Faulted,
            readinessState,
            StatusCode: connected ? 0 : -1,
            Attempt: 1,
            MaximumAttempts: 1,
            connected ? "connect-ex-connected" : "sdk-connection-not-ready",
            DateTimeOffset.UtcNow,
            new WorkerRuntimeIdentitySnapshot(ActivatedSdk(scenario), connectedSpatialAnalyzer));
    }

    // The worker observes the activated SDK once, at SDK start, and reports the same
    // observation in every snapshot of the generation, Ready included. The
    // runtime-verified scenarios observe it, so they need no attestation of either
    // kind; every other scenario leaves it unavailable.
    private static WorkerRuntimeIdentityEvidence ActivatedSdk(SmokeWorkerScenario scenario) =>
        RecognizedVersion(scenario) is null
            ? UnavailableEvidence
            : new WorkerRuntimeIdentityEvidence("2026.1.0529.7", WorkerRuntimeIdentityEvidenceSource.RuntimeVerified);

    private static WorkerConnectionSnapshot DisconnectedSnapshot(SmokeWorkerScenario scenario) =>
        new(
            WorkerConnectionState.Disconnected,
            WorkerExecutionReadinessState.Unverified,
            StatusCode: null,
            Attempt: 0,
            MaximumAttempts: 1,
            "sdk-started",
            DateTimeOffset.UtcNow,
            new WorkerRuntimeIdentitySnapshot(ActivatedSdk(scenario), UnavailableEvidence));

    private static bool ClaimFirstExecution(string? statePath)
    {
        if (string.IsNullOrWhiteSpace(statePath))
        {
            throw new InvalidOperationException(
                "The hang-first-execute scenario requires a state path.");
        }

        try
        {
            using var marker = new FileStream(
                statePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private enum SmokeWorkerScenario
    {
        Ready,
        Disconnected,
        MpFailure,
        OutputFailure,
        SdkCallFaulted,
        MpPartialSuccess,
        DelayFirstExecute,
        DelayFirstConnect,
        HangFirstExecute,
        LargeResult,
        CliSmokeInline,
        CliSmokeSpill,
        RuntimeVerifiedMatch,
        RuntimeVerifiedMismatch
    }

    private sealed record SmokeWorkerOptions(
        string PipeName,
        SmokeWorkerScenario Scenario,
        string? StatePath,
        string? ExitSignalPath)
    {
        public static SmokeWorkerOptions Parse(string[] arguments)
        {
            if (!TryGetArgument(arguments, "--control-pipe", out var pipeName))
            {
                throw new ArgumentException(
                    "The control pipe argument is required.",
                    nameof(arguments));
            }

            var scenarioName =
                Environment.GetEnvironmentVariable("BRIOSA_TEST_WORKER_SCENARIO") ??
                "ready";
            var scenario = scenarioName switch
            {
                "ready" => SmokeWorkerScenario.Ready,
                "disconnected" => SmokeWorkerScenario.Disconnected,
                "mp-failure" => SmokeWorkerScenario.MpFailure,
                "output-failure" => SmokeWorkerScenario.OutputFailure,
                "sdk-call-faulted" => SmokeWorkerScenario.SdkCallFaulted,
                "mp-partial-success" => SmokeWorkerScenario.MpPartialSuccess,
                "delay-first-execute" => SmokeWorkerScenario.DelayFirstExecute,
                "delay-first-connect" => SmokeWorkerScenario.DelayFirstConnect,
                "hang-first-execute" => SmokeWorkerScenario.HangFirstExecute,
                "large-result" => SmokeWorkerScenario.LargeResult,
                "cli-smoke-inline" => SmokeWorkerScenario.CliSmokeInline,
                "cli-smoke-spill" => SmokeWorkerScenario.CliSmokeSpill,
                "runtime-verified-match" => SmokeWorkerScenario.RuntimeVerifiedMatch,
                "runtime-verified-mismatch" => SmokeWorkerScenario.RuntimeVerifiedMismatch,
                _ => throw new ArgumentOutOfRangeException(
                    nameof(arguments),
                    scenarioName,
                    "The smoke worker scenario is not supported.")
            };
            return new SmokeWorkerOptions(
                pipeName,
                scenario,
                Environment.GetEnvironmentVariable(
                    "BRIOSA_TEST_WORKER_STATE_PATH"),
                Environment.GetEnvironmentVariable(
                    "BRIOSA_TEST_WORKER_EXIT_SIGNAL_PATH"));
        }

        private static bool TryGetArgument(
            string[] arguments,
            string name,
            out string value)
        {
            var index = Array.IndexOf(arguments, name);
            if (index >= 0 && index + 1 < arguments.Length)
            {
                value = arguments[index + 1];
                return true;
            }

            value = string.Empty;
            return false;
        }
    }
}
