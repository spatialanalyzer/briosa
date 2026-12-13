using Google.Protobuf;

namespace Briosa.Desktop;

public sealed record DesktopState
{
    public bool Available { get; init; }
    public bool CanManage { get; init; }
    public bool Ready { get; init; }
    public bool NeedsAttention { get; init; }
    public string Heading { get; init; } = "Server stopped";
    public string Guidance { get; init; } = "Start the API host when you are ready to use Briosa.";
    public string Host { get; init; } = "Stopped";
    public string Endpoint { get; init; } = "";
    public DateTimeOffset? ObservedAt { get; init; }
    public GetServerInfoResponse? Info { get; init; }
    public SpatialAnalyzerSdkLifecycleState? Sdk { get; init; }
    public SpatialAnalyzerLifecycleState? Application { get; init; }

    public bool CanStartSdk => CanManage && Available && Sdk?.SdkState == SpatialAnalyzerSdkState.Stopped;
    public bool IdentityMismatch => Info?.ActivatedSdkIdentity?.MatchState == RuntimeIdentityMatchState.Mismatch ||
        Info?.ConnectedSpatialAnalyzerIdentity is { Source: RuntimeIdentityEvidenceSource.RuntimeVerification,
            MatchState: RuntimeIdentityMatchState.Mismatch };
    public bool CanConnect => CanManage && Available && !IdentityMismatch && CanAttachToApplication(Application) &&
        Sdk is { SdkState: SpatialAnalyzerSdkState.Running,
        ConnectionState: SpatialAnalyzerConnectionState.Disconnected, RecoveryState: SpatialAnalyzerSdkRecoveryState.NotRequired };
    // A retryable fault can precede attachment and the runtime connected-SA observation.
    // An attached generation needs to be stopped before it can run another readiness probe.
    public bool CanReconnect => CanManage && Available && !Ready && !IdentityMismatch && CanAttachToApplication(Application) &&
        Info?.ActivatedSdkIdentity?.MatchState == RuntimeIdentityMatchState.ExactMatch && Sdk is { SdkState: SpatialAnalyzerSdkState.Running,
        ConnectionState: SpatialAnalyzerConnectionState.Faulted, RecoveryState: SpatialAnalyzerSdkRecoveryState.NotRequired };
    public bool CanRecover => CanManage && Available && Sdk?.RecoveryState is SpatialAnalyzerSdkRecoveryState.RecoveryAvailable
        or SpatialAnalyzerSdkRecoveryState.OperatorActionRequired;
    public bool CanStopSdk => CanManage && Available && Sdk is { HasSdkGeneration: true } &&
        Sdk.SdkState is SpatialAnalyzerSdkState.Running or SpatialAnalyzerSdkState.Ready or SpatialAnalyzerSdkState.Faulted;
    public bool OutcomeUnknown => HasUnknownOutcome(Sdk);

    private static bool HasUnknownOutcome(SpatialAnalyzerSdkLifecycleState? sdk) =>
        sdk?.LastIncident is { HasExecutionDisposition: true, ExecutionDisposition: ExecutionDisposition.StartedOutcomeUnknown };

    private static bool CanAttachToApplication(SpatialAnalyzerLifecycleState? application) =>
        application?.ApplicationState is SpatialAnalyzerApplicationState.Running or SpatialAnalyzerApplicationState.Ambiguous;

    // A field that a later server adds is ignored, never a parse failure, but a value this
    // Control Center does not recognize makes the whole reply not recognized (#400).
    // Control Center 0.10.0 parsed strictly, so it reads only the server in its own package.
    public static DesktopState FromReply(DesktopReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var info = DesktopReplyReader.Read<GetServerInfoResponse>(reply.ServerInfoJson, out var infoRecognized);
        var sdk = DesktopReplyReader.Read<SpatialAnalyzerSdkLifecycleState>(reply.SdkStateJson, out var sdkRecognized);
        var application = DesktopReplyReader.Read<SpatialAnalyzerLifecycleState>(
            reply.ApplicationStateJson, out var applicationRecognized);
        if (!infoRecognized || !sdkRecognized || !applicationRecognized) return NotRecognized(reply);
        bool available = reply.HostState == "Running";
        bool ready = available && info.ReadyForMp && sdk.ReadyForMp;
        var (heading, guidance, attention) = Describe(reply.HostState, info, sdk, application, ready, reply.CanManage);
        if (available && HasUnknownOutcome(sdk))
        {
            if (ready) heading = "Ready — earlier command outcome unknown";
            guidance += "\nAn earlier command may have run. Inspect SpatialAnalyzer before deciding what to do. Recovery does not replay it or establish its result.";
            attention = true;
        }
        return new DesktopState
        {
            Available = available, CanManage = reply.CanManage, Ready = ready, NeedsAttention = attention,
            Heading = heading, Guidance = guidance, Host = reply.HostState, Endpoint = reply.Endpoint,
            ObservedAt = DateTimeOffset.Now, Info = info, Sdk = sdk, Application = application
        };
    }

