using System.Text.Json.Nodes;
using Grpc.Core;

namespace Briosa.Cli.Engine;

/// <summary>
/// The unary calls started by one lifecycle command. The async scope follows the
/// command, including on an MCP connection shared by successive tool calls.
/// </summary>
internal sealed class LifecycleRequestTimings : IDisposable
{
    public const string Member = "grpc_requests";

    private static readonly AsyncLocal<LifecycleRequestTimings?> Current = new();
    private readonly LifecycleRequestTimings? _previous;
    private readonly TimeProvider _clock;
    private readonly List<Request> _requests = [];

    public LifecycleRequestTimings(TimeProvider clock)
    {
        _clock = clock;
        _previous = Current.Value;
        Current.Value = this;
    }

    public static Request? Begin(string method) => Current.Value?.Start(method);

    private Request Start(string method)
    {
        lock (_requests)
        {
            var request = new Request(method, _clock);
            _requests.Add(request);
            return request;
        }
    }

    public void WriteTo(BridgeEnvelope envelope)
    {
        if (envelope.Data is JsonObject data && data.ContainsKey(Member))
        {
            // The command has awaited each call's completion before building its result.
            lock (_requests)
            {
                data[Member] = new JsonArray(_requests.Select(request => (JsonNode)request.ToJson()).ToArray());
            }
        }
    }

    public void Dispose() => Current.Value = _previous;

    internal sealed class Request(string method, TimeProvider clock)
    {
        private readonly long _started = clock.GetTimestamp();
        private StatusCode _status = StatusCode.Unknown;
        private double _elapsedMilliseconds;

        public void Complete(Exception? failure = null)
        {
            _elapsedMilliseconds = clock.GetElapsedTime(_started).TotalMilliseconds;
            _status = failure switch
            {
                null => StatusCode.OK,
                RpcException rpc => rpc.StatusCode,
                OperationCanceledException => StatusCode.Cancelled,
                _ => StatusCode.Unknown
            };
        }

        public JsonObject ToJson()
        {
            var result = LifecycleTransport.Describe(method, _status);
            result["elapsed_milliseconds"] = _elapsedMilliseconds;
            return result;
        }
    }
}
