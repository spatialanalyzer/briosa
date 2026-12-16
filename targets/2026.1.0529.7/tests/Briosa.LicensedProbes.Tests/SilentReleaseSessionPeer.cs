using System.Reflection;
using Briosa.Worker.Control;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.Extensions.Configuration;
using Api = global::Briosa;

namespace Briosa.LicensedProbes.Tests;

/// <summary>
/// What the server observed about its worker and SpatialAnalyzer when it answers one identity check.
/// The defaults are a healthy external session: both versions read at runtime, both exact.
/// </summary>
internal sealed record SilentReleaseObservation
{
    public const int ExpectedApplication = 2;
    public const int ExpectedSdk = 3;

    public string? SdkRuntimeVersion { get; init; } = SilentReleaseShipped.Target;

    public string? SdkAttestedVersion { get; init; }

    public string? SaRuntimeVersion { get; init; } = SilentReleaseShipped.Target;

    public string? SaAttestedVersion { get; init; }

    public int ApplicationGeneration { get; init; } = ExpectedApplication;

    public int SdkGeneration { get; init; } = ExpectedSdk;

    /// <summary>False when Connect could not confirm which application generation it attached to.</summary>
    public bool Associated { get; init; } = true;
}

/// <summary>
/// The control-plane answers of this exact target, made by the shipped server code. The server does not
/// open its internals to this test project, so the producers are called by reflection.
/// </summary>
internal static class SilentReleaseShipped
{
    /// <summary>The coordinates a 0.14.0 release build reports; a test build reports its own.</summary>
    public const string ReleaseVersion = "0.14.0";
    public const string ReleaseRevision = "0123456789abcdef0123456789abcdef01234567";

    private const string Services = "Briosa.Server.Services.";
    private const string Workers = "Briosa.Server.Workers.";
    private const string Discovery = Services + "ServerDiscoveryService";
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private static readonly Assembly Server = Assembly.Load("Briosa.Server");
    private static readonly object ReleasePolicy = CreatePolicy(("Profile", "standard"),
        ("Overrides:utility_operations:set_interaction_mode", "allow"));
    private static readonly Api.ListCapabilitiesResponse ReleaseCapabilities = ListCapabilities(ReleasePolicy);

    public static string Target { get; } = (string)TypeOf("Briosa.Server.Operations.SpatialAnalyzerApi").GetField("TargetVersion", Any)!.GetRawConstantValue()!;

    public static string ReleaseFingerprint { get; } = (string)Get(ReleasePolicy, "Fingerprint")!;

    /// <summary>The pair the server itself sends when it applies a configured interaction mode.</summary>
    public static (Api.MpInteractionMode Mp, Api.MpDialogInteractionMode Dialog) InteractionModePair { get; } =
        ((Api.MpInteractionMode)ModeConstant("MpInteractionMode"), (Api.MpDialogInteractionMode)ModeConstant("MpDialogInteractionMode"));

    public static Api.ListCapabilitiesResponse Capabilities() => ReleaseCapabilities.Clone();

    /// <summary>Capabilities of a server with other settings under Briosa:Security:Operations.</summary>
    public static Api.ListCapabilitiesResponse Capabilities(params (string Key, string Value)[] settings) =>
        ListCapabilities(CreatePolicy(settings));