    // Nothing is offered or claimed from a reply this Control Center cannot read in full.
    private static DesktopState NotRecognized(DesktopReply reply) => new()
    {
        Available = false, CanManage = false, Ready = false, NeedsAttention = true,
        Heading = "Status not recognized", Host = reply.HostState, Endpoint = reply.Endpoint,
        ObservedAt = DateTimeOffset.Now, Guidance =
            "The server reported a state that this Control Center does not recognize, so no action is offered. Use the Control Center from the server's own package."
    };

    public DesktopState Unavailable(string heading = "Status unavailable") => this with
    {
        Available = false, CanManage = false, Ready = false, NeedsAttention = true,
        Heading = heading, Host = "Unavailable", Guidance = ObservedAt is null
            ? "No status has been observed from this server yet. Refresh after checking the server; no action has been retried."
            : "The last observation is shown below. Refresh after checking the server; no action has been retried."
    };

    // Once a server has exited there is nothing left to refresh, so the guidance names the next step.
    // Exit codes 2 and 3 are the server's documented startup refusals; an exit record from an
    // earlier server, or one left by a crash, carries no reason.
    public DesktopState Exited(bool? clean, int? exitCode) => Stopped(exitCode switch
    {
        ServerExitCode.InvalidConfiguration or ServerExitCode.EndpointBindFailed => StartupRefusal(exitCode.Value),
        _ when clean == true => ("Server exited", "The server stopped. Start the API host when you are ready to use Briosa."),
        _ when clean == false => ("Server startup or shutdown failed", "The server stopped without recording a reason. " + FindTheError),
        _ => ("Server exited", "The server is no longer running and recorded no reason. " + FindTheError)
    });

    // An owned server that exited, or could not be launched, before it answered.
    public DesktopState StartupFailed(int? exitCode) => Stopped(exitCode switch
    {
        null => ("Server startup failed", "Briosa.Server.exe could not be launched. Check that the complete package is installed, then start the server again."),
        0 => ("Server exited", "The server stopped during startup. Start the API host when you are ready to use Briosa."),
        ServerExitCode.InvalidConfiguration or ServerExitCode.EndpointBindFailed => StartupRefusal(exitCode.Value),
        _ => ("Server startup failed", "The server exited during startup without a documented reason. " + FindTheError)
    });

    private const string FindTheError =
        "Check the server log, or run Briosa.Server.exe from a command prompt with the same settings to see the error, then start the server again.";

    private static (string, string) StartupRefusal(int exitCode) => exitCode == ServerExitCode.InvalidConfiguration
        ? ("Server startup failed · invalid configuration",
            "The server refused its configuration and did not start. Run Briosa.Server.exe from a command prompt with the same settings to see which setting it refuses, correct that setting, then start the server again.")
        : ("Server startup failed · endpoint unavailable",
            "The server could not listen on its configured endpoint, usually because another program, such as another Briosa server, is using the port. Stop that program or set Briosa:Endpoint:Port to a free port, then start the server again.");

    private DesktopState Stopped((string Heading, string Guidance) description) => this with
    {
        Available = false, CanManage = false, Ready = false, NeedsAttention = true,
        Heading = description.Heading, Host = "Unavailable", Guidance = description.Guidance
    };

