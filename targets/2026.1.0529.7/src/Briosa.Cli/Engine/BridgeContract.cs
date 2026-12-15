namespace Briosa.Cli.Engine;

/// <summary>
/// The fixed facts of the one exact target this build serves. Each is a reviewed
/// fact of this target's server, not a setting.
/// </summary>
internal static class BridgeContract
{
    /// <summary>The exact SpatialAnalyzer release this build attaches to.</summary>
    public const string SpatialAnalyzerTarget = "2026.1.0529.7";

    /// <summary>The stable protobuf package of every Briosa target.</summary>
    public const string ProtocolPackage = "briosa";

    /// <summary>
    /// The compatibility major this build understands, which Server 0.14.0 is the first
    /// to declare. A server that declares any other major is refused after the first
    /// discovery read, before any listing, operation, or lifecycle request.
    /// </summary>
    public const uint CompatibilityMajor = 4;

    /// <summary>
    /// The lowest revision of that major whose server is sent an operation or a
    /// lifecycle change, as <c>version</c> reports it. Every revision of the major
    /// enforces the caller restriction header, reports <c>mp_step</c>, and describes
    /// request options and denials, so it is the major's first revision and the major
    /// check in <see cref="ServerAssessment"/> is the whole gate. A feature that needs a
    /// later revision must be checked there.
    /// </summary>
    public const uint MinimumExecutionRevision = 0;

    /// <summary>
    /// How help, tool descriptions, and guidance name the servers this build works with.
    /// Server 0.14.0 is the first release that declares <see cref="CompatibilityMajor"/>
    /// for this target.
    /// </summary>
    public const string ServerVersions = "Server 0.14.0 or later for SA " + SpatialAnalyzerTarget;

    /// <summary>The binary trailer that carries the typed <c>OperationError</c>.</summary>
    public const string OperationErrorTrailer = "briosa-operation-error-bin";

    /// <summary>The request header that narrows admission for one call.</summary>
    public const string CallerRestrictionHeader = "briosa-caller-restriction";

    /// <summary>
    /// The restriction every read-only call sends: the read-only profile, with
    /// operator UI denied, so the server enforces the promise even when its own
    /// configuration admits more.
    /// </summary>
    public const string ReadOnlyCallerRestriction = "profile=read-only; deny=interactive_ui";

    /// <summary>
    /// The server's public receive limit for one request message
    /// (<c>PublicGrpcHosting.MaximumReceiveMessageBytes</c>). A larger request is
    /// rejected by the transport before the service runs, without a typed trailer.
    /// </summary>
    public const int ServerReceiveLimitBytes = 64 * 1024;

    /// <summary>
    /// The receive allowance for one response. The server's largest public response
    /// stays below it, so the CLI never lowers what the server can return.
    /// </summary>
    public const int ClientReceiveLimitBytes = 4 * 1024 * 1024;

    /// <summary>
    /// The HTTP/2 stream receive window the CLI grants each response: more than the
    /// largest response it accepts, one message of at most
    /// <see cref="ClientReceiveLimitBytes"/> with its 5-byte length prefix. The server
    /// then never waits on the stream window for a unary response the CLI accepts, which
    /// keeps the CLI clear of an ASP.NET Core defect in the 10.0.15 runtime the server
    /// ships (dotnet/aspnetcore#70124, fixed by dotnet/aspnetcore#70100 but in no
    /// released runtime yet): when the tail
    /// of a response waits on the client's stream window and a window update races its
    /// final write, the next response on a reused stream of that connection is never
    /// sent. A <c>call</c> sends its MP call right after the capability listing, which
    /// is larger than the 65,535-byte default window, and an MP call has no default
    /// deadline, so the call could wait until it is interrupted or the connection ends.
    /// </summary>
    public const int ClientStreamWindowBytes = ClientReceiveLimitBytes + 64 * 1024;

    /// <summary>The bound on each discovery RPC. MP calls have no default deadline.</summary>
    public static readonly TimeSpan DiscoveryDeadline = TimeSpan.FromSeconds(15);

    /// <summary>The bound on opening a TCP connection to the loopback endpoint.</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
}