    // The same composition as ServerDiscoveryService.CreateServerInfo. Only the release coordinates differ.
    public static Api.GetServerInfoResponse ServerInfo(SilentReleaseObservation seen)
    {
        var snapshot = Snapshot(seen);
        var connection = (WorkerConnectionSnapshot)Get(snapshot, "Connection")!;
        var identity = Get(snapshot, "RuntimeIdentity")!;
        var version = (Api.VersionCoordinates)Call(Services + "BuildIdentityProvider", "CreateVersionCoordinates",
            Activator.CreateInstance(TypeOf(Services + "BuildIdentityProvider")))!;
        version.BriosaVersion = ReleaseVersion;
        version.SourceRevision = ReleaseRevision;
        var info = new Api.GetServerInfoResponse
        {
            Version = version,
            Compatibility = (Api.CompatibilityContract)Call(Services + "ServerCompatibility", "Create", null)!,
            WorkerState = (Api.WorkerRuntimeState)Call(Discovery, "ToProtocolState", null, Get(snapshot, "State"))!,
            SpatialAnalyzerConnectionState = (Api.SpatialAnalyzerConnectionState)Call(Discovery, "ToProtocolState", null, connection.State)!,
            SpatialAnalyzerExecutionReadinessState = (Api.SpatialAnalyzerExecutionReadinessState)Call(
                Discovery, "ToProtocolState", null, connection.ExecutionReadinessState)!,
            ReadyForMp = (bool)Call(Services + "WorkerReadinessHealthCheck", "IsReady", null, snapshot)!,
            TargetIsolationMode = (Api.TargetIsolationMode)Get(ReleasePolicy, "TargetIsolationMode")!,
            ActivatedSdkIdentity = (Api.RuntimeIdentityEvidence)Call(Discovery, "ToProtocolIdentity", null, Get(identity, "ActivatedSdk"))!,
            ConnectedSpatialAnalyzerIdentity = (Api.RuntimeIdentityEvidence)Call(
                Discovery, "ToProtocolIdentity", null, Get(identity, "ConnectedSpatialAnalyzer"))!,
            ConfiguredSpatialAnalyzerInteractionMode = (Api.ConfiguredSpatialAnalyzerInteractionMode)Call(
                Services + "ServerLifecycleDiscovery", "ToProtocol", null, Value(Workers + "SpatialAnalyzerInteractionMode", "Silent"))!
        };
        _ = Call(Discovery, "PopulateLegacyConnectedIdentity", null, info, Get(identity, "ConnectedSpatialAnalyzer"));
        return info;
    }

    // What SpatialAnalyzerLifecycleCoordinator publishes for one eligible application it did not start.
    public static Api.GetSpatialAnalyzerStateResponse ApplicationState(SilentReleaseObservation seen) => new()
    {
        State = new()
        {
            StateRevision = 2,
            ApplicationState = Api.SpatialAnalyzerApplicationState.Running,
            Ownership = Api.SpatialAnalyzerOwnership.External,
            ApplicationGeneration = seen.ApplicationGeneration,
            DiagnosticCode = "external-spatial-analyzer-running"
        }
    };

    /// <summary>The diagnostic of an application the server could neither see nor confirm as exited.</summary>
    public static string UnconfirmedApplication { get; } = (string)TypeOf(Services + "SpatialAnalyzerLifecycleCoordinator")
        .GetField("UnconfirmedDiagnosticCode", Any)!.GetRawConstantValue()!;

    public static Api.GetSpatialAnalyzerSdkStateResponse SdkState(SilentReleaseObservation seen) => new()
    {
        State = (Api.SpatialAnalyzerSdkLifecycleState)Call(
            Services + "SpatialAnalyzerSdkLifecycleStateProjection", "ToPublicState", null, Snapshot(seen))!
    };