    private static (string, string, bool) Describe(string host, GetServerInfoResponse info,
        SpatialAnalyzerSdkLifecycleState sdk, SpatialAnalyzerLifecycleState application, bool ready, bool canManage)
    {
        if (host != "Running") return ("Server · " + host, "Waiting for the API host. No SDK connection is started automatically.", host == "Failed");
        if (sdk.RecoveryState is SpatialAnalyzerSdkRecoveryState.OperatorActionRequired or SpatialAnalyzerSdkRecoveryState.Blocked)
            return ("Operator action required", (canManage ? "Establish" : "Ask the server owner to establish") +
                " a clean SDK/SpatialAnalyzer execution owner before recovery. Repeated reconnects can leave competing SDK clients.", true);
        if (sdk.RecoveryState == SpatialAnalyzerSdkRecoveryState.RecoveryAvailable)
            return ("SDK recovery required", (canManage ? "Recover" : "Ask the server owner to recover") +
                " the stopped or faulted SDK generation, then connect explicitly. Commands are not replayed.", true);
        if (ready) return ("Ready for commands", "The SDK connection, both version identities, and execution channel meet readiness requirements for this generation.", false);
        if (sdk.SdkState == SpatialAnalyzerSdkState.Stopped)
            return ("Server running · SDK stopped", (canManage ? "Start" : "Ask the server owner to start") +
                " the SDK, then connect to the separately running SpatialAnalyzer application.", false);
        if (info.ActivatedSdkIdentity is { MatchState: RuntimeIdentityMatchState.Mismatch } activatedSdk)
        {
            var guidance = activatedSdk.Source switch
            {
                RuntimeIdentityEvidenceSource.RuntimeVerification => (canManage ? "Stop" : "Ask the server owner to stop") +
                    " the SDK and register the matching SDK for SpatialAnalyzer " +
                    DesktopProtocol.Target + " using the vendor's installation tools, then start the SDK and connect again.",
                RuntimeIdentityEvidenceSource.OperatorAttestation => FallbackMismatchGuidance("activated SDK", canManage),
                _ => "Review the activated SDK evidence. Its version must match SpatialAnalyzer " + DesktopProtocol.Target + "."
            };
            return ("Version mismatch", guidance, true);
        }
        if (info.ConnectedSpatialAnalyzerIdentity is { Source: RuntimeIdentityEvidenceSource.RuntimeVerification,
            MatchState: RuntimeIdentityMatchState.Mismatch })
            return ("Version mismatch", canManage
                ? "Stop the SDK. Make sure SpatialAnalyzer " + DesktopProtocol.Target +
                    " is the first eligible instance to open so it owns SDK communication. Start the SDK, then connect again."
                : "Ask the server owner to stop the SDK and make sure SpatialAnalyzer " + DesktopProtocol.Target +
                    " is the first eligible instance to open, then start the SDK and connect again.", true);
        if (sdk is { SdkState: SpatialAnalyzerSdkState.Running,
            ConnectionState: SpatialAnalyzerConnectionState.Faulted or SpatialAnalyzerConnectionState.Connected } &&
            info.ActivatedSdkIdentity?.MatchState != RuntimeIdentityMatchState.ExactMatch)
            return ("Version identity unavailable", "Briosa could not read the activated SDK version. If you can verify it, " +
                FallbackUnavailableGuidance("activated SDK", canManage), true);
        if (sdk is { SdkState: SpatialAnalyzerSdkState.Running, ConnectionState: SpatialAnalyzerConnectionState.Connected })
        {
            if (info.ConnectedSpatialAnalyzerIdentity is { Source: RuntimeIdentityEvidenceSource.OperatorAttestation,
                MatchState: RuntimeIdentityMatchState.Mismatch })
                return ("Version mismatch", FallbackMismatchGuidance("connected SA", canManage), true);
            if (info.ConnectedSpatialAnalyzerIdentity?.MatchState != RuntimeIdentityMatchState.ExactMatch)
                return ("Version identity unavailable", "Briosa could not read the connected SpatialAnalyzer version. If you can verify the running application, " +
                    FallbackUnavailableGuidance("optional connected SA", canManage), true);
        }
        if (!CanAttachToApplication(application) && sdk is { SdkState: SpatialAnalyzerSdkState.Running,
            ConnectionState: SpatialAnalyzerConnectionState.Disconnected or SpatialAnalyzerConnectionState.Faulted })
        {
            var action = sdk.ConnectionState == SpatialAnalyzerConnectionState.Faulted ? "Reconnect" : "Connect";
            return ("Waiting for SpatialAnalyzer", "Make sure SpatialAnalyzer " + DesktopProtocol.Target +
                (canManage ? " is running, then select " + action + "."
                    : " is running, then ask the server owner to connect the SDK."), false);
        }
        if (sdk.ConnectionState == SpatialAnalyzerConnectionState.Disconnected)
            return ("SDK disconnected", (canManage ? "Connect" : "Ask the server owner to connect") +
                " to the local SpatialAnalyzer application when its environment is ready.", false);
        return ("Commands unavailable", "Review SDK state, identity evidence, and the latest diagnostic before taking another action.", sdk.SdkState == SpatialAnalyzerSdkState.Faulted);
    }

    private static string FallbackUnavailableGuidance(string identity, bool canManage) => canManage
        ? $"stop the server and supply {identity} fallback evidence in Connection setup. Start the server and SDK, then connect again."
        : $"ask the server owner to supply {identity} fallback evidence in the launch configuration, then restart the server and SDK and connect again.";

    private static string FallbackMismatchGuidance(string identity, bool canManage) =>
        (canManage
            ? $"Stop the server. Clear or correct the {identity} fallback in Connection setup or the server configuration file. " +
                "For environment variables, clear or correct the pair, choose Exit tray application, then relaunch Control Center from the corrected environment. "
            : $"Ask the server owner to clear or correct the {identity} fallback in the launch configuration, then restart the server. ") +
        "An unreadable version requires verified matching evidence.";

    public static string IdentityText(RuntimeIdentityEvidence? identity) => identity is null ? "Unavailable" :
        $"{SafeText.IdentityVersion(identity)} · {SafeText.Label(identity.Source)} · {SafeText.Label(identity.MatchState)}";
}