    // The snapshot WorkerProcessSupervisor publishes after a Connect whose readiness probe and Silent
    // command succeeded, with the exact-target policy of the server deciding the evidence.
    private static object Snapshot(SilentReleaseObservation seen)
    {
        var observed = new WorkerRuntimeIdentitySnapshot(Evidence(seen.SdkRuntimeVersion), Evidence(seen.SaRuntimeVersion));
        var policy = Call(Workers + "ExactTargetIdentityPolicy", "CreateForTesting", null, Target, seen.SdkAttestedVersion, seen.SaAttestedVersion)!;
        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["State"] = Value(Workers + "WorkerLifecycleState", "Ready"),
            ["Generation"] = seen.SdkGeneration,
            ["ProcessId"] = 4242,
            ["RecoveryCount"] = 0,
            ["LastTermination"] = Value(Workers + "WorkerTerminationKind", "None"),
            ["DiagnosticCode"] = seen.Associated ? "worker-execution-ready" : "worker-execution-ready-application-unconfirmed",
            ["Connection"] = new WorkerConnectionSnapshot(WorkerConnectionState.Connected, WorkerExecutionReadinessState.ExecutionReady,
                0, 1, 1, "execution-readiness-verified", DateTimeOffset.UnixEpoch, observed),
            ["TransitionedAt"] = DateTimeOffset.UnixEpoch,
            ["RuntimeIdentity"] = Call(Workers + "ExactTargetIdentityPolicy", "Evaluate", policy, observed),
            ["StateRevision"] = 9L,
            ["AdmissionOpen"] = true,
            ["ApplicationGeneration"] = seen.Associated ? seen.ApplicationGeneration : null
        };
        var constructor = TypeOf(Workers + "WorkerLifecycleSnapshot").GetConstructors().Single();
        return constructor.Invoke([.. constructor.GetParameters().Select(parameter =>
            values.TryGetValue(parameter.Name!, out var value) ? value : parameter.DefaultValue)]);
    }

    private static WorkerRuntimeIdentityEvidence Evidence(string? version) => new(version,
        version is null ? WorkerRuntimeIdentityEvidenceSource.Unavailable : WorkerRuntimeIdentityEvidenceSource.RuntimeVerified);

    private static object CreatePolicy(params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings.Select(static setting =>
            new KeyValuePair<string, string?>("Briosa:Security:Operations:" + setting.Key, setting.Value))).Build();
        var operations = TypeOf("Briosa.Server.Operations.SpatialAnalyzerApi").GetProperty("Operations", Any)!.GetValue(null);
        return Call("Briosa.Server.Security.OperationPolicy", "Create", null, configuration, operations, null, null)!;
    }

    public static bool AllowsRestore(WorkerMpCommand command, IMessage request)
    {
        var decision = Call("Briosa.Server.Security.OperationPolicy", "EvaluateRequest", ReleasePolicy, command, request, null)!;
        return Get(decision, "Kind")!.ToString() == "Allowed";
    }

    private static Api.ListCapabilitiesResponse ListCapabilities(object policy) =>
        (Api.ListCapabilitiesResponse)Call(Discovery, "BuildCapabilities", null, policy, false)!;

    private static object ModeConstant(string name) =>
        TypeOf(Workers + "SpatialAnalyzerInteractionModeCommand").GetField(name, Any)!.GetRawConstantValue()!;

    private static Type TypeOf(string name) => Server.GetType(name, throwOnError: true)!;

    private static object Value(string type, string name) => Enum.Parse(TypeOf(type), name);

    private static object? Get(object source, string property) => source.GetType().GetProperty(property, Any)!.GetValue(source);

    private static object? Call(string type, string method, object? instance, params object?[] arguments) =>
        TypeOf(type).GetMethods(Any).Single(candidate => candidate.Name == method && Accepts(candidate.GetParameters(), arguments))
            .Invoke(instance, arguments);

    private static bool Accepts(ParameterInfo[] parameters, object?[] arguments) =>
        parameters.Length == arguments.Length && parameters.Zip(arguments).All(static pair => pair.Second is null ||
            (Nullable.GetUnderlyingType(pair.First.ParameterType) ?? pair.First.ParameterType).IsInstanceOfType(pair.Second));
}

/// <summary>One call of any kind. <see cref="Round"/> counts the calls to the same method, from 1.</summary>
internal sealed record SilentReleaseCall(int Index, string Method, int Round, IMessage Request, CallOptions Options, string? Host);

/// <summary>
/// The server a release session talks to, in memory: the sweep's own fake job, the shipped answers of
/// the four identity reads, and Set Interaction Mode. It opens no connection and starts nothing.
/// </summary>
internal sealed class SilentReleaseSessionPeer : CallInvoker
{
    public const string ServerInfo = "/briosa.DiscoveryService/GetServerInfo";
    public const string Capabilities = "/briosa.DiscoveryService/ListCapabilities";
    public const string Application = "/briosa.SpatialAnalyzerLifecycle/GetSpatialAnalyzerState";
    public const string Sdk = "/briosa.SpatialAnalyzerSdkLifecycle/GetSpatialAnalyzerSdkState";
    public const string Restore = "/briosa.UtilityOperations/SetInteractionMode";

    private int _open;

    public SilentReleaseSessionPeer()
    {
        // One set of hooks serves every call, so a test can address any position of a session.
        Job.During = _ => During?.Invoke(Calls[^1]);
        Job.Fail = _ => Fail?.Invoke(Calls[^1]);
        Job.Alter = (_, reply) => Alter?.Invoke(Calls[^1], reply);
    }

    /// <summary>The reads of one identity check, in order.</summary>
    public static IReadOnlyList<string> IdentityReads { get; } = [ServerInfo, Capabilities, Application, Sdk];

    public SilentRegressionFakeServer Job { get; } = new();

    public List<SilentReleaseCall> Calls { get; } = [];

    /// <summary>What the server observes at the first and at the second identity check.</summary>
    public Func<int, SilentReleaseObservation> Observe { get; set; } = static _ => new();

    /// <summary>Runs while a call is open, after it was recorded.</summary>
    public Action<SilentReleaseCall>? During { get; set; }

    public Func<SilentReleaseCall, Exception?>? Fail { get; set; }

    public Action<SilentReleaseCall, IMessage>? Alter { get; set; }

    /// <summary>The status and trailers that follow the reply of an identity read or of the restore.</summary>
    public Func<SilentReleaseCall, (Status Status, Metadata Trailers)?>? Ending { get; set; }

    public int RestoreCalls => Calls.Count(static call => call.Method == Restore);

    public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
        Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
    {
        ArgumentNullException.ThrowIfNull(method);
        if (Volatile.Read(ref _open) != 0)
        {
            throw new InvalidOperationException("A second call was sent while one was open.");
        }

        var message = (IMessage)request;
        var call = new SilentReleaseCall(Calls.Count, method.FullName, 1 + Calls.Count(item => item.Method == method.FullName),
            message.Descriptor.Parser.ParseFrom(message.ToByteArray()), options, host);
        Calls.Add(call);
        if (SilentRegressionSweep.RequiredMethods.Contains(method.FullName))
        {
            return Job.AsyncUnaryCall(method, host, options, request);
        }

        Interlocked.Increment(ref _open);
        var (status, trailers) = Ending?.Invoke(call) ?? (Status.DefaultSuccess, []);
        return new(AnswerAsync<TResponse>(call), Task.FromResult(new Metadata()), () => status, () => trailers, static () => { });
    }

    private async Task<TResponse> AnswerAsync<TResponse>(SilentReleaseCall call)
    {
        try
        {
            await Task.Yield();
            During?.Invoke(call);
            if (Fail?.Invoke(call) is { } failure)
            {
                throw failure;
            }

            IMessage reply = call.Method switch
            {
                ServerInfo => SilentReleaseShipped.ServerInfo(Observe(call.Round)),
                Capabilities => SilentReleaseShipped.Capabilities(),
                Application => SilentReleaseShipped.ApplicationState(Observe(call.Round)),
                Sdk => SilentReleaseShipped.SdkState(Observe(call.Round)),
                Restore => AnswerRestore(call.Request),
                _ => throw new InvalidOperationException("The session called a method it does not need.")
            };
            Alter?.Invoke(call, reply);
            return (TResponse)reply;
        }
        finally
        {
            Interlocked.Decrement(ref _open);
        }
    }

    private static Api.SetInteractionModeResult AnswerRestore(IMessage request)
    {
        // The shipped mapping rejects a request without all three modes.
        var command = SilentRegressionShipped.CreateCommand(Restore, request);
        if (!SilentReleaseShipped.AllowsRestore(command, request))
        {
            throw SilentRegressionFailures.Typed(command.OperationId, OperationFailureKind.PolicyDenied,
                ExecutionDisposition.NotStarted, status: StatusCode.PermissionDenied);
        }

        return new() { Execution = new() { State = MpExecutionState.Succeeded, MpResultCode = 2 } };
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
